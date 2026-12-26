using System.Text.RegularExpressions;

namespace Terroir.Core.Shell;

/// <summary>
/// The program a variable holds when its folder is known only when the command runs but its name is
/// written out (gate of 2026-12-18): agents locate a tool and call it in one command. Three shapes are
/// read: a double-quoted path whose last part is literal (<c>"$env:windir\...\powershell.exe"</c>);
/// the Visual Studio locator given a <c>-find</c> pattern whose last part is literal
/// (<c>&amp; vswhere.exe -latest -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1</c>); and an
/// array of such paths, all with the same last part, filtered by <c>Test-Path</c> and narrowed to its
/// first item. The call through the variable is then read as a call of that program by its name: the
/// folder it comes from is not the guard's to judge (the capability boundary is, decision log,
/// 2026-12-17), the name is.
/// </summary>
public static partial class PsIndirection
{
    /// <summary>The variables the command sets to a program whose name is written out, with that name.</summary>
    internal static Dictionary<string, string> ProgramLeaves(string command)
    {
        var leaves = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var conflicting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!command.Contains('$', StringComparison.Ordinal))
        {
            return leaves;
        }

        foreach (Match m in Assignments(command))
        {
            var name = m.Groups["name"].Value;
            var leaf = m.Groups["op"].Value == "=" && StatementRest(command, m.Index + m.Length, MaxCallText) is { } rest ? ProgramLeaf(rest.Trim(), leaves) : null;
            if (leaf is null || leaves.TryGetValue(name, out var was) && !was.Equals(leaf, StringComparison.OrdinalIgnoreCase))
            {
                conflicting.Add(name);
                continue;
            }

            leaves[name] = leaf;
        }

        foreach (var name in conflicting)
        {
            leaves.Remove(name);
        }

