using System.Text;
using System.Text.RegularExpressions;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using static Terroir.Core.Shell.ShellPatterns;

namespace Terroir.Core.Shell;

/// <summary>
/// The shell analysis behind the remote-writes rule, ported by parity from the first Project's
/// guard-remote-writes.ps1 (2026-11-28): which text the command-level rules read, whether the command
/// runs text nobody can read first, and which scripts it may run, to be scanned. One instance per
/// command; its state is the guard's script-scope state, set in the same order.
/// </summary>
public sealed partial class RemoteWriteAnalyzer(Func<string, string?> resolve)
{
    private static readonly string[] ReadOnlyCommandsBase =
    [
        "grep", "egrep", "fgrep", "rg", "cat", "head", "tail", "wc", "diff", "cmp", "ls", "dir",
        "cp", "copy", "copy-item", "cpi", "get-content", "gc", "type", "select-string", "sls",
        "test-path", "get-item", "gi", "get-childitem", "gci", "get-filehash",
        "select-object", "select", "measure-object", "measure", "sort-object", "sort", "uniq",
        "out-string", "format-table", "ft", "format-list", "fl",
        "rm", "del", "remove-item", "ri",
        "mv", "move", "move-item", "mi",
        "tee", "tee-object",
    ];

    private static readonly string[] TextFilters =
    [
        "cut", "tr", "nl", "fold", "rev", "tac", "paste", "column", "od", "hexdump", "strings", "file",
        "md5sum", "sha1sum", "sha256sum", "sha512sum", "cksum", "stat", "du",
        "basename", "dirname", "realpath", "readlink",
    ];

    private static readonly string[] ReadOnlyCommands = [.. ReadOnlyCommandsBase, .. TextFilters];
    private static readonly string[] ReadOnlyGit = ["add", "diff", "log", "show", "status", "commit", "blame", "ls-files", "grep", "mv", "update-index", "hash-object"];
    private static readonly string[] PsPrintCommands =
        ["write-host", "write-output", "echo", "write", "write-verbose", "write-warning", "write-information", "write-debug", "out-host", "out-null", "out-default"];
    private static readonly string[] CopyCommands = ["cp", "copy", "copy-item", "cpi", "mv", "move", "move-item", "mi"];
    private static readonly string[] DownloadCommands = ["curl", "wget", "iwr", "irm", "invoke-webrequest", "invoke-restmethod", "start-bitstransfer"];
    private static readonly string[] WriteCmdlets = ["tee", "tee-object", "set-content", "sc", "add-content", "ac", "out-file"];
    private static readonly string[] InertCommands =
        ["mkdir", "md", "rmdir", "touch", "chmod", "echo", "printf", "test", "[", "[[", "true", "false", "cd", "chdir", "pushd", "popd", "pwd", "set-location", "sl", "get-location", "gl"];
    private static readonly string[] ShellCommands = ["bash", "sh", "zsh", "dash", "ksh", "pwsh", "powershell", "cmd", "iex", "invoke-expression", "source", "."];
    private static readonly string[] ScriptLanguages = ["python", "python3", "py", "node", "perl", "ruby"];
    private static readonly string[] RunnerCommands =
    [
        .. ShellCommands, .. ScriptLanguages, "start-process", "saps", "start", "invoke-command", "icm",
        "import-module", "ipmo", "wscript", "cscript", "msiexec", "xargs", "env", "nohup", "time", "exec", "sudo", "timeout", "call",
    ];
    private static readonly string[] LiteralWriters = ["echo", "printf", "set-content", "sc", "add-content", "ac", "write-output", "write"];
    // The programs that run their arguments as a program: the word they run is the call.
    private static readonly string[] WrapperCommands =
        ["timeout", "nohup", "time", "env", "exec", "nice", "ionice", "setsid", "stdbuf", "chrt", "taskset", "flock", "sudo", "doas", "unbuffer", "watch"];
    private const string DownloadText =
        @"(?i)(?<![\w-])(irm|iwr|invoke-restmethod|invoke-webrequest|curl|wget|start-bitstransfer)(\.exe)?(?![\w-])|downloadstring|downloadfile|downloaddata";

    private const string PipedReason =
        "a download run without being read: its text goes straight to a shell, an interpreter or iex, and the guard cannot see it. Ask the user.";
    private const string MadeReason =
        "a file this command downloads or generates (curl, wget, Invoke-WebRequest, git show, a script's output), then runs. The guard cannot read that text before it runs. Ask the user.";

    private bool _evalInCommand = true; // fail closed until set per command

    // An analysis that fails (a pattern past its time limit, on a busy machine or a very long
    // command) has found nothing it can trust: the command is refused, never passed as harmless.
    internal static string FailedReason(Exception e) =>
        $"this command could not be read ({(e is RegexMatchTimeoutException ? "a pattern ran past its time limit" : e.GetType().Name)}): it cannot be read before it runs. Split it into shorter commands, or ask the user first.";

    // The last parse: one analyzer reads one command several times (rule text, unreadable runs,
    // scripts, POSIX runs), and a long command costs most in its parse. Never mutated by readers.
    private string? _parsedText;
    private bool _parsedBash;
    private List<ShellPipeline>? _parsed;
    private List<ShellPipeline>? _verbatim;

    // The parse the readers use: a bash reserved word at the head of a command is looked through, so
    // the stage is the command that runs (the first Project's guard, 2026-12-08).
    private List<ShellPipeline> Parse(string command, bool bash)
    {
        if (_parsed is null || _parsedBash != bash || !ReferenceEquals(_parsedText, command) && _parsedText != command)
        {
            _parsed = ShellParser.Split(command, bash, null, true, out var dropped);
            // With no keyword dropped, the keyword-preserving parse is this one.
            _verbatim = dropped ? null : _parsed;
            _parsedText = command;
            _parsedBash = bash;
        }

        return _parsed;
    }

    // The parse that keeps the keywords in the stage text: for the readers that follow the structure
    // of compound commands (the folder a script runs from, the variables a command sets for sure).
    private List<ShellPipeline> ParseVerbatim(string command, bool bash)
    {
        Parse(command, bash);
        return _verbatim ??= ShellParser.Split(command, bash, null, false);
    }

    /// <summary>
    /// The rule text of a hook call's command, computed once per call and shared by the rules that
    /// read it (remote writes, destructive local acts, egress).
    /// </summary>
    public static string RuleTextFor(HookContext context, string command, string shell)
    {
        var key = "ruletext:" + shell;
        if (context.Memo.TryGetValue(key, out var hit) && hit is (string text, string forCommand) && forCommand == command)
        {
            return text;
        }

        var computed = For(context).RuleText(command, shell);
        context.Memo[key] = (computed, command);
        return computed;
    }

    /// <summary>
    /// The analyzer of a hook call, shared by its rules: the parse, the eval test and the taint of
    /// its command are then computed once. Every entry point resets the state it reads.
    /// </summary>
    public static RemoteWriteAnalyzer For(HookContext context)
    {
        if (context.Memo.TryGetValue("analyzer", out var found) && found is RemoteWriteAnalyzer shared)
        {
            return shared;
        }

        var made = new RemoteWriteAnalyzer(p => context.Paths.Resolve(p, context.Payload.Cwd));
        context.Memo["analyzer"] = made;
        return made;
    }
    private string _stageShell = "bash";
    private Dictionary<string, bool> _safePathVars = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _taintedStages = new(StringComparer.Ordinal);
    private List<Writer> _writerInfo = [];

    private sealed class Writer(string stage)
    {
        public string Stage { get; } = stage;
        public List<string> Leaves { get; } = [];
        public List<string> Vars { get; } = [];
        public List<UnderVar> Under { get; } = [];
        public bool Dynamic { get; set; }
    }

    /// <summary>A write target that is a literal path under one variable: the variable and the pieces below it.</summary>
    private sealed record UnderVar(string Var, List<string> Segs)
    {
        public string Key => "U:" + Var + "|" + string.Join("/", Segs);
    }

    private sealed record CommandWords(string Cmd, List<string> Words, List<string> Raw, bool Called);

    private sealed record RunWords(string Cmd, List<string> Words);

    private sealed class DataStage
    {
        public required string Stage { get; init; }
        public required Match M { get; init; }
        public bool IsHeredoc { get; init; }
        public required string Leaf { get; init; }
        public required List<string> Vars { get; init; }
        public bool Inert { get; set; } = true;
    }

    // --- files -------------------------------------------------------------------------------------

