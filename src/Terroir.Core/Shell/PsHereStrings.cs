using System.Text;
using System.Text.RegularExpressions;
using Terroir.Core.Platform;

namespace Terroir.Core.Shell;

/// <summary>
/// A file written through a PowerShell here-string is data (task 5c): the body of a here-string that
/// is the value of a pure file sink (<c>Set-Content</c>, <c>Add-Content</c>, <c>Out-File -InputObject</c>,
/// <c>New-Item -ItemType File -Value</c>, <c>Set-Item</c>, their aliases) on a file-system path the
/// guard can read is not code, as a quoted Bash heredoc written to a file is not. The rules that read
/// a command as code (remote writes, autonomy, self-protection, egress, destructive-local) read it
/// with such bodies put out; the cmdlet, its path and its options stay. The rules that judge what a
/// file receives (an em dash in a document, a credential) still read the command as written.
/// A here-string that reaches code (piped on, an argument of <c>iex</c>, <c>-Command</c>, a script
/// block, a call operator) is not the value of such a sink and stays code. Any doubt on how
/// PowerShell reads the text (a construct this reader does not follow) leaves the command as it is.
/// </summary>
public static partial class PsIndirection
{
    // What a data body becomes: one plain word, so the here-string is still a value.
    internal const string DataBody = "text";

    private const string MemoKey = "ps.here-string-data";

    // Here-string writes read as data in one command, at most: each is checked against the whole text.
    private const int MaxDataSinks = 64;

    // The pure file sinks, by family: their parameters differ. Not sc: PowerShell 7 has no such alias,
    // sc runs sc.exe (the service control program).
    private static readonly string[] ContentSinks = ["set-content", "add-content", "ac", "set-item", "si"];
    private static readonly string[] OutFileSinks = ["out-file"];
    private static readonly string[] NewItemSinks = ["new-item", "ni"];

    // Options taking a literal value, switches, and the path options, per family (exact names: an
    // abbreviation or another option leaves the body as code).
    private static readonly string[] SinkValueOptions = ["encoding", "erroraction", "ea", "warningaction", "wa"];
    private static readonly string[] SinkSwitches = ["nonewline", "force", "whatif", "verbose", "debug", "confirm"];

    /// <summary>
    /// The command a rule reads as code: for the PowerShell tool, the command with the body of every
    /// here-string written to a file as data put out (<see cref="WithDataHereStrings"/>); any other
    /// tool's command as it is. Computed once per call.
    /// </summary>
    public static string CommandAsCode(Hooks.HookContext context)
    {
        var payload = context.Payload;
        var command = payload.IsShellTool ? payload.Input("command") : "";
        if (payload.ToolName != "PowerShell" || command == "")
        {
            return command;
        }

        if (context.Memo.TryGetValue(MemoKey, out var known) && known is string masked)
        {
            return masked;
        }

        masked = WithDataHereStrings(command);
        context.Memo[MemoKey] = masked;
        return masked;
    }

    /// <summary>
    /// The command with the body of each here-string that is the value of a pure file sink replaced by
    /// one plain word; the command as it is when there is none or when the reading is not sure.
    /// </summary>
    public static string WithDataHereStrings(string command)
    {
        if (!command.Contains("@'", StringComparison.Ordinal) && !command.Contains("@\"", StringComparison.Ordinal))
        {
            return command;
        }

        if (DataBodies(command) is not { Count: > 0 } edits)
        {
            return command;
        }

        var text = new StringBuilder(command.Length);
        var at = 0;
        foreach (var (start, end, with) in edits)
        {
            text.Append(command, at, start - at).Append(with);
            at = end;
        }

        // A command that can define a command (an alias or a function named like a sink, an import, a
        // dot-sourced script, Invoke-Expression, a drive, the search path: ruling D-b's signals) may
        // have made the sink something else: nothing is put out. Read on the text with the bodies put
        // out, so words written in a file are no signal.
        var masked = text.Append(command, at, command.Length - at).ToString();
        var signals = Signals(masked, QuotedMask(masked));
        return signals.FirstEnd != int.MaxValue || signals.SearchEnd != int.MaxValue || Ps.RxMatch(masked, DotSource).Success ||
            signals.Named.Any(n => ContentSinks.Contains(n, StringComparer.OrdinalIgnoreCase) || OutFileSinks.Contains(n, StringComparer.OrdinalIgnoreCase) || NewItemSinks.Contains(n, StringComparer.OrdinalIgnoreCase))
            ? command
            : masked;
    }

