using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Projects;
using Terroir.Core.Shell;

namespace Terroir.Core.Rules;

/// <summary>The rules true on every Project, in the order the dispatcher runs them.</summary>
public static class CoreRules
{
    public static IReadOnlyList<IRule> All { get; } = [new CommitMessageRule(), new EmDashRule(), new SecretWriteRule(), new SecretLeakRule()];

    // Built from its code: the character is data here, never written literally (UR-07).
    internal const char EmDash = (char)0x2014;

    internal static int CountEmDash(string? s) => s is null ? 0 : s.Count(c => c == EmDash);
}

/// <summary>
/// A file others read as text (UR-07, narrowed on 2026-12-16): Markdown, plain text, reStructuredText,
/// AsciiDoc, HTML, or a file with no extension (README, LICENSE, CHANGELOG). Code and data files are
/// not documents. A path that cannot be read before the write runs (a variable, a wildcard, a
/// substitution, an alternate data stream, an empty path) counts as a document: fail closed.
/// </summary>
internal static class DocumentPath
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".markdown", ".mdx", ".txt", ".rst", ".adoc", ".html", ".htm",
    };

    private static readonly char[] Unreadable = ['$', '`', '%', '*', '?', '[', '{', '(', ':'];

    public static bool Is(string? path)
    {
        var name = (path ?? "").Trim().Trim('\'', '"');
        name = name[(name.LastIndexOfAny(['/', '\\']) + 1)..];
        // Windows drops trailing dots and spaces: "x.md." and "x.md " are x.md.
        name = name.TrimEnd('.', ' ');
        if (name.Length == 0 || name.IndexOfAny(Unreadable) >= 0)
        {
            return true;
        }

        var dot = name.LastIndexOf('.');
        return dot < 0 || Extensions.Contains(name[dot..]);
    }
}

/// <summary>
/// No em dash, no Claude attribution in a commit message; a card reference where the Project requires
/// one (UR-07; ported from the first Project's commit guard).
/// </summary>
public sealed class CommitMessageRule : IRule
{
    private static readonly Regex CoAuthored = new(@"(?im)co-authored-by\s*:", RegexOptions.CultureInvariant);
    private static readonly Regex Generated = new(@"(?i)generated (with|by) \[?claude", RegexOptions.CultureInvariant);
    private static readonly Regex CardReference = new(@"#\d{3,5}\b", RegexOptions.CultureInvariant);

    public string Id => "core.commit-message";

    public IReadOnlyCollection<string> Events { get; } = ["PreToolUse"];

    public bool FailClosed => false;

    public RuleVerdict Evaluate(HookContext context)
    {
        var payload = context.Payload;
        if (!payload.IsShellTool)
        {
            return RuleVerdict.None(Id);
        }

        var command = payload.Input("command");
        if (CommitAnalysis.CommitStages(command).Count == 0)
        {
            return RuleVerdict.None(Id);
        }

        var directory = CommitAnalysis.CommitDirectory(command, payload.Cwd);
        var network = false;
        string? unread = null;
        var texts = CommitAnalysis.MessageText(command, path =>
        {
            // A message file on a network or device path is never opened, so it cannot be checked.
            if (NetworkPath.Is(MessageFilePath(path, directory, payload.Cwd)))
            {
                network = true;
                return null;
            }

            var text = ReadFile(context, path, directory, payload.Cwd, out var failed);
            unread = failed ? path : unread;
            return text;
        });
        if (network)
        {
            return new RuleVerdict(Id, Decision.Deny,
                "This commit reads its message from a file on a network or device path (UNC, WebDAV, \\\\?\\, \\\\.\\). " +
                "terroir never opens one, so it cannot check the message. Write the message to a local file, or pass it with -m.");
        }

        if (unread is not null)
        {
            return new RuleVerdict(Id, Decision.Deny,
                $"This commit reads its message from {unread}, which is there and cannot be read (no plain file, over 16 MB, or held by another program), " +
                "so terroir cannot check the message. Write the message to a plain file, or pass it with -m.");
        }

        var requireCard = context.Options.RequireCardReference ||
                          (context.Project is { } project && RequiresCard(project, RepositoryTop(context, HostPath.Normalise(directory, payload.Cwd)), context.Paths));
        var problem = Problem(texts, requireCard);
        return problem is null ? RuleVerdict.None(Id) : new RuleVerdict(Id, Decision.Deny, problem);
    }