    /// <summary>The local path of a word naming a file that exists, else null (Test-Path -PathType Leaf).</summary>
    public string? ExistingFile(string word)
    {
        try
        {
            var local = resolve(word);
            return local is not null && File.Exists(local) ? local : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether a word names a path the service can show is not there: the deepest folder of it that
    /// exists can be listed, and does not hold the next part of the path. A folder it may not list
    /// proves nothing (a file the service may not see looks absent).
    /// </summary>
    public bool ProvablyAbsent(string word)
    {
        try
        {
            if (resolve(word) is not { } local)
            {
                return false;
            }

            var path = Path.GetFullPath(local);
            if (File.Exists(path) || Directory.Exists(path))
            {
                return false;
            }

            var child = path.TrimEnd('\\', '/');
            var parent = Path.GetDirectoryName(child);
            while (parent is not null && !Directory.Exists(parent))
            {
                child = parent;
                parent = Path.GetDirectoryName(parent);
            }

            return parent is not null && !Directory.EnumerateFileSystemEntries(parent, Path.GetFileName(child)).Any();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    // --- eval, sed, words --------------------------------------------------------------------------

    // Every literal EvalWords needs (pwsh, powershell and bash hold sh; invokescript holds invoke):
    // a text with none of them cannot match it, so the pattern does not run over a long command.
    private static readonly System.Buffers.SearchValues<string> EvalLiterals = Ps.Words(
        "iex", "invoke", "icm", "start-", "eval", "source", "xargs", "sh", "cmd", "scriptblock", "addscript");

    private static bool TestEvalInCommand(string command, string shell)
    {
        var text = command;
        // The rewrite can only apply where a heredoc opens.
        if (shell != "powershell" && command.Contains("<<", StringComparison.Ordinal))
        {
            text = Ps.RxReplace(text, QuotedHeredocBody, "<<${dash}${q}${w}${q}${rest}\n${tabs}${w}");
        }

        return (Ps.HoldsAny(text, EvalLiterals) && Ps.Match(text, EvalWords)) ||
               (text.Contains('$', StringComparison.Ordinal) && Ps.Match(text, EvalDotSource));
    }

    private int VarRefCount(string text, string name) =>
        _stageShell == "powershell"
            ? Ps.RxMatches(text, @"(?i)\$\{?(\w+:)?" + Regex.Escape(name) + @"(?!\w)").Count
            : Ps.RxMatches(text, @"\$\{?" + Regex.Escape(name) + @"(?!\w)").Count;

    private static bool? SedScriptRuns(List<string> sedArgs)
    {
        var scripts = new List<string>();
        var positional = new List<string>();
        for (var j = 0; j < sedArgs.Count; j++)
        {
            var w = sedArgs[j];
            if (w == "-e" || Ps.Eq(w, "--expression"))
            {
                if (j + 1 < sedArgs.Count)
                {
                    scripts.Add(sedArgs[++j]);
                }

                continue;
            }

            if (w.StartsWith("--expression=", StringComparison.OrdinalIgnoreCase))
            {
                scripts.Add(w[13..]);
                continue;
            }

            if (Ps.CMatch(w, "^-[nrEsuz]+e$"))
            {
                if (j + 1 < sedArgs.Count)
                {
                    scripts.Add(sedArgs[++j]);
                }

                continue;
            }

            if (Ps.CMatch(w, "^-[A-Za-z]*[ef]") || w.StartsWith("--file", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (w == "-l" || Ps.Match(w, @"^\d*[<>]$"))
            {
                j++;
                continue;
            }

            if (Ps.Match(w, @"^\d*[<>]") || w.StartsWith('-') || w == "")
            {
                continue;
            }

            positional.Add(w);
        }

        if (scripts.Count == 0)
        {
            if (positional.Count == 0)
            {
                return null;
            }

            scripts.Add(positional[0]);
        }

        foreach (var sc0 in scripts)
        {
            var sc = Ps.RxReplace(sc0, SedTextCommand, " ");
            foreach (Match m in Ps.RxMatches(sc, SedSubstitute))
            {
                if (Ps.CMatch(m.Groups[4].Value, "e"))
                {
                    return true;
                }
            }

            var left = Ps.RxReplace(sc, SedSubstitute, " ");
            left = Ps.RxReplace(left, @"y([^\s\\])((?:\\.|(?!\1).)*)\1((?:\\.|(?!\1).)*)\1", " ");
            left = Ps.RxReplace(left, @"/(?:\\.|[^/\\])*/", " ");
            if (Ps.CMatch(left, "e"))
            {
                return true;
            }
        }

        return false;
    }

    private static List<string> SplitShellWords(string text)
    {
        var words = new List<string>();
        foreach (Match m in Ps.RxMatches(text, @"(?:'[^']*'|""(?:[^""\\]|\\.)*""|[^\s'""]+)+"))
        {
            // Only quoted parts change: a word with no quote is kept as it is.
            words.Add(m.Value.AsSpan().IndexOfAny('\'', '"') < 0 ? m.Value : Ps.RxReplace(m.Value, @"'([^']*)'|""((?:[^""\\]|\\.)*)""", "$1$2"));
        }

        return words;
    }

    private bool PagerReadOnly(List<string> pagerArgs, int envPrefixes)
    {
        if (envPrefixes > 0 || _evalInCommand)
        {
            return false;
        }

        return !pagerArgs.Any(w => w.StartsWith('+') || Ps.CMatch(w, "^-[A-Za-z]*[oOk]") || Ps.Match(w, "(?i)^--(log-file|lesskey)"));
    }

    private static bool AwkReadOnly(List<string> awkArgs)
    {
        var programs = new List<string>();
        var j = 0;
        for (; j < awkArgs.Count; j++)
        {
            var w = awkArgs[j];
            if (w == "--")
            {
                j++;
                break;
            }

            if (!w.StartsWith('-') || w == "-")
            {
                break;
            }

            if (w is "-F" or "-v" or "--field-separator" or "--assign")
            {
                j++;
                continue;
            }

            if (w == "-e" || Ps.Eq(w, "--source"))
            {
                if (j + 1 < awkArgs.Count)
                {
                    programs.Add(awkArgs[++j]);
                }

                continue;
            }

            var src = Ps.Matches(w, "^--source=(.*)$");
            if (src.Success)
            {
                programs.Add(src.Groups[1].Value);
                continue;
            }

            if (Ps.CMatch(w, "^-[Fv]"))
            {
                continue;
            }

            if (Ps.CMatch(w, "^-[A-Za-z]*[fEil]") || Ps.Match(w, "^--(file|exec|include|load)"))
            {
                return false;
            }
        }

        if (programs.Count == 0)
        {
            if (j >= awkArgs.Count)
            {
                return false;
            }

            programs.Add(awkArgs[j]);
        }

        foreach (var p in programs)
        {
            var t = Ps.RxReplace(p, @"""(?:[^""\\]|\\.)*""", "\"\"");
            t = Ps.RxReplace(t, @"(?:^|(?<=[;{}(,!~&|\r\n]))\s*/(?:\\.|[^/\\\r\n])*/", " ");
            if (Ps.Match(t, @"\b(system|extension)\s*\(|@\s*(include|load)\b|(?<!\|)\|(?!\|)"))
            {
                return false;
            }

            foreach (var seg in Ps.Split(t, @"[;{}\r\n]"))
            {
                if (AwkPrintRedirect(seg))
                {
                    return false;
                }
            }
        }

        return true;
    }

    // A print or printf statement writes a file when a > (not >=) stands after its keyword at the top
    // level of its argument list. A > before the keyword, or inside parentheses, is a comparison (the
    // first Project's guard, 2026-12-02): in { while ((getline l < r) > 0) print l } the > 0 made awk
    // count as writing, so a file a cp had copied for it was scanned as if run. getline < file reads.
    private static bool AwkPrintRedirect(string segment)
    {
        foreach (Match m in Ps.RxMatches(segment, @"\bprintf?\b"))
        {
            var depth = 0;
            for (var k = m.Index + m.Length; k < segment.Length; k++)
            {
                var ch = segment[k];
                if (ch == '(')
                {
                    depth++;
                }
                else if (ch == ')')
                {
                    if (depth > 0)
                    {
                        depth--;
                    }
                }
                else if (ch == '>' && depth == 0)
                {
                    if (k + 1 < segment.Length && segment[k + 1] == '=')
                    {
                        k++;
                        continue;
                    }

                    return true;
                }
            }
        }

        return false;
    }

    // The last path piece without .exe, lower case: the regex form (-split '[\\/]', -replace
    // '\.exe$') in string operations, since it runs for every word of every stage. Like the regex,
    // ".exe" is also taken off just before a final newline.
    private static string CommandName(string word)
    {
        var leaf = word[(word.LastIndexOfAny(['\\', '/']) + 1)..];
        if (leaf.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            leaf = leaf[..^4];
        }
        else if (leaf.EndsWith(".exe\n", StringComparison.OrdinalIgnoreCase))
        {
            leaf = leaf[..^5] + "\n";
        }

        return leaf.ToLowerInvariant();
    }

    // --- read-only stages --------------------------------------------------------------------------

    // ReadOnlyStage's answers for the state they depend on (the safe path variables, replaced and
    // never changed in place, the eval flag and the shell): the same stage is asked about by the
    // taint, the quiet stages and the exempt text, and a long command repeats stages.
    private Dictionary<string, bool> _readOnly = new(StringComparer.Ordinal);
    private (Dictionary<string, bool> Safe, bool Eval, string Shell) _readOnlyState;

    private bool ReadOnlyStage(string stage)
    {
        var state = (_safePathVars, _evalInCommand, _stageShell);
        if (!ReferenceEquals(_readOnlyState.Safe, state._safePathVars) || _readOnlyState.Eval != state._evalInCommand || _readOnlyState.Shell != state._stageShell)
        {
            _readOnly = new Dictionary<string, bool>(StringComparer.Ordinal);
            _readOnlyState = state;
        }

        if (!_readOnly.TryGetValue(stage, out var known))
        {
            _readOnly[stage] = known = ReadOnlyStageOf(stage);
        }

        return known;
    }

    private bool ReadOnlyStageOf(string stage)
    {
        var call = Ps.Match(stage, @"^\s*&\s");
        if (call)
        {
            stage = Ps.Replace(stage, @"^\s*&\s", "");
        }

        if (_stageShell == "bash" && Ps.Match(stage, @"^\s*\{ \}"))
        {
            return Ps.Match(stage, BraceGroupStage) && !_evalInCommand;
        }

        if (Ps.Match(stage, PsAssign))
        {
            if (_evalInCommand)
            {
                return false;
            }

            if (Ps.Match(stage, Ps1))
            {
                var pa = Ps.Matches(stage, PsPathAssign);
                if (pa.Success)
                {
                    return _safePathVars.ContainsKey(pa.Groups[1].Value.ToLowerInvariant());
                }
            }

            stage = Ps.Replace(stage, PsAssign, "");
        }

        if (_stageShell == "powershell" && !call && !_evalInCommand)
        {
            if (Ps.Match(stage, PsReaderHead + PsSimpleArgs + ExprTail[1..]))
            {
                return true;
            }

            if (Ps.Match(stage, PsStringStage))
            {
                return true;
            }
        }

        var words = SplitShellWords(stage);
        if (words.Count == 0 || Ps.Match(words[0], @"^[.\[-]"))
        {
            return _stageShell == "powershell" && !call && !Ps.Match(stage, Ps1) && Ps.Match(stage, ExprTail);
        }

        var k = 0;
        while (k < words.Count && Ps.Match(words[k], VarAssignWord))
        {
            k++;
        }

        if (k >= words.Count)
        {
            if (_evalInCommand)
            {
                return false;
            }

            if (!Ps.Match(stage, Ps1))
            {
                return true;
            }

            var ba = Ps.CMatches(stage, BashPathAssign);
            return ba.Success && _safePathVars.ContainsKey(ba.Groups[1].Value);
        }

        var cmd = CommandName(words[k]);
        var rest = words.Skip(k + 1).ToList();

        if (Ps.In(cmd, ReadOnlyCommands))
        {
            return true;
        }

        if (cmd is "less" or "more")
        {
            return PagerReadOnly(rest, k);
        }

        if (cmd is "awk" or "gawk" or "mawk" or "nawk")
        {
            return AwkReadOnly(rest);
        }

        if (_stageShell == "powershell" && Ps.In(cmd, PsPrintCommands))
        {
            return !_evalInCommand;
        }

        if (cmd == "sed")
        {
            var runs = SedScriptRuns(rest);
            if (runs is not null)
            {
                return !runs.Value;
            }

            var quiet = rest.Any(r => Ps.CMatch(r, "^-[A-Za-z]*n[A-Za-z]*$") || Ps.Eq(r, "--quiet") || Ps.Eq(r, "--silent"));
            var inPlace = rest.Any(r => Ps.CMatch(r, "^-[A-Za-z]*i") || r.StartsWith("--in-place", StringComparison.OrdinalIgnoreCase));
            if (quiet && !inPlace)
            {
                return true;
            }

            return !_evalInCommand;
        }

        if (cmd == "git")
        {
            var j = 0;
            while (j < rest.Count && rest[j].StartsWith('-'))
            {
                j += Ps.In(rest[j], ["-C", "-c", "--git-dir", "--work-tree", "--namespace"]) ? 2 : 1;
            }

            return j < rest.Count && Ps.In(rest[j].ToLowerInvariant(), ReadOnlyGit);
        }

        return false;
    }

    private void AddExemptPipelineText(IEnumerable<ShellPipeline> pipelines, bool parentExempt, List<string> acc, List<string>? stageAcc)
    {
        foreach (var p in pipelines)
        {
            var ok = parentExempt && !p.Opaque;
            if (ok && p.Stages.Any(s => !HarmlessStage(s)))
            {
                ok = false;
            }

            if (ok)
            {
                acc.Add(string.Join(" | ", p.Stages));
                stageAcc?.AddRange(p.Stages);
            }

            AddExemptPipelineText(p.Children, ok, acc, stageAcc);
        }
    }

    private List<string> ExemptStages(List<ShellPipeline> pipelines)
    {
        var stages = new List<string>();
        AddExemptPipelineText(pipelines, true, [], stages);
        return stages;
    }

    private bool HarmlessStage(string stage) => ReadOnlyStage(stage) && !_taintedStages.Contains(stage);

    // --- words of a stage --------------------------------------------------------------------------

    private static CommandWords StageCommandWords(string stage)
    {
        // Each pattern needs a character the text is checked for first ($, & or ., =): a long command
        // of many stages is read without running them on every stage (task 3b, the 2 s budget).
        var line = Ps.FirstLine(stage);
        if (line.Contains('$'))
        {
            line = Ps.Replace(line, PsAssign, "");
        }

        var called = line.TrimStart() is ['&' or '.', ..] && Ps.Match(line, @"^\s*[&.]\s");
        if (called)
        {
            line = Ps.Replace(line, @"^\s*[&.]\s+", "");
        }

        var raw = Ps.RxMatches(line, QuotedOrWord).Select(m => m.Value).ToList();
        var words = raw.Select(Ps.Unquote).ToList();
        var k = 0;
        while (k < words.Count && words[k].Contains('=') && Ps.Match(words[k], VarAssignWord))
        {
            k++;
        }

        words = words.Skip(k).ToList();
        raw = raw.Skip(k).ToList();
        return new CommandWords(words.Count > 0 ? CommandName(words[0]) : "", words, raw, called);
    }

    private static int WrappedCommandIndex(string wrapper, IReadOnlyList<string> words, int at)
    {
        var j = at;
        var n = words.Count;
        string[] withArg = wrapper switch
        {
            "timeout" => ["-s", "-k", "--signal", "--kill-after"],
            "time" => ["-f", "-o", "--format", "--output"],
            "env" => ["-u", "-C", "--unset", "--chdir"],
            "exec" => ["-a"],
            "nice" => ["-n", "--adjustment"],
            "ionice" => ["-c", "-n", "--class", "--classdata"],
            "stdbuf" => ["-i", "-o", "-e", "--input", "--output", "--error"],
            "chrt" => ["-T", "-P", "-D", "--sched-runtime", "--sched-period", "--sched-deadline"],
            "flock" => ["-w", "-E", "--timeout", "--conflict-exit-code"],
            "sudo" => ["-u", "-g", "-C", "-D", "-h", "-p", "-r", "-t", "-U", "-T", "--user", "--group", "--chdir", "--host", "--prompt", "--role", "--type", "--other-user", "--close-from", "--command-timeout"],
            "doas" => ["-u", "-C"],
            "watch" => ["-n", "--interval"],
            _ => [],
        };
        var flags = wrapper switch
        {
            "timeout" => @"^(-v|--verbose|--foreground|--preserve-status|-[sk]\S+|--signal=\S+|--kill-after=\S+)$",
            "time" => @"^(-[pavq]+|--portability|--append|--verbose|--quiet|-[fo]\S+|--format=\S*|--output=\S+)$",
            "env" => @"^(-[i0v]+|-|--ignore-environment|--null|--debug|-[uC]\S+|--unset=\S+|--chdir=\S+)$",
            "exec" => "^-[cl]+$",
            "nice" => @"^(-n\S+|-\d+|--adjustment=\S+)$",
            "ionice" => @"^(-t|--ignore|-[cn]\S+|--class=\S+|--classdata=\S+)$",
            "setsid" => @"^(-[cfw]+|--ctty|--fork|--wait)$",
            "stdbuf" => @"^(-[ioe]\S+|--(input|output|error)=\S+)$",
            "chrt" => @"^(-[bdfior]+|-R|--(batch|deadline|fifo|idle|other|rr|reset-on-fork|verbose)|-[TPD]\S+|--sched-(runtime|period|deadline)=\S+)$",
            "taskset" => "^(-c|--cpu-list)$",
            "flock" => @"^(-[sxuneo]+|--(shared|exclusive|unlock|nonblock|nb|close|no-fork|verbose)|-[wE]\S+|--(timeout|conflict-exit-code)=\S+)$",
            "sudo" => @"^(-[AbEHkKnPSs]+|--(askpass|background|preserve-env(=\S+)?|set-home|non-interactive|preserve-groups|stdin|reset-timestamp)|-[ugCDhprtUT]\S+|--(user|group|chdir|host|prompt|role|type|other-user|close-from|command-timeout)=\S+)$",
            "doas" => @"^(-[ns]+|-[uC]\S+)$",
            "unbuffer" => "^-p$",
            "watch" => @"^(-[bcegtwpx]+|-d|-n\S+|--(interval=\S+|differences(=\S+)?|beep|color|errexit|chgexit|no-title|no-wrap|precise|exec))$",
            _ => "^$",
        };
        while (j < n && words[j].StartsWith('-'))
        {
            var w = words[j];
            if (w == "--")
            {
                j++;
                break;
            }

            if (withArg.Contains(w, StringComparer.Ordinal))
            {
                j += 2;
                continue;
            }

            if (Ps.CMatch(w, flags))
            {
                j++;
                continue;
            }

            return -1;
        }

        if (wrapper is "env" or "sudo")
        {
            while (j < n && Ps.Match(words[j], VarAssignWord))
            {
                j++;
            }
        }

        if (wrapper == "timeout")
        {
            if (j >= n || !Ps.Match(words[j], @"^\d+(\.\d+)?[smhd]?$"))
            {
                return -1;
            }

            j++;
        }

        // chrt takes a priority, taskset a mask or list, flock a lock file (or descriptor) before
        // the program; flock's -c runs a text, which this walk does not read.
        if (wrapper == "chrt")
        {
            if (j >= n || !Ps.Match(words[j], @"^\d+$"))
            {
                return -1;
            }

            j++;
        }

        if (wrapper is "taskset" or "flock")
        {
            if (j >= n || (j + 1 < n && words[j + 1] is "-c" or "--command"))
            {
                return -1;
            }

            j++;
        }

        return j >= n ? -1 : j;
    }

    private static RunWords StageRunWords(string stage)
    {
        var c = StageCommandWords(stage);
        var words = new List<string>();
        for (var i = 0; i < c.Raw.Count; i++)
        {
            // A redirection holds >: a word without one is none (checked first, task 3b).
            var redirect = c.Raw[i].Contains('>');
            if (redirect && Ps.Match(c.Raw[i], OutRedirect + "$"))
            {
                i++;
                continue;
            }

            if (redirect && Ps.Match(c.Raw[i], OutRedirect))
            {
                continue;
            }

            words.Add(c.Words[i]);
        }

        var k = 0;
        while (k < words.Count && words[k].Contains('=') && Ps.Match(words[k], VarAssignWord))
        {
            k++;
        }

        while (k < words.Count && Ps.In(CommandName(words[k]), WrapperCommands))
        {
            var j = WrappedCommandIndex(CommandName(words[k]), words, k + 1);
            if (j < 0)
            {
                break;
            }

            k = j;
        }

        words = words.Skip(k).ToList();
        return new RunWords(words.Count > 0 ? CommandName(words[0]) : "", words);
    }

    private bool BareVariableOutput(string stage, string firstWord) =>
        _stageShell == "powershell" && Ps.Match(firstWord, @"^\$\{?\w+\}?$") && !StageCommandWords(stage).Called;

    // In PowerShell a quoted string at command position is output, not run; & or . runs it (as in
    // RunScript). The v0.2.3 release gate found "downloaded a.md, $((Get-Item "$dir\a.md").Length)
    // bytes" refused as running the file it names. Bash runs a quoted command word: not here.
    private bool QuotedString(string stage)
    {
        if (_stageShell != "powershell")
        {
            return false;
        }

        var c = StageCommandWords(stage);
        return !c.Called && c.Raw.Count > 0 && c.Raw[0] is ['"' or '\'', ..];
    }

    // The quoted strings printed to the host: a top-level statement of one stage, whose text is no
    // stage anywhere else. Piped on, or inside a block or a substitution, the string may reach
    // something that runs it ("a.ps1" | ForEach-Object { & $_ }), so it stays a run there.
    private HashSet<string> PrintedStrings(List<ShellPipeline> pipes, List<ShellPipeline> all)
    {
        var top = new HashSet<ShellPipeline>(pipes.Where(p => p.Stages.Count == 1), ReferenceEqualityComparer.Instance);
        var elsewhere = all.Where(p => !top.Contains(p)).SelectMany(p => p.Stages).ToHashSet(StringComparer.Ordinal);
        return top.Select(p => p.Stages[0]).Where(s => !elsewhere.Contains(s) && QuotedString(s)).ToHashSet(StringComparer.Ordinal);
    }

    // node -c or --check parses its script without running it (node's documentation). Only that
    // exact form: a preload (--require), another option or an argument after the script is a run.
    private static readonly string[] ShellTextRunners = ["pwsh", "powershell", "bash", "sh", "zsh", "dash", "ksh"];

    // A text that runs text of its own: what it calls cannot be told from where the file is named (a
    // backtick too in a POSIX shell's text, checked where this is used: there it runs a command).
    private const string RunsOwnText =
        @"(?i)\b(?:iex|Invoke-Expression|Invoke-Command|icm|Start-Process|saps|start|source|eval|exec|xargs)\b|scriptblock|\bCreate\x28|\|\s*(?:pwsh|powershell|bash|sh|zsh|cmd)\b";

    // The text a shell is given with -c or -Command (its last word after the option, quotes removed);
    // null for any other call (-File, -EncodedCommand, a script).
    private static string? ShellText(List<string> words)
    {
        var at = words.FindIndex(1, w => Ps.CMatch(w, @"(?i)^-(?:c|command|com|comm|comma|comman)$"));
        if (at < 0 || at == words.Count - 1)
        {
            return null;
        }

        // Every word after the option is read (a text the parse split, the positional words after it).
        var text = string.Join(" ", words.Skip(at + 1));
        return text.Length >= 2 && text[0] is '"' or '\'' && text[^1] == text[0] ? text[1..^1] : text;
    }

    // Whether a shell text calls a written file: its name or variable in a call position (a statement
    // start, after & or ., after -File).
    private bool CallsWritten(Writer w, string text)
    {
        const string Call = @"(?i)(?:^|[;&|{\x28\n]\s*|[&.]\s+|-File\s+)[""']?[^\s'"";|&]*?";
        return w.Leaves.Any(l => Ps.Match(text, Call + Regex.Escape(l) + @"(?![\w.-])")) ||
            w.Vars.Concat(w.Under.Select(u => u.Var)).Any(v => Ps.Match(text, Call + @"\\?\$\{?" + Regex.Escape(v) + @"(?!\w)"));
    }

    private static bool SyntaxCheckOnly(RunWords c) =>
        c.Cmd == "node" && c.Words.Count == 3 && c.Words[1] is "-c" or "--check";

    private bool StageRunsPath(string stage)
    {
        var c = StageRunWords(stage);
        if (c.Words.Count == 0)
        {
            return false;
        }

        if (Ps.Match(c.Words[0], RunnablePath) && !BareVariableOutput(stage, c.Words[0]))
        {
            return true;
        }

        return Ps.In(c.Cmd, RunnerCommands) && c.Words.Skip(1).Any(w => Ps.Match(w, RunnablePath));
    }

    // --- writes and taint --------------------------------------------------------------------------

    private static List<string> StageWriteTargets(string stage)
    {
        var line = Ps.FirstLine(stage);
        var output = new List<string>();
        var rx = @"'[^']*'|""(?:[^""\\]|\\.)*""|(?<r>(?<![<>&])\d*(?:>>?|&>>?)\|?\s*(?!&)(?<t>" + RedirectTarget + "))";
        // Only a redirection is kept, and every redirection holds a >.
        foreach (Match m in line.Contains('>', StringComparison.Ordinal) ? Ps.RxMatches(line, rx) : Enumerable.Empty<Match>())
        {
            if (m.Groups["r"].Success)
            {
                output.Add(m.Groups["t"].Value);
            }
        }

        var words = Ps.RxMatches(Ps.Replace(line, @"^\s*&\s", ""), QuotedOrWord).Select(m => m.Value).ToList();
        var k = 0;
        while (k < words.Count && Ps.Match(words[k], VarAssignWord))
        {
            k++;
        }

        var bare = words.Select(Ps.Unquote).ToList();
        while (k < words.Count && Ps.In(CommandName(bare[k]), WrapperCommands))
        {
            var j = WrappedCommandIndex(CommandName(bare[k]), bare, k + 1);
            if (j < 0)
            {
                break;
            }

            k = j;
        }

        if (k < words.Count)
        {
            var cmd = CommandName(Ps.Unquote(words[k]));
            if (Ps.In(cmd, CopyCommands))
            {
                var args2 = words.Skip(k + 1).Where(w => !Ps.Match(w, "^-") && !Ps.Match(w, @"^\d*[<>&]")).ToList();
                if (args2.Count >= 2)
                {
                    output.Add(args2[^1]);
                }
            }

            if (Ps.In(cmd, DownloadCommands) || Ps.In(cmd, WriteCmdlets))
            {
                var a = words.Skip(k + 1).Where(w => !Ps.Match(w, @"^\d*[<>&]")).ToList();
                var url = a.FirstOrDefault(w => Ps.Match(Ps.Unquote(w), "^https?://"));
                var urlLeaf = url is null ? null : Ps.LastPiece(Ps.Replace(Ps.Unquote(url), "[?#].*$", ""), "/");
                var named = false;
                var remoteName = false;
                var positional = new List<string>();
                for (var j = 0; j < a.Count; j++)
                {
                    var x = a[j];
                    var next = j + 1 < a.Count ? a[j + 1] : null;
                    var opt = Ps.Matches(x, "(?i)^-(OutFile|FilePath|Path|LiteralPath|Destination)(?::(.+))?$");
                    if (opt.Success)
                    {
                        if (opt.Groups[2].Value != "")
                        {
                            output.Add(opt.Groups[2].Value);
                        }
                        else if (!string.IsNullOrEmpty(next))
                        {
                            output.Add(next);
                            j++;
                        }

                        named = true;
                        continue;
                    }

                    if (cmd == "curl")
                    {
                        if (Ps.CMatch(x, "^-[A-Za-z]*o$") || Ps.Eq(x, "--output"))
                        {
                            if (!string.IsNullOrEmpty(next))
                            {
                                output.Add(next);
                                j++;
                            }

                            named = true;
                            continue;
                        }

                        var stuck = Ps.CMatches(x, "^-o(.+)$");
                        if (!stuck.Success)
                        {
                            stuck = Ps.Matches(x, "^--output=(.+)$");
                        }

                        if (stuck.Success)
                        {
                            output.Add(stuck.Groups[1].Value);
                            named = true;
                            continue;
                        }

                        if (Ps.CMatch(x, "^-[A-Za-z]*O[A-Za-z]*$") || Ps.Eq(x, "--remote-name"))
                        {
                            remoteName = true;
                            continue;
                        }
                    }

                    if (cmd == "wget")
                    {
                        if (x == "-O" || Ps.Eq(x, "--output-document"))
                        {
                            if (!string.IsNullOrEmpty(next))
                            {
                                output.Add(next);
                                j++;
                            }

                            named = true;
                            continue;
                        }

                        var stuck = Ps.CMatches(x, "^-O(.+)$");
                        if (!stuck.Success)
                        {
                            stuck = Ps.Matches(x, "^--output-document=(.+)$");
                        }

                        if (stuck.Success)
                        {
                            output.Add(stuck.Groups[1].Value);
                            named = true;
                            continue;
                        }
                    }

                    if (!x.StartsWith('-'))
                    {
                        positional.Add(x);
                    }
                }

                if (remoteName && !string.IsNullOrEmpty(urlLeaf))
                {
                    output.Add(urlLeaf);
                }

                if (cmd == "wget" && !named && !string.IsNullOrEmpty(urlLeaf))
                {
                    output.Add(urlLeaf);
                }

                if (cmd is "tee" or "tee-object")
                {
                    output.AddRange(positional);
                }
                else if (Ps.In(cmd, WriteCmdlets) && !named && positional.Count > 0)
                {
                    output.Add(positional[0]);
                }
            }
        }

        var dlf = Ps.RxMatch(line, @"(?i)DownloadFile\(\s*[^,]+,\s*(['""]?)([^'"")]+)\1");
        if (dlf.Success)
        {
            output.Add(dlf.Groups[2].Value);
        }

        return output.Where(t => !Ps.Match(Ps.Unquote(t), @"(?i)^(/dev/null|\$null|nul|-)$")).ToList();
    }

    /// <summary>
    /// For the taint pass: per name a writer writes (a file's last piece, a variable, or a path run
    /// for a dynamic target), the stages that use it (not assignments), and how many of those are
    /// tainted or do more than read. A stage uses a file name made of word characters, dots and
    /// dashes when one of its runs of such characters is that name (what StageUsesLeaf's bounded
    /// match means), and a variable when it is a word after $ or ${ (or a PowerShell scope), as
    /// VarRefCount reads it; any other name is checked against every stage as before.
    /// </summary>
    private sealed class TaintUsers
    {
        private sealed class Name
        {
            public HashSet<string> Users { get; } = new(StringComparer.Ordinal);

            public int Counted { get; set; }
        }

        private readonly RemoteWriteAnalyzer _a;
        private readonly HashSet<string> _quiet;
        private readonly List<string> _texts;
        private readonly Dictionary<string, Name> _names = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<Name>> _byUser = new(StringComparer.Ordinal);
        private readonly Dictionary<string, bool> _bad = new(StringComparer.Ordinal);
        private readonly HashSet<string> _taintCounted = new(StringComparer.Ordinal);
        private Dictionary<string, List<string>>? _runs;
        private Dictionary<string, List<string>>? _vars;

        public TaintUsers(RemoteWriteAnalyzer a, List<string> all, List<Writer> writers, HashSet<string> quiet)
        {
            _a = a;
            _quiet = quiet;
            _texts = all.Distinct(StringComparer.Ordinal).Where(u => string.IsNullOrEmpty(a.PureAssignName(u))).ToList();
            foreach (var w in writers)
            {
                foreach (var leaf in w.Leaves)
                {
                    Add("L:" + leaf, () => LeafUsers(leaf));
                }

                foreach (var v in w.Vars)
                {
                    Add("V:" + v, () => VarUsers(v));
                }

                foreach (var u in w.Under)
                {
                    Add(u.Key, () => VarUsers(u.Var).Where(s => a.UnderUse(s, u)));
                }

                if (w.Dynamic)
                {
                    Add("D", () => _texts.Where(a.StageRunsPath));
                }
            }
        }

        /// <summary>A stage was tainted: it now counts for every name it uses, once.</summary>
        public void Tainted(string stage)
        {
            if (!_byUser.TryGetValue(stage, out var names) || Bad(stage) || !_taintCounted.Add(stage))
            {
                return;
            }

            foreach (var n in names)
            {
                n.Counted++;
            }
        }

        /// <summary>Another stage that uses what <paramref name="w"/> writes is tainted or does more than read.</summary>
        public bool AnyOther(Writer w)
        {
            bool Other(string key) =>
                _names.TryGetValue(key, out var n) && n.Counted - (n.Users.Contains(w.Stage) && Bad(w.Stage) ? 1 : 0) > 0;

            return w.Leaves.Any(l => Other("L:" + l)) || w.Vars.Any(v => Other("V:" + v)) || w.Under.Any(u => Other(u.Key)) || (w.Dynamic && Other("D"));
        }

        private bool Bad(string stage)
        {
            if (!_bad.TryGetValue(stage, out var bad))
            {
                _bad[stage] = bad = !(_a.ReadOnlyStage(stage) || _quiet.Contains(stage));
            }

            return bad;
        }

        private void Add(string key, Func<IEnumerable<string>> users)
        {
            if (_names.ContainsKey(key))
            {
                return;
            }

            var n = new Name();
            _names[key] = n;
            foreach (var u in users())
            {
                if (!n.Users.Add(u))
                {
                    continue;
                }

                (_byUser.TryGetValue(u, out var list) ? list : _byUser[u] = []).Add(n);
                if (Bad(u))
                {
                    n.Counted++;
                }
            }
        }

        private IEnumerable<string> LeafUsers(string leaf)
        {
            if (!Regex.IsMatch(leaf, @"^[\w.-]+$"))
            {
                return _texts.Where(u => StageUsesLeaf(u, leaf));
            }

            if (_runs is null)
            {
                _runs = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                foreach (var u in _texts)
                {
                    foreach (var run in Regex.Matches(u, @"[\w.-]+").Select(m => m.Value.ToLowerInvariant()).Distinct(StringComparer.Ordinal))
                    {
                        (_runs.TryGetValue(run, out var list) ? list : _runs[run] = []).Add(u);
                    }
                }
            }

            return _runs.TryGetValue(leaf.ToLowerInvariant(), out var found) ? found : [];
        }

        private IEnumerable<string> VarUsers(string name)
        {
            if (!Regex.IsMatch(name, @"^\w+$"))
            {
                return _texts.Where(u => _a.VarRefCount(u, name) > 0);
            }

            var ps = _a._stageShell == "powershell";
            if (_vars is null)
            {
                _vars = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                foreach (var u in _texts)
                {
                    var words = ps
                        ? Regex.Matches(u, @"\$\{?(?:(\w+):)?(\w+)").SelectMany(m => new[] { m.Groups[1].Value, m.Groups[2].Value }).Where(x => x != "").Select(x => x.ToLowerInvariant())
                        : Regex.Matches(u, @"\$\{?(\w+)").Select(m => m.Groups[1].Value);
                    foreach (var word in words.Distinct(StringComparer.Ordinal))
                    {
                        (_vars.TryGetValue(word, out var list) ? list : _vars[word] = []).Add(u);
                    }
                }
            }

            return _vars.TryGetValue(ps ? name.ToLowerInvariant() : name, out var found) ? found : [];
        }
    }

    private static bool StageUsesLeaf(string stage, string leaf) =>
        Ps.RxMatch(stage, @"(?i)(?<![\w.-])" + Regex.Escape(leaf) + @"(?![\w.-])").Success;

    private string? PureAssignName(string stage)
    {
        if (_stageShell == "powershell")
        {
            var m = Ps.Matches(stage, PsPureAssign);
            return m.Success ? m.Groups[1].Value : null;
        }

        var b = Ps.CMatches(stage, BashPureAssign);
        return b.Success ? b.Groups[1].Value : null;
    }

    // InertStage depends on the stage alone: the quiet stages ask about each stage twice.
    private readonly Dictionary<string, bool> _inert = new(StringComparer.Ordinal);

    private bool InertStage(string stage)
    {
        if (!_inert.TryGetValue(stage, out var inert))
        {
            _inert[stage] = inert = InertStageOf(stage);
        }

        return inert;
    }

    private static bool InertStageOf(string stage)
    {
        var c = StageCommandWords(stage);
        if (c.Called || !Ps.In(c.Cmd, InertCommands))
        {
            return false;
        }

        return !(c.Cmd == "printf" && c.Words.Any(w => Ps.CMatch(w, "^-[A-Za-z]*v")));
    }

    private void AddQuietStages(IEnumerable<ShellPipeline> pipes, bool ok, HashSet<string> yes, HashSet<string> no)
    {
        foreach (var p in pipes)
        {
            var here = ok && !p.Opaque;
            var n = p.Stages.Count;
            for (var i = 0; i < n; i++)
            {
                var s = p.Stages[i];
                var quiet = here && InertStage(s);
                for (var j = i + 1; quiet && j < n; j++)
                {
                    if (!ReadOnlyStage(p.Stages[j]))
                    {
                        quiet = false;
                    }
                }

                (quiet ? yes : no).Add(s);
            }

            var kids = here && !p.Stages.Any(st => !(ReadOnlyStage(st) || InertStage(st)));
            AddQuietStages(p.Children, kids, yes, no);
        }
    }

    private HashSet<string> QuietStages(List<ShellPipeline> pipelines)
    {
        var yes = new HashSet<string>(StringComparer.Ordinal);
        var no = new HashSet<string>(StringComparer.Ordinal);
        AddQuietStages(pipelines, true, yes, no);
        yes.ExceptWith(no);
        return yes;
    }

    private bool WriterRefers(Writer w, string stage) =>
        w.Leaves.Any(l => StageUsesLeaf(stage, l)) || w.Vars.Any(v => VarRefCount(stage, v) > 0) || w.Under.Any(u => UnderUse(stage, u));

    // A write target that is a literal path under one variable (the first Project's guard,
    // 2026-12-09): "$EV/output-new.txt", $ev\out\r.txt. Such a target was followed by its variable
    // alone, so every word naming $EV was a use of the file. A local check run twice in one command,
    // each run's output redirected to its own text file under "$EV", then the outputs read with cat
    // and diff, was refused as a generated file run: -File "$EV/check.ps1" named $EV. Such a target is
    // now followed by its path below the variable, and by its file name as a leaf, as a literal
    // target is. A word naming the variable uses the file when what follows the variable is that
    // path, a folder above it (python "$EV", Import-Module "$ev\m"), nothing, or text that cannot be
    // pinned down: a glob, another variable, . or .., anything but a path separator right after the
    // variable. A word whose path below the variable leaves the target's path names another file. A
    // variable referenced where no word can be read still counts as a use. A target with two
    // variables, or one in its last part, is followed by its variables as before.
    private static UnderVar? UnderVarOf(string target)
    {
        var m = Ps.RxMatch(Ps.Replace(target, @"['""]", ""), UnderVarTarget);
        return m.Success
            ? new UnderVar(m.Groups["v"].Value, Ps.Split(m.Groups["rest"].Value, @"[\\/]").Where(x => x != "").ToList())
            : null;
    }

    // True: the word may name the file (or a folder above it); false: it names another path; null:
    // the word does not reference the variable.
    private bool? WordUnderVar(string word, UnderVar under)
    {
        var x = Ps.Replace(word, @"['""]", "");
        var rx = (_stageShell == "powershell" ? @"(?i)\$\{?(\w+:)?" : @"\$\{?") + Regex.Escape(under.Var) + @"\}?(?!\w)";
        var ms = Ps.RxMatches(x, rx);
        if (ms.Count == 0)
        {
            return null;
        }

        var last = ms[^1];
        var rest = x[(last.Index + last.Length)..];
        if (!Ps.Match(rest, @"^[\\/]"))
        {
            return true; // the variable alone, or glued to more text
        }

        var segs = Ps.Split(rest, @"[\\/]").Where(s => s != "").ToList();
        for (var i = 0; i < segs.Count; i++)
        {
            if (!Ps.Match(segs[i], PlainSegment) || i >= under.Segs.Count)
            {
                return true;
            }

            if (!Ps.Eq(segs[i], under.Segs[i]))
            {
                return false;
            }
        }

        return true;
    }

    // Whether a stage, or one word of it, names a file the writer writes through its variable.
    private bool UnderUse(string text, UnderVar under)
    {
        if (VarRefCount(text, under.Var) == 0)
        {
            return false;
        }

        var seen = false;
        foreach (Match m in Ps.RxMatches(text, ShellWord))
        {
            var r = WordUnderVar(m.Value, under);
            if (r == true)
            {
                return true;
            }

            if (r is not null)
            {
                seen = true;
            }
        }

        return !seen; // referenced, but in no word that can be read
    }

    // The taint of the last parse: each entry point computes it right after Reset, from the same
    // parse, shell and eval flag, with no safe path variables yet; readers never change it.
    private List<ShellPipeline>? _taintFor;
    private (string Shell, bool Eval) _taintState;
    private HashSet<string>? _taintMemo;
    private List<Writer>? _writerMemo;

    private HashSet<string> TaintedStages(List<ShellPipeline> pipelines)
    {
        var state = (_stageShell, _evalInCommand);
        if (ReferenceEquals(pipelines, _taintFor) && _taintState == state && _safePathVars.Count == 0)
        {
            _writerInfo = _writerMemo!;
            return _taintMemo!;
        }

        var taint = TaintedStagesOf(pipelines);
        if (_safePathVars.Count == 0)
        {
            (_taintFor, _taintState, _taintMemo, _writerMemo) = (pipelines, state, taint, _writerInfo);
        }

        return taint;
    }

    private HashSet<string> TaintedStagesOf(List<ShellPipeline> pipelines)
    {
        var taint = new HashSet<string>(StringComparer.Ordinal);
        var all = ShellParser.AllStages(pipelines).ToList();
        var writers = new List<Writer>();
        var targetsOf = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var s in all)
        {
            var w = new Writer(s);
            if (!targetsOf.TryGetValue(s, out var targets))
            {
                targetsOf[s] = targets = StageWriteTargets(s);
            }

            foreach (var t in targets)
            {
                if (t.Contains(DynToken, StringComparison.Ordinal))
                {
                    w.Dynamic = true;
                    continue;
                }

                // "$EV/output-new.txt": followed by its path below the variable, and by its file name.
                if (UnderVarOf(t) is { } under)
                {
                    w.Under.Add(under);
                    w.Leaves.Add(under.Segs[^1]);
                    continue;
                }

                var vs = Ps.RxMatches(t, @"\$\{?([A-Za-z_]\w*)").Select(m => m.Groups[1].Value).ToList();
                if (vs.Count > 0)
                {
                    w.Vars.AddRange(vs);
                }
                else
                {
                    var leaf = Ps.LastPiece(Ps.Unquote(t), @"[\\/]");
                    if (leaf != "")
                    {
                        w.Leaves.Add(leaf);
                    }
                }
            }

            if (w.Leaves.Count > 0 || w.Vars.Count > 0 || w.Dynamic)
            {
                writers.Add(w);
            }
        }

        _writerInfo = writers;
        var pipes = ShellParser.AllPipelines(pipelines).ToList();
        foreach (var p in pipes)
        {
            var sinks = p.Children.Where(c => c.ProcOut).ToList();
            if (sinks.Count == 0)
            {
                continue;
            }

            if (ShellParser.AllStages(sinks).Any(st => !ReadOnlyStage(st)))
            {
                taint.UnionWith(p.Stages);
            }
        }

        if (writers.Count == 0)
        {
            return taint;
        }

        // A writer's variables: those assigned from what it writes, closed over the assignments. Only
        // assignment stages can add one, so only they are read (a long command rarely holds many).
        var assigns = all.Where(s => !string.IsNullOrEmpty(PureAssignName(s))).ToList();
        if (assigns.Count > 0)
        {
            foreach (var w in writers)
            {
                bool grew;
                do
                {
                    grew = false;
                    foreach (var s in assigns)
                    {
                        var name = PureAssignName(s);
                        if (string.IsNullOrEmpty(name) || Ps.In(name, w.Vars) || w.Under.Any(u => Ps.Eq(u.Var, name)))
                        {
                            continue;
                        }

                        if (WriterRefers(w, s))
                        {
                            w.Vars.Add(name);
                            grew = true;
                        }
                    }
                }
                while (grew);
            }
        }

        // A writer is tainted when another stage (not an assignment) that uses what it writes is
        // tainted or does more than read. Checked writer by writer, in order, each seeing the taints
        // added before it, as one pass over every stage per writer did; here each name a writer writes
        // keeps a count of such users, kept current as stages are tainted, so a long command of many
        // writers is not one pass over every stage per writer (quadratic: 10 s on 64 KB of echo >> lines).
        var quietStages = QuietStages(pipelines);
        var users = new TaintUsers(this, all, writers, quietStages);
        foreach (var s in taint)
        {
            users.Tainted(s);
        }

        bool changed;
        do
        {
            changed = false;
            foreach (var w in writers)
            {
                if (taint.Contains(w.Stage))
                {
                    continue;
                }

                if (users.AnyOther(w))
                {
                    taint.Add(w.Stage);
                    users.Tainted(w.Stage);
                    changed = true;
                }
            }

            foreach (var p in pipes)
            {
                for (var i = p.Stages.Count - 1; i >= 0; i--)
                {
                    if (!taint.Contains(p.Stages[i]))
                    {
                        continue;
                    }

                    for (var j = 0; j < i; j++)
                    {
                        if (taint.Add(p.Stages[j]))
                        {
                            users.Tainted(p.Stages[j]);
                            changed = true;
                        }
                    }

                    if (Ps.Match(p.Stages[i], @"^\s*\{ \}"))
                    {
                        foreach (var g in ShellParser.AllPipelines(p.Children.Where(c => c.InGroup)))
                        {
                            foreach (var gs in g.Stages)
                            {
                                if (taint.Add(gs))
                                {
                                    users.Tainted(gs);
                                    changed = true;
                                }
                            }
                        }
                    }

                    break;
                }
            }
        }
        while (changed);

        return taint;
    }

    private List<string> TaintedSourceFiles(List<ShellPipeline> pipelines)
    {
        var output = new List<string>();
        if (_taintedStages.Count == 0)
        {
            return output;
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in ShellParser.AllStages(pipelines))
        {
            var m = _stageShell == "powershell" ? Ps.Matches(s, PsPathAssign) : Ps.CMatches(s, BashPathAssign);
            if (m.Success && m.Groups[1].Value != "")
            {
                var name = m.Groups[1].Value;
                counts[name] = counts.GetValueOrDefault(name) + 1;
                values[name] = Ps.Unquote(m.Groups[2].Value);
            }
        }

        string Expand(string w)
        {
            w = Ps.Rx(@"\$\{?([A-Za-z_]\w*)\}?", false).Replace(w, m =>
            {
                var n = m.Groups[1].Value;
                return counts.GetValueOrDefault(n) == 1 ? values[n] : m.Value;
            });
            return Ps.Unquote(w);
        }

        foreach (var s in _taintedStages)
        {
            var line = Ps.FirstLine(s);
            var targets = StageWriteTargets(s).Select(Expand).ToList();
            var words = Ps.RxMatches(line, QuotedOrWord).Select(m => Expand(m.Value)).ToList();
            foreach (var w in words.Skip(1))
            {
                if (w == "" || Ps.Match(w, @"^[-<>&|;]|^\d*[<>]") || Ps.Match(w, @"\.ps1$") || Ps.In(w, targets))
                {
                    continue;
                }

                if (ExistingFile(w) is not null && !output.Contains(w))
                {
                    output.Add(w);
                }
            }
        }

        return output;
    }

    // --- unreadable runs ---------------------------------------------------------------------------

    private bool StdinInterpreter(string stage)
    {
        var c = StageRunWords(stage);
        if (Ps.In(c.Cmd, ShellCommands))
        {
            return true;
        }

        if (Ps.In(c.Cmd, ScriptLanguages))
        {
            var rest = c.Words.Skip(1).Where(w => w == "-" || !w.StartsWith('-')).ToList();
            return rest.Count == 0 || rest.Contains("-");
        }

        return false;
    }

    private bool ReadableStage(string stage)
    {
        if (_stageShell != "powershell" && (Ps.Match(stage, HeredocToFile) || Ps.Match(stage, QuotedTextToFile)))
        {
            return true;
        }

        var c = StageCommandWords(stage);
        if (c.Cmd == "git" || Ps.In(c.Cmd, DownloadCommands) || Ps.Match(stage, "(?i)download(string|file|data)"))
        {
            return false;
        }

        if (c.Cmd is "tee" or "tee-object" or "out-file")
        {
            return true;
        }

        if (Ps.In(c.Cmd, LiteralWriters))
        {
            var line = Ps.FirstLine(stage);
            foreach (var t in StageWriteTargets(stage))
            {
                line = line.Replace(t, "", StringComparison.Ordinal);
            }

            line = Ps.RxReplace(line, "'[^']*'", "");
            return !Ps.Match(line, "[$`(]");
        }

        if (Ps.In(c.Cmd, TextFilters) || c.Cmd is "awk" or "gawk" or "mawk" or "nawk")
        {
            return false;
        }

        return ReadOnlyStage(stage);
    }

    private bool ReadablePrefix(ShellPipeline p, int idx)
    {
        if (p.Opaque)
        {
            return false;
        }

        for (var i = 0; i <= idx; i++)
        {
            if (!ReadableStage(p.Stages[i]))
            {
                return false;
            }
        }

        foreach (var c in p.Children)
        {
            if (!c.InGroup || !ReadablePrefix(c, c.Stages.Count - 1))
            {
                return false;
            }
        }

        return true;
    }

    // The eval test of the last command: Reset runs at every entry point on the same command.
    private string? _evalFor;
    private string? _evalShell;
    // The failure of that test, kept: a command that timed out is not tested again by each reader.
    private Exception? _evalFailure;

    private void Reset(string command, string shell)
    {
        if (_evalShell != shell || !(ReferenceEquals(_evalFor, command) || _evalFor == command))
        {
            (_evalFor, _evalShell, _evalFailure) = (command, shell, null);
            try
            {
                _evalInCommand = TestEvalInCommand(command, shell);
            }
            catch (Exception e) when (e is not (OutOfMemoryException or DeadlineExceededException))
            {
                _evalInCommand = true;
                _evalFailure = e;
            }
        }

        if (_evalFailure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(_evalFailure);
        }

        _stageShell = shell;
        _safePathVars = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The reason a command runs text nobody can read before it runs, or null.</summary>
    public string? UnreadableRunReason(string command, string shell)
    {
        if (Ps.Match(command, @"(?i)(\biex\b|invoke-expression|scriptblock\]::create)[^;\r\n]*?(" + DownloadText + ")"))
        {
            return PipedReason;
        }

        try
        {
            Reset(command, shell);
            var pipes = Parse(command, shell != "powershell");
            _taintedStages = TaintedStages(pipes);
            var allP = ShellParser.AllPipelines(pipes).ToList();
            var feedsShell = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in allP)
            {
                var dl = false;
                for (var i = 0; i < p.Stages.Count; i++)
                {
                    var s = p.Stages[i];
                    if (StdinInterpreter(s))
                    {
                        if (dl)
                        {
                            return PipedReason;
                        }

                        for (var j = 0; j < i; j++)
                        {
                            feedsShell.Add(p.Stages[j]);
                        }
                    }

                    if (Ps.In(StageRunWords(s).Cmd, DownloadCommands) || Ps.Match(s, "(?i)download(string|data)"))
                    {
                        dl = true;
                    }
                }

                var sinks = p.Children.Where(c => c.ProcOut).ToList();
                if (sinks.Count > 0 && ShellParser.AllStages(sinks).Any(StdinInterpreter))
                {
                    if (dl)
                    {
                        return PipedReason;
                    }

                    if (p.Stages.Any(st => !ReadableStage(st)))
                    {
                        return MadeReason;
                    }
                }

                if (p.Stages.Any(st => Ps.In(StageCommandWords(st).Cmd, RunnerCommands)))
                {
                    foreach (var c in ShellParser.AllPipelines(p.Children))
                    {
                        if (!c.InGroup && c.Stages.Any(st => Ps.In(StageRunWords(st).Cmd, DownloadCommands)))
                        {
                            return PipedReason;
                        }
                    }
                }
            }

            var writers = _writerInfo;
            if (writers.Count == 0)
            {
                return null;
            }

            var all = ShellParser.AllStages(pipes).ToList();
            var printed = PrintedStrings(pipes, allP);

            bool Runs(Writer w, string u)
            {
                var c = StageRunWords(u);
                if (c.Words.Count == 0)
                {
                    return feedsShell.Contains(u);
                }

                bool Hit(string x) => WriterRefers(w, x) || (w.Dynamic && Ps.Match(x, RunnablePath));
                if (!BareVariableOutput(u, c.Words[0]) && !printed.Contains(u) && Hit(c.Words[0]))
                {
                    return true;
                }

                // A shell given a text (pwsh -Command "...", bash -c "..."): the file runs from it only
                // where the text calls it, unless the text runs text of its own (gate of 2026-12-18:
                // pwsh -Command "$t = Get-Content '$n.ps1'; Set-Content '$n.ps1' $t" reads and writes it).
                if (Ps.In(c.Cmd, ShellTextRunners) && ShellText(c.Words) is { } inner && !Ps.Match(inner, RunsOwnText) &&
                    (Ps.In(c.Cmd, ["pwsh", "powershell"]) || inner.IndexOf('`') < 0))
                {
                    return CallsWritten(w, inner) || feedsShell.Contains(u);
                }

                if (Ps.In(c.Cmd, RunnerCommands) && !SyntaxCheckOnly(c) && c.Words.Skip(1).Any(Hit))
                {
                    return true;
                }

                return feedsShell.Contains(u);
            }

            var feeds = new HashSet<string>(StringComparer.Ordinal);
            bool changed;
            do
            {
                changed = false;
                foreach (var w in writers)
                {
                    if (feeds.Contains(w.Stage))
                    {
                        continue;
                    }

                    foreach (var u in all)
                    {
                        if (u == w.Stage || !string.IsNullOrEmpty(PureAssignName(u)) || !(w.Dynamic || WriterRefers(w, u)))
                        {
                            continue;
                        }

                        if (feeds.Contains(u) || Runs(w, u))
                        {
                            feeds.Add(w.Stage);
                            changed = true;
                            break;
                        }
                    }
                }

                foreach (var p in allP)
                {
                    for (var i = p.Stages.Count - 1; i >= 0; i--)
                    {
                        if (!feeds.Contains(p.Stages[i]))
                        {
                            continue;
                        }

                        for (var j = 0; j < i; j++)
                        {
                            changed |= feeds.Add(p.Stages[j]);
                        }

                        break;
                    }
                }
            }
            while (changed);

            foreach (var p in allP)
            {
                for (var i = 0; i < p.Stages.Count; i++)
                {
                    var stage = p.Stages[i];
                    if (writers.Any(w => w.Stage == stage) && feeds.Contains(stage) && !ReadablePrefix(p, i))
                    {
                        return MadeReason;
                    }
                }
            }

            return null;
        }
        catch (Exception e) when (e is not (OutOfMemoryException or DeadlineExceededException))
        {
            return FailedReason(e);
        }
    }

    // --- strictly read-only (kill switch) ----------------------------------------------------------

    private static readonly string[] LocalWriters =
        ["cp", "copy", "copy-item", "cpi", "rm", "del", "remove-item", "ri", "mv", "move", "move-item", "mi", "tee", "tee-object"];

    private static readonly string[] PureGitReads = ["diff", "log", "show", "status", "blame", "ls-files", "grep"];

    /// <summary>
    /// True only when every stage of the command only reads: no file written (no redirect, heredoc to
    /// a file, copy, move, delete, tee), no local git change, no in-place sed, nothing opaque, nothing
    /// run that cannot be read. Stricter than the read-only notion of the remote-writes analysis,
    /// which lets local writes through. Used while the kill switch is on (SEC-11).
    /// </summary>
    public bool IsStrictlyReadOnly(string command, string shell)
    {
        try
        {
            if (UnreadableRunReason(command, shell) is not null)
            {
                return false;
            }

            Reset(command, shell);
            var pipes = Parse(command, shell != "powershell");
            _taintedStages = TaintedStages(pipes);
            _safePathVars = SafePathVars(command, pipes);
            foreach (var p in ShellParser.AllPipelines(pipes))
            {
                if (p.Opaque)
                {
                    return false;
                }

                foreach (var s in p.Stages.Where(s => s.Trim() != ""))
                {
                    if (!HarmlessStage(s) || StageWritesFile(s) || ChangesLocally(s))
                    {
                        return false;
                    }
                }
            }

            return true;
        }
        catch (Exception e) when (e is not (OutOfMemoryException or DeadlineExceededException))
        {
            return false;
        }
    }

    private static bool ChangesLocally(string stage)
    {
        var c = StageCommandWords(stage);
        if (Ps.In(c.Cmd, LocalWriters))
        {
            return true;
        }

        var rest = c.Words.Skip(1).ToList();
        if (c.Cmd == "sed")
        {
            return rest.Any(r => Ps.CMatch(r, "^-[A-Za-z]*i") || r.StartsWith("--in-place", StringComparison.OrdinalIgnoreCase));
        }

        if (c.Cmd == "git")
        {
            var j = 0;
            while (j < rest.Count && rest[j].StartsWith('-'))
            {
                j += Ps.In(rest[j], ["-C", "-c", "--git-dir", "--work-tree", "--namespace"]) ? 2 : 1;
            }

            return !(j < rest.Count && Ps.In(rest[j], PureGitReads));
        }

        return false;
    }

    // --- rule text ---------------------------------------------------------------------------------

    private static bool StageWritesFile(string stage)
    {
        var bare = Ps.RxReplace(stage, @"'[^']*'|""(?:[^""\\]|\\.)*""", "");
        return Ps.Match(bare, ">|<<") || StageCommandWords(stage).Cmd is "tee" or "tee-object";
    }

    private List<DataStage> DataStages(List<ShellPipeline> parsed)
    {
        var stages = ShellParser.AllStages(parsed).ToList();
        var data = new List<DataStage>();
        foreach (var p in ShellParser.AllPipelines(parsed))
        {
            if (p.Opaque || p.Stages.Count != 1)
            {
                continue;
            }

            var m = Ps.RxMatch(p.Stages[0], HeredocToFile);
            var isHeredoc = m.Success;
            if (!isHeredoc)
            {
                m = Ps.RxMatch(p.Stages[0], QuotedTextToFile);
            }

            if (!m.Success)
            {
                continue;
            }

            var path = m.Groups["path"].Value;
            var leaf = Ps.LastPiece(path.Trim('"'), @"[\\/]");
            if (leaf == "" || leaf.Contains('$'))
            {
                continue;
            }

            var vars = Ps.RxMatches(path, @"\$\{?([A-Za-z_]\w*)").Select(x => x.Groups[1].Value).ToList();
            data.Add(new DataStage { Stage = p.Stages[0], M = m, IsHeredoc = isHeredoc, Leaf = leaf, Vars = vars });
        }

        // A data stage stays inert until another stage that names its file (or one of its variables)
        // does something. Read once per distinct text: the same stage repeated is judged the same way,
        // so a long command of one repeated stage is not compared with itself pairwise (75 s on 1 MB,
        // task 5b). Data stages of one text share their state; a stage's harmlessness is kept.
        var distinctStages = stages.Distinct(StringComparer.Ordinal).ToList();
        var groups = data.GroupBy(d => d.Stage, StringComparer.Ordinal).Select(g => g.ToList()).ToList();
        // The texts of data stages, and how many of each are no longer inert (one text, any case).
        var dataTexts = data.Select(d => d.Stage).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var activeCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        var harmlessStage = new Dictionary<string, bool>(StringComparer.Ordinal);
        bool changed;
        do
        {
            changed = false;
            foreach (var g in groups)
            {
                Deadline.ThrowIfExpired();
                var d = g[0];
                if (!d.Inert)
                {
                    continue;
                }

                foreach (var s in distinctStages)
                {
                    if (Ps.Eq(s, d.Stage))
                    {
                        continue;
                    }

                    var byVar = d.Vars.Any(v => VarRefCount(s, v) > 0);
                    if (!byVar && s.IndexOf(d.Leaf, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }

                    var isData = dataTexts.Contains(s);
                    bool harmless;
                    if (isData)
                    {
                        harmless = activeCount.GetValueOrDefault(s) == 0;
                    }
                    else
                    {
                        if (!harmlessStage.TryGetValue(s, out harmless))
                        {
                            harmless = HarmlessStage(s);
                            harmlessStage[s] = harmless;
                        }
                    }

                    if (harmless && byVar && !isData && Ps.Match(s, @"^\s*[A-Za-z_][A-Za-z0-9_]*="))
                    {
                        harmless = false;
                    }

                    if (!harmless)
                    {
                        foreach (var x in g)
                        {
                            x.Inert = false;
                        }

                        activeCount[d.Stage] = activeCount.GetValueOrDefault(d.Stage) + g.Count;
                        changed = true;
                        break;
                    }
                }
            }
        }
        while (changed);

        return data;
    }

    /// <summary>The text the command-level rules read: inert data and read-only pipelines left out (bash).</summary>
    public string RuleText(string command, string shell)
    {
        if (shell == "powershell")
        {
            return command;
        }

        try
        {
            Reset(command, "bash");
            var parsed = Parse(command, bash: true);
            _taintedStages = TaintedStages(parsed);
            var data = new List<(string Find, string With)>();
            foreach (var d in DataStages(parsed))
            {
                if (!d.Inert)
                {
                    continue;
                }

                if (d.IsHeredoc)
                {
                    var body = d.M.Groups["body"].Value;
                    if (body != "")
                    {
                        data.Add((body, "\n" + d.M.Groups["w"].Value));
                    }
                }
                else
                {
                    data.Add((d.Stage.Trim(), d.M.Groups["cmd"].Value + " text-to-file >> " + d.M.Groups["path"].Value));
                }
            }

            var text = ReplaceEach(command, data);

            // Each distinct stage once: Replace already covers every copy of it.
            var exempt = ExemptStages(parsed).Select(s => s.Trim()).Distinct(StringComparer.Ordinal)
                .Where(t => t != "" && !StageWritesFile(t)).Select(t => (t, "read-only-stage")).ToList();
            return ReplaceEach(text, exempt);
        }
        catch (Exception e) when (e is not (OutOfMemoryException or DeadlineExceededException))
        {
            return command; // fail closed: the whole command text
        }
    }

    // Above this many replacements, one pass over the text replaces them all: replacing one by one
    // costs a pass over the whole text each, quadratic on a long command of distinct stages (24 s on
    // 1 MB). Below it, the one-by-one form is kept as it was.
    private const int ReplaceEachOnePassFrom = 64;

    /// <summary>
    /// Every occurrence of each text replaced, the first pair winning for a text given twice. Few
    /// pairs: one <see cref="string.Replace(string, string?, StringComparison)"/> after another. Many:
    /// one pass, leftmost then longest, which differs only where one text holds another, and then
    /// neutralizes the same stage.
    /// </summary>
    internal static string ReplaceEach(string text, IReadOnlyList<(string Find, string With)> pairs)
    {
        if (pairs.Count < ReplaceEachOnePassFrom)
        {
            foreach (var (find, with) in pairs)
            {
                if (find != "")
                {
                    text = text.Replace(find, with, StringComparison.Ordinal);
                }
            }

            return text;
        }

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (find, with) in pairs)
        {
            if (find != "")
            {
                map.TryAdd(find, with);
            }
        }

        if (map.Count == 0)
        {
            return text;
        }

        // Candidates by their first characters, longest first; SearchValues finds where any starts.
        var key = Math.Min(16, map.Keys.Min(k => k.Length));
        var byPrefix = map.Keys.GroupBy(k => k[..key], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(k => k.Length).ToArray(), StringComparer.Ordinal);
        var search = System.Buffers.SearchValues.Create(map.Keys.ToArray(), StringComparison.Ordinal);
        var sb = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            var j = text.AsSpan(i).IndexOfAny(search);
            if (j < 0)
            {
                break;
            }

            var at = i + j;
            string? hit = null;
            if (at + key <= text.Length && byPrefix.TryGetValue(text.Substring(at, key), out var candidates))
            {
                hit = candidates.FirstOrDefault(c => at + c.Length <= text.Length && string.CompareOrdinal(text, at, c, 0, c.Length) == 0);
            }

            if (hit is null)
            {
                sb.Append(text, i, at - i + 1);
                i = at + 1;
                continue;
            }

            sb.Append(text, i, at - i).Append(map[hit]);
            i = at + hit.Length;
        }

        sb.Append(text, i, text.Length - i);
        return sb.ToString();
    }

    // --- scripts to scan ---------------------------------------------------------------------------

    private Dictionary<string, bool> SafePathVars(string command, List<ShellPipeline> pipelines)
    {
        var safe = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        if (_evalInCommand)
        {
            return safe;
        }

        var assigns = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var stg in ShellParser.AllStages(pipelines))
        {
            if (!Ps.Match(stg, Ps1))
            {
                continue;
            }

            var m = _stageShell == "powershell" ? Ps.Matches(stg, PsPathAssign) : Ps.CMatches(stg, BashPathAssign);
            if (m.Success && m.Groups[1].Value != "")
            {
                var name = m.Groups[1].Value;
                if (!assigns.TryGetValue(name, out var list))
                {
                    assigns[name] = list = [];
                }

                list.Add(stg);
            }
        }

        if (assigns.Count == 0)
        {
            return safe;
        }

        var exempt = ExemptStages(pipelines);
        static bool IsAssign(string s) => Ps.Match(s, PsAssign) || Ps.Match(s, @"^\s*[A-Za-z_][A-Za-z0-9_]*=");
        foreach (var (name, list) in assigns)
        {
            var total = VarRefCount(command, name) - list.Sum(a => VarRefCount(a, name));
            var placed = exempt.Where(s => !IsAssign(s)).Sum(s => VarRefCount(s, name));
            if (placed == total)
            {
                safe[_stageShell == "powershell" ? name.ToLowerInvariant() : name] = true;
            }
        }

        return safe;
    }

    /// <summary>Every .ps1 path in a text (Get-Ps1Paths).</summary>
    private static List<string> Ps1Paths(string text)
    {
        var output = new List<string>();
        foreach (Match m in Ps.RxMatches(text, Ps1))
        {
            var v = Ps.Unquote(m.Value);
            if (!Ps.Match(v, "[|<>]") && Ps.Match(v, "[;&]"))
            {
                output.Add(Ps.Unquote(Ps.Replace(v, "^.*=", "")));
            }

            foreach (var piece0 in Ps.Split(v, "[|<>;&]"))
            {
                var piece = Ps.Unquote(Ps.Replace(piece0, "^.*=", ""));
                if (Ps.Match(piece, @"(?i)\.ps1$"))
                {
                    output.Add(piece);
                }
            }
        }

        return output;
    }

    // --- POSIX shells: what runs, and what cannot be read --------------------------------------------

    private static readonly string[] PosixShells = ["sh", "bash", "zsh", "dash", "ksh"];

    // A stage of assignments only (AssignmentsOnly, PosixArrayAssignments.cs), each value being one
    // substitution (as ShellParser names it) and nothing else.
    private const string SubstitutionsOnly = @"^(?:[A-Za-z_]\w*=""?\$__terroir_sub\d+__""?\s*)+$";

    /// <summary>
    /// For a POSIX shell command: the shell scripts it runs (by path, through <c>sh</c>, <c>bash</c>,
    /// <c>source</c> or <c>.</c>), with variables assigned literally in the same command resolved;
    /// and the reason it runs something nobody can read first (a program, an <c>eval</c> text, an
    /// <c>sh -c</c> text or a script path held in a variable it does not assign), or null.
    /// </summary>
    public (List<string> Scripts, List<string> Resolved, string? Unreadable) PosixRuns(string command)
    {
        ProgramCalls.Clear();
        ProgramCallWords.Clear();
        _mentioned = null;
        _mentionSource = command;
        _sourceHoldsLiteral = null;
        ProgramUnread = null;
        _programCallText = 0;
        return PosixRuns(command, 0);
    }

    /// <summary>
    /// Each arithmetic expansion <c>$(( ... ))</c> written as the no-op command <c>$(: ... )</c>, its
    /// own parentheses and shifts blanked (gate of 2026-12-18): <c>$(($(wc -l &lt; f)-1))</c> was read as a
    /// subshell whose program word a substitution builds. The command substitutions inside it still
    /// run, and are still read, as substitutions of the no-op's arguments.
    /// </summary>
    internal static string ArithmeticAsCommand(string command)
    {
        var at = command.IndexOf("$((", StringComparison.Ordinal);
        if (at < 0)
        {
            return command;
        }

        var text = command.ToCharArray();
        var shifts = command.Contains("<<", StringComparison.Ordinal) ? ShellParser.ShiftsIn(command) : [];
        var colons = new List<int>();
        while (at >= 0)
        {
            // Inside the expansion: a nested $( ... ) is kept whole; a bare ( ... ) is blanked.
            var i = at + 3;
            var depth = 0;
            var end = -1;
            for (; i < text.Length; i++)
            {
                if (text[i] == '$' && i + 1 < text.Length && text[i + 1] == '(')
                {
                    var close = SubstitutionEnd(text, i + 1);
                    if (close < 0)
                    {
                        break;
                    }

                    i = close;
                }
                else if (shifts.Contains(i))
                {
                    // After the no-op it would read as a heredoc. An opener in a quoted text or a heredoc body
                    // reaches this loop too: the << after it is left alone.
                    text[i++] = ' ';
                    text[i] = ' ';
                }
                else if (text[i] == '(')
                {
                    depth++;
                    text[i] = ' ';
                }
                else if (text[i] == ')')
                {
                    if (depth > 0)
                    {
                        depth--;
                        text[i] = ' ';
                    }
                    else
                    {
                        end = i + 1 < text.Length && text[i + 1] == ')' ? i : -1;
                        break;
                    }
                }
            }

            if (end < 0)
            {
                return command; // not an arithmetic expansion the guard can close: read as written
            }

            text[at + 2] = ':';
            text[end + 1] = ' ';
            colons.Add(at + 3);
            at = new string(text).IndexOf("$((", end, StringComparison.Ordinal);
        }

        // A blank after each no-op, so its first argument is a word of its own.
        var result = new System.Text.StringBuilder(new string(text));
        for (var k = colons.Count - 1; k >= 0; k--)
        {
            result.Insert(colons[k], ' ');
        }

        return result.ToString();
    }

    // The index of the ) closing the ( at `open`, quotes and nested parentheses skipped; -1 if none.
    // The header of an arithmetic for loop (for ((i=1; i<$n; i++))) is one expression: its
    // semicolons end no statement, so i<$n is no program word (gate of 2026-12-18). A substitution
    // inside it ($(...)) is kept whole and read as one.
    internal static string ArithmeticFor(string command)
    {
        if (!command.Contains("((", StringComparison.Ordinal) || !command.Contains("for", StringComparison.Ordinal))
        {
            return command;
        }

        var text = command.ToCharArray();
        foreach (Match m in Ps.RxMatches(command, @"(?m)(?:^|[;&|\x28{]\s*|\b(?:do|then|else)\s+)for\s*\x28\x28"))
        {
            var depth = 0;
            for (var i = m.Index + m.Length; i < text.Length; i++)
            {
                if (text[i] == '$' && i + 1 < text.Length && text[i + 1] == '(')
                {
                    var close = SubstitutionEnd(text, i + 1);
                    if (close < 0)
                    {
                        break;
                    }

                    i = close;
                }
                else if (text[i] == '(')
                {
                    depth++;
                }
                else if (text[i] == ')')
                {
                    if (depth-- == 0)
                    {
                        break;
                    }
                }
                else if (text[i] == ';' && depth == 0)
                {
                    text[i] = ' ';
                }
            }
        }

        return new string(text);
    }

    private static int SubstitutionEnd(char[] text, int open)
    {
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '\'' or '"')
            {
                var q = Array.IndexOf(text, c, i + 1);
                if (q < 0)
                {
                    return -1;
                }

                i = q;
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (c == ')' && --depth == 0)
            {
                return i;
            }
        }

        return -1;
    }

    // How deep a literal sh -c or eval text is read again inside another one.
    private const int MaxInnerTexts = 8;

    private (List<string> Scripts, List<string> Resolved, string? Unreadable) PosixRuns(string command, int depth)
    {
        command = ArithmeticFor(ArithmeticAsCommand(command));
        var scripts = new List<string>();
        var resolved = new List<string>();
        List<string> stages;
        List<string> forms;
        // The aliases defined so far, in the order the stages run.
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        // Set once a stage defines an alias the guard cannot read exactly.
        var aliasUnread = false;
        try
        {
            Reset(command, "bash");
            // The keywords stay in the stage text: an assignment behind one is not certain to run, so
            // it is not taken as the value of the variable. The program a stage runs is read through them.
            stages = ShellParser.AllStages(ParseVerbatim(command, bash: true)).ToList();
            // The same stages with each substitution kept as a word of its own: a plain parse leaves a
            // blank there, so v=$(date)x reads as an empty v and a program x. The assignments are read
            // from these.
            forms = command.Contains("$(", StringComparison.Ordinal) || command.Contains('`')
                ? ShellParser.AllStages(ShellParser.Split(command, true, _substitutions = [], false)).ToList()
                : stages;
            // The two parses out of step ($((0)) { : opens a brace group in one only): the checks
            // that read substitutions could not line a stage up with its form, so nothing is trusted.
            if (forms.Count != stages.Count)
            {
                return (scripts, resolved, "a command whose substitutions the guard cannot line up with its stages: it cannot be read before it runs.");
            }
        }
        catch (Exception e) when (e is not (OutOfMemoryException or DeadlineExceededException))
        {
            return (scripts, resolved, FailedReason(e));
        }

        // A program whose name a substitution builds at run time ($(printf ...) push): unreadable. A
        // folder from $(pwd), $(dirname ...) or the repository top, then a path, is a script path.
        foreach (Match m in Ps.RxMatches(command, @"(?m)(^|[;&|]\s*|(?<![$(])\(\s*|\b(then|do|else)\s+)[""']?(\$\((?!\()|`)(?<inner>[^)`]*)[)`]"))
        {
            // Quoted text is never a program: single quotes keep it literal, and inside double quotes
            // a substitution is an argument.
            var at = m.Groups[3].Index;
            if (at > 0 && command[at - 1] is '"' or '\'')
            {
                at--; // "$(...)" opening a command: the quote itself is at command position
            }

            // A heredoc body is data for the program it feeds: a line starting with a backtick there
            // is markdown, not a command.
            if (InsideQuotes(command, at) || InHeredocBody(command, at))
            {
                continue;
            }

            if (!Ps.Match(m.Groups["inner"].Value, @"^\s*(pwd|dirname\b.*|git\s+rev-parse\s+--show-(toplevel|cdup)|cd\b[^)]*&&\s*pwd)\s*$"))
            {
                return (scripts, [], "a program whose name is built at run time: it cannot be read before it runs.");
            }
        }

        var vars = new Dictionary<string, string>(StringComparer.Ordinal);
        // The programs located by name (PosixProgramLeaves) and the loops over plain names.
        Dictionary<string, string>? leaves = null;
        Dictionary<string, List<string>>? loops = null;
        // The names whose value is a command's output (p=$(printf git), p="$(...)", or a copy of one,
        // q="$p"): a program word through one is known only when it runs (decision D1).
        var substituted = new HashSet<string>(StringComparer.Ordinal);
        for (var si = 0; si < stages.Count; si++)
        {
            // A function body is read as if it ran here (fail closed): its eval, trap and alias
            // stages act in this shell when the function is called.
            var stage = FunctionBody(stages[si]);
            var formText = FunctionBody(forms[si]);
            // A value with a substitution and more text after it (v=$(date)x): the stage is an
            // assignment whole, its value unread, so the name is unknown from here on. A value that is
            // only a substitution takes the path below, as it always did, its name marked substituted.
            var form = Unkeyworded(formText, bash: true).Trim();
            var fromOutput = formText != stage && Ps.CMatch(form, SubstitutionsOnly)
                ? Ps.RxMatches(form, @"(?<![\w$])([A-Za-z_]\w*)=").Select(a => a.Groups[1].Value).ToHashSet(StringComparer.Ordinal)
                : null;
            if (formText != stage && form.Contains("__terroir_sub", StringComparison.Ordinal) &&
                Ps.CMatches(form, AssignmentsOnly) is { Success: true } mixed && !Ps.CMatch(form, SubstitutionsOnly))
            {
                if (MayEvaluateIndex(form, mixed) && SourceHoldsLiteral(command))
                {
                    return (scripts, resolved, IndexReason);
                }

                Forget(mixed);
                continue;
            }

            var assign = Ps.CMatches(stage.Trim(), @"^([A-Za-z_]\w*)=(?:'([^']*)'|""([^""$`]*)""|([^\s'""$`;&|]*))\s*$");
            if (assign.Success)
            {
                vars[assign.Groups[1].Value] = assign.Groups[2].Value + assign.Groups[3].Value + assign.Groups[4].Value;
                Mark(assign.Groups[1].Value, fromOutput?.Contains(assign.Groups[1].Value) == true);
                continue;
            }

            // A double-quoted value made of literal text and variables already known: resolved.
            var built = Ps.CMatches(stage.Trim(), @"^([A-Za-z_]\w*)=""([^""`\\]*)""\s*$");
            if (built.Success && !built.Groups[2].Value.Contains("$(", StringComparison.Ordinal) &&
                ResolveExact(built.Groups[2].Value, vars) is { } value)
            {
                vars[built.Groups[1].Value] = value;
                Mark(built.Groups[1].Value, fromOutput?.Contains(built.Groups[1].Value) == true || NamesAny(built.Groups[2].Value, substituted));
                continue;
            }

            // Assignments only, with values that cannot be read (an unknown "$x" inside, a
            // substitution): the names are unknown from here on, so a later run through them is refused.
            // Behind a keyword (then X=1) the assignment is not certain to run, so it lands here too,
            // and the name is unknown rather than a value the walk could trust.
            var bare = Unkeyworded(stage, bash: true).Trim();
            // An array's assignment lands here as well: element 0 is the variable itself (p[0]=git, then
            // $p push), and an append changes its value.
            // A substitution after it (a[1]=$x $(printf git)) is a program: the stage's text has a blank there,
            // its form keeps the word, so an array's stage counts only when both read as assignments.
            if (Ps.CMatches(bare, AssignmentsOnly) is { Success: true } only &&
                (formText == stage || !only.Groups["array"].Success || Ps.CMatch(form, AssignmentsOnly)))
            {
                if (MayEvaluateIndex(bare, only) && SourceHoldsLiteral(command))
                {
                    return (scripts, resolved, IndexReason);
                }

                Forget(only);
                continue;
            }

            // The program the stage runs, past a keyword (then $P push): the stage text keeps it.
            // builtin and command (and xargs before a program held in a variable) run the next word.
            var runWords = StageRunWords(Unkeyworded(stage, bash: true));
            var c = Unwrapped(runWords);
            if (c.Words.Count == 0)
            {
                continue;
            }

            // A wrapper left in place had options the guard cannot read: the word it runs is not
            // known, so a word after it known only when it runs is refused (fail closed).
            if (Ps.In(c.Cmd, WrapperCommands) && c.Words.Skip(1).Any(Dynamic))
            {
                return (scripts, resolved, $"{c.Cmd} with options the guard cannot read, before a word known only when it runs: it cannot be read before it runs. Write the program out in full.");
            }

            // The stage as written: the stage text has its substitutions removed, this form keeps
            // each as $__terroir_subN__, so the raw-word checks below see them. A program word that
            // holds one (g$(printf it) push) is built at run time.
            var written = formText;
            // A subshell opening on an assignment ((f=$(grep -l x .); echo $f)) assigns: no program word.
            if (written != stage && Unwrapped(StageRunWords(Unkeyworded(written, bash: true))).Words is [var first, ..] &&
                first.Contains("__terroir_sub", StringComparison.Ordinal) && !Ps.CMatch(first, @"^\(+[A-Za-z_]\w*="))
            {
                return (scripts, resolved, "a program whose name is built at run time: it cannot be read before it runs.");
            }

            // An alias definition, decided broadly (a word that reads alias once quotes and escapes are
            // gone, then a word holding =): read exactly when the stage has a form the guard knows
            // (alias g=git, \alias, 'alias', builtin or command alias, behind prefix assignments and
            // redirections), taken from here on in the order the stages run. A definition built at run
            // time is refused. One the guard cannot read exactly (time alias g=git) makes every later
            // stage unreadable, since any of them may run through it.
            // The words the autonomy rows read the call from: as written, so a substitution stays a
            // word of its own (kubectl $(printf apply)), task 4c round 1, C1.
            var noteText = Unkeyworded(written != stage ? written : stage, bash: true);
            var noteRun = written != stage ? StageRunWords(noteText) : runWords;

            if (MayDefineAlias(written, aliases, command))
            {
                if (AliasStage(written) is not { } d)
                {
                    aliasUnread = true;
                    _definesAlias = true;
                    continue;
                }

                if (d.Unreadable is not null)
                {
                    return (scripts, resolved, d.Unreadable);
                }

                foreach (var (name, definition) in d.Definitions)
                {
                    aliases[name] = definition;
                    _definesAlias = true;
                }

                continue;
            }

            if (aliasUnread)
            {
                return (scripts, resolved, "a command after an alias definition the guard cannot read: it cannot be read before it runs. Write the alias as alias name=value.");
            }

            // A program named by an alias the command defines (alias g=git, then g push): read with
            // the alias value in its place, then judged like any other stage.
            if (aliases.Count > 0 && ExpandAliases(c.Words, aliases) is { } expandedWords)
            {
                var expanded = string.Join(" ", expandedWords.Select(w => w.Length == 0 || w.Any(char.IsWhiteSpace) ? "'" + w.Replace("'", "'\\''") + "'" : w));
                resolved.Add(expanded);
                runWords = StageRunWords(expanded);
                noteRun = runWords;
                noteText = expanded;
                c = Unwrapped(runWords);
                if (c.Words.Count == 0)
                {
                    continue;
                }
            }

            string? Resolve(string w) => ResolveExact(w, vars);

            // A call of a program the autonomy rows key on: its verb and arguments read through the
            // variables the command sets (task 4c).
            NoteProgramCall(noteText, command, noteRun, ReferenceEquals(noteRun, runWords) ? c : Unwrapped(noteRun), w => substituted.Count > 0 && NamesAny(w, substituted) ? null : Resolve(w));

            // A program held in a variable assigned from a command's output (p=$(printf git); $p push):
            // its name is known only when it runs. A read passes ($p status after p=$(command -v git)),
            // any other call is refused (decision D1).
            // A program located by its written name (MSB=$(vswhere ... -find '...\MSBuild.exe' | head -1);
            // "$MSB" x.sln), or a loop variable over plain names (for c in py node; do $c --version):
            // read as a call of that name, or of each (gate of 2026-12-18).
            if (Dynamic(c.Words[0]) && ProgramVariable(c.Words[0]) is { } held)
            {
                if ((leaves ??= PosixProgramLeaves(command)).TryGetValue(held, out var leaf))
                {
                    resolved.Add(string.Join(" ", [leaf, .. c.Words.Skip(1).Select(w => Resolve(w) ?? w)]));
                    continue;
                }

                if (!vars.ContainsKey(held) && (loops ??= PosixLoopWords(command)).TryGetValue(held, out var names))
                {
                    foreach (var name in names)
                    {
                        resolved.Add(string.Join(" ", [name, .. c.Words.Skip(1).Select(w => Resolve(w) ?? w)]));
                    }

                    continue;
                }
            }

            if (substituted.Count > 0 && Dynamic(c.Words[0]) && NamesAny(c.Words[0], substituted))
            {
                if (!ReadGitCall(c.Words.Skip(1).ToList()))
                {
                    return (scripts, resolved, "a program held in a variable assigned from a command's output: it cannot be read before it runs. Run the locator first, then call the path it prints.");
                }

                continue;
            }

            if (Dynamic(c.Words[0]))
            {
                if (Resolve(c.Words[0]) is not { } program || program.Contains("$(", StringComparison.Ordinal))
                {
                    return (scripts, resolved, "a program held in a variable or built at run time: it cannot be read before it runs.");
                }

                // A builtin that runs text or changes what later words mean (t=eval; $t ...): the
                // resolved call loses the quoting the builtin reads, so it is refused.
                if (Ps.In(CommandName(program), ShellTextBuiltins))
                {
                    return (scripts, resolved, $"{CommandName(program)} held in a variable: what it runs cannot be read before it runs. Write {CommandName(program)} itself.");
                }

                if (Ps.Match(program, @"[\\/]|\.(sh|bash|zsh)$"))
                {
                    scripts.Add(program);
                }

                // The call as it will run, for the content checks.
                resolved.Add(string.Join(" ", c.Words.Select(w => Resolve(w) ?? w)));
                continue;
            }

            var args = c.Words.Skip(1).ToList();
            // xargs running git with no verb of its own: the verb comes from xargs' input.
            if (c.Cmd == "xargs")
            {
                var run = args.SkipWhile(a => a.StartsWith('-')).ToList();
                if (run.Count == 1 && CommandName(run[0]) == "git")
                {
                    return (scripts, resolved, "git whose verb xargs reads from its input: it cannot be read before it runs.");
                }
            }

            // eval and sh -c run a text. Text with an expansion outside single quotes is built at run
            // time and refused; a literal text (single-quoted: bash -c 'echo $HOME') is read again
            // like a command of its own, so the program words inside it are judged too.
            if (c.Cmd == "eval")
            {
                var raw = RawWords(written);
                var at = raw.FindIndex(r => CommandName(Dequote(r)) == "eval");
                var text = at < 0 ? args : raw.Skip(at + 1).ToList();
                if (depth == 0 && si == 0 && at == 0 && SshAgentSetup(text))
                {
                    continue;
                }

                if (at < 0 ? args.Any(Dynamic) : text.Any(HoldsExpansion))
                {
                    return (scripts, resolved, "eval of text built at run time: it cannot be read before it runs.");
                }

                // An alias eval defines holds in this shell, for the stages after it: the inner read
                // keeps its aliases to itself, so a definition there is refused (alias listing passes).
                var body = string.Join(" ", at < 0 ? text : text.Select(Dequote));
                if (InnerText(body, depth, scripts, resolved, out var definesAlias) is { } inner)
                {
                    return (scripts, resolved, inner);
                }

                if (definesAlias)
                {
                    return (scripts, resolved, "eval of text that defines an alias: it cannot be read before it runs. Define the alias outside eval.");
                }

                continue;
            }

            // trap runs its action text later, in this shell, like eval: read the same way. No action
            // (a listing, -p, -l, a reset with - or a lone signal, '' to ignore) runs nothing.
            if (c.Cmd == "trap")
            {
                if (TrapAction(written) is not { } action)
                {
                    continue;
                }

                if (HoldsExpansion(action))
                {
                    return (scripts, resolved, "trap with a text built at run time: it cannot be read before it runs. Write the trap text in single quotes.");
                }

                if (InnerText(Dequote(action), depth, scripts, resolved, out var definesAlias) is { } inner)
                {
                    return (scripts, resolved, inner);
                }

                if (definesAlias)
                {
                    return (scripts, resolved, "trap text that defines an alias: it cannot be read before it runs. Define the alias outside trap.");
                }

                continue;
            }

            if (Ps.In(c.Cmd, PosixShells))
            {
                var dashC = args.FindIndex(a => Ps.CMatch(a, "^-[a-z]*c[a-z]*$"));
                if (dashC >= 0)
                {
                    if (dashC + 1 >= args.Count)
                    {
                        continue;
                    }

                    var raw = RawWords(written);
                    var shellAt = raw.FindIndex(r => CommandName(Dequote(r)) == c.Cmd);
                    var flagAt = shellAt < 0 ? -1 : raw.FindIndex(shellAt + 1, r => Ps.CMatch(Dequote(r), "^-[a-z]*c[a-z]*$"));
                    var text = flagAt < 0 || flagAt + 1 >= raw.Count ? null : raw[flagAt + 1];
                    // A double-quoted text whose only expansions are variables the command sets to
                    // literals is that literal (bash -c "until [ -s '$F' ]; do sleep 10; done", gate of 2026-12-18).
                    if (text is not null && HoldsExpansion(text) && Ps.CMatch(text, @"^""[^""\\`]*""$") && !NamesAny(text, substituted) &&
                        !text.Contains("$(", StringComparison.Ordinal) && ResolveExact(text[1..^1], vars) is { } literalText)
                    {
                        if (InnerText(literalText, depth, scripts, resolved, out _) is { } innerLiteral)
                        {
                            return (scripts, resolved, innerLiteral);
                        }

                        continue;
                    }

                    if (text is null ? Dynamic(args[dashC + 1]) : HoldsExpansion(text))
                    {
                        return (scripts, resolved, $"{c.Cmd} -c with a text built at run time: it cannot be read before it runs.");
                    }

                    if (InnerText(text is null ? args[dashC + 1] : Dequote(text), depth, scripts, resolved, out _) is { } inner)
                    {
                        return (scripts, resolved, inner);
                    }

                    continue;
                }

                args = args.SkipWhile(a => a.StartsWith('-') || a.StartsWith('+')).ToList();
            }
            else if (!Ps.In(c.Cmd, ["source", "."]))
            {
                // The program itself, when it is a path to a shell script.
                args = Ps.Match(c.Words[0], @"[\\/]") && Ps.Match(c.Words[0], @"\.(sh|bash|zsh)$|^\./") ? [c.Words[0]] : [];
            }

            if (args.Count == 0 || Ps.Match(args[0], "^[<>]"))
            {
                continue;
            }

            if (Resolve(args[0]) is not { } path)
            {
                return (scripts, resolved, $"{c.Cmd} runs a script whose path is in a variable this command does not set: it cannot be read before it runs.");
            }

            if (!Ps.Match(path, @"\.ps1$"))
            {
                scripts.Add(path);
            }
        }

        return (scripts, resolved, null);

        void Forget(Match assignments)
        {
            foreach (Capture name in assignments.Groups["name"].Captures)
            {
                vars.Remove(name.Value);
                substituted.Remove(name.Value);
            }
        }

        void Mark(string name, bool fromOutputNow)
        {
            if (fromOutputNow)
            {
                substituted.Add(name);
            }
            else
            {
                substituted.Remove(name);
            }
        }
    }

    /// <summary>
    /// After <see cref="PosixRuns(string)"/>: the calls of a program the autonomy rows key on
    /// (<see cref="PsIndirection.AutonomyPrograms"/>) that hold a word known only when they run or
    /// that xargs feeds (task 4c), each as its words: the program name, then each argument with the
    /// value the command sets it to, a word the guard cannot read kept as written (it holds a $: a
    /// variable, or $__terroir_subN__ for a command substitution), and what xargs adds as $xargs (at the
    /// end, or in place of its replace word). Its program word may be a variable too.
    /// </summary>
    public List<IReadOnlyList<string>> ProgramCallWords { get; } = [];

    /// <summary>The same calls as text, for the rows to read.</summary>
    public List<string> ProgramCalls { get; } = [];

    /// <summary>After <see cref="PosixRuns(string)"/>: why such calls cannot be read (too many), or null.</summary>
    public string? ProgramUnread { get; private set; }

    // At most this much text of ProgramCalls; more cannot be read (fail closed).
    private const int MaxProgramCallText = 1024 * 1024;

    private int _programCallText;

    // The call a stage makes, as it is written (substitutions kept as words), when its program is one
    // the autonomy rows key on and a word of it is known only when it runs or comes from xargs: noted
    // with what the command sets its variables to. `resolve` gives a word's value, null when it cannot.
    private void NoteProgramCall(string runText, string command, RunWords run, RunWords c, Func<string, string?> resolve)
    {
        var words = c.Words;
        if (words.Count == 0)
        {
            return;
        }

        var before = run.Words.Count - words.Count;
        var xargsAt = run.Words.FindIndex(w => CommandName(w) == "xargs");
        var viaXargs = xargsAt >= 0 && (xargsAt < before || c.Cmd == "xargs");
        string? replace = null;
        if (viaXargs)
        {
            // xargs' options: the word it puts its input in place of (-I x, -Ix, --replace=x, -i).
            var j = xargsAt + 1;
            while (j < run.Words.Count && run.Words[j].StartsWith('-'))
            {
                var o = run.Words[j];
                if (o == "-I" && j + 1 < run.Words.Count)
                {
                    replace = run.Words[j + 1];
                }
                else if (o.StartsWith("-I", StringComparison.Ordinal) && o.Length > 2)
                {
                    replace = o[2..];
                }
                else if (o is "-i" or "--replace")
                {
                    replace = "{}";
                }
                else if (o.StartsWith("--replace=", StringComparison.Ordinal) || o.StartsWith("-i", StringComparison.Ordinal) && o.Length > 2)
                {
                    replace = o[(o.IndexOf('=') is var eq and >= 0 ? eq + 1 : 2)..];
                }

                j += Ps.CMatch(o, "^(-[nIdLPsEa]|--(max-args|delimiter|max-lines|max-procs|max-chars|eof|arg-file))$") ? 2 : 1;
            }

            if (c.Cmd == "xargs")
            {
                if (j >= run.Words.Count)
                {
                    return;
                }

                words = run.Words.Skip(j).ToList();
            }
        }

        var program = Dynamic(words[0]) ? resolve(words[0]) : words[0];
        if (program is null || program.Length == 0 || !PsIndirection.AutonomyPrograms.Contains(CommandName(program)))
        {
            return;
        }

        var args = words.Skip(1).ToList();
        if (!viaXargs && !args.Any(Dynamic))
        {
            return;
        }

        // Each argument as written (quotes kept), to tell a word the shell splits from one it does not.
        var raws = RawTail(runText, words.Count);
        var call = new List<string>(args.Count + 2) { CommandName(program) };
        for (var k = 0; k < args.Count; k++)
        {
            var a = args[k];
            var raw = raws?[k + 1];

            // A redirection is no argument (< verbs.txt): its target word goes with it.
            if (Ps.CMatch(a, @"^\d*(?:<|>|&>)"))
            {
                k += Ps.CMatch(a, @"^\d*(?:<<?<?|>>?|&>>?|>&|<&)$") ? 1 : 0;
                continue;
            }

            if (replace is { Length: > 0 } && a.Contains(replace, StringComparison.Ordinal))
            {
                call.Add(UnreadWord);
            }
            else if (!Dynamic(a))
            {
                call.Add(a);
            }
            else
            {
                call.AddRange(ExpandedWords(a, raw, command, resolve));
            }
        }

        if (viaXargs && replace is null)
        {
            call.Add(UnreadWord);
        }

        var text = string.Join(" ", call.Select(w => w.Length == 0 || w.Any(char.IsWhiteSpace) ? "'" + w.Replace("'", "'\\''") + "'" : w));
        _programCallText += text.Length;
        if (_programCallText > MaxProgramCallText)
        {
            ProgramUnread ??= "a command with more calls through variables than the guard judges: they cannot be read before they run. Run them in smaller commands.";
            return;
        }

        ProgramCallWords.Add(call);
        ProgramCalls.Add(text);
    }

    /// <summary>
    /// A word of <see cref="ProgramCallWords"/> the guard cannot read and that may stand for several
    /// words (a substitution, a variable the command sets to something it cannot read, xargs' input).
    /// A variable from the environment is written as itself ($NAME): one word the guard cannot read.
    /// </summary>
    public const string UnreadWord = "$(unread)";

    // The words a word holding an expansion stands for (task 4c round 3, C1): a substitution, or a
    // variable the command sets to something the guard cannot read, is UnreadWord; a variable the
    // command sets to a literal is its value, split at blanks unless the word is double-quoted; a
    // variable the command never names but in a reference comes from the environment, and is written
    // as itself (fail closed: any other mention of the name counts as an assignment).
    private IEnumerable<string> ExpandedWords(string word, string? raw, string command, Func<string, string?> resolve)
    {
        var text = raw ?? word;

        // A file's text read by cat (kubectl -n $(cat ns.txt) get pods): one word the guard cannot
        // read but no verb it can see built (task 4f; a crafted file is a known gap), as an
        // environment value is.
        if (raw is not null && Ps.CMatches(raw, @"^\$__terroir_sub(\d+)__$") is { Success: true } sub &&
            int.TryParse(sub.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var index) &&
            _substitutions is { } subs && index < subs.Count && Ps.CMatch(subs[index], @"^\s*cat\s+[^\s$`'""|;&<>()\\]+\s*$"))
        {
            return [word];
        }

        if (text.Contains("$(", StringComparison.Ordinal) || text.Contains('`') || word.Contains("__terroir_sub", StringComparison.Ordinal))
        {
            return [UnreadWord];
        }

        var quoted = raw is { Length: >= 2 } && raw[0] == '"' && raw[^1] == '"';
        if (resolve(word) is { } value)
        {
            return quoted ? [value] : value.Split([' ', '\t', '\n'], StringSplitOptions.RemoveEmptyEntries);
        }

        _mentioned ??= MentionedNames(_mentionSource ?? command);
        var names = Ps.RxMatches(text, @"\$\{?([A-Za-z_]\w*)").Select(m => m.Groups[1].Value).ToList();
        return names.Count > 0 && names.All(n => !_mentioned.Contains(n)) ? [word] : [UnreadWord];
    }

    private HashSet<string>? _mentioned;

    // The texts of the command's substitutions, by the index their placeholder ($__terroir_subN__) names.
    private List<string>? _substitutions;

    // The whole command an eval or sh -c text belongs to: a name it assigns outside that text is assigned.
    private string? _mentionSource;

    // Every name the command writes other than as a reference ($name, ${name}) or after a dash (an
    // option such as -f, task 4f): a name it may assign.
    // A for loop's variable over a list of plain words or globs (no expansion or quote) takes one word
    // each time (a glob gives one file name per word, task 4f: a crafted file name is a known gap): it
    // counts only through its other mentions.
    private static HashSet<string> MentionedNames(string command)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in Ps.RxMatches(command, @"(?<![\w$-])(?<!\$\{)(?<!\bfor\s+)[A-Za-z_]\w*"))
        {
            names.Add(m.Value);
        }

        // A parameter expansion that assigns (${name=...}, ${name:=...}); ${name-...}, ${name:-...}
        // and the others only read (task 4f, fix round 1).
        foreach (Match m in Ps.RxMatches(command, @"\$\{([A-Za-z_]\w*):?="))
        {
            names.Add(m.Groups[1].Value);
        }

        foreach (Match m in Ps.RxMatches(command, @"\bfor\s+([A-Za-z_]\w*)(?:\s+in\b([^;\n]*))?"))
        {
            if (!m.Groups[2].Success || m.Groups[2].Value.IndexOfAny(['$', '`', '"', '\'', '(', '\\', '{', '~']) >= 0)
            {
                names.Add(m.Groups[1].Value);
            }
        }

        return names;
    }

