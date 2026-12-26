using System.Text.RegularExpressions;

namespace Terroir.Core.Shell;

/// <summary>
/// The git calls in a text, read word by word: the program however it is written (by path, quoted,
/// after a backslash, inside a string a shell runs), the global options before the verb, and the
/// verb. Behind the core checks on pushes and history rewrites. A git call inside a quoted string is
/// taken as code unless the command that holds the string only prints or searches it.
/// </summary>
public static class GitCallAnalysis
{
    /// <summary>
    /// The program: <c>git</c> or <c>git.exe</c>, by path or not, then a blank or a line
    /// continuation; quotes or a backslash spliced between its letters (<c>"g"it</c>, <c>gi''t</c>,
    /// <c>g\it</c>) are joined by the shell, so they are read through.
    /// </summary>
    private const string GitProgram = @"(?i)(?<![\w.$-])[""'\\]?g[""'\\]*i[""'\\]*t(\.exe)?[""']?(?=\s|\\\r?\n)";

    /// <summary>
    /// The program as PowerShell spells it: a backtick also splices, since PowerShell drops one before
    /// a letter that is not an escape letter (<c>g`it</c>, <c>`git</c>, <c>&amp;("g`it")</c> run git). Before
    /// an escape letter (lower case only: `T is T) it makes another character (<c>gi`t</c> is <c>gi</c> and a tab), so it is not
    /// read through; <c>`e</c> is ESC on PowerShell 7 but <c>e</c> on Windows PowerShell 5.1, so it splices
    /// (fail closed). A call operator may wrap a quoted name in parentheses.
    /// </summary>
    private const string Splice = @"(?:[""'\\]|`(?!(?-i:[0abfnrtv])))";
    private const string GitProgramPowerShell =
        @"(?i)(?<![\w.$-])" + Splice + "?g" + Splice + "*i" + Splice + "*t(?:" + Splice + @"*\." + Splice + "*e" + Splice + "*x" + Splice + @"*e)?" + Splice + @"*(?:[""']\))?(?=\s|\\\r?\n)";

    // Global options that take the next word as their value (git(1)).
    private static readonly string[] ValueOptions = ["-C", "-c", "--git-dir", "--work-tree", "--namespace", "--super-prefix", "--config-env", "--exec-path", "--list-cmds"];

    // Commands that only print or search the strings they are given.
    private static readonly string[] DataCommands =
        ["echo", "printf", "write-host", "write-output", "write", "grep", "egrep", "fgrep", "rg", "select-string", "sls", "jq", "test", "["];

    // Verbs of an outer git call that run a string given to them as code.
    private static readonly string[] RunningGitVerbs = ["rebase", "bisect", "submodule", "worktree", "for-each-repo"];

    /// <summary>
    /// One git call: its verb (null when none), the words after the verb, and what could not be
    /// read. <paramref name="Foreign"/>: found in text no shell runs as such (a string given to perl,
    /// python or a .NET method, a quoted heredoc fed to them), where only a written write counts.
    /// </summary>
    public sealed record GitCall(string? Verb, IReadOnlyList<string> Args, string? Unreadable, bool Foreign = false)
    {
        /// <summary>
        /// The configuration the call sets for itself, before its verb: each <c>-c</c> value as written
        /// (<c>key=value</c>, or <c>key</c> alone for a boolean true), and each <c>--config-env</c> as
        /// <c>key=$VARIABLE</c> (its value comes from the environment, so it cannot be read).
        /// </summary>
        public IReadOnlyList<string> Settings { get; init; } = [];

        /// <summary>
        /// The directory the call runs in when it sets one with <c>-C</c>, as written (relative to the
        /// working directory or rooted); several <c>-C</c> compose as git does (a relative one is taken
        /// from the one before it, an empty one is ignored). Null when the call has no <c>-C</c>.
        /// </summary>
        public string? Directory { get; init; }