    /// <summary>
    /// Whether a commit in the repository at <paramref name="repositoryHostPath"/> names its card
    /// (rules.card_reference_repositories); a linked worktree is taken at its main checkout's place.
    /// </summary>
    public static bool RequiresCard(ProjectContext project, string? repositoryHostPath, IPathResolver? paths = null)
    {
        var rel = paths is null ? HostPath.Relative(repositoryHostPath, project.HostRoot) : ProjectResolver.ProjectRelative(project, repositoryHostPath, paths);
        return rel is not null && project.Config.Rules.CardReferenceRepositories.Any(p => p.IsMatch(rel));
    }

    // The repository's top folder: the nearest one at or above the commit's directory holding .git
    // (a folder, or a file in a worktree); git itself is never run from a hook (ADR 0011 spike).
    internal static string? RepositoryTop(HookContext context, string? directory)
    {
        for (var dir = directory; dir is not null; dir = HostPath.Parent(dir))
        {
            var local = context.Paths.Resolve(HostPath.Join(dir, ".git"), null);
            if (local is not null && (Directory.Exists(local) || File.Exists(local)))
            {
                return dir;
            }
        }

        return directory;
    }

    /// <summary>The reason to refuse the message, or null (the guard's Get-CommitMessageProblem).</summary>
    public static string? Problem(IReadOnlyList<string> texts, bool requireCardReference)
    {
        var all = string.Join("\n", texts);
        if (all.Trim().Length == 0)
        {
            return null;
        }

        var found = new List<string>();
        if (all.Contains(CoreRules.EmDash))
        {
            found.Add("an em dash (U+2014): use a comma, a colon, parentheses or two sentences");
        }

        if (CoAuthored.IsMatch(all))
        {
            found.Add("a Co-Authored-By line");
        }

        if (Generated.IsMatch(all))
        {
            found.Add("a \"Generated with Claude\" line");
        }

        if (requireCardReference && !CardReference.IsMatch(all))
        {
            found.Add("no card reference: put it after the colon, feat(scope): #4605 subject, or as a trailer, Refs: #4605");
        }

        return found.Count == 0
            ? null
            : "The commit message holds:\n  - " + string.Join("\n  - ", found) +
              "\n\nNo em dash and no Claude attribution in a commit; where the Project requires it, every commit names its card. Fix the message and commit again.";
    }

    // The host path of a -F file as the commit sees it: relative to the commit's directory, itself
    // relative to the working directory.
    private static string MessageFilePath(string path, string directory, string cwd)
    {
        var p = path.Trim().Trim('"', '\'');
        if (HostPath.IsRooted(p))
        {
            return p;
        }

        var baseDirectory = HostPath.IsRooted(directory.Trim().Trim('"', '\'')) ? directory : cwd.TrimEnd('\\', '/') + "/" + directory;
        return baseDirectory.TrimEnd('\\', '/') + "/" + p;
    }

    // A relative -F path resolves against the commit's directory, itself relative to the working directory.
    // Failed: there, and it gives no text. /dev/stdin and its like are not: here they are the service's own,
    // not the call's, and a message on the standard input is not checked.
    private static string? ReadFile(HookContext context, string path, string directory, string cwd, out bool failed)
    {
        failed = false;
        var rooted = directory.StartsWith('/') || directory.StartsWith('\\') || (directory.Length >= 2 && directory[1] == ':');
        var baseDirectory = rooted ? directory : cwd.TrimEnd('\\', '/') + "/" + directory;
        var local = context.Paths.Resolve(path, baseDirectory);
        try
        {
            return local is not null && File.Exists(local) ? PlainFile.ReadText(local) : null;
        }
        catch (IOException e)
        {
            failed = e is not (FileNotFoundException or DirectoryNotFoundException) &&
                !(local!.StartsWith("/dev/", StringComparison.Ordinal) || local.StartsWith("/proc/", StringComparison.Ordinal));
            return null;
        }
    }
}