    // The last `count` words of a stage as written, quotes kept, past its output redirections: the
    // raw form of the words StageRunWords and Unwrapped leave (they only take words off the front).
    private static List<string>? RawTail(string stageText, int count)
    {
        var c = StageCommandWords(stageText);
        var raws = new List<string>();
        for (var i = 0; i < c.Raw.Count; i++)
        {
            var redirect = c.Raw[i].Contains('>');
            if (redirect && Ps.Match(c.Raw[i], OutRedirect + "$"))
            {
                i++;
                continue;
            }

            if (redirect && Ps.Match(c.Raw[i], OutRedirect))
            {
                continue;
            }

            raws.Add(c.Raw[i]);
        }

        return raws.Count >= count ? raws.Skip(raws.Count - count).ToList() : null;
    }

    // The action of a trap stage as written (quotes kept), or null when it sets none: trap alone,
    // trap -p or -l (listings), trap - SIG or trap SIG (a reset). A stage where the guard cannot find
    // the trap word gives its whole text, which is then read or refused (fail closed).
    private static string? TrapAction(string stage)
    {
        var raw = RawWords(stage);
        var at = raw.FindIndex(r => CommandName(Dequote(r)) == "trap");
        if (at < 0)
        {
            return stage;
        }

        var rest = raw.Skip(at + 1).Where(r => !Ps.CMatch(r, @"^\d*(?:&>>?|>\||>>?&?|<&?|<>)")).ToList();
        if (rest.Count > 0 && Ps.CMatch(Dequote(rest[0]), "^-[lpP]+$"))
        {
            return null;
        }

        if (rest.Count > 0 && Dequote(rest[0]) == "--")
        {
            rest.RemoveAt(0);
        }

        return rest.Count < 2 || Dequote(rest[0]) == "-" ? null : rest[0];
    }