        /// <summary>
        /// True when the shell builds a <c>-C</c> word when it runs: a <c>$</c> or (in bash) a backtick, or (in
        /// PowerShell) a <c>(</c> outside quotes. A parenthesis in a quoted path is text.
        /// </summary>
        public bool DirectoryUnreadable { get; init; }
    }

    /// <summary>
    /// For each position of <paramref name="text"/>: true when it sits in a quoted string the command
    /// holding it only prints or searches (an echo, a commit message), so a word there is text, not
    /// something that runs. Built once per text.
    /// </summary>
    public static Func<int, bool> QuotedData(string text, string shell)
    {
        var bash = shell != "powershell";
        var map = new TextMap(text, bash);
        // Where quotes nest (a quote inside "$(...)"), data only when the nested reading agrees.
        var nested = bash && ShellParser.MayNestQuotes(text) ? new TextMap(ShellParser.NestedQuoteMap(text)) : null;
        return i =>
        {
            var at = Math.Clamp(i, 0, text.Length);
            return DataAt(map, at) && (nested is null || DataAt(nested, at));
        };

        bool DataAt(TextMap m, int at)
        {
            var q = m.Open[at];
            return q >= 0 && !(text[q] == '"' && OpensSubstitution(text, at, bash)) && IsData(text, q, bash, m);
        }
    }

    /// <summary>Every git call in <paramref name="text"/> that may run (quoted data left out).</summary>
    public static IReadOnlyList<GitCall> Calls(string text, string shell)
    {
        // The rules of one call ask about the same text: the last answer is kept, matched by the
        // text's identity and the shell, swapped as one reference. The list is read-only to callers.
        var last = _lastCalls;
        if (last is not null && ReferenceEquals(last.Text, text) && last.Shell == shell)
        {
            return last.Calls;
        }

        var found = ReadCalls(text, shell).AsReadOnly();
        _lastCalls = new LastCalls(text, shell, found);
        return found;
    }

    private sealed record LastCalls(string Text, string Shell, IReadOnlyList<GitCall> Calls);

    private static LastCalls? _lastCalls;

    /// <summary>What a text whose git words would take more reading than the bound gets: one call that cannot be read, refused.</summary>
    internal const string TooManyGitWords = "a command with more git words than the guard reads in one pass: it cannot be read before it runs.";

    // The git words a text may hold.
    private const int MaxCalls = 4096;

    // The characters a reading may scan, beyond four times the text: each call reads its statement,
    // and git words repeated in one statement would read it again and again (quadratic).
    private const long BudgetFloor = 64 * 1024;

    // What a reading has left to scan; past zero the text is refused as unreadable.
    private sealed class Budget(long left)
    {
        public bool Spend(long n) => (left -= n) >= 0;
    }

    private static List<GitCall> ReadCalls(string text, string shell)
    {
        // A line continuation joins the program and its verb. Bash removes it where it is not quoted,
        // inside a word too (gi\<newline>t is git), in a quoted heredoc body too since this reader
        // cannot tell which bodies a shell runs (bash <<'EOF', fail closed); a pair left after that
        // (single quotes, a comment, PowerShell) reads as a blank, as before. When it differs,
        // the text with every pair removed is read too (ShellParser.Joinings): the
        // calls of both count (fail closed).
        if (shell == "powershell")
        {
            var flat = Regex.Replace(text, @"\\\r?\n", " ");
            return ReadJoinedCalls(flat, false, new TextMap(flat, false));
        }

        var calls = new List<GitCall>();
        foreach (var joined in ShellParser.Joinings(text, quotedHeredocs: true))
        {
            var t = Regex.Replace(joined, @"\\\r?\n", " ");
            var flat = new TextMap(t, true);
            var read = ReadJoinedCalls(t, true, flat);
            calls.AddRange(read);
            // A quote nested in a substitution or a parameter expansion inside double quotes (echo
            // "$(echo "'")"; git push) misleads the flat map: the calls of the nested reading count
            // too, those the flat one missed (fail closed). Not its heredoc bodies: the flat reading
            // judges those already, by the statement that holds the whole string.
            if (ShellParser.MayNestQuotes(t) && ShellParser.NestedQuoteMap(t) is var (open, stmt) &&
                !(open.AsSpan().SequenceEqual(flat.Open) && stmt.AsSpan().SequenceEqual(flat.Stmt)))
            {
                var seen = read.Select(Key).ToHashSet(StringComparer.Ordinal);
                calls.AddRange(ReadJoinedCalls(t, true, new TextMap((open, stmt))).Where(c => !c.Foreign && seen.Add(Key(c))));
            }
        }

        return calls;

        static string Key(GitCall c) =>
            string.Join("\u0001", [c.Verb ?? "", c.Unreadable ?? "", c.Foreign ? "1" : "0", c.Directory ?? "", c.DirectoryUnreadable ? "1" : "0", .. c.Args]);
    }

