using System.Text.RegularExpressions;

namespace Terroir.Core.Shell;

/// <summary>
/// The files a shell command writes, as written in it, for the rules that guard file content
/// (write-once, em dash) and the guard's own files (self-protection), which otherwise see only the
/// edit tools. Heredoc bodies are text, not commands, and are left out. A target held in a
/// variable is kept as written: the rules match it as text.
/// </summary>
public static class ShellWrites
{
    // A word as the shell joins it: quoted and plain pieces side by side (.cl''aude is one word), with
    // the shell's escapes as one unit, so an escaped quote never opens a string that would swallow a
    // later separator or redirect. Bash escapes with a backslash (outside quotes and inside double
    // quotes); PowerShell with a backtick, and doubles a quote inside single quotes.
    internal const string WordBash = @"(?:""(?:[^""\\]|\\[\s\S])*""|'[^']*'|\\[\s\S]|[^\s;&|<>()""'\\])+";
    internal const string WordPowerShell = @"(?:""(?:[^""`]|`[\s\S])*""|'(?:[^']|'')*'|`[\s\S]|[^\s;&|<>()""'`])+";

    // The guard does not know which shell runs a command (bash -c inside PowerShell, Git Bash on
    // Windows): it reads it both ways and keeps every target either reading finds (fail closed).
    // Without a backslash, a backtick, a here-string or a block comment the two readings find the same words: one is enough.
    internal static bool ReadsAlike(string command) =>
        command.IndexOfAny(['\\', '`']) < 0 && !HasHereString(command) && !command.Contains("<#", StringComparison.Ordinal);

    private static bool HasHereString(string text) =>
        text.Contains("@\"", StringComparison.Ordinal) || text.Contains("@'", StringComparison.Ordinal);

