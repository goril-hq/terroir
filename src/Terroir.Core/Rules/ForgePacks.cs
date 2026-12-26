using System.Text.RegularExpressions;
using Terroir.Core.Shell;

namespace Terroir.Core.Rules;

/// <summary>
/// A forge's command-line client (<c>gh</c>, <c>glab</c>) read word by word: its write commands by
/// group and verb, and its <c>api</c> command's method, fields and input. What cannot be read (a
/// group, verb or method in a variable) is a write.
/// </summary>
public sealed class ForgeCli(string program, string forge, IReadOnlyDictionary<string, string[]> writeVerbs, IReadOnlyList<string> apiValueOptions)
{
    /// <summary>The program, by path or with <c>.exe</c>, quoted or not, then a blank.</summary>
    // Quotes or a backslash spliced between the letters (`"g"h`, `gl''ab`) are joined by the shell.
    public string Call { get; } = @"(?i)(?<![\w.$-])[""'\\]?" + string.Join(@"[""'\\]*", program.Select(c => Regex.Escape(c.ToString()))) + @"(\.exe)?[""']?(?=\s)";

    /// <summary>The reason some call of the program in <paramref name="t"/> writes, or null.</summary>
    public string? Write(string t, string shell)
    {
        var bash = shell != "powershell";
        foreach (Match m in Ps.RxMatches(t, Call))
        {
            var start = m.Index + m.Length;
            var end = HttpCallAnalysis.StatementEnd(t, start, bash);
            var words = HttpCallAnalysis.SplitCallWords(t[start..end], bash).Select(w => Word(w, bash)).ToList();
            var why = words.Count > 0 && Ps.Eq(words[0], "api") ? ApiWrite(words, t[start..end]) : CommandWrite(words);
            if (why is not null)
            {
                return why;
            }
        }

        return null;
    }

    // A word as the client receives it. A PowerShell single-quoted word is literal: its backticks and
    // dollars expand nothing, so its backticks are dropped before the dynamic check (task 5c, I1: a
    // Markdown code span in a here-string value). A name spelled with them then reads as the name.
    private static string Word(string w, bool bash) =>
        !bash && w.Length >= 2 && w[0] == '\'' && w[^1] == '\''
            ? w[1..^1].Replace("''", "'", StringComparison.Ordinal).Replace("`", "", StringComparison.Ordinal)
            : Ps.Unquote(w);

    private static bool Dynamic(string w) => w.StartsWith('$') || w.Contains("$(", StringComparison.Ordinal) || w.Contains('`');

    // The next word that is not an option, from k; -R/--repo take a value.
    private static int NextVerb(List<string> words, int k)
    {
        while (k < words.Count && words[k].StartsWith('-'))
        {
            k += words[k] is "-R" or "--repo" ? 2 : 1;
        }

        return k;
    }

    private string? CommandWrite(List<string> words)
    {
        if (words.Count == 0)
        {
            return null;
        }

        var group = words[0];
        if (Dynamic(group))
        {
            return $"a {program} command whose name is in a variable: it cannot be read before it runs.";
        }

        if (!writeVerbs.TryGetValue(group, out var verbs))
        {
            return null;
        }

        var k = NextVerb(words, 1);
        if (k >= words.Count)
        {
            return null;
        }

        var verb = words[k];
        if (Dynamic(verb))
        {
            return $"{program} {group} with a verb in a variable: it cannot be read before it runs.";
        }

        if (writeVerbs.TryGetValue(group + " " + verb, out var sub))
        {
            var j = NextVerb(words, k + 1);
            return j < words.Count && (Dynamic(words[j]) || Ps.In(words[j], sub)) ? $"{program} {group} {verb} {words[j]}, a write to {forge}." : null;
        }

        return Ps.In(verb, verbs) ? $"{program} {group} {verb}, a write to {forge}." : null;
    }