    // A script dot-sourced (its functions stay in the session): a dot then a blank, not after a word,
    // a dot or a closing bracket (member access, a range); . ./x and . .\x included (round 1, C4).
    private const string DotSource = @"(?<![\w.\])}$])\.[ \t]+\S";

    // The bodies (start, end) of the here-strings written as data, in order; null when the text holds
    // something this reader does not follow (then nothing is put out). One pass, left to right, with
    // a stack of the open double-quoted strings (") and brackets (( a grouping, $ a subexpression or
    // an array, { a block): a sink counts only where PowerShell reads code, never inside a string or
    // a comment.
    private static List<(int Start, int End, string With)>? DataBodies(string s)
    {
        // A carriage return alone ends a line for PowerShell, so a closer may follow it; this reader
        // takes only a line feed as a line end. Nothing is put out.
        for (var k = s.IndexOf('\r'); k >= 0; k = s.IndexOf('\r', k + 1))
        {
            if (k + 1 >= s.Length || s[k + 1] != '\n')
            {
                return null;
            }
        }

        // Typographic quotes are quotes to PowerShell (after an @ they open a here-string, before one at
        // a line start they close it), which this reader does not follow: next to an @, nothing is put
        // out. Elsewhere in code or a string they stop the reading below; in a body or a comment they
        // are text.
        for (var k = s.AsSpan().IndexOfAny(TypographicQuotes); k >= 0; k = s.AsSpan(k + 1).IndexOfAny(TypographicQuotes) is var d and >= 0 ? k + 1 + d : -1)
        {
            if ((k > 0 && s[k - 1] == '@') || (k + 1 < s.Length && s[k + 1] == '@'))
            {
                return null;
            }
        }

        var sinks = new List<(int Start, int End, int At, int StatementEnd, string? Name, string? Variable, string? Literal)>();
        var stack = new List<char>();
        var n = s.Length;
        var i = 0;
        while (i < n)
        {
            if ((i & 0xFFF) == 0)
            {
                Deadline.ThrowIfExpired();
            }

            var c = s[i];
            var next = i + 1 < n ? s[i + 1] : '\0';
            if (TypographicQuotes.Contains(c) && !(stack.Count > 0 && stack[^1] == '"' && c is '\u2018' or '\u2019' or '\u201A' or '\u201B'))
            {
                // A typographic quote in code, or a typographic double quote in a string: not followed.
                return null;
            }

            if (stack.Count > 0 && stack[^1] == '"')
            {
                // Inside a double-quoted string: an escape, the end, a subexpression (code), a braced name.
                if (c == '`')
                {
                    i += 2;
                }
                else if (c == '"')
                {
                    if (next == '"')
                    {
                        i += 2;
                    }
                    else
                    {
                        stack.RemoveAt(stack.Count - 1);
                        i++;
                    }
                }
                else if (c == '$' && next == '(')
                {
                    stack.Add('$');
                    i += 2;
                }
                else if (c == '$' && next == '{')
                {
                    var close = BracedNameEnd(s, i + 1);
                    if (close < 0)
                    {
                        return null;
                    }

                    i = close + 1;
                }
                else
                {
                    i++;
                }

                continue;
            }

            switch (c)
            {
                case '`':
                    i += 2;
                    continue;
                case '\'':
                {
                    var close = SingleQuoteEnd(s, i);
                    if (close < 0)
                    {
                        return null;
                    }

                    i = close + 1;
                    continue;
                }

                case '"':
                    stack.Add('"');
                    i++;
                    continue;
                case '-' when s.AsSpan(i).StartsWith("--%"):
                    // A verbatim argument: quoting is off to the end of the line. Not followed.
                    return null;
                case '(' or '{':
                    // A subexpression or an array (statements) apart from a grouping (one pipeline).
                    stack.Add(c == '(' && i > 0 && s[i - 1] == '@' ? '$' : c);
                    i++;
                    continue;
                case ')' or '}':
                    if (stack.Count == 0 || (c == ')' ? stack[^1] is not ('(' or '$') : stack[^1] != '{'))
                    {
                        return null;
                    }

                    stack.RemoveAt(stack.Count - 1);
                    i++;
                    continue;
                case '$' when next == '{':
                {
                    var close = BracedNameEnd(s, i + 1);
                    if (close < 0)
                    {
                        return null;
                    }

                    i = close + 1;
                    continue;
                }

                case '$' when next == '(':
                    stack.Add('$');
                    i += 2;
                    continue;
                case '@' when next is '\'' or '"':
                {
                    // A here-string anywhere else: its body is skipped whole (it is not read as data).
                    if (HereString(s, i) is not { } here || here.Unsure)
                    {
                        return null;
                    }

                    i = here.End;
                    continue;
                }

                case '#':
                case '<' when next == '#':
                {
                    // A comment starts a word; elsewhere a # is part of the word. Where it is not sure
                    // which, nothing is put out.
                    if (!AfterBlank(s, i))
                    {
                        if (c == '#' && i > 0 && IsWordChar(s[i - 1]))
                        {
                            i++;
                            continue;
                        }

                        return null;
                    }

                    if (c == '#')
                    {
                        var eol = s.IndexOf('\n', i);
                        i = eol < 0 ? n : eol;
                    }
                    else
                    {
                        var end = s.IndexOf("#>", i + 2, StringComparison.Ordinal);
                        i = end < 0 ? n : end + 2;
                    }

                    continue;
                }
            }

            // A sink right inside a grouping (one pipeline, its value used) is not read as a write.
            if ((i == 0 || !IsWordChar(s[i - 1])) && char.IsAsciiLetter(c) && !(stack.Count > 0 && stack[^1] == '(') &&
                SinkAt(s, i) is { } sink && StatementStart(s, i))
            {
                if (SinkBody(s, i, sink) is { } body)
                {
                    sinks.Add((body.Start, body.End, i, body.StatementEnd, body.Name, body.Variable, body.Literal));
                    if (sinks.Count > MaxDataSinks)
                    {
                        return null;
                    }

                    i = body.Next;
                    continue;
                }
            }

            i++;
        }

        if (stack.Count > 0)
        {
            return null;
        }

        if (sinks.Count == 0)
        {
            return [];
        }

        // A variable path resolves on the text with the write bodies put out (same length, so the
        // places stay): words in a body neither set nor change a variable (round 2, N2).
        var blanked = new StringBuilder(s);
        foreach (var w in sinks)
        {
            for (var k = w.Start; k < w.End; k++)
            {
                blanked[k] = ' ';
            }
        }

        var facts = new SinkFacts(blanked.ToString());

        // The target first (ruling of round 2): a body is data only when the file it writes is one with
        // a data extension (a document, a configuration, source code that no shell runs). A script or
        // a launcher, a file with no extension, a path that does not resolve: its body stays code.
        var data = new List<(int Start, int End, int At, int StatementEnd, string Path, string Resolved, string? Variable)>();
        var spelled = new List<(int Start, int End, string With)>();
        foreach (var w in sinks)
        {
            var resolved = w.Literal ?? (w.Variable is { } v && facts.Value(v, w.At) is { } value && FileSystemPath(value) ? value : null);
            if (resolved is null)
            {
                continue;
            }

            // A path read through a variable is written out as the literal it holds, whether the body
            // is data or code, so the rules that judge the target see it (ruling C1).
            if (w.Variable is { } name)
            {
                spelled.AddRange(Spelled(s, w.At, w.Start, w.End, w.StatementEnd, name, resolved));
            }

            if (w.Start < w.End && DataLike(w.Name ?? resolved))
            {
                data.Add((w.Start, w.End, w.At, w.StatementEnd, w.Name ?? resolved, resolved, w.Variable));
            }
        }

        // The whole command (ruling of round 5): the bodies are data only when everything outside the
        // data writes is a plain read, a literal text written out, the literal assignment of a write's
        // path variable (fix D) or a comment. Any other statement (a build, a test, git, a move, a
        // call, a write that is not one of these) leaves every body code, as the guard read it before.
        var outside = new StringBuilder();
        var after = 0;
        foreach (var w in data)
        {
            outside.Append(s, after, w.At - after).Append('\n');
            after = w.StatementEnd;
        }

        var rest = outside.Append(s, after, s.Length - after).ToString();
        if (data.Count == 0 || !OnlyPlainReads(rest, data.Select(w => w.Variable)))
        {
            return spelled;
        }

        return [.. data.Select(w => (w.Start, w.End, DataBody)).Concat(spelled).OrderBy(e => e.Item1)];
    }