    private static List<GitCall> ReadJoinedCalls(string t, bool bash, TextMap map)
    {
        var calls = new List<GitCall>();
        // More git words than any command a session runs: refused, not read (each is a call to judge).
        var matches = new List<Match>();
        for (var found = Ps.Rx(bash ? GitProgram : GitProgramPowerShell, false).Match(t); found.Success; found = found.NextMatch())
        {
            if (matches.Count == MaxCalls)
            {
                return [new GitCall(null, [], TooManyGitWords)];
            }

            matches.Add(found);
        }

        var budget = new Budget(4L * t.Length + BudgetFloor);
        var literalBodies = bash ? LiteralHeredocBodies(t, map, budget, matches.Select(m => m.Index).ToList()) : [];
        if (literalBodies is null)
        {
            return [new GitCall(null, [], TooManyGitWords)];
        }

        // For each position, whether it lies in a quoted heredoc fed to a program that is not a shell.
        var inForeignBody = ForeignBodyMap(t.Length, literalBodies);
        int[]? lineEnds = null;
        int LineEnd(int i) => (lineEnds ??= LineEnds(t))[i];
        var dataAt = new Dictionary<int, bool>();
        var shellAt = new Dictionary<int, bool>();
        var xargsAt = new Dictionary<int, (int To, bool Found)>();
        // A call's words stop at the next git word that starts a word in the same quoting: in
        // "git git git ..." each call would otherwise take every word after it.
        var cuts = new int[matches.Count];
        var next = t.Length;
        var nextOpen = int.MinValue;
        for (var j = matches.Count - 1; j >= 0; j--)
        {
            var at = matches[j].Index;
            cuts[j] = nextOpen == map.Open[at] ? next : t.Length;
            if (at == 0 || char.IsWhiteSpace(t[at - 1]))
            {
                next = at;
                nextOpen = map.Open[at];
            }
        }

        for (var j = 0; j < matches.Count; j++)
        {
            var m = matches[j];
            var cut = cuts[j];
            // Inside a quoted heredoc fed to a program that is not a shell, the shell's quoting
            // means nothing: the text is the other language's, where only a written push counts.
            if (inForeignBody[m.Index])
            {
                if (!IsCodeSpan(t, m.Index, LineEnd(m.Index)))
                {
                    var bodyEnd = Math.Min(LineEnd(m.Index), Math.Max(cut, m.Index + m.Length));
                    if (!budget.Spend(bodyEnd - m.Index))
                    {
                        calls.Add(new GitCall(null, [], TooManyGitWords));
                        return calls;
                    }

                    var line = HttpCallAnalysis.SplitCallWords(t[(m.Index + m.Length)..bodyEnd], bash).Select(Ps.Unquote).Where(w => w != "").ToList();
                    calls.Add(Read(line) with { Foreign = true });
                }

                continue;
            }

            // Judged at the letter g: in 'git push' the quote opens a string holding the call, in
            // "g"it the quote is spliced into the program name.
            var letter = m.Index;
            while (letter < t.Length - 1 && t[letter] is '"' or '\'' or '\\' or '`')
            {
                letter++;
            }

            var quoteStart = map.Open[letter];
            // A backtick inside single quotes is a letter of the name (& 'g`it' runs no git).
            if (!bash && Enumerable.Range(m.Index, m.Length).Any(i => t[i] == '`' && map.Open[i] >= 0 && t[map.Open[i]] == '\''))
            {
                continue;
            }

            // Inside double quotes, a substitution still runs, whatever the command that gets its
            // output: `git ...` or $(git ...) in bash, $(git ...) in PowerShell.
            var substituted = quoteStart >= 0 && t[quoteStart] == '"' && OpensSubstitution(t, m.Index, bash);
            var quotedProgram = Ps.Match(t[m.Index..(m.Index + m.Length)], "[\"']\\)?$");
            // Every git word in one quoted string shares its judgement: it is made once.
            if (quoteStart >= 0 && !substituted && !quotedProgram)
            {
                if (!dataAt.TryGetValue(quoteStart, out var data))
                {
                    if (!budget.Spend(Math.Min(4096, t.Length - quoteStart) + quoteStart - map.Stmt[quoteStart]))
                    {
                        calls.Add(new GitCall(null, [], TooManyGitWords));
                        return calls;
                    }

                    dataAt[quoteStart] = data = IsData(t, quoteStart, bash, map);
                }

                if (data)
                {
                    continue;
                }
            }

            // Text no shell runs: a quoted string no shell reads (in PowerShell, any string outside a
            // subexpression). A quoted heredoc fed to a program that is not a shell was read above.
            var foreign = false;
            if (!quotedProgram && !substituted && quoteStart >= 0 && (t[quoteStart] == '\'' || !bash))
            {
                if (!shellAt.TryGetValue(quoteStart, out var shellReads))
                {
                    if (!budget.Spend(64 + quoteStart - map.Stmt[quoteStart]))
                    {
                        calls.Add(new GitCall(null, [], TooManyGitWords));
                        return calls;
                    }

                    shellAt[quoteStart] = shellReads = ShellConsumer(t, quoteStart, bash, map);
                }

                foreign = !shellReads;
            }

            // A markdown code span (`git status`) there is prose.
            if (foreign && IsCodeSpan(t, m.Index, LineEnd(m.Index)))
            {
                continue;
            }

            var start = m.Index + m.Length;
            var end = cut >= t.Length ? HttpCallAnalysis.StatementEnd(t, start, bash)
                : cut <= start ? start : start + HttpCallAnalysis.StatementEnd(t[start..cut], 0, bash);
            if (!budget.Spend(end - start))
            {
                calls.Add(new GitCall(null, [], TooManyGitWords));
                return calls;
            }

            var split = KeepOptionValues(HttpCallAnalysis.SplitCallWords(t[start..end], bash).Select(w => (Raw: w, Word: Joined(w, bash))).ToList());
            var call = Read(split.ConvertAll(p => p.Word), split.ConvertAll(p => p.Raw), bash) with { Foreign = foreign };

            // git fed its verb by xargs: the verb comes from text the rule cannot read. A statement is
            // read once, however many git words it holds: each read starts where the last one stopped.
            if (call.Verb is null && call.Unreadable is null)
            {
                var stmt = map.Stmt[m.Index];
                var (from, found) = xargsAt.TryGetValue(stmt, out var seen) ? seen : (stmt, false);
                if (!found && from < m.Index)
                {
                    if (!budget.Spend(m.Index - from))
                    {
                        calls.Add(new GitCall(null, [], TooManyGitWords));
                        return calls;
                    }

                    found = HttpCallAnalysis.SplitCallWords(t[from..m.Index], bash).Any(w => Ps.Eq(Ps.Unquote(w), "xargs"));
                    xargsAt[stmt] = (m.Index, found);
                }

                if (found)
                {
                    call = call with { Unreadable = "git whose verb xargs reads from its input: it cannot be read before it runs." };
                }
            }

            calls.Add(call);
        }

        return calls;
    }