/// <summary>
/// No write may add an em dash to a document (UR-07, <see cref="DocumentPath"/>); code and data files
/// are free. Only added ones count: the new text is compared with what it replaces, so a legacy file
/// holding one stays editable (ported from the first Project's written-text guard; its board-file part
/// is a Project rule).
/// </summary>
public sealed class EmDashRule : IRule
{
    public string Id => "core.em-dash";

    public IReadOnlyCollection<string> Events { get; } = ["PreToolUse"];

    public bool FailClosed => false;

    public RuleVerdict Evaluate(HookContext context)
    {
        var payload = context.Payload;
        var input = payload.ToolInput;
        string oldText = "", newText = "";
        if (payload.ToolName is "Write" or "Edit" or "MultiEdit" && !DocumentPath.Is(payload.Input("file_path")))
        {
            return RuleVerdict.None(Id);
        }

        switch (payload.ToolName)
        {
            case "Write":
                newText = payload.Input("content");
                oldText = ExistingContent(context, payload.Input("file_path"), payload.Cwd);
                break;
            case "Edit":
                oldText = payload.Input("old_string");
                newText = payload.Input("new_string");
                break;
            case "MultiEdit":
                if (input.ValueKind == JsonValueKind.Object && input.TryGetProperty("edits", out var edits) && edits.ValueKind == JsonValueKind.Array)
                {
                    foreach (var edit in edits.EnumerateArray())
                    {
                        oldText += Text(edit, "old_string");
                        newText += Text(edit, "new_string");
                    }
                }

                break;
            default:
                // A shell command that writes a document and carries an em dash: the text may go in it.
                // (A commit message is the commit rule's.)
                var command = payload.IsShellTool ? payload.Input("command") : "";
                if (CoreRules.CountEmDash(command) > 0 && ShellWrites.Targets(command).Where(DocumentPath.Is).ToList() is { Count: > 0 } targets &&
                    !OnlySearched(command, payload.ToolName))
                {
                    return new RuleVerdict(Id, Decision.Deny,
                        $"This command writes {string.Join(", ", targets)} with an em dash (U+2014) in its text. " +
                        "No em dash in a document (Markdown, text, HTML, no extension): use a comma, a colon, parentheses or two sentences. Code and data files may hold one.");
                }

                return RuleVerdict.None(Id);
        }

        var added = CoreRules.CountEmDash(newText) - CoreRules.CountEmDash(oldText);
        return added <= 0
            ? RuleVerdict.None(Id)
            : new RuleVerdict(Id, Decision.Deny,
                $"This {payload.ToolName} adds {added} em dash(es) (U+2014) to {payload.Input("file_path")}. " +
                "No em dash in a document (Markdown, text, HTML, no extension): use a comma, a colon, parentheses or two sentences. Code and data files may hold one.");
    }