    // The $name words of a write statement (outside its body) with the literal the variable holds.
    private static IEnumerable<(int Start, int End, string With)> Spelled(string s, int at, int start, int end, int statementEnd, string name, string literal)
    {
        var spelled = "$" + name;
        foreach (var (from, to) in new[] { (at, start), (end, statementEnd) })
        {
            for (var k = s.IndexOf(spelled, from, StringComparison.OrdinalIgnoreCase); k >= 0 && k + spelled.Length <= to; k = s.IndexOf(spelled, k + 1, StringComparison.OrdinalIgnoreCase))
            {
                if (k + spelled.Length >= s.Length || !(char.IsLetterOrDigit(s[k + spelled.Length]) || s[k + spelled.Length] == '_'))
                {
                    yield return (k, k + spelled.Length, "'" + literal.Replace("'", "''", StringComparison.Ordinal) + "'");
                }
            }
        }
    }

    // True when the text outside the data writes holds only plain statements: a read (Get-Content,
    // Test-Path, Get-ChildItem, Get-Item, Resolve-Path and their aliases) piped into nothing but
    // Out-Host, a Format cmdlet or Select-Object -First/-Last; Write-Host or Write-Output of literal
    // text; a literal assignment of a write's path variable; a comment. Words hold no variable, no
    // subexpression, no script block, no call operator. Longer text is not read: it is code.
    private static bool OnlyPlainReads(string rest, IEnumerable<string?> variables)
    {
        if (rest.Length > MaxPlainText)
        {
            return false;
        }

        var m = Ps.RxMatch(rest, PlainCommand);
        if (!m.Success)
        {
            return false;
        }

        var names = variables.OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return m.Groups["v"].Captures.All(v => names.Contains(v.Value));
    }