        return leaves;
    }

    /// <summary>
    /// The variables the command sets only to a script block written in it that passes on nothing it
    /// is given (no <c>$args</c>, <c>$input</c>, bound parameters or splat): <c>$clean = { param($s) ... };
    /// &amp; $clean $x</c>. The block's own calls are judged where it is written, its parameters being
    /// variables the guard cannot read, so a call of it is read like a call of a function the command
    /// defines (gate of 2026-12-18).
    /// </summary>
    internal static HashSet<string> PlainBlockVariables(string command)
    {
        var plain = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var other = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Assignments(command))
        {
            var name = m.Groups["name"].Value;
            var open = SkipBlanks(command, m.Index + m.Length);
            var close = m.Groups["op"].Value == "=" && open < command.Length && command[open] == '{' ? Closing(command, open) : -1;
            var after = close + 1;
            while (close >= 0 && after < command.Length && command[after] is ' ' or '\t')
            {
                after++;
            }

            if (close < 0 || after < command.Length && command[after] is not (';' or '\r' or '\n' or '}' or ')') ||
                PassesOn(command[open..close]) || command[open..close].Contains("MyInvocation", StringComparison.OrdinalIgnoreCase))
            {
                other.Add(name);
                continue;
            }

            plain.Add(name);
        }

        // A [scriptblock] parameter of a function the command defines: what its calls pass is a block
        // written in the command (a string does not convert to one), judged where it is written, when
        // no block passes on what it is given and no block reaches the command from elsewhere (gate
        // of 2026-12-18).
        if (command.Contains("[scriptblock]", StringComparison.OrdinalIgnoreCase) && !PassesOn(command) &&
            !Ps.Match(command, @"(?i)\.ScriptBlock\b|GetNewClosure|function:|\[scriptblock\]\s*::|\$ExecutionContext"))
        {
            foreach (Match m in Ps.RxMatches(command, @"(?i)\[scriptblock\]\s*\$(?<name>\w+)"))
            {
                var name = m.Groups["name"].Value;
                if (!Assignments(command).Any(a => a.Groups["name"].Value.Equals(name, StringComparison.OrdinalIgnoreCase)) && !SetOtherwise(command, name))
                {
                    plain.Add(name);
                }
            }
        }

        plain.ExceptWith(other);
        return plain;
    }

    /// <summary>
    /// The program a <c>(Join-Path &lt;folder&gt; '&lt;name&gt;')</c> call operand names, when its last part is a
    /// literal program name (<c>&amp; (Join-Path $sp 'build.ps1') -Source x</c>); null otherwise.
    /// </summary>
    internal static string? JoinPathLeaf(string expression) =>
        Ps.RxMatch(expression.Trim(), JoinPathCall) is { Success: true } m ? LiteralLeaf(Ps.Unquote(m.Groups["child"].Value)) : null;

    // The same call as one literal path, when its folder is a literal or a variable the command sets
    // to one: the script it names can then be read.
    private static string? JoinPathLiteral(string expression, Dictionary<string, string?> values)
    {
        if (Ps.RxMatch(expression.Trim(), JoinPathCall) is not { Success: true } m || JoinPathLeaf(expression) is null ||
            ResolvedWord(m.Groups["folder"].Value, values) is not { Length: > 0 } folder || folder.IndexOf('$') >= 0)
        {
            return null;
        }

        return folder.TrimEnd('\\', '/') + "\\" + Ps.Unquote(m.Groups["child"].Value);
    }

    private const string JoinPathCall =
        @"(?i)^\(\s*Join-Path\s+(?:-Path\s+)?(?<folder>""[^""`]*""|'[^']*'|\$[\w:]+|[\w.:\\/-]+)\s+(?:-ChildPath\s+)?(?<child>'[^']*'|""[^""$`]*""|[\w.\\/-]+)\s*\)$";

    // The program name an assignment's value names, or null.
    private static string? ProgramLeaf(string value, Dictionary<string, string> leaves)
    {
        if (Ps.RxMatch(value, LocatorFind) is { Success: true } find &&
            (find.Groups["var"].Value is not { Length: > 0 } locator ||
             leaves.TryGetValue(locator, out var located) && Ps.Match(located, @"(?i)^vswhere\.exe$")))
        {
            return LiteralLeaf(Ps.Unquote(find.Groups["pattern"].Value));
        }

        var open = value.StartsWith("@(", StringComparison.Ordinal) ? 1 : value.StartsWith('(') ? 0 : -1;
        if (open >= 0 && Closing(value, open) is var close && close > open && Ps.RxMatch(value[(close + 1)..], FirstExisting).Success)
        {
            string? common = null;
            foreach (var item in SplitTopLevel(value[(open + 1)..close]))
            {
                if (PathLeaf(item.Trim()) is not { } leaf || common is not null && !common.Equals(leaf, StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                common = leaf;
            }

            return common;
        }

        // A listing of one path whose last part is literal, its first item kept (Get-ChildItem
        // "$vs\...\tf.exe" -ErrorAction SilentlyContinue | Select-Object -First 1): that program.
        if (Ps.RxMatch(value, ListedProgram) is { Success: true } listed)
        {
            return PathLeaf(listed.Groups["path"].Value);
        }

        return PathLeaf(value);
    }

    // Get-ChildItem of one quoted path, with only options that keep its items to that name.
    private const string ListedProgram =
        @"(?i)^\s*(?:Get-ChildItem|gci|ls|dir)\s+(?:-(?:Path|LiteralPath)\s+)?(?<path>""[^""$`(]*(?:\$\{?\w+(?::\w+)?\}?[^""$`(]*)*""|'[^']*')" +
        @"(?:\s+-(?:ErrorAction|ea)\s+\w+|\s+-(?:File|Force)\b)*\s*\|\s*(?:Select-Object|select)\s+-(?:First|f)\s+1\s*$";

    // The members of a listed or located item that hold its path.
    private const string PathMember = @"(?i)^\$(?<name>\w+)(?:\.(?:FullName|Path|Source))?$";

    // A quoted path (literal, or double-quoted with variables but no subexpression or backtick) whose
    // last part is literal: that part.
    private static string? PathLeaf(string word)
    {
        if (word.Length < 2 || word[0] is not ('"' or '\'') || QuoteEnd(word, 0) != word.Length - 1)
        {
            return null;
        }

        var body = word[1..^1];
        if (word[0] == '"' && (body.IndexOf('`') >= 0 || body.Contains("$(", StringComparison.Ordinal)))
        {
            return null;
        }

        return body.IndexOfAny(['\\', '/']) < 0 ? null : LiteralLeaf(body);
    }

    // The last part of a path, when it names a program: letters, digits, dots, dashes and underscores,
    // with an extension (no variable, no wildcard).
    private static string? LiteralLeaf(string path)
    {
        var leaf = path[(path.LastIndexOfAny(['\\', '/']) + 1)..];
        return Ps.CMatch(leaf, ProgramFileName) ? leaf : null;
    }

    // The items of a comma-separated list, split outside quotes and brackets.
    private static List<string> SplitTopLevel(string list)
    {
        var items = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < list.Length; i++)
        {
            var c = list[i];
            if (c is '\'' or '"')
            {
                var end = QuoteEnd(list, i);
                if (end < 0)
                {
                    return [list];
                }

                i = end;
            }
            else if (c is '(' or '{' or '[')
            {
                depth++;
            }
            else if (c is ')' or '}' or ']')
            {
                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                items.Add(list[start..i]);
                start = i + 1;
            }
        }

        items.Add(list[start..]);
        return items;
    }

    private const string ProgramFileName = @"^[\w][\w.-]*\.[A-Za-z0-9]{1,4}$";

    // The Visual Studio locator with a -find pattern, its first result kept.
    private const string LocatorFind =
        @"(?i)^&\s*(?:""[^""`]*[\\/]vswhere(?:\.exe)?""|'[^']*[\\/]vswhere(?:\.exe)?'|vswhere(?:\.exe)?|\$(?<var>\w+))\s+(?:-\w+(?:\s+[\w.*]+)?\s+)*?" +
        @"-find\s+(?<pattern>'[^']*'|""[^""$`]*""|[^\s'""|;]+)(?:\s+-\w+(?:\s+[\w.*]+)?)*\s*" + FirstOnly + "$";

    // An array of paths filtered by Test-Path, its first item kept.
    private const string FirstExisting =
        @"(?i)^\s*\|\s*(?:\?|Where-Object|where)\s*\{\s*Test-Path\s+(?:-LiteralPath\s+|-Path\s+)?\$_\s*\}\s*" + FirstOnly + "$";

    private const string FirstOnly = @"(?:\|\s*(?:Select-Object|select)\s+-(?:First|f)\s+1\s*)?";
}