    // A search program named plainly at the head of a stage, after bash environment assignments:
    // grep and its variants, rg, git grep, findstr, Select-String and its alias sls. A quoted name, a
    // path or a variable is no search.
    private static readonly Regex SearchStage = new(
        @"^\s*(?:[A-Za-z_][A-Za-z0-9_]*=(?:'[^']*'|""[^""]*""|[^\s'""])*\s+)*(?:grep|egrep|fgrep|rg|git\s+grep|findstr(?:\.exe)?|select-string|sls)(?=\s|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout.Value);

    /// <summary>
    /// Every em dash of the command is the pattern of a search: each sits in a stage whose program is a
    /// search (<see cref="SearchStage"/>), in a top-level pipeline that writes nothing, and none is in
    /// a substitution or anywhere the parse does not reach (a heredoc body, a grouping other than a
    /// PowerShell grouping of one search pipeline). A command
    /// that checks a file it wrote holds no em dash (<c>sed -i ... f; grep -c '&#x2014;' f</c>) then
    /// passes; any doubt keeps the deny. Read in the tool's own shell, and in both when the shell
    /// behind the tool is not known (the app's terminal).
    /// </summary>
    private static bool OnlySearched(string command, string toolName) => toolName switch
    {
        "PowerShell" => OnlySearched(command, bash: false),
        "Bash" or "Monitor" => OnlySearched(command, bash: true),
        _ => OnlySearched(command, bash: true) && OnlySearched(command, bash: false),
    };

    // A PowerShell grouping that holds one search pipeline, quotes kept whole and no nested
    // parenthesis: (Select-String -Path f -Pattern 'x' | Measure-Object).
    private static readonly Regex SearchGroup = new(
        @"\((?<inner>\s*(?:select-string|sls)\s(?:'[^'\r\n]*'|""[^""\r\n]*""|[^()'""\r\n])*)\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout.Value);

    // What a search group stands as once judged: a variable no command sets.
    private const string SearchedMarker = "$__terroir_searched__";

    private static bool OnlySearched(string command, bool bash)
    {
        var searched = 0;
        var text = command;
        if (!bash)
        {
            // A check inside a PowerShell grouping ("n: " + (Select-String ... | Measure-Object).Count):
            // the parse marks any grouping opaque, so a group that is one search pipeline writing
            // nothing is judged alone, counted, and stands as a marker in the rest of the command; the
            // statement holding it must write nothing too.
            var clean = true;
            text = SearchGroup.Replace(command, m =>
            {
                var inner = m.Groups["inner"].Value;
                if (CoreRules.CountEmDash(inner) == 0)
                {
                    return m.Value;
                }

                var pipelines = ShellParser.Split(inner, bash: false);
                if (pipelines.Count != 1 || !Searches(pipelines[0], ref searched))
                {
                    clean = false;
                }

                return SearchedMarker;
            });
            if (!clean)
            {
                return false;
            }
        }

        foreach (var pipeline in ShellParser.Split(text, bash))
        {
            if (!Searches(pipeline, ref searched) ||
                (pipeline.Stages.Any(s => s.Contains(SearchedMarker, StringComparison.Ordinal)) && ShellWrites.Targets(string.Join(" | ", pipeline.Stages)).Count > 0))
            {
                return false;
            }
        }

        return searched == CoreRules.CountEmDash(command);
    }

    /// <summary>
    /// The pipeline holds no em dash, or holds them only in search stages and writes nothing; its
    /// em dashes are added to <paramref name="searched"/>.
    /// </summary>
    private static bool Searches(ShellPipeline pipeline, ref int searched)
    {
        // An em dash the parse did not reach in this pipeline is caught by the count in OnlySearched.
        var dashed = pipeline.Stages.Where(s => CoreRules.CountEmDash(s) > 0).ToList();
        if (ShellParser.AllStages(pipeline.Children).Any(s => CoreRules.CountEmDash(s) > 0))
        {
            return false;
        }

        if (dashed.Count == 0)
        {
            return true;
        }

        if (pipeline.Opaque || pipeline.ProcOut || !dashed.All(s => SearchStage.IsMatch(s)) || ShellWrites.Targets(string.Join(" | ", pipeline.Stages)).Count > 0)
        {
            return false;
        }

        searched += dashed.Sum(CoreRules.CountEmDash);
        return true;
    }

    private static string ExistingContent(HookContext context, string hostPath, string cwd)
    {
        var local = context.Paths.Resolve(hostPath, cwd);
        try
        {
            return local is not null && File.Exists(local) ? PlainFile.ReadText(local) : "";
        }
        catch (IOException)
        {
            return "";
        }
    }

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}

/// <summary>
/// A watched secret found in a tool's input or output is reported at once, as the first Project's
/// client AI policy requires (ported from its leak detector). Exact values only: raw, base64 of
/// ":" + value (the Basic credential), base64 of the value (UTF-8, as the store hashes them), with
/// JSON-escaped slashes too. The secrets are the ones registered with terroir secret set, read from
/// the store in the data root (audit CTRL-01): the rule sees names, never a value. Two views are
/// scanned: the raw payload (JSON, as sent) and its decoded strings, where a value holding a quote,
/// a backslash or a tab, or written with \u escapes, appears as it was.
/// </summary>
public sealed class SecretLeakRule : IRule
{
    public string Id => "core.secret-leak";

    public IReadOnlyCollection<string> Events { get; } = ["PostToolUse"];

    public bool FailClosed => false;

    public RuleVerdict Evaluate(HookContext context)
    {
        IReadOnlyList<string> names;
        try
        {
            // One read of the store per call. Nothing watched (every install until secret set is run):
            // no scan, no decoded view. The raw scan first, on its own: nothing about the decoded view
            // may stop it; when it found every secret, the decoded view has nothing left to find.
            var secrets = context.Secrets.Current();
            if (secrets.Count == 0)
            {
                return RuleVerdict.None(Id);
            }

            var raw = secrets.Find(context.Payload.RawText);
            names = raw.Count == secrets.Count ? raw : Merge(raw, secrets.Find(Decoded(context.Payload)));
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            // The tool has already run: this only tells the session the detector is blind. No path,
            // no message of the exception (it names the store's path).
            return new RuleVerdict(Id, Decision.Deny,
                "the leak detector cannot read its secret store, so this call was not checked for a leak. The call itself ran: keep working, and tell the user once that the detector is blind until they run terroir doctor.");
        }

        return names.Count == 0
            ? RuleVerdict.None(Id)
            : new RuleVerdict(Id, Decision.Deny,
                $"SECRET LEAK: the value of {string.Join(", ", names)} appeared in this {context.Payload.ToolName} call, so it is now in the conversation and in the transcript. " +
                "Stop and tell the user now: which secret, which call, and that the leak must be reported. Recommend revoking that token, which is the user's act. Never repeat the value.");
    }

    /// <summary>The names found in either view (raw and decoded), sorted ordinal; names only.</summary>
    public static IReadOnlyList<string> Scan(ISecretSource secrets, string raw, string decoded) =>
        Merge(secrets.Find(raw), secrets.Find(decoded));

    // The decoded view, or nothing when it cannot be built: the raw scan has run already. Decode
    // does not throw; this keeps a future change to it from blinding the detector.
    private static string Decoded(HookPayload payload)
    {
        try
        {
            return payload.DecodedText;
        }
        catch (Exception e) when (e is not (OutOfMemoryException or DeadlineExceededException))
        {
            return "";
        }
    }

    private static IReadOnlyList<string> Merge(IReadOnlyList<string> found, IReadOnlyList<string> more)
    {
        if (more.Count == 0)
        {
            return found;
        }

        var names = found.Union(more, StringComparer.Ordinal).ToList();
        names.Sort(StringComparer.Ordinal);
        return names;
    }

    /// <summary>
    /// The names whose value appears in <paramref name="text"/>, raw or encoded, sorted: the matching
    /// semantics <see cref="SecretStore.Find"/> reproduces on hashes (vectors, <see cref="FixedSecretSource"/>).
    /// </summary>
    public static IReadOnlyList<string> Find(string text, IReadOnlyDictionary<string, string> secrets)
    {
        var names = new List<string>();
        if (string.IsNullOrEmpty(text))
        {
            return names;
        }

        foreach (var (name, value) in secrets)
        {
            string[] forms =
            [
                value,
                Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + value)),
                Convert.ToBase64String(Encoding.UTF8.GetBytes(value)),
            ];
            if (forms.Any(f => text.Contains(f, StringComparison.Ordinal) || text.Contains(f.Replace("/", "\\/"), StringComparison.Ordinal)))
            {
                names.Add(name);
            }
        }

        names.Sort(StringComparer.Ordinal);
        return names;
    }
}

