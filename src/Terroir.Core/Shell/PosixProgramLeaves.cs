using System.Text.RegularExpressions;

namespace Terroir.Core.Shell;

/// <summary>
/// The POSIX side of the program a variable holds when its name is written out (gate of 2026-12-18,
/// as PsProgramLeaves on the PowerShell side): a locator whose output is captured and narrowed to its
/// first line, and a <c>for</c> loop over a list of plain program names.
/// <list type="bullet">
/// <item><c>MSB=$(vswhere.exe -latest -find 'MSBuild\**\Bin\MSBuild.exe' | head -1)</c>,
/// <c>M=$(ls "/c/.../MSBuild.exe" | head -1)</c>, <c>EXE=$(find "$S/bin" -name tool.exe | head -1)</c>:
/// a call through the variable is a call of that program by its name.</item>
/// <item><c>for c in py python3 node; do $c --version; done</c>: a call through the loop variable is
/// a call of each name.</item>
/// </list>
/// The folder is not the guard's to judge (the capability boundary is, decision log, 2026-12-17); the
/// name is. Any other assignment of the name leaves it unread.
/// </summary>
public sealed partial class RemoteWriteAnalyzer
{
    // An assignment at a statement start: the name; its value is read by AssignedValue.
    private const string PosixAssignment = @"(?m)(?:^|[;&|(]\s*|\b(?:then|do|else)\s+)(?<name>[A-Za-z_]\w*)" + ShellPatterns.BashSetTail;

    // Any other way a name is set: read, for, export, declare, local, typeset, readonly, printf -v, mapfile.
    private const string PosixOtherSet =
        @"\b(?:read(?:\s+-\w+)*|export|declare(?:\s+-\w+)*|local|typeset|readonly|mapfile(?:\s+-\w+)*|readarray(?:\s+-\w+)*|printf\s+-v)\s+(?<names>[A-Za-z_][\w\s=]*)";

    // The locators narrowed to their first line.
    private const string FirstLine = @"\|\s*head\s+-(?:n\s*)?1\s*$";
    private const string VswhereFind = @"(?i)^\s*""?[^""|]*vswhere(?:\.exe)?""?\s[^|]*-find\s+(?<pattern>'[^']*'|""[^""$`]*""|[^\s|]+)[^|]*" + FirstLine;
    private const string ListedPath = @"^\s*ls\s+(?:-\w+\s+)*(?<path>(?:""[^""`$]*""|'[^']*'|[^\s|""'$`])+)(?:\s+2>\s*/dev/null)?\s*" + FirstLine;
    private const string FoundName = @"^\s*find\s+(?:""[^""`]*""|'[^']*'|[^\s|]+)\s+(?:-(?:type|maxdepth|mindepth)\s+\w+\s+)*-i?name\s+(?<name>'[^']*'|""[^""$`]*""|[^\s|]+)(?:\s+-(?:type|maxdepth|mindepth)\s+\w+)*(?:\s+2>\s*/dev/null)?\s*" + FirstLine;

    // A loop over plain names: for c in a b c; do (or the line break before do).
    private const string PlainLoop = @"(?m)\bfor\s+(?<name>[A-Za-z_]\w*)\s+in\s+(?<words>[^;\n`$""'*?\[]*?)\s*(?:;|\n)\s*do\b";
    private const string LoopFor = @"\bfor\s+(?<name>[A-Za-z_]\w*)\b";

    // A program word that is one variable, quoted or not, maybe opening a subshell (($c --version)).
    private const string VariableWord = @"^\(*""?\$(?:\{(?<name>[A-Za-z_]\w*)\}|(?<name>[A-Za-z_]\w*))""?$";

    private const string ProgramFile = @"^[\w][\w.+-]*\.[A-Za-z0-9]{1,4}$";

    // The variables the command sets only to a located program, with its name.
    private static Dictionary<string, string> PosixProgramLeaves(string command)
    {
        var leaves = new Dictionary<string, string>(StringComparer.Ordinal);
        var conflicting = new HashSet<string>(StringComparer.Ordinal);
        if (!command.Contains('=', StringComparison.Ordinal))
        {
            return leaves;
        }

        foreach (Match m in Ps.RxMatches(command, PosixAssignment))
        {
            var name = m.Groups["name"].Value;
            var leaf = AssignedValue(command, m.Index + m.Length) is { } value ? LocatedLeaf(value) : null;
            if (leaf is null || leaves.TryGetValue(name, out var was) && !was.Equals(leaf, StringComparison.OrdinalIgnoreCase))
            {
                conflicting.Add(name);
                continue;
            }

            leaves[name] = leaf;
        }

        foreach (var name in OtherwiseSet(command))
        {
            conflicting.Add(name);
        }

        foreach (var name in conflicting)
        {
            leaves.Remove(name);
        }

        return leaves;
    }