    // True when a word refers to one of the names ($name or ${name}).
    private static bool NamesAny(string w, HashSet<string> names) =>
        names.Count > 0 && Ps.RxMatches(w, @"\$\{?([A-Za-z_]\w*)").Any(m => names.Contains(m.Groups[1].Value));

    // The git verbs that only read: a call through a program the guard cannot name passes with one.
    private static readonly string[] ReadGitVerbs = ["status", "diff", "log", "show", "blame", "ls-files", "grep", "rev-parse", "describe"];

    // True when the arguments of a call read as a git read: -C <dir>, --no-pager or -P, then a read
    // verb. Any other global option (-c, --config-env, --exec-path, --git-dir) can make git run
    // something, and a read that writes a file or starts a program (diff --output, grep -O,
    // --open-files-in-pager, --ext-diff) is no read.
    internal static bool ReadGitCall(List<string> args)
    {
        var j = 0;
        while (j < args.Count && args[j].StartsWith('-'))
        {
            if (args[j] == "-C")
            {
                j += 2;
            }
            else if (args[j] is "--no-pager" or "-P")
            {
                j++;
            }
            else
            {
                return false;
            }
        }

        return j < args.Count && Ps.In(args[j].ToLowerInvariant(), ReadGitVerbs) &&
               !args.Skip(j + 1).Any(a => Ps.CMatch(a, "^(--output|-O|--open-files-in-pager|--ext-diff)"));
    }