    // For each position of a text of length n: true inside a quoted heredoc no shell reads.
    private static bool[] ForeignBodyMap(int n, List<Body> bodies)
    {
        var depth = new int[n + 1];
        foreach (var b in bodies.Where(b => !b.ShellReads))
        {
            depth[b.Start]++;
            depth[b.End]--;
        }

        var inside = new bool[n + 1];
        var d = 0;
        for (var i = 0; i <= n; i++)
        {
            d += depth[i];
            inside[i] = d > 0;
        }

        return inside;
    }

    // For each position, where its line ends (the next newline, or the text's end).
    private static int[] LineEnds(string s)
    {
        var ends = new int[s.Length + 1];
        var end = s.Length;
        for (var i = s.Length; i >= 0; i--)
        {
            if (i < s.Length && s[i] == '\n')
            {
                end = i;
            }

            ends[i] = end;
        }

        return ends;
    }

    // Quote and statement boundaries of a text, computed once: for each position, the quote that
    // opens the string holding it (-1 outside any) and where its statement starts.
    private sealed class TextMap
    {
        public TextMap((int[] Open, int[] Stmt) nested)
        {
            Open = nested.Open;
            Stmt = nested.Stmt;
        }

        public TextMap(string s, bool bash)
        {
            Open = new int[s.Length + 1];
            Stmt = new int[s.Length + 1];
            var open = -1;
            var from = 0;
            var q = '\0';
            for (var j = 0; j < s.Length; j++)
            {
                Open[j] = open;
                Stmt[j] = from;
                var c = s[j];
                var escape = q == '\0' ? bash && c == '\\' : q == '"' && ((bash && c == '\\') || (!bash && c == '`'));
                if (escape && j + 1 < s.Length)
                {
                    Open[j + 1] = open;
                    Stmt[j + 1] = from;
                    j++;
                }
                else if (q == '\0' && c is '\'' or '"')
                {
                    q = c;
                    open = j;
                }
                else if (q == '\0' && "\n;&|({`".IndexOf(c) >= 0)
                {
                    from = j + 1;
                }
                else if (q != '\0' && c == q)
                {
                    q = '\0';
                    open = -1;
                }
            }

            Open[s.Length] = open;
            Stmt[s.Length] = from;
        }