    /// <summary>
    /// The texts one shell's reading reads (R16d: a mask only adds a reading, never replaces one): the
    /// text as given, and, when their marker is there, the text without its comments (and, for
    /// PowerShell, without its here-string bodies). Targets are the union of what each text gives, so
    /// a mask that misreads (an <c>@"</c> inside a string, a quote inside a comment) can reveal a
    /// statement but never hide one. Each text is one pass.
    /// </summary>
    internal static List<string> TextsOf(string text, bool powershell)
    {
        var texts = new List<string> { text };
        if (powershell)
        {
            if (HasHereString(text))
            {
                texts.Add(WithoutHereStrings(text));
            }

            if (text.Contains('#') || HasHereString(text))
            {
                texts.Add(PowerShellCode(text));
            }
        }
        else if (text.Contains('#'))
        {
            texts.Add(BashCode(text));
        }

        return texts.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Every reading of a command: a word pattern, its escape, and the text it reads. Bash's texts always;
    /// PowerShell's when the two shells could read it differently. With <paramref name="heredocs"/>,
    /// heredoc bodies are text and left out, unless an opener may not be one (quoted, after a comment,
    /// <c>&lt;&lt;&lt;</c>, escaped): then the command as written is read too.
    /// </summary>
    internal static List<(string Text, string Word, char Escape)> ReadingsOf(string command, bool heredocs)
    {
        var bases = new List<string>();
        if (heredocs)
        {
            var masked = WithoutHeredocBodies(command);
            bases.Add(masked);
            if (masked != command && MayNotBeHeredoc(command))
            {
                bases.Add(command);
            }
        }
        else
        {
            bases.Add(command);
        }

        var alike = ReadsAlike(command);
        var readings = new List<(string Text, string Word, char Escape)>();
        foreach (var b in bases)
        {
            readings.AddRange(TextsOf(b, powershell: false).Select(t => (t, WordBash, '\\')));
            if (!alike)
            {
                readings.AddRange(TextsOf(b, powershell: true).Select(t => (t, WordPowerShell, '`')));
            }
        }

        return readings.Distinct().ToList();
    }

    // Whether a heredoc opener the body mask took might not open one (R16e: an allow-list). An
    // opener is trusted, its body read as text only, when everything before it on its line is plain
    // in the bash reading (words, assignments, redirects, separators, closed quotes), optionally
    // inside one still-open $( or "$( whose content before it is plain the same way (the
    // git commit -m "$(cat <<'EOF' idiom); when no quote of either shell holds it but that "$(;
    // when its line holds no --%, ((, $[, ${, backtick or <<<; and when the text since the last
    // heredoc holds no <#, --%, ((, $[ or ${ (a block comment, an argument run as text, arithmetic
    // or an expansion opened on an earlier line), nor a PowerShell here-string (@" or @'); when the
    // line before does not end in an unescaped \ (bash joins the two, and <\ then << reads <<<); and
    // when the delimiter, with its closing quote, ends where bash's word ends (a blank, ;, &, |, <, >
    // or ), not E\OF, 'E'"OF", "E"OF or E.F). Anything else: the command is read as written too.
    internal static bool MayNotBeHeredoc(string command)
    {
        int[]? bash = null;
        int[]? ansi = null;
        int[]? powershell = null;
        var since = 0;
        foreach (Match m in Regex.Matches(command, HeredocBody))
        {
            var at = m.Index;
            var start = command.LastIndexOf('\n', Math.Max(0, at - 1)) + 1;
            if (at == 0)
            {
                start = 0;
            }

            var end = command.IndexOf('\n', at);
            var line = command.AsSpan(start, (end < 0 ? command.Length : end) - start);
            var before = command.AsSpan(since, start - since);
            if (HoldsAny(line, "--%", "((", "$[", "${", "`", "<<<", "<#") ||
                HoldsAny(before, "<#", "--%", "((", "$[", "${", "@\"", "@'") ||
                JoinedToLineBefore(command, start) || !DelimiterEnds(command, m) ||
                !PlainPrefix(command, start, at, out var open))
            {
                return true;
            }

            bash ??= QuoteOpen(command, '\\', ansiC: false);
            ansi ??= QuoteOpen(command, '\\', ansiC: true);
            powershell ??= QuoteOpen(command, '`', ansiC: false);
            if (bash[at] >= 0 && bash[at] != open || ansi[at] >= 0 && ansi[at] != open || powershell[at] >= 0 && powershell[at] != open)
            {
                return true;
            }

            since = m.Index + m.Length;
        }

        return false;
    }

    // Whether the line that starts at start continues the one before it: that line
    // ends in a backslash that no other backslash escapes.
    private static bool JoinedToLineBefore(string s, int start)
    {
        var slashes = 0;
        for (var i = start - 2; i >= 0 && s[i] == '\\'; i--)
        {
            slashes++;
        }

        return start >= 2 && slashes % 2 == 1;
    }

    // Whether the heredoc delimiter the mask took, with its closing quote, is the whole word bash reads:
    // the next character ends a word (an allow-list: anything else, a letter, a quote, \, $ or a dot,
    // makes bash's delimiter longer than the mask's).
    private static bool DelimiterEnds(string s, Match m)
    {
        var after = m.Groups[3].Index + m.Groups[3].Length + m.Groups[2].Length;
        return after >= s.Length || s[after] is ' ' or '\t' or '\r' or '\n' or ';' or '&' or '|' or '<' or '>' or ')';
    }

    private static bool HoldsAny(ReadOnlySpan<char> text, params string[] marks)
    {
        foreach (var mark in marks)
        {
            if (text.Contains(mark, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // Whether text[start..at] is plain in the bash reading: words, assignments ($name included),
    // redirects (not <( or <<<), separators, closed quotes without escapes or substitutions, and at
    // most one $( or "$( left open. <paramref name="open"/> is the quote of that "$( (or -1).
    private static bool PlainPrefix(string s, int start, int at, out int open)
    {
        open = -1;
        var opened = false;
        var i = start;
        while (i < at)
        {
            var c = s[i];
            var next = i + 1 < s.Length ? s[i + 1] : '\0';
            if (c == '\'')
            {
                var close = s.IndexOf('\'', i + 1, at - i - 1);
                if (close < 0)
                {
                    return false;
                }

                i = close + 1;
            }
            else if (c == '"' && !opened && next == '$' && i + 2 < at && s[i + 2] == '(' && !(i + 3 < s.Length && s[i + 3] == '('))
            {
                opened = true;
                open = i;
                i += 3;
            }
            else if (c == '"')
            {
                var j = i + 1;
                while (j < at && s[j] != '"')
                {
                    if (s[j] is '\\' or '`' || s[j] == '$' && !(j + 1 < at && IsNameChar(s[j + 1])))
                    {
                        return false;
                    }

                    j++;
                }

                if (j >= at)
                {
                    return false;
                }

                i = j + 1;
            }
            else if (c == '$' && next == '(' && !opened && !(i + 2 < s.Length && s[i + 2] == '('))
            {
                opened = true;
                i += 2;
            }
            else if (c == '$' && IsNameChar(next))
            {
                i++;
            }
            else if (c == '<')
            {
                // A redirect from a file; << here would be a third < before the opener, <( a process.
                if (next is '<' or '(')
                {
                    return false;
                }

                i++;
            }
            else if (IsNameChar(c) || c is ' ' or '\t' or '\r' or '.' or '/' or ':' or '=' or '@' or '%' or '+' or ',' or '~' or '-' or '*' or '?' or '>' or '&' or '|' or ';')
            {
                i++;
            }
            else
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsNameChar(char c) => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_';

    // The command as bash runs it with its comments left out: a # that starts a word outside quotes, to
    // the end of its line.
    internal static string BashCode(string text)
    {
        var result = new System.Text.StringBuilder(text.Length);
        var q = '\0';
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (q == '\'')
            {
                q = c == '\'' ? '\0' : q;
            }
            else if (c == '\\' && i + 1 < text.Length)
            {
                result.Append(c);
                c = text[++i];
            }
            else if (q == '"')
            {
                q = c == '"' ? '\0' : q;
            }
            else if (c is '\'' or '"')
            {
                q = c;
            }
            else if (c == '#' && WordStart(text, i))
            {
                var eol = text.IndexOf('\n', i);
                if (eol < 0)
                {
                    break;
                }

                i = eol - 1;
                continue;
            }

            result.Append(c);
        }

        return result.ToString();
    }

    // The command as PowerShell runs it with its comments (# to the end of the line, <# ... #>) left
    // out and each here-string body replaced by an empty string, read in one pass with its quotes.
    internal static string PowerShellCode(string text)
    {
        var result = new System.Text.StringBuilder(text.Length);
        var closed = new HashSet<char>();
        var q = '\0';
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (q == '\'')
            {
                if (c == '\'' && next == '\'')
                {
                    result.Append(c);
                    c = text[++i];
                }
                else if (c == '\'')
                {
                    q = '\0';
                }
            }
            else if (c == '`' && i + 1 < text.Length)
            {
                result.Append(c);
                c = text[++i];
            }
            else if (q == '"')
            {
                if (c == '"' && next == '"')
                {
                    result.Append(c);
                    c = text[++i];
                }
                else if (c == '"')
                {
                    q = '\0';
                }
            }
            else if (c == '@' && next is '"' or '\'' && !closed.Contains(next) && HereStringEnd(text, i, closed) is var end and >= 0)
            {
                result.Append(next).Append(next);
                i = end - 1;
                continue;
            }
            else if (c == '<' && next == '#')
            {
                var close = text.IndexOf("#>", i + 2, StringComparison.Ordinal);
                if (close < 0)
                {
                    break;
                }

                result.Append(' ');
                i = close + 1;
                continue;
            }
            else if (c == '#' && WordStart(text, i))
            {
                var eol = text.IndexOf('\n', i);
                if (eol < 0)
                {
                    break;
                }

                i = eol - 1;
                continue;
            }
            else if (c is '\'' or '"')
            {
                q = c;
            }

            result.Append(c);
        }

        return result.ToString();
    }

    // Where the here-string opened at <paramref name="at"/> ends (after its closing "@ or '@), or -1
    // when the opener does not end its line or has no closer (then none of its kind has one later).
    private static int HereStringEnd(string text, int at, HashSet<char> closed)
    {
        var q = text[at + 1];
        var eol = at + 2;
        while (eol < text.Length && text[eol] is ' ' or '\t' or '\r')
        {
            eol++;
        }

        if (eol >= text.Length || text[eol] != '\n')
        {
            return -1;
        }

        var end = text.IndexOf("\n" + q + "@", eol, StringComparison.Ordinal);
        if (end < 0)
        {
            closed.Add(q);
            return -1;
        }

        return end + 3;
    }

    // A # starts a comment at the start of a word: the text's start, after a space or a separator.
    private static bool WordStart(string text, int i) => i == 0 || text[i - 1] is ' ' or '\t' or '\r' or '\n' or ';' or '&' or '|' or '(' or ')' or '{' or '}';

    /// <summary>
    /// The command with each PowerShell here-string (<c>@"</c> or <c>@'</c> ending a line, up to a line
    /// starting <c>"@</c> or <c>'@</c>) replaced by an empty quoted string: its body is text, whatever
    /// quotes it holds. One pass: an opener without a closer ends the search for its kind.
    /// </summary>
    internal static string WithoutHereStrings(string command)
    {
        if (!command.Contains("@\"", StringComparison.Ordinal) && !command.Contains("@'", StringComparison.Ordinal))
        {
            return command;
        }

        var result = new System.Text.StringBuilder(command.Length);
        var closed = new HashSet<char>();
        var i = 0;
        while (i < command.Length)
        {
            var c = command[i];
            if (c == '@' && i + 1 < command.Length && command[i + 1] is '"' or '\'' && !closed.Contains(command[i + 1]))
            {
                var q = command[i + 1];
                var eol = i + 2;
                while (eol < command.Length && command[eol] is ' ' or '\t' or '\r')
                {
                    eol++;
                }

                if (eol < command.Length && command[eol] == '\n')
                {
                    var end = command.IndexOf("\n" + q + "@", eol, StringComparison.Ordinal);
                    if (end < 0)
                    {
                        // No closer for this kind: none later either.
                        closed.Add(q);
                    }
                    else
                    {
                        result.Append(q).Append(q);
                        i = end + 3;
                        continue;
                    }
                }
            }

            result.Append(c);
            i++;
        }

        return result.ToString();
    }

    // A heredoc's body, after its opening line, up to its first delimiter line, which may be the line
    // right after the opener (an empty body: bash ends it there, so the lines after it run). Also
    // read by TextHeredocs.
    internal const string HeredocBody = @"(<<-?[ \t]*(['""]?)(\w+)\2[^\n]*\n)(?:[\s\S]*?\n)??[ \t]*\3[ \t]*(?=\r?\n|$)";

    /// <summary>Every file the command writes: overwritten (<c>&gt;</c>, <c>tee</c>, <c>Set-Content</c>, <c>cp</c>...) or modified (<c>&gt;&gt;</c>, <c>tee -a</c>, <c>Add-Content</c>, <c>sed -i</c>).</summary>
    public static List<string> Targets(string command) => ReadingsOf(command, heredocs: true).SelectMany(r => Scan(r.Text, overwritesOnly: false, r.Word, r.Escape)).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The files the command replaces whole: what write-once refuses, as it refuses Write and lets Edit through.</summary>
    public static List<string> Overwrites(string command) => ReadingsOf(command, heredocs: true).SelectMany(r => Scan(r.Text, overwritesOnly: true, r.Word, r.Escape)).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The files and folders the command removes, moves away or changes the rights of (also at the start of quoted text a shell runs: cmd /c "del x").</summary>
    public static List<string> Removals(string command) =>
        ReadingsOf(command, heredocs: true).SelectMany(r => Removals(r.Text, r.Word, r.Escape)).Distinct(StringComparer.Ordinal).ToList();

    private const string RemovalVerbs = "rm|rmdir|unlink|del|erase|rd|Remove-Item|ri|mv|move|Move-Item|mi|ren|Rename-Item|chmod|attrib|icacls|truncate";
    private static readonly System.Buffers.SearchValues<string> RemovalStarts = Ps.Words(RemovalVerbs.Split('|'));

    private static List<string> Removals(string text, string word, char escape)
    {
        var found = new List<string>();
        if (!MayHold(text, "rm", "unlink", "del", "erase", "rd", "remove", "ri", "mv", "move", "mi", "ren", "chmod", "attrib", "icacls", "truncate"))
        {
            return found;
        }

        // The verb first, then a lookbehind for what stands before it: the scan looks for the verb words
        // only (task 3b: this pattern ran past its time limit on 1 MB of allowed PowerShell). Only
        // blanks lie between the separator and the verb, so the quote state is read at the same place.
        foreach (Match m in Outside(text, @"(?im)(?:" + RemovalVerbs + @")(?<=(?:^|[;&|(]\s*|\s|(?<=[""']))(?:" + RemovalVerbs + @"))((?:[ \t]+" + word + ")+)", escape: escape, starts: RemovalStarts))
        {
            foreach (Match w in Regex.Matches(m.Groups[1].Value, word))
            {
                var t = w.Value.Trim('"', '\'');
                if (t != "" && !t.StartsWith('-') && !t.StartsWith('/') || t.Length > 2 && t.StartsWith('/') && !Regex.IsMatch(t, @"^/[A-Za-z?]$"))
                {
                    found.Add(t);
                }
            }
        }

        return found.Distinct(StringComparer.Ordinal).ToList();
    }

    private static string WithoutHeredocBodies(string command) => Regex.Replace(command, HeredocBody, "$1");

    /// <summary>
    /// True when every match of <paramref name="pattern"/> sits in quoted text no shell runs (a commit message, an echo),
    /// in every quote reading of <paramref name="shell"/> ("bash", "powershell", or null when unknown). A match one
    /// reading puts outside quotes, or in a quote the text never closes, is a command (fail closed).
    /// </summary>
    public static bool AllInsideQuotes(string text, string pattern, string? shell = null) =>
        Regex.IsMatch(text, pattern) && !Outside(text, pattern, readings: ReadingsOfShell(shell)).Any();

    /// <summary>
    /// True when a match of <paramref name="pattern"/> sits outside quoted text in every quote reading of
    /// <paramref name="shell"/>, and no reading ends inside a quote it never closes: for a word that lifts a
    /// check (a local socket), where doubt must keep the check.
    /// </summary>
    public static bool SurelyOutsideQuotes(string text, string pattern, string? shell = null) =>
        Regex.IsMatch(text, pattern) && Outside(text, pattern, readings: ReadingsOfShell(shell), every: true).Any();

    // The ways a quote map can read a text. Bash plain is the map as it was before ANSI-C strings were
    // read; bash ANSI-C reads $'...' with backslash escapes; PowerShell escapes with a backtick. A
    // reading's matches count as commands when any of its maps says so.
    [Flags]
    internal enum QuoteReadings
    {
        None = 0,
        BashPlain = 1,
        BashAnsiC = 2,
        PowerShell = 4,
    }

    // PowerShell has no ANSI-C strings: its text is read as before (a backslash escape) and with its own
    // backtick. An unknown shell is read both bash ways.
    private static QuoteReadings ReadingsOfShell(string? shell) => shell switch
    {
        "powershell" => QuoteReadings.BashPlain | QuoteReadings.PowerShell,
        _ => QuoteReadings.BashPlain | QuoteReadings.BashAnsiC,
    };

    private static QuoteReadings ReadingsOfEscape(char escape) =>
        escape == '\\' ? QuoteReadings.BashPlain | QuoteReadings.BashAnsiC : QuoteReadings.PowerShell;

    // A shell, eval or trap named before a quote opens: the quoted text is what it runs. The name bare, or
    // quoted at the end of its path ("C:\Program Files\Git\bin\bash.exe" -c "...").
    private const string ShellNames = "(?:powershell|pwsh|bash|sh|zsh|dash|ksh|cmd|iex|Invoke-Expression|eval|trap)";
    private const string ShellRunsQuoted = @"(?i)(?:\b" + ShellNames + @"(\.exe)?\b|[\\/""']" + ShellNames + @"(\.exe)?[""'])[^""'\r\n;&|]*$";

    // The matches that are commands: outside quoted text, or inside text a shell runs
    // (powershell -Command '...', bash -c "...", iex '...', a shell by its quoted path: "...\bash.exe" -c
    // "..."). A command named in a commit message or an echo is text.
    // Judged where the match starts, or where its group <paramref name="at"/> does.
    // The quote map reads escapes the way the reading's shell does (a backslash for bash, a backtick for PowerShell).
    // With `starts`, the pattern is verb-first and found in place (Ps.MatchesFrom).
    // With `readings`, the maps read are those (else the escape's: both bash ways, or PowerShell's).
    // A position counts as a command when one map has it outside quotes, in text a shell runs, or in the
    // quote a map leaves open at the end (a misread pairing, or a string the shell never closes). With
    // `every`, a match counts only when every map has it outside quotes or in text a shell runs, and no
    // map ends inside a quote.
    private static IEnumerable<Match> Outside(string text, string pattern, string? at = null, char escape = '\\', System.Buffers.SearchValues<string>? starts = null,
        QuoteReadings readings = QuoteReadings.None, bool every = false)
    {
        if (readings == QuoteReadings.None)
        {
            readings = ReadingsOfEscape(escape);
        }

        List<int[]>? maps = null;
        foreach (var m in starts is null ? Regex.Matches(text, pattern) : Ps.MatchesFrom(text, pattern, starts))
        {
            maps ??= MapsOf(text, readings);
            var i = Math.Min(at is null ? m.Index : m.Groups[at].Index, text.Length);
            if (every ? AllRun(text, maps, i) : AnyRuns(text, maps, i))
            {
                yield return m;
            }
        }
    }

    private static bool AnyRuns(string text, List<int[]> maps, int i)
    {
        foreach (var map in maps)
        {
            if (map[i] < 0 || map[i] == map[text.Length] || RunsAt(text, map[i]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool AllRun(string text, List<int[]> maps, int i)
    {
        foreach (var map in maps)
        {
            if (map[text.Length] >= 0 || (map[i] >= 0 && !RunsAt(text, map[i])))
            {
                return false;
            }
        }

        return true;
    }

    private static bool RunsAt(string text, int o) => RunsQuoted(text.AsSpan(Math.Max(0, o - 120), Math.Min(o, 120)));

    private static List<int[]> MapsOf(string text, QuoteReadings readings)
    {
        var maps = new List<int[]>(4);
        if (readings.HasFlag(QuoteReadings.BashPlain))
        {
            maps.Add(QuoteMapOf(text, QuoteReadings.BashPlain));
        }

        if (readings.HasFlag(QuoteReadings.BashAnsiC))
        {
            maps.Add(QuoteMapOf(text, QuoteReadings.BashAnsiC));
        }

        if (readings.HasFlag(QuoteReadings.PowerShell))
        {
            maps.Add(QuoteMapOf(text, QuoteReadings.PowerShell));
        }

        // Where quotes nest (a quote inside "$(...)" or "${...}"), bash's own pairing is read too.
        if ((readings & (QuoteReadings.BashPlain | QuoteReadings.BashAnsiC)) != 0 && ShellParser.MayNestQuotes(text))
        {
            maps.Add(NestedQuoteMapOf(text));
        }

        return maps;
    }

    // ShellRunsQuoted on the text before a quote. Each of its names holds sh, cmd, iex, eval, trap or
    // Invoke-Expression, so a text with none of them cannot match: a 1 MB command with a quote on
    // every line would otherwise run the pattern once per match.
    private static bool RunsQuoted(ReadOnlySpan<char> before) =>
        MayHold(before, "sh", "cmd", "iex", "eval", "trap", "Invoke-Expression") && Regex.IsMatch(before, ShellRunsQuoted);

    private static readonly IEnumerable<Match> NoMatches = [];

    // Redirect targets that are no file, compared exactly as written (case matters: nul and NUL only),
    // a final line feed left out as the pattern this replaces did ($ matches before one).
    private static readonly HashSet<string> NotFiles = new(["/dev/null", "/dev/stdout", "/dev/stderr", "nul", "NUL", "EOF"], StringComparer.Ordinal);

    // Whether a case-insensitive pattern that needs one of these words could match the text: a
    // precheck, so a 1 MB command is not walked by every pattern whose keyword it does not hold. It
    // answers no only for an ASCII text, where folding to lower case folds as the pattern does; on
    // any other text (a Kelvin sign or a long s, which (?i) may take for k or s) the pattern always
    // runs. The words are written in lower case.
    private static bool MayHold(string text, params ReadOnlySpan<string> words)
    {
        var lower = LowerAscii(text);
        if (lower is null)
        {
            return true;
        }

        foreach (var w in words)
        {
            if (lower.Contains(w, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MayHold(ReadOnlySpan<char> text, params ReadOnlySpan<string> words)
    {
        if (!System.Text.Ascii.IsValid(text))
        {
            return true;
        }

        foreach (var w in words)
        {
            if (text.Contains(w, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // The last text in lower case, or null when it is not ASCII: one fold per text, kept like the quote
    // map (swapped as one reference, matched by the text's identity).
    private sealed record Lowered(string Text, string? Lower);

    private static Lowered? _lastLowered;

    private static string? LowerAscii(string text)
    {
        var last = _lastLowered;
        if (last is not null && ReferenceEquals(last.Text, text))
        {
            return last.Lower;
        }

        var lower = System.Text.Ascii.IsValid(text) ? text.ToLowerInvariant() : null;
        _lastLowered = new Lowered(text, lower);
        return lower;
    }

    // The quote map of the last text: the rules of one call ask about the same command many times,
    // and a 1 MB command's map is a 1 MB array. Swapped as one reference, so concurrent calls only
    // ever see a whole map, matched by the text's identity.
    private sealed record QuoteMap(string Text, char Escape, int[] Open);

    // One slot per reading: bash plain, bash ANSI-C, PowerShell.
    private static readonly QuoteMap?[] _lastQuoteMaps = new QuoteMap?[3];

    private static int[] QuoteMapOf(string text, QuoteReadings reading)
    {
        var slot = reading switch { QuoteReadings.BashPlain => 0, QuoteReadings.BashAnsiC => 1, _ => 2 };
        var last = Volatile.Read(ref _lastQuoteMaps[slot]);
        if (last is not null && ReferenceEquals(last.Text, text))
        {
            return last.Open;
        }

        var escape = slot == 2 ? '`' : '\\';
        var open = QuoteOpen(text, escape, ansiC: slot == 1);
        Volatile.Write(ref _lastQuoteMaps[slot], new QuoteMap(text, escape, open));
        return open;
    }

    private static QuoteMap? _lastNestedQuoteMap;

    // The bash quote map as bash nests quotes (ShellParser.NestedQuoteMap), kept like the flat one.
    internal static int[] NestedQuoteMapOf(string text)
    {
        var last = _lastNestedQuoteMap;
        if (last is not null && ReferenceEquals(last.Text, text))
        {
            return last.Open;
        }

        var open = ShellParser.NestedQuoteMap(text).Open;
        _lastNestedQuoteMap = new QuoteMap(text, '\\', open);
        return open;
    }

    // For each position, the quote that opens the string holding it, or -1; the last entry (at the
    // text's length) is the quote the text ends inside. With ansiC (bash only), $'...' is read with
    // backslash escapes, a quote included. Only an odd run of unescaped $ before the quote opens one:
    // in $$'...' the $$ is the shell's PID and the quote is a plain one.
    private static int[] QuoteOpen(string s, char escape, bool ansiC)
    {
        var open = new int[s.Length + 1];
        var at = -1;
        var q = '\0';
        var ansi = false; // inside bash $'...': a backslash escapes there, a quote included
        var dollars = 0; // the run of unescaped $ outside quotes just before j
        for (var j = 0; j < s.Length; j++)
        {
            open[j] = at;
            var c = s[j];
            if ((q == '\0' || q == '"' || ansi) && c == escape && j + 1 < s.Length)
            {
                open[++j] = at;
                dollars = 0;
            }
            else if (q == '\0' && c is '\'' or '"')
            {
                q = c;
                at = j;
                ansi = ansiC && c == '\'' && dollars % 2 == 1;
                dollars = 0;
            }
            else if (q != '\0' && c == q)
            {
                q = '\0';
                at = -1;
                ansi = false;
            }
            else
            {
                dollars = q == '\0' && c == '$' ? dollars + 1 : 0;
            }
        }

        open[s.Length] = at;
        return open;
    }

    private static List<string> Scan(string text, bool overwritesOnly, string word, char escape)
    {
        var targets = new List<string>();
        void Add(string w)
        {
            var t = w.Trim('"', '\'');
            if (t != "" && !t.StartsWith('&') && !NotFiles.Contains(t.EndsWith('\n') ? t[..^1] : t))
            {
                targets.Add(t);
            }
        }

        // Redirects: > replaces, >> appends, &> and &>> and >&file send both streams to a file;
        // not a descriptor (2>&1, >&2, >&-).
        foreach (Match m in Outside(text, @"(?<![<>&\d])(?:&|\d)?(>{1,2})\|?(?:&(?![ \t]*(?:\d+|-)(?![^\s;&|<>()])))?[ \t]*(?!&)(" + word + ")", escape: escape))
        {
            if (!overwritesOnly || m.Groups[1].Value == ">")
            {
                Add(m.Groups[2].Value);
            }
        }

        foreach (Match m in MayHold(text, "tee") ? Outside(text, @"(?im)(?:^|[;&|(]\s*|\s)tee(?:\.exe)?((?:[ \t]+-[\w-]+)*)((?:[ \t]+" + word + ")+)", escape: escape) : NoMatches)
        {
            var append = Regex.IsMatch(m.Groups[1].Value, @"(?:^|\s)(-a\w*|--append)\b");
            if (!overwritesOnly || !append)
            {
                foreach (Match w in Regex.Matches(m.Groups[2].Value, word))
                {
                    Add(w.Value);
                }
            }
        }

        foreach (Match m in MayHold(text, "set-content", "add-content", "out-file", "sc", "ac") ? Outside(text, @"(?i)\b(Set-Content|Add-Content|Out-File|sc|ac)\b([^;&|\r\n]*)", escape: escape) : NoMatches)
        {
            var append = Regex.IsMatch(m.Groups[1].Value, "(?i)^(Add-Content|ac)$") || Regex.IsMatch(m.Groups[2].Value, @"(?i)\s-Append\b");
            var path = Regex.Match(m.Groups[2].Value, @"(?i)^(?:\s+-(?:Path|FilePath|LiteralPath))?\s+(" + word + ")");
            if (path.Success && (!overwritesOnly || !append))
            {
                // A parameter with its value attached (-Path:x, or -Out:'C:\x' from the call-site
                // reading): the value is the path (gate of 2026-12-18).
                var target = path.Groups[1].Value;
                Add(Regex.Match(target, @"^-[A-Za-z][\w-]*:(.+)$") is { Success: true } attached ? attached.Groups[1].Value : target);
            }
        }

        foreach (Match m in MayHold(text, "-destination") ? Outside(text, @"(?i)\b(?:Copy-Item|Move-Item|cpi|mi)\b[^;&|\r\n]*?-Destination\s+(" + word + ")", escape: escape) : NoMatches)
        {
            Add(m.Groups[1].Value);
        }

        // copy, Copy-Item, Move-Item with a positional destination; ln and install: the last word.
        foreach (Match m in MayHold(text, "copy", "cpi", "move", "ln", "install") ? Outside(text, @"(?im)(?:^|[;&|(][ \t]*|[ \t])(?:copy|cpi|Copy-Item|move|Move-Item|ln|install)((?:[ \t]+" + word + "){2,})", escape: escape) : NoMatches)
        {
            var words = Regex.Matches(m.Groups[1].Value, word).Select(x => x.Value).Where(x => !x.StartsWith('-')).ToList();
            if (words.Count >= 2)
            {
                Add(words[^1]);
            }
        }

        // New-Item: its -Path, or its positional path, once the options with values are left out.
        foreach (Match m in MayHold(text, "new-item") ? Outside(text, @"(?i)\bNew-Item\b([^;&|\r\n]*)", escape: escape) : NoMatches)
        {
            var words = Regex.Matches(m.Groups[1].Value, word).Select(x => x.Value).ToList();
            for (var k = 0; k < words.Count; k++)
            {
                if (Regex.IsMatch(words[k], @"(?i)^-(ItemType|Type|Value|Name)$"))
                {
                    k++;
                }
                else if (Regex.IsMatch(words[k], @"(?i)^-(Path|LiteralPath)$") && k + 1 < words.Count)
                {
                    Add(words[++k]);
                }
                else if (!words[k].StartsWith('-'))
                {
                    Add(words[k]);
                }
            }
        }

        // git checkout or restore of named paths writes those files from another revision. Read from the
        // first git of each statement, once: a match from a later git is a suffix of one from the first,
        // and trying each git word of "git git git ..." again would scan the statement once per word.
        foreach (Match m in MayHold(text, "git") && MayHold(text, "checkout", "restore") && MayHold(text, "--") ? Outside(text, @"(?i)(?:^|(?<=[;&|\r\n]))(?>[^;&|\r\n]*?(?<git>\bgit\b))(?>[^;&|\r\n]*?\b(?:checkout|restore)\b)(?>[^;&|\r\n]*?[ \t]--[ \t]+)([^;&|\r\n]+)", at: "git", escape: escape) : NoMatches)
        {
            foreach (Match w in Regex.Matches(m.Groups[1].Value, word))
            {
                Add(w.Value);
            }
        }

        // cp and mv on one line: the last word is the destination, replaced whole.
        foreach (Match m in MayHold(text, "cp", "mv") ? Outside(text, @"(?im)(?:^|[;&|(][ \t]*|[ \t])(?:cp|mv)((?:[ \t]+" + word + "){2,})", escape: escape) : NoMatches)
        {
            var words = Regex.Matches(m.Groups[1].Value, word).Select(x => x.Value).Where(x => !x.StartsWith('-')).ToList();
            if (words.Count >= 2)
            {
                Add(words[^1]);
            }
        }

        // sed -i and perl -i edit in place: the words after the script that are not options.
        if (!overwritesOnly)
        {
            foreach (Match m in MayHold(text, "perl") ? Outside(text, @"(?im)(?:^|[;&|(][ \t]*|[ \t])perl[ \t]+(?:-\w+[ \t]+)*?-\w*i\w*[ \t]+(?:-\w+[ \t]+)*(?:-e|-E)?((?:[ \t]*" + word + ")+)", escape: escape) : NoMatches)
            {
                var words = Regex.Matches(m.Groups[1].Value, word).Select(x => x.Value).Where(x => !x.StartsWith('-')).ToList();
                foreach (var w in words.Skip(1))
                {
                    Add(w);
                }
            }

            foreach (Match m in MayHold(text, "sed") ? Outside(text, @"(?im)(?:^|[;&|(][ \t]*|[ \t])sed[ \t]+(?:-\w*[ \t]+)*-i\S*((?:[ \t]+" + word + ")+)", escape: escape) : NoMatches)
            {
                var words = Regex.Matches(m.Groups[1].Value, word).Select(x => x.Value).Where(x => !x.StartsWith('-')).ToList();
                foreach (var w in words.Skip(1))
                {
                    Add(w);
                }
            }
        }

        return targets.Distinct(StringComparer.Ordinal).ToList();
    }
}