    // The builtins a program variable may not name: they run text in this shell or change what
    // later words mean.
    private static readonly string[] ShellTextBuiltins = ["eval", "trap", "alias", "builtin", "command", "source", ".", "exec", "xargs"];

    // A stage that defines a function (f() { ..., function f { ..., f() ( ...): its body's first
    // stage, else the stage itself.
    private static string FunctionBody(string stage)
    {
        var m = Ps.CMatches(stage, @"^\s*(?:function\s+[^\s(){}]+(?:\s*\(\s*\))?|[^\s(){}<>=$'""`;&|\\]+\s*\(\s*\))\s*([{(])([\s\S]*)$");
        if (!m.Success)
        {
            return stage;
        }

        return m.Groups[1].Value == "(" ? Ps.Replace(m.Groups[2].Value, @"\)\s*$", "") : m.Groups[2].Value;
    }

    // A call with builtin or command (and their options) taken off, so the word they run is the
    // program; command -v or -V only looks a name up, so nothing runs. xargs is taken off before a
    // program word held in a variable (xargs $p push), which is then judged like any such word.
    private static RunWords Unwrapped(RunWords c)
    {
        var words = c.Words;
        for (var hops = 0; hops < 16 && words.Count > 0; hops++)
        {
            var cmd = CommandName(words[0]);
            var j = 1;
            if (cmd is "command" or "builtin")
            {
                while (j < words.Count && words[j].StartsWith('-') && words[j] != "--")
                {
                    if (cmd == "command" && Ps.CMatch(words[j], "^-[pvV]*[vV][pvV]*$"))
                    {
                        return new RunWords("", []);
                    }

                    j++;
                }

                if (j < words.Count && words[j] == "--")
                {
                    j++;
                }
            }
            else if (cmd == "xargs")
            {
                while (j < words.Count && words[j].StartsWith('-'))
                {
                    j += Ps.CMatch(words[j], "^(-[nIdLPsEa]|--(max-args|replace|delimiter|max-lines|max-procs|max-chars|eof|arg-file))$") ? 2 : 1;
                }

                if (j >= words.Count ||
                    !(Dynamic(words[j]) || CommandName(words[j]) is "command" or "builtin" or "xargs" || Ps.In(CommandName(words[j]), WrapperCommands)))
                {
                    break;
                }
            }
            else if (hops > 0 && Ps.In(cmd, WrapperCommands))
            {
                // A wrapper after command, builtin or xargs (command env $p push): StageRunWords
                // took off only those in front of them.
                j = WrappedCommandIndex(cmd, words, 1);
                if (j < 0)
                {
                    break;
                }
            }
            else
            {
                break;
            }

            words = words.Skip(j).ToList();
        }

        return ReferenceEquals(words, c.Words) ? c : new RunWords(words.Count > 0 ? CommandName(words[0]) : "", words);
    }