/// <summary>
/// A credential written where it stays (core.secret-write): a file the edit tools write, or a shell
/// command (its text lands in the transcript and often in a file). Formats that cannot be mistaken
/// for anything else only: GitHub, GitLab, AWS, Slack, Anthropic and OpenAI tokens, private key
/// blocks, JWTs, storage account keys, a literal Basic authorization header. Refused before the call;
/// the post-call leak rule still watches the exact values of the user's own secrets.
/// </summary>
public sealed class SecretWriteRule : IRule
{
    private static readonly (string Name, Regex Pattern)[] Formats =
    [
        ("a GitHub token", new(@"\b(ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{36}\b|\bgithub_pat_[A-Za-z0-9_]{60,}", RegexOptions.CultureInvariant)),
        ("a GitLab token", new(@"\bglpat-[A-Za-z0-9_-]{20,}", RegexOptions.CultureInvariant)),
        ("an AWS access key", new(@"\b(AKIA|ASIA)[0-9A-Z]{16}\b", RegexOptions.CultureInvariant)),
        ("a private key", new(@"-----BEGIN ([A-Z0-9]+ )*PRIVATE KEY-----", RegexOptions.CultureInvariant)),
        ("a Slack token", new(@"\bxox[abprs]-[A-Za-z0-9-]{10,}", RegexOptions.CultureInvariant)),
        ("an Anthropic API key", new(@"\bsk-ant-[A-Za-z0-9_-]{20,}", RegexOptions.CultureInvariant)),
        ("an OpenAI API key", new(@"\bsk-(proj-)?[A-Za-z0-9_-]{40,}", RegexOptions.CultureInvariant)),
        ("a JWT", new(@"\beyJ[A-Za-z0-9_-]{10,}\.eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}", RegexOptions.CultureInvariant)),
        ("a storage account key", new(@"(?i)AccountKey=[A-Za-z0-9+/]{40,}={0,2}", RegexOptions.CultureInvariant)),
        ("a Basic authorization header", new(@"(?i)Authorization[""']?\s*[:=]\s*[""']?Basic\s+[A-Za-z0-9+/]{16,}={0,2}", RegexOptions.CultureInvariant)),
    ];