    private const int MaxPlainText = 64 * 1024;

    private const string PlainWord = @"(?>'[^'\r\n]*'|""[^""$`\r\n]*""|[^\s;|&$`'""(){}\[\]@<>,#*?]+)";

    private const string PlainArgs = "(?>(?:[ \\t]+" + PlainWord + ")*)";

    private const string PlainStatement =
        @"(?>[ \t]*(?:(?:" +
        @"(?:Get-Content|gc|cat|type|Test-Path|Get-ChildItem|gci|ls|dir|Get-Item|gi|Resolve-Path|rvpa)(?![\w-])" + PlainArgs +
        @"(?:[ \t]*\|[ \t]*(?:Out-Host|oh|Format-(?:Table|List|Wide|Custom)|ft|fl|fw|fc|(?:Select-Object|select)[ \t]+-(?:First|Last)[ \t]+\d+)(?![\w-])" + PlainArgs + ")*" +
        @"|(?:Write-Host|Write-Output|echo)(?![\w-])" + PlainArgs +
        @"|\$(?<v>\w+)[ \t]*=[ \t]*(?:'[^'\r\n]*'|""[^""$`\r\n]*"")" +
        @")[ \t]*)?(?:\#[^\r\n]*|<\#(?:(?!\#>)[\s\S])*\#>)?[ \t]*)";

    private const string PlainCommand = @"(?i)\A" + PlainStatement + @"(?:[;\r\n]" + PlainStatement + @")*\z";

    // A file whose content no shell or script host runs: a document, a configuration, a data file,
    // source code built by its own toolchain (ruling of round 2). Anything else is code.
    private static bool DataLike(string path)
    {
        var leaf = path[(path.LastIndexOfAny(['/', '\\']) + 1)..].TrimEnd('.', ' ');
        var dot = leaf.LastIndexOf('.');
        return dot > 0 && DataExtensions.Contains(leaf[dot..]);
    }