    // True when position i is inside the body of a heredoc (<<EOF, <<'EOF', <<-EOF ... EOF).
    private static bool InHeredocBody(string s, int i)
    {
        foreach (Match h in Ps.RxMatches(s, @"<<-?[ \t]*(?:(['""])(?<d>\w+)\1|\\(?<d>\w+)|(?<d>\w+))[^\n]*\n"))
        {
            var start = h.Index + h.Length;
            if (start > i)
            {
                break;
            }

            var close = Ps.RxMatch(s[start..], @"(?m)^[ \t]*" + Regex.Escape(h.Groups["d"].Value) + @"[ \t]*\r?$");
            var end = close.Success ? start + close.Index : s.Length;
            if (i < end)
            {
                return true;
            }
        }

        return false;
    }

    // True when position i of a bash text is inside single or double quotes (an opening quote at i
    // itself counts as outside). Where quotes nest (a quote inside "$(...)"), only when bash's own
    // pairing agrees (fail closed).
    private static bool InsideQuotes(string s, int i) =>
        FlatInsideQuotes(s, i) && (!ShellParser.MayNestQuotes(s) || ShellWrites.NestedQuoteMapOf(s)[Math.Clamp(i, 0, s.Length)] >= 0);

    private static bool FlatInsideQuotes(string s, int i)
    {
        var q = '\0';
        for (var j = 0; j < i && j < s.Length; j++)
        {
            var c = s[j];
            if (q == '\0')
            {
                if (c == '\\')
                {
                    j++;
                }
                else if (c is '\'' or '"')
                {
                    q = c;
                }
            }
            else if (q == '"' && c == '\\')
            {
                j++;
            }
            else if (c == q)
            {
                q = '\0';
            }
        }

        return q != '\0';
    }