    public string Id => "core.secret-write";

    public IReadOnlyCollection<string> Events { get; } = ["PreToolUse"];

    public bool FailClosed => false;

    public RuleVerdict Evaluate(HookContext context)
    {
        var payload = context.Payload;
        string added;
        string old = "";
        switch (payload.ToolName)
        {
            case "Write":
                added = payload.Input("content");
                break;
            case "Edit":
                added = payload.Input("new_string");
                old = payload.Input("old_string");
                break;
            case "MultiEdit":
                added = payload.ToolInput.ValueKind == JsonValueKind.Object && payload.ToolInput.TryGetProperty("edits", out var edits) && edits.ValueKind == JsonValueKind.Array
                    ? string.Join("\n", edits.EnumerateArray().Select(e => e.TryGetProperty("new_string", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : ""))
                    : "";
                break;
            default:
                added = payload.IsShellTool ? payload.Input("command") : "";
                break;
        }

        foreach (var (name, pattern) in Formats)
        {
            // A credential already in the replaced text is not added by this edit.
            if (pattern.Matches(added).Any(m => !old.Contains(m.Value, StringComparison.Ordinal)))
            {
                return new RuleVerdict(Id, Decision.Deny,
                    $"This {payload.ToolName} writes {name}. A credential never goes in a file or a command: reference it by name " +
                    "(an environment variable, a credential store) and read it at run time. Where a test needs one, build an obviously fake value at run time.");
            }
        }

        return RuleVerdict.None(Id);
    }
}
