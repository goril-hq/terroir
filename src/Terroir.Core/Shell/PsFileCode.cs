using System.Text;
using System.Text.RegularExpressions;

namespace Terroir.Core.Shell;

/// <summary>
/// Code a command takes from a script file on disk and runs (gate of 2026-12-18, the user's ruling):
/// <c>iex $t.Substring($i, $j - $i)</c> after <c>$t = Get-Content -Raw x.ps1</c>, or
/// <c>. ([scriptblock]::Create($m.Value))</c> after a regex match or an AST lookup on the file. When
/// every text that reaches the run comes from files read by a path the guard reads, through steps
/// that only cut a piece out (Substring, a regex match's value, an AST extent, an indexed split),
/// the run is read as a dot-source of each whole file: the file is the code the guard judges. A
/// replacement, a concatenation, a join, a format or any text the command writes refuses the
/// reading (the run stays code built at run time). The known gap (docs/known-gaps.md): a cut can
/// start inside a quoted string of the file, so a piece can run what the whole file holds as text.
/// </summary>
public static partial class PsIndirection
{
    // Invoke-Expression in a call position; its text is the rest of the statement.
    private const string InvokeExpressionCall = @"(?i)(?:^|(?<=[;|{(\r\n]\s*)|(?<=^\s+))(?:Invoke-Expression|iex)(?![\w-])";

    // A script block made from a text and run at once: . ([scriptblock]::Create(...)) or & (...).
    private const string CreateRun = @"(?i)(?<op>[.&])\s*\(\s*\[(?:System\.Management\.Automation\.)?scriptblock\]::Create\(";

    // The reads of a whole file, as the value of an assignment or inline.
    private const string ContentRead = @"(?i)^\(?\s*(?:Get-Content|gc)\s+(?<words>[^()|;\r\n]*)\)?$";
    private const string AllTextRead = @"(?i)^\(?\s*\[(?:System\.)?IO\.File\]::ReadAllText\(\s*(?<path>[^,()]+?)\s*(?:,[^()]*)?\)\)?$";
    private const string ParseFileRead =
        @"(?i)^\[(?:System\.)?Management\.Automation\.Language\.Parser\]::ParseFile\(\s*(?<path>[^,()]+?)\s*,\s*\[ref\]\s*\$\w+\s*,\s*\[ref\]\s*\$\w+\s*\)$";
    private const string InlineContentRead = @"(?i)\(\s*(?:Get-Content|gc)\s+[^()|;\r\n]*\)|\[(?:System\.)?IO\.File\]::ReadAllText\([^()]*\)";

    // Steps that make text rather than cut it: refused.
    private const string TextMaking =
        @"(?i)-[ic]?(?:replace|join|f)\b|\.(?:Replace|Insert|Remove|PadLeft|PadRight|Trim\w*|ToUpper\w*|ToLower\w*|Normalize|Concat)\s*\(|::\s*(?:Concat|Format|Join|Matches)\b|\+|@['""(]|\$\(|""[^""]*[$`][^""]*""|\.Matches\s*\(";

    // A variable named in a piece of code; the automatic ones the reading allows.
    private const string NamedVariable = @"(?i)\$(?:(?:script|global|local|private):)?(?<name>\w+)";
    private static readonly string[] AllowedAutomatic = ["null", "true", "false", "args", "_", "PSItem"];

    private const int MaxFileCodeDepth = 8;