        public int[] Open { get; }

        public int[] Stmt { get; }
    }

    // True when the text right before i opens a substitution: a backtick or $( in bash, $( in PowerShell.
    private static bool OpensSubstitution(string s, int i, bool bash)
    {
        var k = i - 1;
        while (k >= 0 && s[k] is ' ' or '\t')
        {
            k--;
        }

        if (!bash && k >= 0 && s[k] == '&')
        {
            k--;
            while (k >= 0 && s[k] is ' ' or '\t')
            {
                k--;
            }
        }

        return k >= 0 && ((bash && s[k] == '`') || (s[k] == '(' && k >= 1 && s[k - 1] == '$'));
    }

    // A word as the shell passes it on: quotes joined (pu''sh, "pu"sh) and escapes taken out (p\ush
    // in bash, pu`sh in PowerShell). A $ or a bash backtick stays, so a substitution is still seen.
    private static string Joined(string w, bool bash)
    {
        if (bash)
        {
            w = Regex.Replace(w, @"\\(.)", "$1");
            return w.Replace("'", "", StringComparison.Ordinal).Replace("\"", "", StringComparison.Ordinal);
        }

        w = Regex.Replace(w, "`(.)", "$1");
        return w.Replace("'", "", StringComparison.Ordinal).Replace("\"", "", StringComparison.Ordinal);
    }