    // api: a write with a method other than GET or HEAD, or, without a method, with fields or an
    // input (the client then sends a POST). A GraphQL call with fields is a write when it holds a
    // mutation or its query comes from a file the rule cannot read.
    private string? ApiWrite(List<string> words, string segment)
    {
        string? method = null;
        string? endpoint = null;
        var fields = false;
        var fromFile = false;
        var k = 1;
        while (k < words.Count)
        {
            var w = words[k];
            var mm = Ps.CMatches(w, @"^(-X|--method=?)(.*)$");
            if (mm.Success)
            {
                method = mm.Groups[2].Value != "" ? Ps.Unquote(mm.Groups[2].Value) : k + 1 < words.Count ? words[k + 1] : "";
                k += mm.Groups[2].Value != "" ? 1 : 2;
                continue;
            }

            var fm = Ps.CMatches(w, @"^(-f|-F|--field|--raw-field)(=?)(.*)$");
            if (fm.Success)
            {
                fields = true;
                var value = fm.Groups[3].Value != "" ? fm.Groups[3].Value : k + 1 < words.Count ? words[k + 1] : "";
                fromFile |= fm.Groups[1].Value is "-F" or "--field" && Ps.Match(value, "=@");
                k += fm.Groups[3].Value != "" ? 1 : 2;
                continue;
            }

            if (Ps.CMatch(w, "^--input(=|$)"))
            {
                fields = true;
                fromFile = true;
                k += w.Contains('=') ? 1 : 2;
                continue;
            }

            if (w.StartsWith('-'))
            {
                k += apiValueOptions.Contains(w, StringComparer.Ordinal) ? 2 : 1;
                continue;
            }

            endpoint ??= w;
            k++;
        }

        if (method is not null)
        {
            return Dynamic(method) || method == "" ? $"{program} api with a method in a variable: it cannot be read before it runs."
                : Ps.In(method, ["GET", "HEAD"]) ? null
                : $"{program} api --method {method.ToUpperInvariant()}, a write to {forge}.";
        }

        if (!fields)
        {
            return null;
        }

        if (Ps.Eq(endpoint, "graphql"))
        {
            return fromFile || Ps.Match(segment, @"(?i)\bmutation\b") ? $"{program} api graphql with a mutation (or a query read from a file), a write to {forge}." : null;
        }

        return $"{program} api with fields or an input and no method: {program} sends a POST, a write to {forge}.";
    }
}

/// <summary>
/// Writes to GitHub (pack <c>github</c>): the <c>gh</c> CLI's write commands, <c>gh api</c> calls
/// that change something, HTTP calls other than GET to the API hosts, and the tools of the GitHub
/// MCP server other than its reads. What cannot be read (a verb or method in a variable) is a write.
/// </summary>
public static class GitHubPack
{
    public const string Host = @"(?i)\b(api|uploads)\.github\.com\b";

    // Write verbs by command group ("group sub" for a nested group). Groups not listed only read
    // (auth status, browse, search, status, ruleset list|view|check, run view|list|watch).
    private static readonly ForgeCli Cli = new("gh", "GitHub", new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        ["pr"] = ["create", "new", "merge", "close", "reopen", "comment", "review", "edit", "ready", "lock", "unlock", "update-branch", "revert"],
        ["issue"] = ["create", "new", "comment", "close", "reopen", "edit", "delete", "transfer", "pin", "unpin", "lock", "unlock", "develop"],
        ["release"] = ["create", "new", "upload", "delete", "delete-asset", "edit"],
        ["repo"] = ["create", "new", "delete", "edit", "fork", "rename", "archive", "unarchive", "sync"],
        ["repo deploy-key"] = ["add", "delete"],
        ["repo autolink"] = ["create", "delete"],
        ["workflow"] = ["run", "enable", "disable"],
        ["run"] = ["rerun", "cancel", "delete"],
        ["secret"] = ["set", "delete", "remove"],
        ["variable"] = ["set", "delete", "remove"],
        ["label"] = ["create", "edit", "delete", "clone"],
        ["cache"] = ["delete"],
        ["gist"] = ["create", "new", "edit", "delete", "rename"],
        ["project"] = ["create", "edit", "delete", "close", "copy", "link", "unlink", "mark-template", "item-add", "item-create", "item-edit", "item-delete", "item-archive", "field-create", "field-delete"],
        ["ssh-key"] = ["add", "delete"],
        ["gpg-key"] = ["add", "delete"],
        ["codespace"] = ["create", "delete", "edit", "stop", "rebuild"],
        ["agent-task"] = ["create"],
    },
    // gh api options that take a value as the next word.
    ["-H", "--header", "-q", "--jq", "-t", "--template", "--hostname", "--cache", "-p", "--preview"]);

    /// <summary>A <c>gh</c> call: the program, by path or as <c>gh.exe</c>, quoted or not, then a blank.</summary>
    public static string GhCall => Cli.Call;

    public static RemoteWritePack Pack { get; } = new(
        "github",
        [(t, shell, _) => Cli.Write(t, shell), HttpWrite],
        // No POST endpoint list: on GitHub every method other than GET writes (HttpWrite).
        [],
        [],
        [],
        [],
        [])
    {
        McpServers = ["github", "plugin_github_github"],
        // get_me, get_file_contents, list_issues, search_code, issue_read, pull_request_read...
        McpReadTools = @"(?i)^((get|list|search)_\w+|\w+_read)$",
    };

    private static string? HttpWrite(string t, string shell, RemoteWritePolicy policy) =>
        Ps.Match(t, Host) && HttpCallAnalysis.WriteToEndpoint(t, shell, Host)
            ? "a POST, PUT, PATCH or DELETE to the GitHub API."
            : null;
}

