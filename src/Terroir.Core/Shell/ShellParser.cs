using System.Text;

namespace Terroir.Core.Shell;

/// <summary>
/// One pipeline of a parsed command line: its stages as text, whether it holds something the parser
/// does not model, and the pipelines nested in it (substitutions, brace groups, process sinks).
/// </summary>
public sealed class ShellPipeline
{
    public List<string> Stages { get; } = [];

    /// <summary>Holds grouping, a script block, bash backticks, an unterminated quote or heredoc.</summary>
    public bool Opaque { get; set; }

    public List<ShellPipeline> Children { get; } = [];

    /// <summary>A bash <c>&gt;(cmd)</c> output sink.</summary>
    public bool ProcOut { get; set; }

    /// <summary>A pipeline of a bash brace group's list.</summary>
    public bool InGroup { get; set; }

    /// <summary>
    /// The operator that ends it: <c>;</c> (or a new line), <c>&amp;&amp;</c>, <c>||</c>, <c>&amp;</c>, or
    /// empty at the end of its list.
    /// </summary>
    public string End { get; init; } = "";
}

/// <summary>
/// The patterns of the remote-writes analysis, shared by the parser and the analyser. Ported by
/// parity from the first Project's guard-remote-writes.ps1 (2026-11-28); each is the guard's own.
/// </summary>
internal static class ShellPatterns
{
    public const string Ps1 = @"(?i)[^\s""']+\.ps1";
    public const string PsAssign = @"^\s*(\[[\w.\[\]]+\]\s*)*\$[\w:]+\s*\+?=(?!=)\s*";
    public const string PsGroupHead = @"^\s*(&\s*)?$|" + PsAssign + "$";
    // Eval is its two halves joined: a program that runs text, or a dot-source or call of a variable.
    // Tested apart, the second only when the text holds a $ (it ends with one).
    private const string EvalWordsBody =
        @"(?<![\w-])(iex|invoke-expression|invoke-command|icm|start-job|start-threadjob|eval|source|xargs|pwsh|powershell|bash|sh|cmd)(\.exe)?(?![\w-])|scriptblock\]::create|newscriptblock|getscriptblock|invokescript|addscript";
    private const string EvalDotSourceBody = @"(^|[\s;|&(])[.&]\s+[""']?\$";
    public const string Eval = "(?i)" + EvalWordsBody + "|" + EvalDotSourceBody;
    public const string EvalWords = "(?i)" + EvalWordsBody;
    public const string EvalDotSource = "(?i)" + EvalDotSourceBody;
    public const string ExprTail = @"^\s*((\.[A-Za-z_]\w*|\[[^\]]*\])\s*)*(-[A-Za-z]+\b.*)?$";
    public const string PsReaderHead =
        @"(?i)^\s*(?:\[void\]\s*)?\[(?:System\.)?(?:Management\.Automation\.Language\.Parser\]::Parse(?:File|Input)|Management\.Automation\.PSParser\]::Tokenize|IO\.File\]::(?:ReadAllText|ReadAllLines|ReadAllBytes|ReadLines|Exists))";
    public const string PsSimpleArgs =
        @"\((?:\s*(?:'[^']*'|""(?:[^""`$]|\$\w+(?::\w+)?|\$\{[^}]*\})*""|\[ref\]\s*\$\w+|\$\w+(?::\w+)?|\d+)\s*,?)*\s*\)";
    public static readonly string PsStringStage = @"^\s*(?:'[^']*'|""(?:[^""`]|`.|"""")*"")" + ExprTail[1..];
    public const string QuotedHeredocBody =
        @"(?m)(?<!<)<<(?<dash>-?)[ \t]*(?<q>['""])(?<w>[A-Za-z_]\w*)\k<q>(?<rest>[^\n]*)\n[\s\S]*?^(?<tabs>\t*)\k<w>[ \t\r]*$";
    public const string BashPathAssign = @"^\s*([A-Za-z_][A-Za-z0-9_]*)=('[^']*'|""[^""$`\\]*""|[^\s""'$`\\;&|<>()]+)\s*$";
    public const string PsPathAssign = @"^\s*\$(\w+)\s*=\s*('[^']*'|""[^""$`]*"")\s*$";
    public const string BraceTarget = @"(?:""(?:[^""$`\\]|\$\{?[A-Za-z_]\w*\}?)*""|'[^']*'|(?:[^\s'""$`\\;&|<>(){}]|\$\{?[A-Za-z_]\w*\}?)+)";

    // A redirect target holding a backslash (the first Project's guard, 2026-12-09). BraceTarget
    // refuses a \, so > "$ev\y.ps1" and > "C:\t\y.ps1" were no write target at all, and
    // > $ev\y.ps1 was cut at the \: a file made there, then run, passed unread. A \ is part of a
    // write target now, quoted or not, except right before a closing quote. BraceTarget, which
    // decides the brace group exemption, and HeredocPath are unchanged: what is exempt does not grow.
    public const string RedirectTarget = @"(?:""(?:[^""$`\\]|\\(?!"")|\$\{?[A-Za-z_]\w*\}?)*""|'[^']*'|(?:[^\s'""$`;&|<>(){}]|\$\{?[A-Za-z_]\w*\}?)+)";

    // A write target that is a literal path under one variable ("$EV/output-new.txt", $ev\out\r.txt):
    // the variable, then one or more path pieces made of plain characters.
    public const string UnderVarTarget = @"^(?<pre>[^$`(]*)\$\{?(?<v>[A-Za-z_]\w*)\}?(?<rest>(?:[\\/]+[\w+@-][\w.+@-]*)+)$";
    public const string PlainSegment = @"^[\w+@-][\w.+@-]*$";
    public const string ShellWord = @"(?:'[^']*'|""(?:[^""\\]|\\.)*""|[^\s'"";|&<>()])+";

    // Bash reserved words at the head of a command (the first Project's guard, 2026-12-08): if, then,
    // elif, else, while, until, do and ! open or continue a compound command, and the command after
    // them is the one that runs. fi and done alone, before a separator or the end, leave nothing.
    public const string BashOpenKeyword = @"^(?:if|then|elif|else|while|until|do|!)(?=[ \t\r\n]|$)";
    public const string BashCloseKeyword = @"^(?:fi|done)(?=[ \t]*(?:$|[;&|)\r\n]))";
    public const string BraceGroupStage = @"^\s*\{ \}(?:\s*\d*>&\d|\s*(?:\d*>>?|&>>?)\s*" + BraceTarget + @")*\s*$";
    public const string SedAddress = @"(?:\d+|\$|/(?:\\.|[^/\\\n])*/[IM]*)";
    public const string SedTextCommand =
        @"^\s*(?:" + SedAddress + @"(?:[ \t]*,[ \t]*(?:" + SedAddress + @"|[+~]\d+))?[ \t]*!?[ \t]*)?[aic](?:\\\r?\n|\\|[ \t]+|$)(?:\\[\s\S]|[^\\\n])*";
    public const string SedSubstitute = @"s([^\s\\])((?:\\.|(?!\1).)*)\1((?:\\.|(?!\1).)*)\1([A-Za-z0-9]*)";
    public const string BashPureAssign = @"^\s*([A-Za-z_][A-Za-z0-9_]*)=(?:'[^']*'|""(?:[^""\\]|\\.)*""|[^\s'"";&|<>])*\s*$";
    public const string PsPureAssign = @"^\s*\$(\w+)\s*=\s*(?:'[^']*'|""[^""`]*""|\$\{?\w+\}?)\s*$";
    public const string DynToken = "__DYN_TARGET__";
    public const string DynWriterHead =
        @"(?i)^\s*(?:[A-Za-z_]\w*=\S*\s+)*(?:&\s*)?(?:\S*[\\/])?(cp|mv|tee|install|ln|rsync|copy|copy-item|cpi|move|move-item|mi|tee-object|set-content|sc|add-content|ac|out-file|curl|wget|iwr|invoke-webrequest|irm|invoke-restmethod)(?:\.exe)?\s";
    public const string RunnablePath = @"^(\.{1,2}[\\/]|[\\/]|[A-Za-z]:[\\/]|~|\$)|[\\/]|(?i)\.(ps1|psm1|sh|bash|py|cmd|bat|js|rb|pl)$";
    public const string OutRedirect = @"^(?:\d+|&|\*)?>>?[|&]?";
    public const string HeredocPath = @"(?:""(?:[^""$`\\]|\$\{?[A-Za-z_]\w*\}?)*""|(?:[^\s'""$`|;&<>()]|\$\{?[A-Za-z_]\w*\}?)+)";
    public const string HeredocToFile =
        @"^\s*(cat\s+>>?\s*(?<path>" + HeredocPath + @")\s+<<-?\s*(?<qa>['""]?)(?<w>[A-Za-z_]\w*)\k<qa>|cat\s+<<-?\s*(?<qb>['""]?)(?<w>[A-Za-z_]\w*)\k<qb>\s+>>?\s*(?<path>" +
        HeredocPath + @")|tee\s+(-a\s+)?(?<path>(?!-)" + HeredocPath + @")\s+<<-?\s*(?<qc>['""]?)(?<w>[A-Za-z_]\w*)\k<qc>)[ \t]*\r?\n(?<body>[\s\S]*)$";
    public const string QuotedTextToFile =
        @"^\s*(?<cmd>printf|echo)(?:\s+(?:-[A-Za-z-]*|'[^']*'|""[^""$`\\]*""))+\s*>>?\s*(?<path>[^\s'""$`|;&<>()]+)\s*$";
    public const string VarAssignWord = "^[A-Za-z_][A-Za-z0-9_]*=";

    /// <summary>What may stand between a bash variable's name and the = that sets it: an element's index, a +.</summary>
    public const string BashSetTail = @"(?>\[(?:[^\[\]\n""']|""[^""\n]*""|'[^'\n]*'|\[[^\[\]\n]*\])*\])?\+?=";
    public const string QuotedOrWord = @"'[^']*'|""(?:[^""\\]|\\.)*""|\S+";

    /// <summary>Test-DynTargetPosition: the text so far ends where a file name to write is expected.</summary>
    public static bool IsDynTargetPosition(string text) =>
        Ps.Match(text, @"(?<![<>&])\d*(?:>>?|&>>?)\|?\s*""?[^\s""'<>|;&]*$") ||
        Ps.Match(text, @"(?i)-(OutFile|FilePath|Path|LiteralPath|Destination|[A-Za-z]*o|-output|-output-document)[\s:=]\s*""?[^\s""']*$") ||
        Ps.Match(text, DynWriterHead);
}

/// <summary>
/// Splits a command line into pipelines of stages, quote aware, for bash or PowerShell (the guard's
/// Split-ShellCommand and Read-CommandList). Command substitutions become child pipelines of the
/// pipeline they sit in; a pipeline holding anything not modelled is marked opaque.
/// </summary>
public static class ShellParser
{
    /// <summary>How many levels of <c>$(</c>, <c>(</c>, <c>{</c> and <c>@(</c> a command may nest. The reader
    /// recurses per level, so an unbounded one ends the process in a stack overflow (audit CTRL-02).</summary>
    public const int MaxNesting = 64;

    public static List<ShellPipeline> Split(string text, bool bash) => Split(text, bash, null, true);

    public static List<ShellPipeline> Split(string text, bool bash, List<string>? substitutions) => Split(text, bash, substitutions, true);

    /// <summary>
    /// The pipelines of <paramref name="text"/>. With <paramref name="substitutions"/>, each
    /// <c>$( )</c> substitution outside a write target stays in its stage as the variable named by
    /// <see cref="SubstitutionVariable"/>, its index being that of its text (what lies between the
    /// parentheses) in the list; without, it is a space. With <paramref name="lookThroughKeywords"/>
    /// (the default), a bash reserved word at the head of a command (<c>if</c>, <c>then</c>,
    /// <c>elif</c>, <c>else</c>, <c>while</c>, <c>until</c>, <c>do</c>, <c>!</c>) is dropped, and
    /// <c>fi</c> or <c>done</c> alone leaves an empty stage: the stage is the command that runs.
    /// Without it the keywords stay in the stage text, for the readers that follow the structure of
    /// compound commands (the folder a script runs from).
    /// </summary>
    public static List<ShellPipeline> Split(string text, bool bash, List<string>? substitutions, bool lookThroughKeywords) =>
        Split(text, bash, substitutions, lookThroughKeywords, out _);

    /// <summary>
    /// As above, saying whether a keyword was dropped: when none was, the parse is the one
    /// <c>lookThroughKeywords: false</c> gives, and the caller need not make it twice.
    /// </summary>
    public static List<ShellPipeline> Split(string text, bool bash, List<string>? substitutions, bool lookThroughKeywords, out bool droppedKeywords)
    {
        var state = new State(bash ? JoinContinuations(text) : text, bash) { Substitutions = substitutions, LookThrough = lookThroughKeywords };
        var output = new List<ShellPipeline>();
        ReadCommandList(state, null, output);
        droppedKeywords = state.Dropped;
        return output;
    }

    /// <summary>
    /// The bash text with its line continuations joined. Bash removes a backslash and the newline
    /// after it (LF or CRLF) wherever that backslash is not quoted: outside quotes, inside double
    /// quotes and in the body of a heredoc whose delimiter is unquoted. Inside single quotes
    /// (<c>$'...'</c> included), in a comment and in the body of a heredoc with a quoted delimiter
    /// the pair stays. Joined first, every reader sees the word bash runs (<c>gi\</c>, newline,
    /// <c>t</c> is <c>git</c>); between words the blanks around the pair remain, so it still parts
    /// them. With <paramref name="quotedHeredocs"/>, quoted heredoc bodies are joined too: a reader
    /// that cannot tell which bodies a shell reads as a script (<c>bash &lt;&lt;'EOF'</c>) joins
    /// them all (fail closed). A <c>#</c> starting a word outside quotes, <c>${...}</c> and backticks
    /// starts a comment. The comment test is a model, not bash: a reader also judges a reading with
    /// every pair removed, and the stricter verdict wins (<see cref="Joinings"/>).
    /// </summary>
    internal static string JoinContinuations(string s, bool quotedHeredocs = false)
    {
        if (!s.Contains("\\\n", StringComparison.Ordinal) && !s.Contains("\\\r\n", StringComparison.Ordinal))
        {
            return s;
        }

        var sb = new StringBuilder(s.Length);
        var n = s.Length;
        var q = '\0'; // '\'' single quotes, '$' ANSI-C quotes, '"' double quotes
        var arith = 0; // open parentheses of an arithmetic (( )) or $(( )): a # there is no comment
        var shifts = new BitShifts(s);
        var brace = 0; // open ${ of a parameter expansion: a # in it is no comment
        var tick = false; // inside backticks: a # there is no comment
        var heredocs = new List<(string Word, bool Strip, bool Quoted)>();
        var i = 0;

        // The length of a line continuation at j (a backslash, then LF or CRLF), else 0.
        int Continuation(int j) =>
            s[j] != '\\' || j + 1 >= n ? 0 : s[j + 1] == '\n' ? 2 : s[j + 1] == '\r' && j + 2 < n && s[j + 2] == '\n' ? 3 : 0;

        while (i < n)
        {
            var c = s[i];
            if (q == '\'')
            {
                q = c == '\'' ? '\0' : q;
                sb.Append(c);
                i++;
                continue;
            }

            if (q == '$')
            {
                // $'...': a backslash escapes the next character, a newline included; nothing joins.
                var len = c == '\\' ? Math.Min(2, n - i) : 1;
                q = c == '\'' ? '\0' : q;
                sb.Append(s, i, len);
                i += len;
                continue;
            }

            if (c == '\\' && i + 1 < n)
            {
                var cont = Continuation(i);
                if (cont == 0)
                {
                    sb.Append(s, i, 2);
                }

                i += cont == 0 ? 2 : cont;
                continue;
            }

            if (q == '"')
            {
                q = c == '"' ? '\0' : q;
                sb.Append(c);
                i++;
                continue;
            }

            shifts.Open(i);
            if (c == '\'' || c == '"')
            {
                q = c;
            }
            else if (c == '$' && i + 1 < n && s[i + 1] == '\'')
            {
                q = '$';
                sb.Append("$'");
                i += 2;
                continue;
            }
            else if (c == '$' && i + 1 < n && s[i + 1] == '{')
            {
                brace++;
                sb.Append("${");
                i += 2;
                continue;
            }
            else if (c == '}' && brace > 0)
            {
                brace--;
            }
            else if (c == '`')
            {
                tick = !tick;
            }
            else if (c == '#' && arith == 0 && brace == 0 && !tick && (sb.Length == 0 || sb[^1] is ' ' or '\t' or '\n' or ';' or '&' or '|' or '(' or ')' or '<' or '>'))
            {
                // A comment, to the end of its line: no join, no quote, no heredoc opener in it.
                var eol = s.IndexOf('\n', i);
                eol = eol < 0 ? n : eol;
                sb.Append(s, i, eol - i);
                i = eol;
                continue;
            }
            else if (c == '(' && i + 1 < n && s[i + 1] == '(' && arith == 0)
            {
                arith = 2;
                sb.Append("((");
                i += 2;
                continue;
            }
            else if (arith > 0 && (c == '(' || c == ')'))
            {
                arith += c == '(' ? 1 : -1;
            }
            else if (c == '<' && i + 1 < n && s[i + 1] == '<' && !shifts.Holds(i))
            {
                if (i + 2 < n && s[i + 2] == '<')
                {
                    sb.Append("<<<");
                    i += 3;
                    continue;
                }

                // A heredoc opener: any delimiter word bash takes (<<\E, <<'E.x', <<E.x), its quotes
                // and backslashes removed; any quoting makes the body literal.
                var m = Ps.Rx(JoinHeredocOpener, false).Match(s, i);
                if (m.Success)
                {
                    var word = m.Groups[2].Value;
                    heredocs.Add((HeredocEnd(word), m.Groups[1].Value == "-",
                        word.IndexOfAny(['\'', '"', '\\']) >= 0 && !quotedHeredocs));
                    sb.Append(m.Value);
                    i += m.Length;
                    continue;
                }
            }
            else if (c == '\n' && heredocs.Count > 0)
            {
                sb.Append(c);
                i++;
                foreach (var h in heredocs)
                {
                    while (i < n)
                    {
                        // One line of the body; in an unquoted body a line ending with an odd run of
                        // backslashes (before LF or CRLF) goes on with the next line, the pair removed.
                        var line = new StringBuilder();
                        var ended = false;
                        while (i < n)
                        {
                            var e = s.IndexOf('\n', i);
                            if (e < 0)
                            {
                                line.Append(s, i, n - i);
                                i = n;
                                break;
                            }

                            var k = e - 1 >= i && s[e - 1] == '\r' ? e - 1 : e;
                            var run = 0;
                            while (k - run - 1 >= i && s[k - run - 1] == '\\')
                            {
                                run++;
                            }

                            if (!h.Quoted && run % 2 == 1)
                            {
                                line.Append(s, i, k - 1 - i);
                                i = e + 1;
                                continue;
                            }

                            line.Append(s, i, e - i);
                            i = e + 1;
                            ended = true;
                            break;
                        }

                        sb.Append(line);
                        if (ended)
                        {
                            sb.Append('\n');
                        }

                        var cmp = line.ToString().TrimEnd('\r');
                        if (h.Strip)
                        {
                            cmp = cmp.TrimStart('\t');
                        }

                        if (Ps.Eq(cmp, h.Word))
                        {
                            break;
                        }
                    }
                }

                heredocs.Clear();
                continue;
            }

            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }

    /// <summary>
    /// The readings of a bash text with line continuations: the join, and the text with every
    /// backslash-newline pair removed, whatever the quotes, comments and heredocs around it, when it
    /// differs. The join rests on models (comments, quotes, heredoc openers) that a text can defeat;
    /// the second reading does not (fail closed: it over-joins inside single quotes, so
    /// <c>'gi\</c>, newline, <c>t' push</c> is refused, an accepted cost). One text when both are
    /// the same.
    /// </summary>
    internal static string[] Joinings(string s, bool quotedHeredocs = false)
    {
        var joined = JoinContinuations(s, quotedHeredocs);
        if (ReferenceEquals(joined, s))
        {
            return [joined];
        }

        var stripped = Ps.RxReplace(s, @"\\\r?\n", "");
        return stripped == joined ? [joined] : [joined, stripped];
    }

    // True when the word at j is the keyword w: a blank, a separator or the text's start before it, a
    // blank, a separator or the text's end after it.
    private static bool CaseWord(string s, int j, string w) =>
        string.CompareOrdinal(s, j, w, 0, w.Length) == 0 &&
        (j == 0 || s[j - 1] is ' ' or '\t' or '\n' or ';' or '&' or '|' or '(') &&
        (j + w.Length >= s.Length || s[j + w.Length] is ' ' or '\t' or '\n' or ';' or '&' or '|' or ')');

    // Where a backtick substitution or a ${...} expansion starting at i ends (past its closing
    // character, or the text's end), its own quotes and escapes read on their own.
    private static int NestedEnd(string s, int i)
    {
        var tick = s[i] == '`';
        var j = tick ? i + 1 : i + 2;
        var q = '\0';
        var depth = 0;
        while (j < s.Length)
        {
            var c = s[j];
            if (q == '\'')
            {
                q = c == '\'' ? '\0' : q;
            }
            else if (c == '\\')
            {
                j++;
            }
            else if (q == '"')
            {
                q = c == '"' ? '\0' : q;
            }
            else if (c is '\'' or '"')
            {
                q = c;
            }
            else if (tick && c == '`')
            {
                return j + 1;
            }
            else if (!tick && c == '$' && j + 1 < s.Length && s[j + 1] == '{')
            {
                depth++;
                j++;
            }
            else if (!tick && c == '}' && depth-- == 0)
            {
                return j + 1;
            }

            j++;
        }

        return s.Length;
    }

    /// <summary>
    /// True when a flat quote map (each quote closed by the next one of its kind) may misread the bash
    /// text: a double-quoted string holding a substitution, a parameter expansion or a backtick, whose
    /// own quotes bash reads in a context of their own.
    /// </summary>
    internal static bool MayNestQuotes(string s) =>
        s.Contains('"') && (s.Contains("$(", StringComparison.Ordinal) || s.Contains("${", StringComparison.Ordinal) || s.Contains('`'));

    /// <summary>
    /// For each position of a bash text: the quote that opens the string holding it (-1 outside any),
    /// and where its statement starts, read as bash nests quotes. Inside double quotes, <c>$(...)</c>
    /// and backticks open a context of their own whose text runs (-1 outside its own quotes), and
    /// <c>${...}</c> one whose quotes pair on their own (its plain text stays in the outer string).
    /// A comment holds no quote; a heredoc body holds no quote (it takes the outermost string's quote,
    /// or -1). A model, not bash (a <c>case</c> pattern's <c>)</c> closes a substitution): readers
    /// use it beside the flat map and keep the stricter answer.
    /// </summary>
    internal static (int[] Open, int[] Stmt) NestedQuoteMap(string s) => NestedQuoteMap(s, null);

    /// <summary>Where a <c>&lt;&lt;</c> shifts bits, comments, quoted text and heredoc bodies left out.</summary>
    internal static HashSet<int> ShiftsIn(string s)
    {
        var found = new HashSet<int>();
        NestedQuoteMap(s, found);
        return found;
    }

    /// <summary><see cref="ShiftsIn"/> and the open quotes of <see cref="NestedQuoteMap(string)"/>, read once.</summary>
    internal static (HashSet<int> Shifts, int[] Quote) ShiftsAndQuotes(string s)
    {
        var found = new HashSet<int>();
        return (found, NestedQuoteMap(s, found).Open);
    }

    /// <summary>
    /// The line that closes the heredoc a <c>&lt;&lt;</c> at <paramref name="at"/> opens, and where the
    /// opener's delimiter ends; null when the parser takes no heredoc there (<c>&lt;&lt;\EOF</c>,
    /// <c>&lt;&lt;12</c>: the body is read as commands).
    /// </summary>
    internal static (string Word, int End)? HeredocDelimiter(string s, int at) =>
        Ps.Rx(HeredocOpener, false).Match(s, at).Success && Ps.Rx(JoinHeredocOpener, false).Match(s, at) is { Success: true } m
            ? (HeredocEnd(m.Groups[2].Value), m.Index + m.Length)
            : null;

    private static (int[] Open, int[] Stmt) NestedQuoteMap(string s, HashSet<int>? shiftsFound)
    {
        var n = s.Length;
        var open = new int[n + 1];
        var stmt = new int[n + 1];
        // Each context opened inside double quotes: its kind ('(', '{' or '`'), the quote and the
        // statement start to restore when it closes, its depth of nested ( or ${, and its open case
        // commands (a pattern's ) there closes nothing).
        var frames = new List<(char Kind, int Open, int From, int Depth, int Case)>();
        var heredocs = new List<(string Word, bool Strip)>();
        var q = '\0'; // '\'' single, '$' ANSI-C, '"' double; '\0' outside quotes
        var at = -1;
        var from = 0;
        var lastBacktick = s.LastIndexOf('`');
        var shifts = new BitShifts(s);

        int Base() => frames.Count == 0 || frames[^1].Kind != '{' ? -1 : frames[^1].Open;

        void Mark(int j)
        {
            open[j] = at;
            stmt[j] = from;
        }

        for (var j = 0; j < n; j++)
        {
            Mark(j);
            var c = s[j];
            var nx = j + 1 < n ? s[j + 1] : '\0';
            if (q == '\'')
            {
                if (c == '\'')
                {
                    q = '\0';
                    at = Base();
                }

                continue;
            }

            if (q == '$')
            {
                if (c == '\\' && j + 1 < n)
                {
                    Mark(++j);
                }
                else if (c == '\'')
                {
                    q = '\0';
                    at = Base();
                }

                continue;
            }

            if (c == '\\' && j + 1 < n)
            {
                Mark(++j);
                continue;
            }

            if (q == '"')
            {
                if (c == '"')
                {
                    q = '\0';
                    at = Base();
                }
                else if (c == '$' && nx is '(' or '{')
                {
                    shifts.Open(j);
                    frames.Add((nx, at, from, 0, 0));
                    q = '\0';
                    Mark(++j);
                    if (nx == '(')
                    {
                        at = -1;
                        from = j + 1;
                    }
                }
                // A backtick no later backtick closes opens nothing: bash refuses the text and runs
                // none of it (a PowerShell escape such as `? read the bash way, gate of 2026-12-18).
                else if (c == '`' && j < lastBacktick)
                {
                    frames.Add(('`', at, from, 0, 0));
                    q = '\0';
                    at = -1;
                    from = j + 1;
                }

                continue;
            }

            // Outside quotes, in the text or in a context: first the end of the context.
            if (frames.Count > 0)
            {
                var f = frames[^1];
                var close = (f.Kind == '(' && c == ')') || (f.Kind == '{' && c == '}') || (f.Kind == '`' && c == '`');
                if (close && f.Depth > 0)
                {
                    frames[^1] = f with { Depth = f.Depth - 1 };
                }
                else if (close && f.Kind == '(' && f.Case > 0)
                {
                    // A case pattern ends here (a) ...), not the substitution.
                }
                else if (f.Kind != '{' && CaseWord(s, j, "case"))
                {
                    frames[^1] = f with { Case = f.Case + 1 };
                }
                else if (f.Kind != '{' && f.Case > 0 && CaseWord(s, j, "esac"))
                {
                    frames[^1] = f with { Case = f.Case - 1 };
                }
                else if (close)
                {
                    frames.RemoveAt(frames.Count - 1);
                    q = '"';
                    at = f.Open;
                    from = f.From;
                    continue;
                }
                else if ((f.Kind == '(' && c == '(') || (f.Kind == '{' && c == '$' && nx == '{'))
                {
                    frames[^1] = f with { Depth = f.Depth + 1 };
                }
            }

            shifts.Open(j);
            var inBrace = frames.Count > 0 && frames[^1].Kind == '{';
            if (c is '\'' or '"')
            {
                q = c;
                at = j;
            }
            else if (c == '$' && nx == '\'')
            {
                q = '$';
                Mark(++j);
                at = j;
            }
            else if (c == '#' && !inBrace && (j == 0 || s[j - 1] is ' ' or '\t' or '\n' or ';' or '&' or '|' or '(' or ')' or '<' or '>'))
            {
                while (j + 1 < n && s[j + 1] != '\n')
                {
                    Mark(++j);
                }
            }
            else if (c == '<' && nx == '<' && shifts.Holds(j))
            {
                shiftsFound?.Add(j);
                Mark(++j);
            }
            else if (c == '<' && nx == '<' && !inBrace)
            {
                if (j + 2 < n && s[j + 2] == '<')
                {
                    Mark(++j);
                    Mark(++j);
                    continue;
                }

                var m = Ps.Rx(JoinHeredocOpener, false).Match(s, j);
                if (m.Success)
                {
                    heredocs.Add((HeredocEnd(m.Groups[2].Value), m.Groups[1].Value == "-"));
                    while (j + 1 < m.Index + m.Length)
                    {
                        Mark(++j);
                    }
                }
            }
            else if (c == '\n' && heredocs.Count > 0)
            {
                from = j + 1;
                var bodyOpen = frames.Count == 0 ? -1 : frames[0].Open;
                foreach (var (word, strip) in heredocs)
                {
                    while (j + 1 < n)
                    {
                        var e = s.IndexOf('\n', j + 1);
                        e = e < 0 ? n : e;
                        var line = s[(j + 1)..e].TrimEnd('\r');
                        for (var k = j + 1; k <= e && k < n; k++)
                        {
                            open[k] = bodyOpen;
                            stmt[k] = from;
                        }

                        j = Math.Min(e, n - 1);
                        if (Ps.Eq(strip ? line.TrimStart('\t') : line, word))
                        {
                            break;
                        }
                    }
                }

                heredocs.Clear();
                from = j + 1;
            }
            else if (!inBrace && "\n;&|({`".Contains(c))
            {
                from = j + 1;
            }
        }

        open[n] = at;
        stmt[n] = from;
        return (open, stmt);
    }

    // The heredoc openers the parser takes, at the position a match starts from: a delimiter that
    // starts with a name, bare or alone in its quotes. Its whole word is read by JoinHeredocOpener
    // (<<E'O'F, <<E.x). Any other (<<\EOF, <<'E x', <<'END-OF', <<12) is left out on purpose: its body is read as commands, and
    // taking it as data would let bash <<\EOF through (fail closed).
    private const string HeredocOpener = @"\G<<(-?)[ \t]*(['""]?)([A-Za-z_][A-Za-z0-9_]*)\2";

    // A bash heredoc opener as the join reads it: <<, <<-, then any delimiter word (quoted parts,
    // escaped characters, anything up to a blank or an operator).
    private const string JoinHeredocOpener = @"\G<<(-?)[ \t]*((?:'[^'\n]*'|""[^""\n]*""|\\[^\n]|[^\s;&|<>()'""\\])+)";

    // The line that closes a heredoc whose delimiter is written as word: its quotes and backslashes
    // removed, those of $'...' included.
    private static string HeredocEnd(string word) => Ps.RxReplace(word, @"\$?'([^']*)'|""([^""]*)""|\\(.)", "$1$2$3");

    /// <summary>The name of the variable that stands for substitution <paramref name="index"/>.</summary>
    public static string SubstitutionVariable(int index) => "__terroir_sub" + index + "__";

    private sealed class State(string s, bool bash)
    {
        public string S { get; } = s;
        public bool Bash { get; } = bash;
        public int I { get; set; }
        public BitShifts Shifts { get; } = new(bash ? s : "");
        public int CommentEnd { get; set; }
        public bool HeredocLeft { get; set; }
        public List<string>? Substitutions { get; init; }
        public bool LookThrough { get; init; } = true;
        public bool Dropped { get; set; }
        public int Depth { get; set; }
    }

    private sealed class PendingHeredoc
    {
        public required string Word { get; init; }
        public bool Strip { get; init; }
        public bool Quoted { get; init; }
        public int? StageIdx { get; set; }
        public ShellPipeline? Pipe { get; set; }
    }

    private static void ReadCommandList(State st, char? close, List<ShellPipeline> into)
    {
        // The top call (no closing character) is level 0; each nested one is a level.
        if (close is not null && ++st.Depth > MaxNesting)
        {
            throw new ShellNestingException();
        }

        try
        {
            ReadCommandListLevel(st, close, into);
        }
        finally
        {
            if (close is not null)
            {
                st.Depth--;
            }
        }
    }

    private static void ReadCommandListLevel(State st, char? close, List<ShellPipeline> into)
    {
        var s = st.S;
        var n = s.Length;
        var bash = st.Bash;
        var stage = new StringBuilder();
        var stages = new List<string>();
        var children = new List<ShellPipeline>();
        var heredocs = new List<PendingHeredoc>();
        var opaque = false;
        var depth = 0;

        void EndStage()
        {
            foreach (var h in heredocs)
            {
                h.StageIdx ??= stages.Count;
            }

            stages.Add(stage.ToString());
            stage.Clear();
        }

        void EndPipeline(string end = "")
        {
            EndStage();
            var pipe = new ShellPipeline { Opaque = opaque, End = end };
            pipe.Stages.AddRange(stages);
            pipe.Children.AddRange(children);
            into.Add(pipe);
            foreach (var h in heredocs)
            {
                h.Pipe ??= pipe;
            }

            stages.Clear();
            children = [];
            opaque = false;
        }

        string Placeholder(bool dyn, int from = -1)
        {
            if (dyn)
            {
                return ShellPatterns.DynToken;
            }

            if (from < 0 || st.Substitutions is not { } subs)
            {
                return " ";
            }

            // The text between the parentheses: ReadCommandList stops after the closing one, or at
            // the end of an unterminated substitution.
            var end = Math.Min(st.I, n);
            if (end > from && s[end - 1] == ')')
            {
                end--;
            }

            subs.Add(s[from..Math.Max(from, end)]);
            return "$" + SubstitutionVariable(subs.Count - 1);
        }

        while (st.I < n)
        {
            var c = s[st.I];
            var nx = st.I + 1 < n ? s[st.I + 1] : '\0';

            // A bash reserved word at the head of the stage: see ShellPatterns.BashOpenKeyword. Left
            // as the stage's command word, a quoted heredoc opened after else (if [ -e "$F" ]; then
            // echo EXISTS; else cat > "$F" <<'EOF' ...) was no readable writer, and a run behind then
            // or do (if true; then ./y.ps1; fi) hid behind the keyword.
            if (bash && st.LookThrough && "itewudf!".Contains(c) && stage.Length < 64 && IsBlank(stage))
            {
                var head = s.Substring(st.I, Math.Min(8, n - st.I));
                var kw = Ps.RxMatch(head, ShellPatterns.BashOpenKeyword);
                if (!kw.Success)
                {
                    kw = Ps.RxMatch(head, ShellPatterns.BashCloseKeyword);
                }

                if (kw.Success)
                {
                    st.I += kw.Length;
                    st.Dropped = true;
                    continue;
                }
            }

            // Single quotes: literal in both shells.
            if (c == '\'')
            {
                var j = s.IndexOf('\'', st.I + 1);
                if (j < 0)
                {
                    opaque = true;
                    j = n - 1;
                }

                stage.Append(s, st.I, j - st.I + 1);
                st.I = j + 1;
                continue;
            }

            // PowerShell here-strings.
            if (!bash && c == '@' && (nx == '\'' || nx == '"'))
            {
                var m = Ps.RxMatch(s[st.I..], @"^@(['""])[ \t]*\r?\n[\s\S]*?\r?\n\1@");
                if (m.Success)
                {
                    if (m.Groups[1].Value == "\"" && Ps.Match(m.Value, @"\$\("))
                    {
                        opaque = true;
                    }

                    stage.Append(m.Value);
                    st.I += m.Length;
                    continue;
                }
            }

            // Double quotes, with escapes and $( ) inside.
            if (c == '"')
            {
                stage.Append('"');
                st.I++;
                var closed = false;
                while (st.I < n)
                {
                    var d = s[st.I];
                    if (d == '"')
                    {
                        if (!bash && st.I + 1 < n && s[st.I + 1] == '"')
                        {
                            stage.Append("\"\"");
                            st.I += 2;
                            continue;
                        }

                        stage.Append('"');
                        st.I++;
                        closed = true;
                        break;
                    }

                    if ((bash && d == '\\') || (!bash && d == '`'))
                    {
                        stage.Append(s, st.I, Math.Min(2, n - st.I));
                        st.I += 2;
                        continue;
                    }

                    // A backtick substitution or a ${...} expansion inside double quotes reads its own
                    // quotes ("`echo "'"`", "${x:-"'"}"): kept whole, so a quote in it closes nothing.
                    if (bash && (d == '`' || (d == '$' && st.I + 1 < n && s[st.I + 1] == '{')))
                    {
                        if (d == '`')
                        {
                            opaque = true;
                        }

                        var end = NestedEnd(s, st.I);
                        if (s.AsSpan(st.I + 1, Math.Max(0, end - st.I - 1)).IndexOfAny('`', '(') >= 0)
                        {
                            opaque = true; // a substitution inside: not split into stages here
                        }

                        stage.Append(s, st.I, end - st.I);
                        st.I = end;
                        continue;
                    }

                    if (d == '$' && st.I + 1 < n && s[st.I + 1] == '(')
                    {
                        var dyn = ShellPatterns.IsDynTargetPosition(stage.ToString());
                        st.Shifts.Open(st.I);
                        st.I += 2;
                        var from = st.I;
                        ReadCommandList(st, ')', children);
                        stage.Append(Placeholder(dyn, from));
                        continue;
                    }

                    stage.Append(d);
                    st.I++;
                }

                if (!closed)
                {
                    opaque = true;
                }

                continue;
            }

            // A comment opens no arithmetic: # handle ${VAR would be read down to a } far below.
            if (bash && c == '#' && st.I >= st.CommentEnd && (st.I == 0 || s[st.I - 1] is ' ' or '\t' or '\n' or ';' or '&' or '|' or '('))
            {
                var eol = s.IndexOf('\n', st.I);
                st.CommentEnd = eol < 0 ? n : eol;
            }

            if (st.I >= st.CommentEnd)
            {
                st.Shifts.Open(st.I);
            }

            // Command substitution; a bash >(cmd) is an output sink.
            if (nx == '(' && (c == '$' || c == '<' || c == '>' || (!bash && c == '@')))
            {
                var dyn = c == '$' && ShellPatterns.IsDynTargetPosition(stage.ToString());
                st.I += 2;
                var from = c == '$' ? st.I : -1;
                if (bash && c == '>')
                {
                    var sink = new List<ShellPipeline>();
                    ReadCommandList(st, ')', sink);
                    foreach (var g in sink)
                    {
                        g.ProcOut = true;
                        children.Add(g);
                    }
                }
                else
                {
                    ReadCommandList(st, ')', children);
                }

                stage.Append(Placeholder(dyn, from));
                continue;
            }

            // Backtick: command substitution in bash, escape character in PowerShell.
            if (c == '`')
            {
                if (bash)
                {
                    opaque = true;
                    stage.Append(c);
                    st.I++;
                    continue;
                }

                stage.Append(s, st.I, Math.Min(2, n - st.I));
                st.I += 2;
                continue;
            }

            if (bash && c == '\\')
            {
                stage.Append(s, st.I, Math.Min(2, n - st.I));
                st.I += 2;
                continue;
            }

            // A here-string (<<<x) is a word of this line, not a heredoc whose delimiter is <x.
            if (bash && c == '<' && nx == '<' && st.I + 2 < n && s[st.I + 2] == '<')
            {
                stage.Append("<<<");
                st.I += 3;
                continue;
            }

            // Bash heredoc: the body, on the lines after this one, is data of this stage.
            if (bash && c == '<' && nx == '<' && !st.Shifts.Holds(st.I))
            {
                var m = Ps.Rx(HeredocOpener, false).Match(s, st.I);
                if (m.Success)
                {
                    m = Ps.Rx(JoinHeredocOpener, false).Match(s, st.I);
                    var word = m.Groups[2].Value;
                    heredocs.Add(new PendingHeredoc { Word = HeredocEnd(word), Strip = m.Groups[1].Value == "-", Quoted = word.IndexOfAny(['\'', '"', '\\']) >= 0 });
                    stage.Append(m.Value);
                    st.I += m.Length;
                    continue;
                }
            }

            if (c == '\n')
            {
                st.I++;
                foreach (var h in heredocs)
                {
                    var found = false;
                    var body = new StringBuilder();
                    var bodyOpaque = false;
                    while (st.I < n)
                    {
                        var e = s.IndexOf('\n', st.I);
                        if (e < 0)
                        {
                            e = n;
                        }

                        var line = s[st.I..e];
                        body.Append('\n').Append(line);
                        st.I = Math.Min(e + 1, n);
                        var cmp = line.TrimEnd('\r');
                        if (h.Strip)
                        {
                            cmp = cmp.TrimStart('\t');
                        }

                        if (Ps.Eq(cmp, h.Word))
                        {
                            found = true;
                            break;
                        }

                        if (!h.Quoted && Ps.Match(line, @"\$\(|`"))
                        {
                            bodyOpaque = true;
                        }
                    }

                    if (!found)
                    {
                        bodyOpaque = true;
                    }

                    if (bodyOpaque)
                    {
                        opaque = true;
                    }

                    if (h.StageIdx is null)
                    {
                        stage.Append(body);
                    }
                    else if (h.Pipe is null)
                    {
                        stages[h.StageIdx.Value] += body.ToString();
                    }
                    else
                    {
                        h.Pipe.Stages[h.StageIdx.Value] += body.ToString();
                        if (bodyOpaque)
                        {
                            h.Pipe.Opaque = true;
                        }
                    }
                }

                heredocs.Clear();
                EndPipeline(";");
                continue;
            }

            if (c == ';')
            {
                st.I++;
                EndPipeline(";");
                continue;
            }

            // >| is a redirection that overwrites (noclobber aside), not a pipe after >.
            if (bash && c == '|' && st.I > 0 && s[st.I - 1] == '>')
            {
                stage.Append(c);
                st.I++;
                continue;
            }

            if (c == '|')
            {
                if (nx == '|')
                {
                    st.I += 2;
                    EndPipeline("||");
                }
                else
                {
                    st.I++;
                    EndStage();
                }

                continue;
            }

            if (c == '&')
            {
                var prev = st.I > 0 ? s[st.I - 1] : '\0';
                if (prev == '>' || prev == '<' || nx == '>')
                {
                    stage.Append(c);
                    st.I++;
                    continue;
                }

                if (nx == '&')
                {
                    st.I += 2;
                    EndPipeline("&&");
                    continue;
                }

                st.I++;
                EndPipeline("&");
                // The PowerShell call operator stays on the stage it calls.
                if (!bash)
                {
                    stage.Append("& ");
                }

                continue;
            }

            // PowerShell grouping at the head of a stage: a child pipeline.
            if (!bash && c == '(' && depth == 0 && Ps.Match(stage.ToString(), ShellPatterns.PsGroupHead))
            {
                st.I++;
                ReadCommandList(st, ')', children);
                stage.Append(' ');
                continue;
            }

            // The argument list of a known reader call, kept as text when every argument is a literal.
            if (!bash && c == '(' && depth == 0 &&
                Ps.Match(Ps.Replace(stage.ToString(), ShellPatterns.PsAssign, ""), ShellPatterns.PsReaderHead + "$"))
            {
                var m = Ps.RxMatch(s[st.I..], "^" + ShellPatterns.PsSimpleArgs);
                if (m.Success)
                {
                    stage.Append(m.Value);
                    st.I += m.Length;
                    continue;
                }
            }

            if (c == '(')
            {
                depth++;
                opaque = true;
                stage.Append(c);
                st.I++;
                continue;
            }

            if (c == ')')
            {
                if (depth > 0)
                {
                    depth--;
                    stage.Append(c);
                    st.I++;
                    continue;
                }

                if (close == ')')
                {
                    st.I++;
                    EndPipeline();
                    return;
                }

                opaque = true;
                stage.Append(c);
                st.I++;
                continue;
            }

            // Bash brace group { list; }: its list becomes child pipelines of this one.
            if (bash && c == '{' && stage.ToString().Trim() == "" && char.IsWhiteSpace(nx))
            {
                st.I++;
                st.HeredocLeft = false;
                var group = new List<ShellPipeline>();
                ReadCommandList(st, '}', group);
                foreach (var g in group)
                {
                    g.InGroup = true;
                    children.Add(g);
                }

                if (st.HeredocLeft)
                {
                    opaque = true;
                }

                stage.Append("{ }");
                continue;
            }

            if (bash && close == '}' && c == '}' && stage.ToString().Trim() == "")
            {
                st.I++;
                if (heredocs.Count > 0)
                {
                    st.HeredocLeft = true;
                    opaque = true;
                }

                if (stages.Count > 0 || opaque)
                {
                    EndPipeline();
                }

                return;
            }

            if (c == '{' && !(st.I > 0 && s[st.I - 1] == '$'))
            {
                opaque = true;
            }

            stage.Append(c);
            st.I++;
        }

        if (close is not null)
        {
            opaque = true; // unterminated substitution
        }

        EndPipeline();
    }

    private static bool IsBlank(StringBuilder text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsWhiteSpace(text[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Every stage of the parse, children included (Get-AllStages).</summary>
    public static IEnumerable<string> AllStages(IEnumerable<ShellPipeline> pipelines)
    {
        foreach (var p in pipelines)
        {
            foreach (var s in p.Stages)
            {
                yield return s;
            }

            foreach (var s in AllStages(p.Children))
            {
                yield return s;
            }
        }
    }

    /// <summary>Every pipeline of the parse, children included (Get-AllPipelines).</summary>
    public static IEnumerable<ShellPipeline> AllPipelines(IEnumerable<ShellPipeline> pipelines)
    {
        foreach (var p in pipelines)
        {
            yield return p;
            foreach (var c in AllPipelines(p.Children))
            {
                yield return c;
            }
        }
    }
}

/// <summary>A command nests deeper than <see cref="ShellParser.MaxNesting"/>: it cannot be read before it runs.</summary>
public sealed class ShellNestingException()
    : Exception($"the command nests deeper than {ShellParser.MaxNesting} levels")
{
}