    // Programs that run the text given to them as shell code.
    private static readonly string[] Shells =
        ["sh", "bash", "zsh", "dash", "ksh", "eval", "trap", "source", ".", "exec", "pwsh", "powershell", "cmd", "iex", "invoke-expression", "ssh", "wsl",
         "start-process", "saps", "start", "invoke-command", "icm", "&", "xargs", "find", "watch", "git"];

    // `git ...` opened by a backtick and closed by one on the same line.
    private static bool IsCodeSpan(string s, int i, int eol) =>
        i > 0 && s[i - 1] == '`' && s.IndexOf('`', i, eol - i) > i;

    // True when a shell runs the string opening at q: some word of its statement names a shell.
    private static bool ShellConsumer(string s, int q, bool bash, TextMap map) =>
        Ps.Match(s[Math.Max(0, q - 64)..q], @"(?i)scriptblock\]::create\s*\(\s*$") || StatementWords(s, q, bash, map).Any(w => Ps.In(Ps.Replace(Ps.LastPiece(w, @"[\\/]"), @"(?i)\.exe$", ""), Shells));

    private sealed record Body(int Start, int End, bool ShellReads);

    // Heredocs with a quoted delimiter (<<'EOF', <<"EOF", <<\EOF): the shell keeps their body
    // literal, so only the program fed with it can run any of it.
    // Only those holding one of the git words at <paramref name="gitWords"/> (in order). Null when
    // reading them would take more than the budget.
    private static List<Body>? LiteralHeredocBodies(string s, TextMap map, Budget budget, List<int> gitWords)
    {
        var bodies = new List<Body>();
        foreach (Match h in Ps.RxMatches(s, @"<<-?[ \t]*(?:(['""])(?<d>\w+)\1|\\(?<d>\w+))[^\n]*\n"))
        {
            var start = h.Index + h.Length;
            var end = ClosingLine(s, start, h.Groups["d"].Value);
            // Each search scans the body; the statement's words up to the heredoc are read when it holds git.
            if (!budget.Spend(end - start))
            {
                return null;
            }

            var first = gitWords.BinarySearch(start);
            if ((first < 0 ? ~first : first) is var k && (k >= gitWords.Count || gitWords[k] >= end))
            {
                continue;
            }

            if (!budget.Spend(h.Index - map.Stmt[h.Index]))
            {
                return null;
            }

            // A shell reads it when its statement names one, when the line pipes it to one, or
            // when it is written to a shell script.
            var line = s[(s.LastIndexOf('\n', h.Index) + 1)..(h.Index + h.Length)];
            var shellReads = ShellConsumer(s, h.Index, true, map) ||
                Ps.Match(line, @"\|\s*(sh|bash|zsh|dash|ksh|source|eval|pwsh|powershell)\b|>\s*[""']?\S+\.(sh|bash|zsh)\b");
            bodies.Add(new Body(start, end, shellReads));
        }

        return bodies;
    }

    // Where the line that closes a heredoc starts (its delimiter alone, blanks around it), from start; the text's end when none does.
    private static int ClosingLine(string s, int start, string delimiter)
    {
        for (var i = start; i < s.Length;)
        {
            var eol = s.IndexOf('\n', i);
            var a = i;
            var b = eol < 0 ? s.Length : eol;
            while (a < b && s[a] is ' ' or '\t')
            {
                a++;
            }

            if (b > a && s[b - 1] == '\r')
            {
                b--;
            }

            while (b > a && s[b - 1] is ' ' or '\t')
            {
                b--;
            }

            if (s.AsSpan(a, b - a).SequenceEqual(delimiter))
            {
                return i;
            }

            if (eol < 0)
            {
                break;
            }

            i = eol + 1;
        }

        return s.Length;
    }