    // The value written after NAME= at `at`: a substitution $( ... ) or "$( ... )" read to its
    // closing parenthesis (quotes and nested parentheses inside), or one plain or quoted word.
    private static string? AssignedValue(string command, int at)
    {
        var quotedSubstitution = command.AsSpan(at).StartsWith("\"$(", StringComparison.Ordinal);
        var start = quotedSubstitution ? at + 1 : at;
        if (command.AsSpan(start).StartsWith("$(", StringComparison.Ordinal))
        {
            var depth = 0;
            for (var i = start + 1; i < command.Length; i++)
            {
                var c = command[i];
                if (c is '\'' or '"')
                {
                    var close = command.IndexOf(c, i + 1);
                    if (close < 0)
                    {
                        return null;
                    }

                    i = close;
                }
                else if (c == '(')
                {
                    depth++;
                }
                else if (c == ')' && --depth == 0)
                {
                    return command[start..(i + 1)];
                }
            }

            return null;
        }

        var word = Ps.RxMatch(command[at..], @"^(?:""[^""$`]*""|'[^']*'|[^\s;&|()'""$`]+)");
        return word.Success ? word.Value : null;
    }

    // The program name an assignment's value names: a literal path, or a locator's first line.
    private static string? LocatedLeaf(string value)
    {
        var text = value.Length >= 2 && value[0] == '"' && value[^1] == '"' ? value[1..^1] : value;
        if (text.StartsWith("$(", StringComparison.Ordinal) && text.EndsWith(')'))
        {
            var inner = text[2..^1];
            if (Ps.RxMatch(inner, VswhereFind) is { Success: true } find)
            {
                return Leaf(Unquoted(find.Groups["pattern"].Value));
            }

            if (Ps.RxMatch(inner, ListedPath) is { Success: true } listed)
            {
                return Leaf(Unquoted(listed.Groups["path"].Value));
            }

            if (Ps.RxMatch(inner, FoundName) is { Success: true } found)
            {
                return Leaf(Unquoted(found.Groups["name"].Value));
            }

            return null;
        }

        return Leaf(Unquoted(value));

        static string Unquoted(string w) => w.Replace("\"", "", StringComparison.Ordinal).Replace("'", "", StringComparison.Ordinal);

        static string? Leaf(string path)
        {
            var leaf = path[(path.LastIndexOfAny(['\\', '/']) + 1)..];
            return Ps.CMatch(leaf, ProgramFile) ? leaf : null;
        }
    }

    // The loop variables over plain names, with those names; a name set any other way is left out.
    private static Dictionary<string, List<string>> PosixLoopWords(string command)
    {
        var loops = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (!command.Contains("for", StringComparison.Ordinal))
        {
            return loops;
        }

        var counts = Ps.RxMatches(command, LoopFor).GroupBy(m => m.Groups["name"].Value, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var assigned = Ps.RxMatches(command, @"(?<![\w$])(?<name>[A-Za-z_]\w*)" + ShellPatterns.BashSetTail).Select(m => m.Groups["name"].Value).ToHashSet(StringComparer.Ordinal);
        assigned.UnionWith(OtherwiseSet(command));
        foreach (Match m in Ps.RxMatches(command, PlainLoop))
        {
            var name = m.Groups["name"].Value;
            var words = m.Groups["words"].Value.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).ToList();
            if (counts.GetValueOrDefault(name) == 1 && !assigned.Contains(name) && words.Count > 0 &&
                words.All(w => Ps.CMatch(w, @"^[\w.+-]+$")))
            {
                loops[name] = words;
            }
        }

        return loops;
    }

    private static IEnumerable<string> OtherwiseSet(string command) =>
        Ps.RxMatches(command, PosixOtherSet).SelectMany(m => Ps.RxMatches(m.Groups["names"].Value, @"[A-Za-z_]\w*").Select(n => n.Value));

    // The variable a program word is, or null.
    private static string? ProgramVariable(string word) =>
        Ps.RxMatch(word, VariableWord) is { Success: true } m ? m.Groups["name"].Value : null;
}