    // A text with its $name and ${name} references replaced by known values; null when one is unknown.
    private static string? ResolveKnown(string w, Dictionary<string, string> vars) =>
        Ps.Rx(@"\$\{?([A-Za-z_]\w*)\}?", false).Replace(w, m => vars.TryGetValue(m.Groups[1].Value, out var v) ? v : "\0") is var r && r.Contains('\0') ? null : r;

    // The same, stricter, for what a POSIX command runs: only a whole $name or ${name} is replaced,
    // and null when an expansion is left that is not a plain reference (${!x}, ${x/a/b}, ${x,,},
    // ${x:1}, $1, $@, $'...', $(...)): its value is known only when it runs.
    private static string? ResolveExact(string w, Dictionary<string, string> vars) =>
        Ps.Rx(@"\$(?:\{([A-Za-z_]\w*)\}|([A-Za-z_]\w*))", false)
            .Replace(w, m => vars.TryGetValue(m.Groups[1].Value + m.Groups[2].Value, out var v) ? v : "\0") is var r &&
        (r.Contains('\0') || r.Contains('$') || r.Contains('`')) ? null : r;

    // A word that holds an expansion anywhere: $x, ${x}, $(...) or a backtick. In a program word
    // (gi${NOPE}t, g$x, git${IFS}push) the name is known only when it runs, so it is resolved from
    // the command's own assignments or refused (SEC-A01).
    private static bool Dynamic(string w) => w.Contains('$') || w.Contains('`');

    // One bash word as written: quoted parts, escaped characters and plain characters, up to an
    // unquoted blank.
    private const string BashWord = @"(?:'[^']*'|""(?:[^""\\]|\\[\s\S])*""|\\[\s\S]|[^\s'""\\])+";

    // The words of a stage as written (quotes kept), past a leading keyword.
    private static List<string> RawWords(string stage) =>
        Ps.RxMatches(Unkeyworded(stage, bash: true), BashWord).Select(m => m.Value).ToList();

    // A word with its quotes and escapes removed, as bash passes it to the program.
    private static string Dequote(string w)
    {
        var sb = new StringBuilder(w.Length);
        var q = '\0';
        for (var i = 0; i < w.Length; i++)
        {
            var ch = w[i];
            if (q == '\'')
            {
                if (ch == '\'')
                {
                    q = '\0';
                }
                else
                {
                    sb.Append(ch);
                }
            }
            else if (q == '"')
            {
                if (ch == '"')
                {
                    q = '\0';
                }
                else if (ch == '\\' && i + 1 < w.Length && w[i + 1] is '$' or '`' or '"' or '\\' or '\n')
                {
                    // A backslash before a newline joins the lines: both go, as outside quotes.
                    if (w[++i] != '\n')
                    {
                        sb.Append(w[i]);
                    }
                }
                else
                {
                    sb.Append(ch);
                }
            }
            else if (ch is '\'' or '"')
            {
                q = ch;
            }
            else if (ch == '\\' && i + 1 < w.Length)
            {
                if (w[++i] != '\n')
                {
                    sb.Append(w[i]);
                }
            }
            else
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }

    // eval "$(ssh-agent -s)" (final review fix wave, 3a): ssh-agent prints only the assignments of
    // its socket and process id, so the text eval runs is known. Held to the command's first stage, as
    // its first word (no assignment, no function, alias or search path change can come before it), and
    // to a substitution that is ssh-agent alone, bare or with -s.
    private bool SshAgentSetup(List<string> text)
    {
        if (text.Count != 1 || _substitutions is not { } subs)
        {
            return false;
        }

        var m = Ps.CMatches(text[0], @"^(""?)\$__terroir_sub(\d+)__\1$");
        return m.Success && int.TryParse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture, out var index) &&
            index < subs.Count && Ps.CMatch(subs[index], @"^\s*ssh-agent(?:\s+-s)?\s*$");
    }

    // True when a word as written holds an expansion ($ or a backtick) outside single quotes and not
    // escaped: its text is known only when it runs.
    private static bool HoldsExpansion(string w)
    {
        var q = '\0';
        for (var i = 0; i < w.Length; i++)
        {
            var ch = w[i];
            if (q == '\'')
            {
                if (ch == '\'')
                {
                    q = '\0';
                }
            }
            else if (ch == '\\')
            {
                i++;
            }
            else if (ch is '$' or '`')
            {
                return true;
            }
            else if (ch == '"')
            {
                q = q == '"' ? '\0' : '"';
            }
            else if (ch == '\'' && q == '\0')
            {
                q = '\'';
            }
        }

        return false;
    }

    // Whether a stage may define an alias: a word that reads alias once its quotes and escapes are
    // gone, in command position, followed by a word holding =. Command position is the first word
    // past prefix assignments, redirections ({x}> included), ! and the words that keep the call in
    // the shell (builtin, command, time, with their options). After a plain program (grep alias
    // --include=*.sh) alias is an argument. Any other word there (one the walk cannot place, an
    // expansion, a keyword) keeps the broad reading: a later alias counts. A stage that matches is
    // read exactly or taken as a definition the guard cannot read.
    private static bool MayDefineAlias(string stage, Dictionary<string, string> aliases, string command)
    {
        if (!stage.Contains('=') || !stage.Replace("'", "").Replace("\"", "").Replace("\\", "").Contains("alias", StringComparison.Ordinal))
        {
            return false;
        }

        var raw = RawWords(stage);
        var i = 0;
        var precommand = false;
        while (i < raw.Count)
        {
            var w = raw[i];
            if (Ps.CMatch(w, @"^(?:\d*|\{[A-Za-z_]\w*\})(?:&>>?|>\||>>?&?|<<<|<<-?|<&?|<>)$"))
            {
                i += 2;
            }
            else if (Ps.CMatch(w, @"^(?:\d*|\{[A-Za-z_]\w*\})(?:&>>?|>\||>>?&?|<<<|<<-?|<&?|<>)") ||
                     (!precommand && Ps.CMatch(w, @"^[A-Za-z_]\w*\+?=")))
            {
                i++;
            }
            else if (Dequote(w) is "builtin" or "command" or "time" or "!")
            {
                precommand = true;
                i++;
                while (i < raw.Count && raw[i].StartsWith('-'))
                {
                    i++;
                }
            }
            else
            {
                break;
            }
        }

        if (i < raw.Count && Dequote(raw[i]) == "alias")
        {
            return raw.Skip(i + 1).Any(w => w.Contains('='));
        }

        // Only a plain program the shell runs as a call makes alias an argument: not a word the walk
        // cannot place (time X=1, a[1]=x, >|, {, f(), case), not a builtin that runs text in the
        // shell, not an alias the command defines, not any word once the command defines a function.
        if (i < raw.Count && !aliases.ContainsKey(raw[i]) &&
            Ps.CMatch(raw[i], @"^(?:[A-Za-z0-9_][A-Za-z0-9_.+-]*|[A-Za-z0-9_.~+-]*/[A-Za-z0-9_./+-]*)$") &&
            !Ps.CMatch(raw[i], ShellRunsText) && !Ps.CMatch(command, FunctionDefinition))
        {
            return false;
        }

        var at = raw.FindIndex(Math.Min(i, raw.Count), w => Dequote(w) == "alias");
        return at >= 0 && raw.Skip(at + 1).Any(w => w.Contains('='));
    }

    // The words that keep a call in the shell, run text there, or open a compound command: after
    // them alias may still be the alias builtin.
    private const string ShellRunsText =
        @"^(?:alias|builtin|command|time|eval|exec|source|trap|fc|mapfile|readarray|enable|coproc|case|esac|if|then|else|elif|fi|do|done|while|until|for|select|function|in)$";

    // A function definition anywhere in a command (f() {, f () {, function f): a word that names it
    // runs shell code, so it is not a plain program.
    private const string FunctionDefinition =
        @"(?:^|[\s;&|({])(?:function\s+[^\s;&|()]|[^\s;&|(){}<>=$'""`\\]+[ \t]*\([ \t]*\))";

    // A stage that runs the alias builtin (alias, \alias, 'alias', builtin alias, command alias): the
    // definitions it makes, quotes removed, or the reason one cannot be read; null for any other stage.
    private static (List<(string Name, string Value)> Definitions, string? Unreadable)? AliasStage(string stage)
    {
        // Redirections (>/dev/null, 2> x) go wherever they stand, prefix assignments (X=1) before the
        // command: neither is a word of the call.
        var raw = new List<string>();
        var all = RawWords(stage);
        for (var i = 0; i < all.Count; i++)
        {
            if (Ps.CMatch(all[i], @"^(?:\d*|\{[A-Za-z_]\w*\})(?:&>>?|>\||>>?&?|<<<|<<-?|<&?|<>)$"))
            {
                i++;
            }
            else if (!Ps.CMatch(all[i], @"^(?:\d*|\{[A-Za-z_]\w*\})(?:&>>?|>\||>>?&?|<<<|<<-?|<&?|<>)") && (raw.Count > 0 || !Ps.CMatch(all[i], @"^[A-Za-z_]\w*\+?=")))
            {
                raw.Add(all[i]);
            }
        }

        var k = 0;
        while (k < raw.Count && Dequote(raw[k]) is "builtin" or "command")
        {
            k++;
            while (k < raw.Count && raw[k].StartsWith('-'))
            {
                k++;
            }
        }

        if (k >= raw.Count || Dequote(raw[k]) != "alias")
        {
            return null;
        }

        var definitions = new List<(string, string)>();
        foreach (var w in raw.Skip(k + 1))
        {
            if (HoldsExpansion(w))
            {
                return (definitions, "an alias whose definition is built at run time: it cannot be read before it runs.");
            }

            var d = Dequote(w);
            var eq = d.IndexOf('=');
            if (eq > 0)
            {
                definitions.Add((d[..eq], d[(eq + 1)..]));
            }
        }

        return (definitions, null);
    }

    // The words of a call with the aliases it names replaced by their values, or null when it names
    // none. The first word is an alias, and so is the word after a value ending with a blank
    // (alias g='git ', then g p): from such a value on, every later word is checked, which may
    // expand a word bash would leave (fail closed). A name is not expanded inside its own value.
    private static List<string>? ExpandAliases(List<string> words, Dictionary<string, string> aliases)
    {
        var tokens = new List<string>(words);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var changed = false;
        var scanOn = false;
        var p = 0;
        for (var hops = 0; p < tokens.Count && hops < 64; hops++)
        {
            if (!seen.Contains(tokens[p]) && aliases.TryGetValue(tokens[p], out var value))
            {
                seen.Add(tokens[p]);
                tokens.RemoveAt(p);
                tokens.InsertRange(p, Ps.RxMatches(value, BashWord).Select(m => Dequote(m.Value)));
                scanOn |= value.Length > 0 && char.IsWhiteSpace(value[^1]);
                changed = true;
                continue; // the value's first word may be an alias too
            }

            if (!scanOn)
            {
                break;
            }

            p++;
            seen.Clear();
        }

        return changed ? tokens : null;
    }

    // Set when a POSIX read met an alias definition: an eval text that defines one is refused.
    private bool _definesAlias;

    // A literal eval or sh -c text, read again as a command of its own: the scripts and calls it runs
    // join this command's, and the reason it cannot be read is returned. Nested texts stop at a depth.
    private string? InnerText(string text, int depth, List<string> scripts, List<string> resolved, out bool definesAlias)
    {
        definesAlias = false;
        if (depth >= MaxInnerTexts)
        {
            return "sh -c or eval texts nested too deep: they cannot be read before they run.";
        }

        var analyser = new RemoteWriteAnalyzer(resolve) { _mentionSource = _mentionSource, _mentioned = _mentioned, _sourceHoldsLiteral = _sourceHoldsLiteral };
        var (innerScripts, innerResolved, unreadable) = analyser.PosixRuns(text, depth + 1);
        scripts.AddRange(innerScripts);
        resolved.AddRange(innerResolved);
        definesAlias = analyser._definesAlias;
        _sourceHoldsLiteral ??= analyser._sourceHoldsLiteral;
        ProgramCalls.AddRange(analyser.ProgramCalls);
        ProgramCallWords.AddRange(analyser.ProgramCallWords);
        ProgramUnread ??= analyser.ProgramUnread;
        return unreadable;
    }

    // --- the scripts a command runs, each with where to read it -------------------------------------

    private static readonly string[] CdCommands = ["cd", "chdir", "pushd", "set-location", "sl", "push-location"];

    private static readonly string[] PopCommands = ["popd", "pop-location"];

    private const string ScriptPath = @"\.(ps1|sh|bash|zsh)$";

    // A wrapper or option that runs the script from another folder: env -C, pwsh -WorkingDirectory.
    private const string MovesFolder = @"(^|[\s;&|(])env\s(?:[^;&|]*\s)?(-C|--chdir)|(?i)\s-(wd|workingdirectory)\s";

    // Bash words that open a compound command; the command after them is the one that runs.
    private const string LeadingKeywords = @"^\s*(?:(?:do|then|else|elif|if|while|until|!)\s+)+";

    // A word that changes folder, wherever it stands in the text (quoted text included): each must be
    // one the walk followed, or no folder is known.
    private const string CdWord = @"(?<=^|[\s;&|({!])(cd|chdir|pushd|popd|set-location|sl|push-location|pop-location)(?=$|[\s;&|)}])";