    // Drops the words the shell passes empty, but not the value of a global option before the verb:
    // git -C "" push stays in the cwd and pushes, so the empty word is -C's, never the verb's place.
    private static List<(string Raw, string Word)> KeepOptionValues(List<(string Raw, string Word)> words)
    {
        var kept = new List<(string Raw, string Word)>(words.Count);
        var options = true;
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i].Word;
            if (options && Ps.In(w, ValueOptions) && i + 1 < words.Count)
            {
                kept.Add(words[i]);
                kept.Add(words[++i]);
                continue;
            }

            if (w != "")
            {
                options &= w.StartsWith('-');
                kept.Add(words[i]);
            }
        }

        return kept;
    }

    // raw: the same words as written (quotes and escapes kept), to read a -C directory as the shell
    // passes it; null when only the joined words are known.
    private static GitCall Read(List<string> words, List<string>? raw = null, bool bash = true)
    {
        var k = 0;
        var settings = new List<string>();
        string? directory = null;
        var directoryUnreadable = false;
        while (k < words.Count && words[k].StartsWith('-'))
        {
            var w = words[k];
            var name = w.Split('=', 2)[0];
            var value = w.Contains('=') && name.StartsWith("--", StringComparison.Ordinal) ? w[(name.Length + 1)..]
                : name is "-c" or "-C" && w.Length > 2 ? w[2..]
                : Ps.In(name, ValueOptions) && k + 1 < words.Count ? words[k + 1] : "";
            var config = name.StartsWith("-c", StringComparison.Ordinal) && !name.StartsWith("-C", StringComparison.Ordinal) || name == "--config-env";
            if (config && Ps.Match(value, @"^\s*alias\."))
            {
                return new GitCall(null, [], "a git alias defined on the command line: what it runs cannot be read before it runs.");
            }

            if (config && value != "")
            {
                var eq = value.IndexOf('=');
                settings.Add(name != "--config-env" ? value : eq < 0 ? value + "=$" : value[..(eq + 1)] + "$" + value[(eq + 1)..]);
            }

            // -C <path> or -C<path>: the directory, read from the word as written.
            if (w.StartsWith("-C", StringComparison.Ordinal))
            {
                var glued = w.Length > 2;
                var spelled = raw is null ? (glued ? w : k + 1 < words.Count ? words[k + 1] : "") : glued ? raw[k] : k + 1 < raw.Count ? raw[k + 1] : "";
                if (raw is null ? spelled.IndexOfAny(['$', '`', '(']) >= 0 : BuiltAtRunTime(spelled, bash))
                {
                    directoryUnreadable = true;
                }
                else
                {
                    var path = raw is null ? spelled : ShellWord(spelled, bash);
                    path = !glued ? path : path.StartsWith("-C", StringComparison.Ordinal) ? path[2..] : w[2..];
                    if (path != "")
                    {
                        directory = directory is null || IsRooted(path) ? path : directory.TrimEnd('/', '\\') + "/" + path;
                    }
                }
            }

            k += w.Contains('=') || (name is "-c" or "-C" && w.Length > 2) || !Ps.In(name, ValueOptions) ? 1 : 2;
        }

        if (k >= words.Count)
        {
            return new GitCall(null, [], null) { Settings = settings, Directory = directory, DirectoryUnreadable = directoryUnreadable };
        }

        // A closing code-span backtick or punctuation after the verb is not part of it.
        // A word of punctuation alone (git '.', a comma) names no command, built-in or alias: git
        // refuses it (gate of 2026-12-18).
        var verb = Ps.Replace(words[k], @"[`)\].,;:]+$", "");
        if (verb == "" && Ps.CMatch(words[k], @"^[.,;:]+$"))
        {
            verb = words[k];
        }

        return verb == "" || Dynamic(verb)
            ? new GitCall(null, [], "git with a verb in a variable: it cannot be read before it runs.") { Settings = settings, Directory = directory, DirectoryUnreadable = directoryUnreadable }
            : new GitCall(verb.ToLowerInvariant(), words.Skip(k + 1).ToList(), null) { Settings = settings, Directory = directory, DirectoryUnreadable = directoryUnreadable };
    }

    // True when the shell builds the word when it runs: outside single quotes, bash expands $ and a
    // backtick, PowerShell expands $ and runs a bare ( as a subexpression. An escaped character, and
    // anything in single quotes, is literal; a parenthesis in quotes is text ("Program Files (x86)").
    private static bool BuiltAtRunTime(string word, bool bash)
    {
        var quote = '\0';
        var escape = bash ? '\\' : '`';
        for (var i = 0; i < word.Length; i++)
        {
            var c = word[i];
            if (quote == '\'')
            {
                quote = c == '\'' ? '\0' : quote;
            }
            else if (c == escape)
            {
                i++;
            }
            else if (c == '$' || (bash && c == '`') || (!bash && c == '(' && quote == '\0'))
            {
                return true;
            }
            else if (c is '"' or '\'' && (quote == '\0' || c == quote))
            {
                quote = quote == '\0' ? c : '\0';
            }
        }

        return false;
    }

    private static bool IsRooted(string p) => p.StartsWith('/') || p.StartsWith('\\') || (p.Length >= 2 && char.IsLetter(p[0]) && p[1] == ':');

    // A word as the shell passes it to the program: quotes removed, escapes applied. Bash keeps a
    // backslash inside double quotes unless it escapes $, `, " or \, and every character inside
    // single quotes; PowerShell escapes with a backtick and doubles a quote inside single quotes.
    private static string ShellWord(string word, bool bash)
    {
        var sb = new System.Text.StringBuilder(word.Length);
        var quote = '\0';
        var escape = bash ? '\\' : '`';
        for (var i = 0; i < word.Length; i++)
        {
            var c = word[i];
            if (quote == '\'')
            {
                if (c != '\'')
                {
                    sb.Append(c);
                }
                else if (!bash && i + 1 < word.Length && word[i + 1] == '\'')
                {
                    sb.Append(c);
                    i++;
                }
                else
                {
                    quote = '\0';
                }
            }
            else if (c == escape && i + 1 < word.Length && (quote == '\0' || !bash || word[i + 1] is '$' or '`' or '"' or '\\'))
            {
                sb.Append(word[++i]);
            }
            else if (c is '"' or '\'' && (quote == '\0' || c == quote))
            {
                quote = quote == '\0' ? c : '\0';
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    private static bool Dynamic(string w) => w.StartsWith('$') || w.Contains("$(", StringComparison.Ordinal) || w.Contains('`');

    // The words of the statement that holds position q, up to q.
    private static List<string> StatementWords(string s, int q, bool bash, TextMap map) =>
        HttpCallAnalysis.SplitCallWords(s[map.Stmt[q]..q], bash).Select(Ps.Unquote).ToList();

    // True when the string opening at q is an argument of a command that only prints or searches it.
    private static bool IsData(string s, int q, bool bash, TextMap map)
    {
        // A string piped on into a shell is run, whatever printed it.
        var rest = s[q..Math.Min(s.Length, q + 4096)];
        var stop = rest.IndexOfAny(['\n', ';']);
        if (Ps.Match(stop < 0 ? rest : rest[..stop], @"(?i)\|\s*(sh|bash|zsh|dash|ksh|pwsh|powershell|iex|invoke-expression)\b"))
        {
            return false;
        }

        var words = StatementWords(s, q, bash, map);
        var k = 0;
        while (k < words.Count && Ps.Match(words[k], @"^[A-Za-z_]\w*="))
        {
            k++;
        }

        if (k >= words.Count)
        {
            return false;
        }

        var cmd = Ps.Replace(Ps.LastPiece(words[k], @"[\\/]"), @"(?i)\.exe$", "");
        if (Ps.Eq(cmd, "git"))
        {
            return !words.Skip(k + 1).Any(w => Ps.In(w, RunningGitVerbs) || Ps.Match(w, @"^(-x|--exec)$|^-c$"));
        }

        return Ps.In(cmd, DataCommands);
    }
}