    private static readonly HashSet<string> DataExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".markdown", ".txt", ".rst", ".adoc", ".json", ".yaml", ".yml", ".toml", ".xml", ".csproj", ".fsproj", ".props", ".targets",
        ".sln", ".slnx", ".config", ".ini", ".editorconfig", ".html", ".htm", ".css", ".scss", ".cs", ".fs", ".vb", ".java", ".kt", ".go", ".rs",
        ".ts", ".tsx", ".jsx", ".c", ".h", ".cpp", ".hpp", ".sql", ".csv", ".svg",
    };

    private static readonly System.Buffers.SearchValues<char> TypographicQuotes =
        System.Buffers.SearchValues.Create("\u2018\u2019\u201A\u201B\u201C\u201D\u201E");

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or '\\' or '/' or ':';

    // Only blanks (or nothing) before `at` on its line, or a ; or a space: where a # opens a comment for sure.
    private static bool AfterBlank(string s, int at) => at == 0 || s[at - 1] is ' ' or '\t' or '\r' or '\n' or ';';

    // The index of the } closing a braced variable name whose { is at `open` (a backtick escapes); -1 if none.
    private static int BracedNameEnd(string s, int open)
    {
        for (var j = open + 1; j < s.Length; j++)
        {
            if (s[j] == '`')
            {
                j++;
            }
            else if (s[j] == '}')
            {
                return j;
            }
        }

        return -1;
    }

    // The index of the quote closing the single-quoted string at `open` ('' is a quote inside); -1 if none.
    // A typographic single quote ends the string too, which this reader does not follow: -1.
    private static int SingleQuoteEnd(string s, int open)
    {
        for (var j = open + 1; j < s.Length; j++)
        {
            if (s[j] is '\u2018' or '\u2019' or '\u201A' or '\u201B')
            {
                return -1;
            }

            if (s[j] == '\'')
            {
                if (j + 1 < s.Length && s[j + 1] == '\'')
                {
                    j++;
                    continue;
                }

                return j;
            }
        }

        return -1;
    }

    // A here-string opened at `at`: where its body starts and ends (before the line break of its
    // closing line), and the index after its closer. Null when no here-string opens there (the opener
    // does not end its line) or none closes. Unsure when a double-quoted body holds a subexpression or
    // a braced name: PowerShell reads code in it, which could hide the closer.
    private static (int Start, int End, int Next, bool Plain, bool Unsure)? HereStringAt(string s, int at)
    {
        if (HereStringClose(s, at) is not (var eol, var close))
        {
            return null;
        }

        var q = s[at + 1];
        var start = Math.Min(eol + 1, close);
        var body = s.AsSpan(start, close - start);
        var plain = q == '\'' || body.IndexOfAny('$', '`') < 0;
        var unsure = q == '"' && (body.IndexOf("$(", StringComparison.Ordinal) >= 0 || body.IndexOf("${", StringComparison.Ordinal) >= 0);
        return (start, close, close + 3, plain, unsure);
    }

    /// <summary>
    /// The here-string opened at <paramref name="at"/> (<c>@'</c> or <c>@"</c> ending its line): the index of
    /// its opening line break and of the line break before its closer (<c>'@</c> or <c>"@</c> at a line
    /// start). Null when no here-string opens there or none closes. The closers of a text are found once
    /// (one pass per kind), so a reader that meets many openers stays linear.
    /// </summary>
    internal static (int Eol, int Close)? HereStringClose(string s, int at)
    {
        if (at + 1 >= s.Length || s[at] != '@' || s[at + 1] is not ('\'' or '"'))
        {
            return null;
        }

        var eol = at + 2;
        while (eol < s.Length && s[eol] is ' ' or '\t' or '\r')
        {
            eol++;
        }

        if (eol >= s.Length || s[eol] != '\n')
        {
            return null;
        }

        var closers = Closers.GetValue(s, static text => [Find(text, "\n'@"), Find(text, "\n\"@")])[s[at + 1] == '\'' ? 0 : 1];
        var k = Array.BinarySearch(closers, eol);
        k = k < 0 ? ~k : k;
        return k < closers.Length ? (eol, closers[k]) : null;

        static int[] Find(string text, string marker)
        {
            var found = new List<int>();
            for (var i = text.IndexOf(marker, StringComparison.Ordinal); i >= 0; i = text.IndexOf(marker, i + 1, StringComparison.Ordinal))
            {
                found.Add(i);
            }

            return [.. found];
        }
    }

    // The closers of each kind in a text, by the text's identity (weak keys: collected with the text).
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<string, int[][]> Closers = new();

    private static (int End, bool Unsure)? HereString(string s, int at) =>
        HereStringAt(s, at) is { } h ? (h.Next, h.Unsure) : null;

    // The sink whose name starts at `at`, followed by a blank; null otherwise.
    private static string? SinkAt(string s, int at)
    {
        var end = at;
        while (end < s.Length && (char.IsAsciiLetter(s[end]) || s[end] == '-'))
        {
            end++;
        }

        if (end >= s.Length || s[end] is not (' ' or '\t'))
        {
            return null;
        }

        var name = s[at..end].ToLowerInvariant();
        return ContentSinks.Contains(name) || OutFileSinks.Contains(name) || NewItemSinks.Contains(name) ? name : null;
    }

    // True when the word at `at` starts a statement or a pipeline stage: the text's start, after ;,
    // {, |, && or ||, or on a new line whose line before ends a statement (not an operator that
    // carries on to the next line, not a backtick). After a call operator, a dot, an opening
    // parenthesis, an assignment or any other word it is an argument: not a sink.
    private static bool StatementStart(string s, int at)
    {
        var j = at - 1;
        while (j >= 0 && s[j] is ' ' or '\t')
        {
            j--;
        }

        if (j < 0)
        {
            return true;
        }

        switch (s[j])
        {
            case ';' or '{':
                return true;
            case '&':
                return j > 0 && s[j - 1] == '&';
            case '|':
                return true;
            case '\n' or '\r':
                break;
            default:
                return false;
        }

        // A new line: the last character of the text before it (blank lines skipped).
        while (j >= 0 && char.IsWhiteSpace(s[j]))
        {
            j--;
        }

        if (j < 0)
        {
            return true;
        }

        var last = s[j];
        // A block comment's end (#>) ends nothing it continues.
        return char.IsLetterOrDigit(last) || last is '_' or '\'' or '"' or ')' or ']' or '}' or '@' or ';' or '{' ||
            (last == '>' && j > 0 && s[j - 1] == '#') ||
            (last is '&' or '|' && j > 0 && s[j - 1] == last);
    }

    // A variable changed otherwise than by a plain assignment, anywhere in the command.
    private const string VariableMutation =
        @"(?i)(?<![\w$-])(?:Get-Variable|gv|Set-Variable|sv|New-Variable|nv|Clear-Variable|clv|Remove-Variable|rv)(?![\w-])|\.Value\s*=(?!=)|\[ref\]|PSVariable|\$ExecutionContext|(?<![\w$])-(?:OutVariable|ov|PipelineVariable|pv|ErrorVariable|ev|WarningVariable|wv|InformationVariable|iv)(?![\w-])|variable:|\bforeach\b";

    // What the sink facts need from the whole command: the variables it sets to a literal, and where each is first set.
    private sealed class SinkFacts(string command)
    {
        private Dictionary<string, string?>? _values;

        private Dictionary<string, List<Match>>? _byName;

        // The assignments of each variable, by name, in order: found once.
        private List<Match> Set(string name)
        {
            if (_byName is null)
            {
                _byName = new Dictionary<string, List<Match>>(StringComparer.OrdinalIgnoreCase);
                foreach (Match m in Ps.RxMatches(command, Assignment))
                {
                    var key = m.Groups["name"].Value;
                    if (!_byName.TryGetValue(key, out var list))
                    {
                        _byName[key] = list = [];
                    }

                    list.Add(m);
                }
            }

            return _byName.TryGetValue(name, out var found) ? found : [];
        }

        private bool? _mutates;

        // The literal a variable holds when the sink at `at` runs: set once, before it, to one literal,
        // in a command that changes no variable any other way (ruling C3: Get-Variable, Set-Variable,
        // .Value =, [ref], a PSVariable, the engine, a common variable parameter, the variable drive).
        public string? Value(string name, int at)
        {
            _values ??= VariableValues(command);
            _mutates ??= Ps.RxMatch(command, VariableMutation).Success;
            var set = Set(name);
            return _mutates == false && set.Count == 1 && set[0].Groups["op"].Value == "=" && set[0].Index < at &&
                _values.TryGetValue(name, out var value) ? value : null;
        }

        // The statements that set a variable (from its name to the end of the value), in order.
        public List<(int Start, int End)> Assignments(string name) =>
            Set(name).Select(m => (m.Index, m.Index + m.Length + (StatementRest(command, m.Index + m.Length, MaxCallText)?.Length ?? 0))).ToList();
    }

    // One word of a sink's statement.
    private enum SinkWord
    {
        Literal,
        Variable,
        Option,
        HereString,
    }

    // The data body of the sink call at `at`: the here-string bound to its value, when every word of
    // the statement is one this reader binds for sure and the path is a file-system path it can read.
    // Null otherwise (the command is then read as written).
    private static (int Start, int End, int Next, int StatementEnd, string? Name, string? Variable, string? Literal)? SinkBody(string s, int at, string sink)
    {
        var n = s.Length;
        var pos = at + sink.Length;
        var words = new List<(SinkWord Kind, string Text, string? Option)>();
        (int Start, int End, int Next)? body = null;
        while (true)
        {
            while (pos < n && s[pos] is ' ' or '\t')
            {
                pos++;
            }

            // The statement ends at a line end, a ;, a closing brace, && or ||, or a comment after a blank.
            if (pos >= n || s[pos] is '\n' or '\r' or ';' or '}' || (s[pos] is '&' or '|' && pos + 1 < n && s[pos + 1] == s[pos]) ||
                (s[pos] == '#' && s[pos - 1] is ' ' or '\t'))
            {
                break;
            }

            var c = s[pos];
            SinkWord kind;
            string text;
            string? option = null;
            if (c == '@' && pos + 1 < n && s[pos + 1] is '\'' or '"')
            {
                if (body is not null || HereStringAt(s, pos) is not { } here || !here.Plain || here.Unsure)
                {
                    return null;
                }

                body = (here.Start, here.End, here.Next);
                kind = SinkWord.HereString;
                text = "";
                pos = here.Next;
            }
            else if (c == '\'')
            {
                var close = SingleQuoteEnd(s, pos);
                if (close < 0)
                {
                    return null;
                }

                kind = SinkWord.Literal;
                text = s[(pos + 1)..close].Replace("''", "'", StringComparison.Ordinal);
                pos = close + 1;
            }
            else if (c == '"')
            {
                var close = pos + 1;
                while (close < n && s[close] is not ('"' or '$' or '`'))
                {
                    close++;
                }

                if (close >= n || s[close] != '"' || (close + 1 < n && s[close + 1] == '"'))
                {
                    return null;
                }

                kind = SinkWord.Literal;
                text = s[(pos + 1)..close];
                pos = close + 1;
            }
            else if (c == '$')
            {
                var end = pos + 1;
                while (end < n && (char.IsAsciiLetterOrDigit(s[end]) || s[end] == '_'))
                {
                    end++;
                }

                if (end == pos + 1)
                {
                    return null;
                }

                kind = SinkWord.Variable;
                text = s[(pos + 1)..end];
                pos = end;
            }
            else if (c == '-' && pos + 1 < n && char.IsAsciiLetter(s[pos + 1]))
            {
                var end = pos + 1;
                while (end < n && char.IsAsciiLetter(s[end]))
                {
                    end++;
                }

                kind = SinkWord.Option;
                option = s[(pos + 1)..end].ToLowerInvariant();
                text = "";
                pos = end;
                if (pos < n && s[pos] == ':')
                {
                    // An attached value: only $true or $false (a switch set explicitly).
                    var value = pos + 1;
                    while (value < n && (char.IsAsciiLetter(s[value]) || s[value] == '$'))
                    {
                        value++;
                    }

                    text = s[(pos + 1)..value].ToLowerInvariant();
                    if (text is not ("$true" or "$false"))
                    {
                        return null;
                    }

                    pos = value;
                }
            }
            else
            {
                var end = pos;
                while (end < n && (char.IsLetterOrDigit(s[end]) || s[end] is '_' or '-' or '.' or '\\' or '/' or ':' or '~' or '+' or '='))
                {
                    end++;
                }

                if (end == pos || s[pos] == '-')
                {
                    return null;
                }

                kind = SinkWord.Literal;
                text = s[pos..end];
                pos = end;
            }

            // Each word ends at a blank or at the statement's end: a word glued to another is not read.
            if (pos < n && s[pos] is not (' ' or '\t' or '\r' or '\n' or ';' or '}') && !(s[pos] is '&' or '|' && pos + 1 < n && s[pos + 1] == s[pos]))
            {
                return null;
            }

            words.Add((kind, text, option));
        }

        return body is { } found && Binds(sink, words) is { } bound ? (found.Start, found.End, found.Next, pos, bound.Name, bound.Variable, bound.Literal) : null;
    }

    // True when the words bind as a write of the here-string to a file-system path the guard reads: the
    // here-string is the value, the path one literal (or a variable set to one before the sink), and
    // every option is one the sink family takes with a literal value.
    private static (string? Name, string? Variable, string? Literal)? Binds(string sink, List<(SinkWord Kind, string Text, string? Option)> words)
    {
        var content = ContentSinks.Contains(sink);
        var outFile = OutFileSinks.Contains(sink);
        string[] pathOptions = outFile ? ["filepath", "path", "literalpath", "lp", "pspath"] : ["path", "literalpath", "lp", "pspath"];
        var valueOption = outFile ? "inputobject" : "value";
        var paths = new List<(SinkWord Kind, string Text)>();
        var positional = new List<(SinkWord Kind, string Text)>();
        var hereBound = false;
        string? itemType = null;
        string? name = null;
        for (var i = 0; i < words.Count; i++)
        {
            var (kind, text, option) = words[i];
            if (kind != SinkWord.Option)
            {
                positional.Add((kind, text));
                continue;
            }

            if (SinkSwitches.Contains(option) || (outFile && option is "append" or "noclobber"))
            {
                continue;
            }

            // Every other option takes the next word as its value.
            if (text != "" || i + 1 >= words.Count || words[i + 1].Kind == SinkWord.Option)
            {
                return null;
            }

            var (valueKind, value, _) = words[++i];
            if (option == valueOption)
            {
                if (valueKind != SinkWord.HereString || hereBound)
                {
                    return null;
                }

                hereBound = true;
            }
            else if (pathOptions.Contains(option))
            {
                paths.Add((valueKind, value));
            }
            else if (valueKind == SinkWord.HereString)
            {
                return null;
            }
            else if (!content && !outFile && option is "itemtype" or "type")
            {
                itemType = valueKind == SinkWord.Literal ? value : "";
            }
            else if (!content && !outFile && option == "name" && valueKind == SinkWord.Literal)
            {
                name = value;
            }
            else if (!(SinkValueOptions.Contains(option) || (outFile && option == "width") || (content && option == "stream")) || valueKind != SinkWord.Literal)
            {
                return null;
            }
        }

        // Positional words bind to the path, then (Set-Content, Add-Content, Set-Item) to the value.
        var p = 0;
        if (paths.Count == 0 && p < positional.Count)
        {
            paths.Add(positional[p++]);
        }

        if (content && !hereBound && p < positional.Count && positional[p].Kind == SinkWord.HereString)
        {
            hereBound = true;
            p++;
        }

        if (!hereBound || p < positional.Count || paths.Count != 1)
        {
            return null;
        }

        if (NewItemSinks.Contains(sink) && !string.Equals(itemType, "file", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // A variable path is resolved once every write is known, on the text with their bodies put out.
        return paths[0].Kind switch
        {
            _ when name is not null && !(FileSystemPath(name) && name.IndexOfAny([':', '\\', '/']) < 0) => null,
            SinkWord.Literal when FileSystemPath(paths[0].Text) => (name, null, paths[0].Text),
            SinkWord.Variable => (name, paths[0].Text, null),
            _ => null,
        };
    }

    // A path the file-system provider reads, written out: not empty, no wildcard, no drive other than
    // a letter (alias:, function:, env:, a provider-qualified path), no variable.
    private static bool FileSystemPath(string path)
    {
        if (path.Trim().Length == 0 || path.IndexOfAny(['*', '?', '[', ']', '$', '`', '\n', '\r']) >= 0)
        {
            return false;
        }

        var colon = path.IndexOf(':');
        return colon < 0 || (colon == 1 && char.IsAsciiLetter(path[0]) && path.IndexOf(':', 2) < 0);
    }
}