    /// <summary>
    /// The shell and PowerShell scripts the command runs (by their path, through <c>sh</c>,
    /// <c>bash</c>, <c>source</c>, <c>.</c> or <c>&amp;</c>, or through <c>pwsh</c> and
    /// <c>powershell</c> with <c>-File</c> or a <c>.ps1</c> argument), each as written and with the
    /// path to read it from: joined to the folder a <c>cd</c> before it moved to (once per folder it
    /// may run from, through <c>&amp;&amp;</c> and <c>||</c>), with what the command itself fixes put
    /// in (a variable it sets once to a fixed value, the path a <c>cygpath</c> converts, <c>$(pwd)</c>
    /// when it does not change folder). The path is null when it cannot be known before the command
    /// runs: a variable it does not set that way, another command's output, a <c>cd</c> to such a
    /// place, <c>env -C</c> or <c>-WorkingDirectory</c>, or a <c>cd</c> the walk cannot follow (in a
    /// loop, a branch, a block, a subshell, a pipe or the background of PowerShell).
    /// A script the command writes itself is left out: <see cref="UnreadableRunReason"/> judges a
    /// file made, then run.
    /// </summary>
    public List<(string Written, string? Path, bool OneOfSeveral)> ScriptRuns(string command, string shell)
    {
        var output = new List<(string, string?, bool)>();
        var bash = shell != "powershell";
        var subs = new List<string>();
        // No catch: a failure here goes on to the rule, which refuses (an empty list would say the
        // command runs no script).
        Reset(command, shell);
        // Without a substitution the parse is the one the other checks use, already made.
        // The keywords stay: the walk follows the structure of compound commands.
        var pipes = command.Contains("$(", StringComparison.Ordinal) ? ShellParser.Split(command, bash, subs, false) : ParseVerbatim(command, bash);

        var changesFolder = Ps.Rx(CdWord, true).IsMatch(command);
        var vars = new Dictionary<string, string>(bash ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        // A command that names the substitution variables itself could pass one off: none is put in.
        if (!command.Contains("__terroir_sub", StringComparison.OrdinalIgnoreCase))
        {
            for (var i = 0; i < subs.Count; i++)
            {
                if (SubstitutionValue(subs[i], changesFolder) is { } value)
                {
                    vars[ShellParser.SubstitutionVariable(i)] = value;
                }
            }
        }

        var written = ShellWrites.Targets(command).Select(LeafOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, int>? settings = null;
        var runs = new List<(string Script, string? Path, List<string?> From)>();
        // Where the stages run, relative to the call's folder (null: unknown). The top-level lists
        // are walked in order. A cd is followed only when it is a command of its own there, outside
        // a compound command or a block; through && and || a stage may run from more than one
        // folder, and a failed cd is taken as having moved (its scripts are then read where there is
        // nothing to read). A subshell keeps what changes inside it, and a list in the background
        // leaves the folder as it was.
        List<string?> start = [""], ok = start, failed = start;
        string? joint = null;
        int compound = 0, braces = 0, followed = 0;
        var cdInBackground = false;
        var listMoves = false;
        var unmatched = false;
        var subshells = new Stack<(string? Joint, List<string?> Ok, List<string?> Failed, List<string?> Start, bool ListMoves)>();
        foreach (var pipe in pipes.Where(p => p.Children.Count > 0 || p.Stages.Any(t => !string.IsNullOrWhiteSpace(t))))
        {
            var from = joint == "&&" ? ok : joint == "||" ? failed : start;
            List<string?>? moved = null;
            // Subshells open and close outside compound commands (a case pattern ends with a
            // parenthesis); inside one, no cd is followed anyway.
            var (compoundBefore, bracesBefore, opens, closes) = (compound, braces, 0, 0);
            foreach (var original in pipe.Stages)
            {
                var (o, c) = Subshells(original, bash);
                opens += compound == 0 ? o : 0;
                (compound, braces) = (compound + CompoundStep(original, bash), braces + BraceStep(original));
                closes += compound == 0 ? c : 0;
            }

            // A subshell opens a list of its own, run from here.
            for (var k = opens; k > 0; k--)
            {
                subshells.Push((joint, ok, failed, start, listMoves));
                (start, joint, listMoves) = (from, null, false);
            }

            // Grouping marks a pipeline opaque: a subshell's own parentheses are read here.
            var plain = pipe.Stages.Count == 1 && compoundBefore == 0 && bracesBefore == 0 &&
                        (!pipe.Opaque || (opens > 0 && !Bare(pipe.Stages[0], bash).Contains('(') && !pipe.Stages[0].Contains('`')));

            foreach (var original in ShellParser.AllStages([pipe]))
            {
                var top = pipe.Stages.Contains(original, ReferenceEqualityComparer.Instance);
                var stage = Bare(original, bash);
                var assign = Ps.CMatches(stage.Trim(), bash
                    ? @"^([A-Za-z_]\w*)=('[^']*'|""(?:[^""\`]|\.)*""|[^\s'""`;&|<>()]*)\s*$"
                    : @"^\$([A-Za-z_]\w*)\s*=\s*('[^']*'|""(?:[^""`]|"""")*""|\$\{?[A-Za-z_]\w*\}?)\s*$");
                if (assign.Success)
                {
                    // Put in only when the command sets it this once, at its top level, to a fixed value.
                    var name = assign.Groups[1].Value;
                    if (top && (settings ??= SettingCounts(command, bash)).GetValueOrDefault(name) == 1 && AssignedValue(assign.Groups[2].Value, bash, vars) is { } value)
                    {
                        vars[name] = value;
                    }
                    else
                    {
                        vars.Remove(name);
                    }

                    continue;
                }

                var c = StageRunWords(stage);
                if (c.Words.Count == 0)
                {
                    continue;
                }

                if (IsCd(c.Cmd))
                {
                    // Followed only as written at the head of its own stage: no keyword, parenthesis
                    // or brace around it.
                    var head = original.TrimStart().TrimStart('(');
                    if (top && plain && Unkeyworded(head, bash) == head && !original.Contains('{') && !original.Contains('}'))
                    {
                        followed++;
                        var to = Ps.In(c.Cmd, PopCommands) ? null : c.Words.Skip(1).FirstOrDefault(w => !Ps.Match(w, "^(/d|-L|-P|-Path|-LiteralPath)$"));
                        var target = to is null || to == "-" || to.StartsWith('~') ? null : Known(to, vars);
                        moved = from.Select(d => target is null ? null : JoinPath(d, target)).Distinct().ToList();
                    }

                    continue;
                }

                var script = RunScript(stage, c, bash);
                if (script is null || Ps.Match(script, "^[<>]"))
                {
                    continue;
                }

                var path = Known(script, vars);
                if (written.Contains(LeafOf(path ?? script)))
                {
                    continue;
                }

                runs.Add((script, path, Ps.CMatch(stage, MovesFolder) ? [null] : from));
            }

            var next = moved ?? from;
            listMoves |= moved is not null;
            (ok, failed) = joint switch
            {
                "&&" => (next, failed.Union(next).ToList()),
                "||" => (ok.Union(next).ToList(), next),
                _ => (next, next),
            };

            // A subshell closes: what changed inside stays there; it counts as one command, run from
            // where it opened, that does not change folder.
            unmatched |= closes > subshells.Count;
            for (; closes > 0 && subshells.Count > 0; closes--)
            {
                var outer = subshells.Pop();
                var at = outer.Joint == "&&" ? outer.Ok : outer.Joint == "||" ? outer.Failed : outer.Start;
                (ok, failed) = outer.Joint switch
                {
                    "&&" => (outer.Ok, outer.Failed.Union(outer.Ok).ToList()),
                    "||" => (outer.Ok.Union(outer.Failed).ToList(), outer.Failed),
                    _ => (at, at),
                };
                (start, joint, listMoves) = (outer.Start, outer.Joint, outer.ListMoves);
            }

            if (pipe.End is "&&" or "||")
            {
                joint = pipe.End;
                continue;
            }

            // The list ends.
            if (pipe.End == "&")
            {
                // PowerShell 7 runs it as a job; this parser also ends a pipeline at a call operator.
                cdInBackground |= listMoves && !bash;
            }
            else
            {
                start = ok.Union(failed).ToList();
            }

            (joint, listMoves) = (null, false);
        }

        // A cd word the walk did not follow (in a block, a loop, a branch, a subshell, a pipe, a
        // substitution) leaves every folder unknown.
        var folderLost = cdInBackground || unmatched || subshells.Count > 0 || Ps.Rx(CdWord, true).Matches(command).Count != followed;
        foreach (var (script, path, from) in runs)
        {
            var folders = folderLost ? [null] : from;
            foreach (var d in folders)
            {
                var run = (script, JoinPath(d, path), folders.Count > 1);
                if (!output.Contains(run))
                {
                    output.Add(run);
                }
            }
        }

        return output;
    }

    private static bool IsCd(string cmd) => Ps.In(cmd, CdCommands) || Ps.In(cmd, PopCommands);

    // How a bash stage changes the depth of compound commands: if, while, until, for, select and
    // case at its head (after other keywords) open one; fi, done and esac close one.
    private static int CompoundStep(string stage, bool bash)
    {
        if (!bash)
        {
            return 0;
        }

        var head = Ps.CMatches(stage, @"^[\s(!]*((?:(?:do|then|else|elif|if|while|until|!)\s+[\s(]*)*)(\w*)");
        var opens = Ps.Rx(@"(?<![\w-])(if|while|until)(?![\w-])", false).Matches(head.Groups[1].Value).Count;
        var word = head.Groups[2].Value;
        return opens + (word is "for" or "select" or "case" ? 1 : 0) - (word is "fi" or "done" or "esac" ? 1 : 0);
    }

    // The subshells a bash stage opens and closes: the parser leaves a subshell's parentheses on the
    // first and last stages of its list (as Bare reads them).
    private static (int Opens, int Closes) Subshells(string stage, bool bash)
    {
        if (!bash)
        {
            return (0, 0);
        }

        var t = Unkeyworded(stage, bash);
        var opens = 0;
        while (t.TrimStart().StartsWith('('))
        {
            t = Unkeyworded(t.TrimStart()[1..], bash);
            opens++;
        }

        var open = t.Count(ch => ch == '(');
        var close = t.Count(ch => ch == ')');
        var closes = 0;
        while (close > open && t.TrimEnd().EndsWith(')'))
        {
            t = t.TrimEnd()[..^1];
            close--;
            closes++;
        }

        return (opens, closes);
    }

    // How a stage changes the depth of braces: a PowerShell script block, an if or a loop body, which
    // the parser keeps in the stage text and splits at its ;. Counted on the stage's own line (a
    // heredoc body or a here-string follows it), outside quoted text.
    private static int BraceStep(string stage)
    {
        var line = Ps.Rx(@"'[^']*'|""(?:[^""\\`]|[\\`].)*""", false).Replace(stage.Split('\n')[0], "");
        return line.Count(ch => ch == '{') - line.Count(ch => ch == '}');
    }

    private static string Unkeyworded(string stage, bool bash) => bash ? Ps.Rx(LeadingKeywords, false).Replace(stage, "") : stage;

    // A bash stage as the command it runs: without the keywords before it, nor the parentheses of a
    // subshell, which the parser leaves on its first and last stages.
    private static string Bare(string stage, bool bash)
    {
        var t = Unkeyworded(stage, bash);
        if (!bash)
        {
            return t;
        }

        while (t.TrimStart().StartsWith('('))
        {
            t = Unkeyworded(t.TrimStart()[1..], bash);
        }

        var open = t.Count(ch => ch == '(');
        var close = t.Count(ch => ch == ')');
        while (close > open && t.TrimEnd().EndsWith(')'))
        {
            t = t.TrimEnd()[..^1];
            close--;
        }

        return t;
    }

    // The script a stage runs, as written, or null.
    private string? RunScript(string stage, RunWords c, bool bash)
    {
        var first = c.Words[0];
        if (Ps.Match(first, ScriptPath))
        {
            // In PowerShell a quoted path at command position is a string it prints; & or . runs it.
            var words = StageCommandWords(stage);
            return !bash && !words.Called && words.Raw.Count > 0 && words.Raw[0] is ['"' or '\'', ..] ? null : first;
        }

        var args = c.Words.Skip(1).ToList();
        if (bash && Ps.In(c.Cmd, PosixShells))
        {
            return PosixShellScript(args);
        }

        // Only bash has source; in PowerShell the word is a hashtable key (@{ Source = ... }),
        // which the parser splits from its block at ';'. PowerShell dot-sources with '.'.
        if (bash && c.Cmd == "source")
        {
            return args.FirstOrDefault();
        }

        return Ps.In(c.Cmd, ["pwsh", "powershell"]) ? PowerShellFile(args) : null;
    }

    // The script a POSIX shell runs: its first argument after the options; null when it runs text
    // (-c) or reads its commands from standard input (-s, -), which the other checks read.
    private static string? PosixShellScript(List<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (a == "--")
            {
                return i + 1 < args.Count ? args[i + 1] : null;
            }

            if (a == "-" || Ps.CMatch(a, "^-[A-Za-z]*[cs][A-Za-z]*$"))
            {
                return null;
            }

            if (Ps.CMatch(a, "^[-+][A-Za-z]*[oO]$|^--(rcfile|init-file)$"))
            {
                i++;
                continue;
            }

            if (a.StartsWith('-') || a.StartsWith('+'))
            {
                continue;
            }

            return a;
        }

        return null;
    }

    // The script pwsh or powershell runs: the value of -File, else a first argument naming a .ps1.
    // Text given with -Command or -EncodedCommand, or read from standard input (-File -), is not a
    // file: the other checks read it.
    private static string? PowerShellFile(List<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (Ps.Match(a, "^-(c|command|e|ec|encodedcommand|cwa|commandwithargs)$"))
            {
                return null;
            }

            if (Ps.Match(a, "^-(f|file)$"))
            {
                return i + 1 < args.Count && args[i + 1] != "-" ? args[i + 1] : null;
            }

            if (a.StartsWith('-'))
            {
                if (Ps.Match(a, "^-(ex|ep|executionpolicy|wd|workingdirectory|w|windowstyle|v|version|of|outputformat|if|inputformat|config|configurationname|configurationfile|settingsfile|psconsolefile|custompipename)$"))
                {
                    i++;
                }

                continue;
            }

            return Ps.Match(a, @"\.ps1$") ? a : null;
        }

        return null;
    }

    // What a command substitution gives when the command fixes it: the path a cygpath converts (the
    // same file, spelled for another shell), the current folder for pwd when the command does not
    // change folder (else it is the folder at that point, which the order of stages may not tell);
    // null for anything else.
    private static string? SubstitutionValue(string text, bool changesFolder)
    {
        var t = text.Trim();
        if (Ps.Match(t, "^(pwd|get-location|gl)$"))
        {
            return changesFolder ? null : ".";
        }

        var m = Ps.CMatches(t, @"^cygpath((?:\s+-[A-Za-z]+)*)\s+('[^']*'|""(?:[^""\\`$]|\$\{?[A-Za-z_]\w*\}?)*""|(?:[^\s'""`;&|<>()$]|\$\{?[A-Za-z_]\w*\}?)+)$");
        if (!m.Success || (changesFolder && m.Groups[1].Value.Contains('a', StringComparison.Ordinal)))
        {
            return null;
        }

        return Ps.Unquote(m.Groups[2].Value);
    }

    // The value an assignment gives, when the command fixes it: a quoted or bare literal, with the
    // variables already put in; null when it holds anything else (an escape it would have to guess,
    // a variable it does not know).
    private static string? AssignedValue(string value, bool bash, Dictionary<string, string> vars)
    {
        if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'')
        {
            return value[1..^1];
        }

        string text;
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            var inner = value[1..^1];
            if (!bash)
            {
                if (inner.Contains('`'))
                {
                    return null;
                }

                text = inner.Replace("\"\"", "\"", StringComparison.Ordinal);
            }
            else
            {
                // In bash double quotes \\ and \" stand for one character; \$ and \` are refused.
                var sb = new StringBuilder(inner.Length);
                for (var i = 0; i < inner.Length; i++)
                {
                    if (inner[i] == '\\' && i + 1 < inner.Length)
                    {
                        var next = inner[i + 1];
                        if (next is '\\' or '"')
                        {
                            sb.Append(next);
                            i++;
                            continue;
                        }

                        if (next is '$' or '`')
                        {
                            return null;
                        }
                    }

                    sb.Append(inner[i]);
                }

                text = sb.ToString();
            }
        }
        else
        {
            text = value;
            if (bash && text.Contains('\\'))
            {
                return null;
            }
        }

        return Known(text, vars);
    }

    // How many times the command sets each variable, in any form: an assignment, export, read, for, a
    // PowerShell -OutVariable or Set-Variable... A path is put in only from a variable set once. One
    // pass per form over the command, whatever the number of variables; a form that names a list
    // (read a b, Set-Variable ...) counts every name in it, which can only make a variable unknown.
    private static Dictionary<string, int> SettingCounts(string command, bool bash)
    {
        var counts = new Dictionary<string, int>(bash ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        void Count(string name) => counts[name] = counts.GetValueOrDefault(name) + 1;
        void CountAll(string text, string namePattern)
        {
            foreach (Match m in Ps.Rx(namePattern, !bash).Matches(text))
            {
                Count(m.Groups[1].Value);
            }
        }

        // Each form: its pattern, and how to read names from a match (its group 1 is the name, or
        // the text that holds the names).
        (string Form, string? Names)[] forms = bash
            ? [
                (@"(?<![\w$-])([A-Za-z_]\w*)(?:\[[^\]]*\])?\+?=", null),
                (@"(?:^|[\s;&|(])(?:read|mapfile|readarray|getopts|unset|printf\s+-v)\s([^;&|\n]*)", @"(?<![\w$-])([A-Za-z_]\w*)"),
                (@"(?:^|[\s;&|(])(?:for|select)\s+([A-Za-z_]\w*)", null),
            ]
            : [
                (@"\$(?:(?:script|global|local|private|using|variable):)?(\w+)\s*(?:[-+*/%]|\?\?)?=(?!=)", null),
                (@"((?:\$(?:\w+:)?\w+\s*,\s*)+)\$(?:\w+:)?\w+\s*=(?!=)", @"\$(?:\w+:)?(\w+)"),
                (@"\[ref\]\s*\$(?:\w+:)?(\w+)", null),
                (@"(?:^|[\s;|(])(?:set-variable|new-variable|sv|nv|clear-variable|clv|remove-variable|rv)\s([^;|\n]*)", @"([A-Za-z_]\w*)"),
                (@"-(?:outvariable|ov|errorvariable|ev|warningvariable|wv|informationvariable|iv|pipelinevariable|pv)\s*:?\s*['""]?\+?(\w+)", null),
                (@"(?:^|[\s;|(])(?:foreach|for)\s*\(\s*\$(?:\w+:)?(\w+)", null),
                (@"(?:^|[\s;|(])param\s*\(([^)]*)\)", @"\$(?:\w+:)?(\w+)"),
                (@"variable:\\?(\w+)", null),
            ];
        foreach (var (form, names) in forms)
        {
            foreach (Match m in Ps.Rx(form, !bash).Matches(command))
            {
                if (names is null)
                {
                    Count(m.Groups[1].Value);
                }
                else
                {
                    CountAll(m.Groups[1].Value, names);
                }
            }
        }

        return counts;
    }

    // A word with what the command fixes put in (its variables, the substitutions it can read);
    // null when any part of it is known only when the command runs.
    private static string? Known(string word, Dictionary<string, string> vars)
    {
        for (var pass = 0; pass < 4 && word.Contains('$'); pass++)
        {
            if (ResolveKnown(word, vars) is not { } r)
            {
                return null;
            }

            word = r;
        }

        return word.Contains('$') || word.Contains('`') || word.Contains(DynToken, StringComparison.Ordinal) ||
               word.StartsWith('(') || word.StartsWith("@(", StringComparison.Ordinal)
            ? null
            : word;
    }

    private static string? JoinPath(string? dir, string? path) =>
        path is null ? null
        : path.StartsWith('/') || path.StartsWith('\\') || (path.Length >= 2 && char.IsLetter(path[0]) && path[1] == ':') ? path
        : dir is null ? null
        : dir == "" ? path
        : dir.TrimEnd('\\', '/') + "/" + path;

    private static string LeafOf(string path) => Ps.LastPiece(path.TrimEnd('\\', '/'), @"[\\/]");

    /// <summary>The files the command may run, as written in it: to be read and scanned.</summary>
    public List<string> ScriptsToScan(string command, string shell)
    {
        var all = Ps1Paths(command);
        try
        {
            Reset(command, shell);
            var pipelines = Parse(command, shell != "powershell");
            _taintedStages = TaintedStages(pipelines);
            _safePathVars = SafePathVars(command, pipelines);
            var exemptStages = ExemptStages(pipelines);
            var data = shell == "powershell" ? [] : DataStages(pipelines);
            var dataText = data.Select(d => d.Stage).ToList();
            var exemptText = exemptStages.Where(s => !Ps.In(s, dataText)).Concat(data.Where(d => d.Inert).Select(d => d.Stage));
            var exempt = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in exemptText)
            {
                foreach (var v in Ps1Paths(t))
                {
                    exempt[v] = exempt.GetValueOrDefault(v) + 1;
                }
            }

            var total = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            foreach (var v in all)
            {
                if (!total.ContainsKey(v))
                {
                    order.Add(v);
                }

                total[v] = total.GetValueOrDefault(v) + 1;
            }

            var result = order.Where(v => exempt.GetValueOrDefault(v) < total[v]).ToList();
            result.AddRange(TaintedSourceFiles(pipelines));
            return result;
        }
        catch (Exception e) when (e is not (OutOfMemoryException or DeadlineExceededException))
        {
            return all.Distinct(StringComparer.Ordinal).ToList(); // fail closed: scan them all
        }
    }
}