    // The command with each run of code taken from files put as a dot-source of those files; the
    // command itself when none is read.
    private static string FileCode(string command)
    {
        if (command.IndexOf("iex", StringComparison.OrdinalIgnoreCase) < 0 &&
            command.IndexOf("Invoke-Expression", StringComparison.OrdinalIgnoreCase) < 0 &&
            command.IndexOf("scriptblock", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return command;
        }

        if (_lastFileCode is { } memo && string.Equals(memo.Command, command, StringComparison.Ordinal))
        {
            return memo.Read;
        }

        var quoted = QuotedMask(command);
        var values = VariableValues(command);
        var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        VariableValues(command, touched);
        var edits = new List<(int At, int Length, string With)>();
        foreach (Match m in Ps.RxMatches(command, InvokeExpressionCall))
        {
            if (quoted[m.Index] || StatementRest(command, m.Index + m.Length, MaxCallText) is not { } rest)
            {
                continue;
            }

            var words = Words(rest);
            if (words.Count > 0 && words[0].Equals("-Command", StringComparison.OrdinalIgnoreCase))
            {
                words.RemoveAt(0);
            }

            var files = new List<string>();
            if (words.Count == 1 && CodeFiles(words[0], command, values, touched, files, 0) && files.Count > 0)
            {
                var length = command.IndexOf(words[0], m.Index + m.Length, StringComparison.Ordinal) + words[0].Length - m.Index;
                edits.Add((m.Index, length, DotSources([.. files.Distinct(StringComparer.OrdinalIgnoreCase)])));
            }
        }

        foreach (Match m in Ps.RxMatches(command, CreateRun))
        {
            var outer = command.IndexOf('(', m.Index);
            var inner = m.Index + m.Length - 1;
            var innerClose = Closing(command, inner);
            var outerClose = Closing(command, outer);
            if (quoted[m.Index] || innerClose < 0 || outerClose < 0 || command[(innerClose + 1)..outerClose].Trim().Length > 0)
            {
                continue;
            }

            var files = new List<string>();
            if (CodeFiles(command[(inner + 1)..innerClose], command, values, touched, files, 0) && files.Count > 0)
            {
                files = [.. files.Distinct(StringComparer.OrdinalIgnoreCase)];
                edits.Add((outer, outerClose + 1 - outer, files.Count == 1 ? Quoted(files[0]) : "{ " + DotSources(files) + " }"));
            }
        }

        var read = Apply(command, edits);
        _lastFileCode = new FileCodeMemo(command, read);
        return read;
    }

    private sealed record FileCodeMemo(string Command, string Read);

    private static FileCodeMemo? _lastFileCode;

    private static string DotSources(List<string> files) => string.Join("; ", files.Select(f => ". " + Quoted(f)));

    // Whether every text in `expression` comes from whole files read by a path the guard reads,
    // through steps that only cut; those files are added to `files`.
    private static bool CodeFiles(string expression, string command, Dictionary<string, string?> values, HashSet<string> touched,
        List<string> files, int depth)
    {
        var text = expression.Trim();
        if (depth > MaxFileCodeDepth || text.Length == 0)
        {
            return false;
        }

        // A whole read, alone.
        if (FileRead(text, values) is { } path)
        {
            files.Add(path);
            return true;
        }

        // Whole reads inline (in parentheses), then what is left is checked.
        var reads = 0;
        foreach (Match r in Ps.RxMatches(text, InlineContentRead))
        {
            if (FileRead(r.Value, values) is not { } inline)
            {
                return false;
            }

            files.Add(inline);
            reads++;
        }

        if (reads > 0)
        {
            text = Ps.Replace(text, InlineContentRead, "$$read");
        }

        if (SplitTopLevel(text).Count > 1 || Ps.Match(text, TextMaking) || !SplitsIndexed(text) || !ListsNarrowed(text))
        {
            return false;
        }

        // A $ in single-quoted text is a character (a double-quoted one is refused above).
        var named = 0;
        var quoted = QuotedMask(text);
        foreach (Match v in Ps.RxMatches(text, NamedVariable))
        {
            if (quoted[v.Index])
            {
                continue;
            }

            var name = v.Groups["name"].Value;
            if (name == "read" && reads > 0 || AllowedAutomatic.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            named++;
            if (touched.Contains(name) || Assigned(command, name) is not { } source)
            {
                return false;
            }

            if (Ps.CMatch(source.Trim(), @"^-?\d+$"))
            {
                continue;
            }

            if (!CodeFiles(source, command, values, touched, files, depth + 1))
            {
                return false;
            }
        }

        return reads > 0 || named > 0;
    }

    // The value of the one plain assignment of a variable; null when it is assigned otherwise or more than once.
    private static string? Assigned(string command, string name)
    {
        string? source = null;
        var count = 0;
        foreach (Match m in Assignments(command))
        {
            if (m.Groups["name"].Value.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                count++;
                source = m.Groups["op"].Value == "=" ? StatementRest(command, m.Index + m.Length, MaxCallText) : null;
            }
        }

        return count == 1 ? source : null;
    }

    // The path of a read of a whole file: Get-Content -Raw, ReadAllText, the parser's ParseFile.
    private static string? FileRead(string text, Dictionary<string, string?> values)
    {
        if (Ps.RxMatch(text, AllTextRead) is { Success: true } all)
        {
            return Path(all.Groups["path"].Value);
        }

        if (Ps.RxMatch(text, ParseFileRead) is { Success: true } parse)
        {
            return Path(parse.Groups["path"].Value);
        }

        if (Ps.RxMatch(text, ContentRead) is not { Success: true } content)
        {
            return null;
        }

        // -Raw is required: lines joined back by a blank are not the file.
        string? path = null;
        var raw = false;
        var words = Words(content.Groups["words"].Value);
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i].ToLowerInvariant();
            if (w == "-raw")
            {
                raw = true;
            }
            else if (w is "-path" or "-literalpath" or "-lp")
            {
                path = i + 1 < words.Count ? words[++i] : null;
            }
            else if (w is "-encoding")
            {
                i++;
            }
            else if (w.StartsWith('-') || path is not null)
            {
                return null;
            }
            else
            {
                path = words[i];
            }
        }

        return raw && path is not null ? Path(path) : null;

        string? Path(string word) => ResolvedWord(word.Trim(), values) is { Length: > 0 } p && p.IndexOf('$') < 0 ? p : null;
    }

    // Every -split is in parentheses followed by an index: a piece, not the pieces joined.
    private static bool SplitsIndexed(string text)
    {
        foreach (Match m in Ps.RxMatches(text, @"(?i)-[ic]?split\b"))
        {
            var open = text.LastIndexOf('(', m.Index);
            var close = open < 0 ? -1 : Closing(text, open);
            if (close < m.Index || !Ps.Match(text[(close + 1)..], @"^\s*\[\s*\d+\s*\]"))
            {
                return false;
            }
        }

        return true;
    }

    // Every AST search is narrowed to one result: an index, or Select-Object -First 1.
    private static bool ListsNarrowed(string text)
    {
        foreach (Match m in Ps.RxMatches(text, @"(?i)\.FindAll\s*\("))
        {
            var open = m.Index + m.Length - 1;
            var close = Closing(text, open);
            if (close < 0 || !Ps.Match(text[(close + 1)..], @"(?i)^\s*(?:\[\s*\d+\s*\]|\|\s*(?:Select-Object|select)\s+-First\s+1\s*$)"))
            {
                return false;
            }
        }

        return true;
    }
}