/// <summary>
/// Writes to GitLab (pack <c>gitlab</c>): the <c>glab</c> CLI's write commands, <c>glab api</c>
/// calls that change something, HTTP calls other than GET to a GitLab API (gitlab.com, or any host's
/// <c>/api/v4/</c> and <c>/api/graphql</c>, for self-managed instances), and the tools of a GitLab
/// MCP server other than its reads.
/// </summary>
public static class GitLabPack
{
    public const string Host = @"(?i)(\bgitlab\.com/api/|/api/v4/|/api/graphql\b)";

    private static readonly string[] Ci = ["run", "retry", "cancel", "delete", "trigger", "run-trig"];
    private static readonly string[] Variable = ["set", "update", "delete", "import"];

    // Write verbs by command group (aliases listed as their own group). Groups not listed only read
    // (auth status, changelog generate, check-update, config, help, version).
    private static readonly ForgeCli Cli = new("glab", "GitLab", new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        ["mr"] = ["create", "new", "merge", "accept", "close", "reopen", "note", "approve", "revoke", "update", "rebase", "delete", "del", "subscribe", "unsubscribe", "todo"],
        ["issue"] = ["create", "new", "close", "reopen", "note", "update", "delete", "del", "subscribe", "unsubscribe"],
        ["incident"] = ["close", "reopen", "note", "subscribe", "unsubscribe"],
        ["release"] = ["create", "new", "upload", "delete"],
        ["repo"] = ["create", "new", "delete", "fork", "transfer", "update", "mirror", "publish"],
        ["ci"] = Ci,
        ["pipe"] = Ci,
        ["pipeline"] = Ci,
        ["job"] = ["retry", "cancel", "play", "delete"],
        ["variable"] = Variable,
        ["var"] = Variable,
        ["label"] = ["create", "edit", "delete"],
        ["snippet"] = ["create", "new"],
        ["schedule"] = ["create", "delete", "run", "update"],
        ["ssh-key"] = ["add", "delete"],
        ["gpg-key"] = ["add", "delete"],
        ["deploy-key"] = ["add", "delete"],
        ["token"] = ["create", "revoke", "rotate"],
        ["milestone"] = ["create", "edit", "delete"],
        ["securefile"] = ["create", "remove", "delete"],
        ["stack"] = ["sync"],
        // A nested group needs its parent listed, even with no write verb of its own.
        ["cluster"] = [],
        ["cluster agent"] = ["bootstrap"],
        // Sends the question, and the context glab adds, to GitLab's AI: nothing leaves without a yes.
        ["duo"] = ["ask"],
    },
    // glab api options that take a value as the next word.
    ["-H", "--header", "--hostname"]);

    /// <summary>A <c>glab</c> call: the program, by path or as <c>glab.exe</c>, quoted or not, then a blank.</summary>
    public static string GlabCall => Cli.Call;

    public static RemoteWritePack Pack { get; } = new(
        "gitlab",
        [(t, shell, _) => Cli.Write(t, shell), HttpWrite],
        [],
        [],
        [],
        [],
        [])
    {
        McpServers = ["gitlab", "plugin_gitlab_gitlab"],
        // get_issue, get_merge_request_diffs, list_..., search_repositories, gitlab_search, semantic_code_search.
        McpReadTools = @"(?i)^((get|list|search)_\w+|\w+_read|\w+_search)$",
    };

    private static string? HttpWrite(string t, string shell, RemoteWritePolicy policy) =>
        Ps.Match(t, Host) && HttpCallAnalysis.WriteToEndpoint(t, shell, Host)
            ? "a POST, PUT, PATCH or DELETE to the GitLab API."
            : null;
}
