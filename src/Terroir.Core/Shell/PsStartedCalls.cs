using System.Text.RegularExpressions;

namespace Terroir.Core.Shell;

/// <summary>
/// The programs a PowerShell command starts as a process (task 4c, round 1, M3): Start-Process (saps)
/// and [Diagnostics.Process]::Start. Each is read as the call it makes, the program and its arguments,
/// so the rules that read a program's verb see it. What cannot be read is said: a program the guard
/// cannot resolve, a ProcessStartInfo (its fields are set anywhere), more such calls than it reads.
/// </summary>
public static partial class PsIndirection
{
    // Start-Process at a command's position, by any of its names: the cmdlet, module-qualified or
    // not, and its aliases start and saps (round 2, R3).
    private const string StartProcess = @"(?im)(?:^|[;|&({}=\n]|(?<=(?:^|[\s;|&({}=]))\.(?=\s))\s*(?:[\w.]+\\)?(?<cmd>Start-Process|saps|start)(?![\w.-])(?!\s*=(?!=))";

    // PowerShell reflection (round 3, C4, narrowed in task 4f to what invokes): a member invoked by
    // a name in a variable or a quoted name (::$m(, .$m(, ::'x'(, .'x'( ), ForEach-Object invoking a
    // member by a computed, quoted or Start name, the method table (psobject.Methods), and the
    // reflection API (Activator, InvokeMember, GetMethod). The guard cannot show what it calls is no
    // process start, so it is refused (outside quotes). A member invoked by an expression's value
    // (.(...)( and ::(...)( ) is found by ComputedInvocation. Reads pass: a property by a computed
    // or quoted name, GetType(), a [type] cast.
    private const string Reflection =
        @"(?i)(?:::|(?<=[\w)\]}])\.)\s*(?:\$\w+|'[^']*'|""[^""]*"")[ \t]*\(|(?:ForEach-Object|(?<=\|\s*)(?:%|foreach))\s+(?:-M\w*\s*:?\s*)?(?:[($@'""]|Start\b)|\.psobject\.Methods\b|\.Methods\s*\[|\[\s*(?:System\.)?Activator\s*\]|\bInvokeMember\b|\bGetMethod\s*\(";

    // A member reached by an expression's value: ::( or .( , then the call's own parenthesis.
    private const string ComputedMember = @"(?:::|(?<=[\w)\]}])\.)\s*\(";

    // WMI and CIM process creation (round 3, C5): read when its class, its method and its command
    // line are literal, else refused.
    private const string WmiCall =
        @"(?i)\b(?:Invoke-CimMethod|Invoke-WmiMethod|icim|iwmi|InvokeMethod|ManagementClass|New-CimInstance)\b|\[\s*(?:wmiclass|wmi|System\.Management\.ManagementClass)\s*\]";
    private const string WmiProcess = @"(?i)Win32_Process\b";
    // A static member named Create ([IO.FileMode]::Create, [scriptblock]::Create) is no WMI method
    // (gate of 2026-12-18: a Get-CimInstance Win32_Process query beside a file stream).
    private const string WmiCreate = @"(?i)(?<!::\s*)\bCreate\b";
    private const string WmiCommandLine = @"(?i)\bCommandLine\s*=\s*";

    // A variable the command sets to a new stopwatch or timer: its Start() starts no process.
    private const string TimerAssignment =
        @"(?i)\$(?<name>\w+)\s*=\s*(?:\[\s*(?:System\.)?(?:Diagnostics\.Stopwatch|Timers\.Timer)\s*\]::new\s*\(|New-Object\s+(?:System\.)?(?:Diagnostics\.Stopwatch|Timers\.Timer)\b)";
    private const string AnyAssignment = @"\$(?<name>\w+)\s*(?:[+\-*/]?=)(?!=)";
    private const string ProcessStart = @"(?i)\[\s*(?:System\.)?Diagnostics\.Process\s*\]\s*::\s*Start\s*\(";

    // What reaches a process start the guard does not read exactly (round 2, R3, fail closed): a
    // start-information object, the Process type named anywhere else than in the forms read here, a
    // member named Start invoked on anything else.
    private const string StartInfo = @"(?i)StartInfo\b";
    private const string ProcessType = @"(?i)Diagnostics\s*\.\s*Process\b";
    private const string ProcessExact = @"(?i)\[\s*(?:System\.)?Diagnostics\.Process\s*\]\s*::\s*(?:Start|GetProcesses|GetProcessById|GetProcessesByName|GetCurrentProcess)\s*\(";
    private const string StartMember = @"(?i)(?:::|\.)\s*['""]?Start['""]?\s*\(";

    // The parameters of Start-Process and the common ones, with their aliases: a name is any of them
    // or a prefix of exactly one (PowerShell resolves unique prefixes). Value: whether it takes one.
    private static readonly (string Name, string[] Aliases, bool Value)[] StartParameters =
    [
        ("FilePath", ["PSPath", "Path"], true), ("ArgumentList", ["Args"], true), ("Credential", ["RunAs"], true),
        ("WorkingDirectory", [], true), ("RedirectStandardError", ["RSE"], true), ("RedirectStandardInput", ["RSI"], true),
        ("RedirectStandardOutput", ["RSO"], true), ("WindowStyle", [], true), ("Verb", [], true), ("Environment", [], true),
        ("NoNewWindow", ["nnw"], false), ("Wait", [], false), ("PassThru", [], false), ("UseNewEnvironment", [], false),
        ("LoadUserProfile", ["Lup"], false), ("Verbose", ["vb"], false), ("Debug", ["db"], false), ("WhatIf", ["wi"], false),
        ("Confirm", ["cf"], false), ("ErrorAction", ["ea"], true), ("WarningAction", ["wa"], true), ("InformationAction", ["infa"], true),
        ("ErrorVariable", ["ev"], true), ("WarningVariable", ["wv"], true), ("InformationVariable", ["iv"], true),
        ("OutVariable", ["ov"], true), ("OutBuffer", ["ob"], true), ("PipelineVariable", ["pv"], true), ("ProgressAction", ["proga"], true),
    ];

    // The Start-Process parameter a written name stands for, or null when it names none or several.
    private static (string Name, string[] Aliases, bool Value)? StartParameter(string written)
    {
        foreach (var p in StartParameters)
        {
            if (p.Name.Equals(written, StringComparison.OrdinalIgnoreCase) || p.Aliases.Any(a => a.Equals(written, StringComparison.OrdinalIgnoreCase)))
            {
                return p;
            }
        }

        var matches = StartParameters.Where(p => p.Name.StartsWith(written, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    private const int MaxStartedCalls = 64;

    /// <summary>
    /// The processes the command starts: each as its words, the program's name (no folder, no .exe),
    /// then its arguments, a word the guard cannot read written as <c>$expr</c>; and why one cannot be
    /// read (its program, a ProcessStartInfo), or null.
    /// </summary>
    public static (List<IReadOnlyList<string>> Calls, string? Unread) StartedCalls(string command)
    {
        // Code taken from script files is read as those files (PsFileCode).
        command = FileCode(command);
        var calls = new List<IReadOnlyList<string>>();
        var quoted = QuotedMask(command);
        if (Ps.RxMatches(command, Reflection).Any(m => !quoted[m.Index] && !(m.Value.StartsWith("GetMethod", StringComparison.OrdinalIgnoreCase) && FileAssemblyMethod(command, m.Index))) ||
            ComputedInvocation(command, quoted))
        {
            return (calls, "a command that invokes a member by a computed or quoted name, or through the reflection API (Activator, InvokeMember, GetMethod, the method table): the guard cannot tell it starts no process, so it cannot be read before it runs. Call the program itself.");
        }

        if (Ps.Match(command, WmiCall) || Ps.Match(command, WmiProcess) && Ps.Match(command, WmiCreate))
        {
            if (WmiCommand(command) is not { } line)
            {
                return (calls, "a process created through WMI or CIM whose class, method or command line the guard cannot read: it cannot be read before it runs. Call the program itself.");
            }

            calls.Add([.. line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)]);
        }

        if (!command.Contains("start", StringComparison.OrdinalIgnoreCase) && !command.Contains("saps", StringComparison.OrdinalIgnoreCase))
        {
            return (calls, null);
        }

        // Quoted text counts here: a type or a member can be named by a string.
        var exact = Ps.RxMatches(command, ProcessExact).Select(m => m.Index).ToList();
        var infos = StartInfos(command);
        if (Ps.RxMatches(command, StartInfo).Any(m => !infos.Values.Any(i => m.Index >= i.At && m.Index < i.End)) ||
            Ps.RxMatches(command, ProcessType).Any(m => !exact.Any(e => m.Index > e && m.Index - e < 32)) ||
            Ps.RxMatches(command, StartMember).Any(m => !exact.Any(e => m.Index > e && m.Index - e < 48) && !TimerStart(command, m.Index)))
        {
            return (calls, "a process started through the Process type or a Start member the guard does not read exactly (a start-information object, a type in a variable, a quoted member): it cannot be read before it runs. Call the program itself.");
        }

        var values = VariableValues(command);

        // A program located in a folder known only when it runs (vswhere -find, "$env:windir\...\x.exe")
        // is started by its name (PsProgramLeaves, gate of 2026-12-18).
        foreach (var (name, leaf) in ProgramLeaves(command))
        {
            if (values.TryGetValue(name, out var value) && value is null)
            {
                values[name] = leaf;
            }
        }
        foreach (Match m in Ps.RxMatches(command, StartProcess))
        {
            var cmd = m.Groups["cmd"];
            if (quoted[cmd.Index])
            {
                continue;
            }

            if (calls.Count >= MaxStartedCalls || StatementRest(command, cmd.Index + cmd.Length, MaxCallText, call: true) is not { } rest)
            {
                return (calls, "a command that starts more processes than the guard reads: they cannot be read before they run. Run them in smaller commands.");
            }

            string? file = null;
            var fileSeen = false;
            var args = new List<string>();
            var positional = 0;
            var words = Words(rest);
            for (var i = 0; i < words.Count; i++)
            {
                var w = words[i];
                var name = Ps.RxMatch(w, @"^-([A-Za-z]+)(?::(.*))?$");
                if (name.Success)
                {
                    var inline = name.Groups[2].Success ? name.Groups[2].Value : null;
                    if (StartParameter(name.Groups[1].Value) is not { } parameter)
                    {
                        return (calls, $"Start-Process with a parameter the guard cannot place ({w}): it cannot be read before it runs. Write the parameter names out.");
                    }

                    if (parameter.Name == "FilePath")
                    {
                        fileSeen = true;
                        file = StartedValue(inline ?? (i + 1 < words.Count ? words[++i] : ""), values);
                        continue;
                    }

                    if (parameter.Name == "ArgumentList")
                    {
                        // One argument: a word, or a list whose words end with a comma (a, b, c).
                        var item = inline ?? (i + 1 < words.Count ? words[++i] : "");
                        args.AddRange(StartedArguments(item.TrimEnd(','), values));
                        while (item.EndsWith(',') && i + 1 < words.Count)
                        {
                            item = words[++i];
                            args.AddRange(StartedArguments(item.TrimEnd(','), values));
                        }

                        continue;
                    }

                    if (parameter.Value && inline is null)
                    {
                        i++;
                    }

                    continue;
                }

                if (positional++ == 0 && !fileSeen)
                {
                    fileSeen = true;
                    file = StartedValue(w, values);
                }
                else
                {
                    args.AddRange(StartedArguments(w.TrimEnd(','), values));
                    while (w.EndsWith(',') && i + 1 < words.Count)
                    {
                        w = words[++i];
                        args.AddRange(StartedArguments(w.TrimEnd(','), values));
                    }
                }
            }

            if (!Started(file, args, calls))
            {
                return (calls, "a process started from a program the guard cannot read (a variable it does not set to a fixed value, a computed value): it cannot be read before it runs. Write the program out in full.");
            }
        }

        foreach (Match m in Ps.RxMatches(command, ProcessStart))
        {
            if (quoted[m.Index])
            {
                continue;
            }

            var open = m.Index + m.Length - 1;
            var close = Closing(command, open);
            if (calls.Count >= MaxStartedCalls || close < 0)
            {
                return (calls, "a process started through Diagnostics.Process with arguments the guard cannot read to their end: it cannot be read before it runs. Call the program itself.");
            }

            var parts = TopLevelParts(command[(open + 1)..close]);
            var file = parts.Count > 0 ? StartedValue(parts[0].Trim(), values) : null;
            var args = parts.Skip(1).SelectMany(part => StartedArguments(part.Trim(), values)).ToList();

            // A start-information object read above: its program and arguments.
            if (parts.Count == 1 && Ps.RxMatch(parts[0].Trim(), @"^\$(?<name>\w+)$") is { Success: true } held &&
                infos.TryGetValue(held.Groups["name"].Value, out var info))
            {
                file = StartedValue(info.File, values);
                args = InfoArguments(info.Arguments, values);
            }
            if (!Started(file, args, calls))
            {
                return (calls, "a process started through Diagnostics.Process from a program the guard cannot read: it cannot be read before it runs. Write the program out in full.");
            }
        }

        return (calls, null);
    }

    // The command line of a WMI or CIM process creation, when the class is Win32_Process written once,
    // the method Create, and the command line one literal (or a static expression); null otherwise.
    private static string? WmiCommand(string command)
    {
        if (Ps.RxMatches(command, WmiProcess).Count != 1 || !Ps.Match(command, WmiCreate) || Ps.RxMatches(command, WmiCommandLine) is not { Count: 1 } lines)
        {
            return null;
        }

        var from = lines[0].Index + lines[0].Length;
        var end = from;
        var depth = 0;
        for (; end < command.Length; end++)
        {
            var c = command[end];
            if (c is '\'' or '"')
            {
                var close = QuoteEnd(command, end);
                if (close < 0)
                {
                    return null;
                }

                end = close;
                continue;
            }

            if (c is '(' or '{' or '[')
            {
                depth++;
            }
            else if (c is ')' or '}' or ']')
            {
                if (depth == 0)
                {
                    break;
                }

                depth--;
            }
            else if (c is ';' or '\n' && depth == 0)
            {
                break;
            }
        }

        return StaticString(command[from..end].Trim());
    }

    // Whether a member reached by an expression's value is invoked: .(...)( or ::(...)( outside quotes.
    private static bool ComputedInvocation(string command, bool[] quoted)
    {
        foreach (Match m in Ps.RxMatches(command, ComputedMember))
        {
            if (quoted[m.Index])
            {
                continue;
            }

            var open = m.Index + m.Length - 1;
            var close = Closing(command, open);
            if (close < 0)
            {
                return true;
            }

            var next = close + 1;
            while (next < command.Length && command[next] is ' ' or '\t')
            {
                next++;
            }

            if (next < command.Length && command[next] == '(')
            {
                return true;
            }
        }

        return false;
    }

    // Whether the Start member call at `at` is on a variable the command sets once, to a new stopwatch or timer.
    private static bool TimerStart(string command, int at)
    {
        var before = command[..at].TrimEnd();
        var name = Ps.RxMatch(before, @"\$(\w+)$");
        if (!name.Success)
        {
            return false;
        }

        var timers = Ps.RxMatches(command, TimerAssignment).Count(m => m.Groups["name"].Value.Equals(name.Groups[1].Value, StringComparison.OrdinalIgnoreCase));
        var assigned = Ps.RxMatches(command, AnyAssignment).Count(m => m.Groups["name"].Value.Equals(name.Groups[1].Value, StringComparison.OrdinalIgnoreCase));
        return timers == 1 && assigned == 1;
    }

    // Adds the call; false when its program cannot be read.
    private static bool Started(string? file, List<string> args, List<IReadOnlyList<string>> calls)
    {
        if (file is null || file.Length == 0)
        {
            return false;
        }

        var leaf = LeafName(file.Trim());
        if (leaf.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || leaf.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
        {
            leaf = leaf[..^4];
        }

        calls.Add([leaf, .. args]);
        return true;
    }

    // The value of a word: a literal, a static expression, a variable the command sets to one; null otherwise.
    private static string? StartedValue(string word, Dictionary<string, string?> values)
    {
        if (word.Length == 0)
        {
            return null;
        }

        if (word[0] == '$' && Ps.CMatch(word[1..], @"^(?:\{\w+\}|\w+)$"))
        {
            return values.TryGetValue(word[1..].Trim('{', '}'), out var value) ? value : null;
        }

        if (StaticString(word) is { } literal)
        {
            return literal;
        }

        if (PathLeaf(word) is { } leaf)
        {
            return leaf;
        }

        return word.IndexOfAny(['$', '(', '@', '`', '\'', '"']) < 0 ? word : null;
    }

    // The words an argument list word gives the program: each comma-separated part's value split at
    // blanks (Start-Process joins the list with blanks); a part the guard cannot read is $expr.
    // A start-information object built from a program and an argument text, by New-Object or ::new
    // (gate of 2026-12-18): read when its variable is assigned once, changed no other way, and none of
    // its program, arguments or environment is set later.
    private const string StartInfoNew =
        @"(?i)\$(?<name>\w+)\s*=\s*(?:New-Object\s+(?:-TypeName\s+)?(?:System\.)?Diagnostics\.ProcessStartInfo\s+(?:-ArgumentList\s+)?|\[\s*(?:System\.)?Diagnostics\.ProcessStartInfo\s*\]::new\(\s*)" +
        @"(?<file>'[^']*'|""[^""$`]*"")\s*,\s*(?<args>'[^']*'|""(?:[^""`]|`.)*"")\s*\)?";
    private const string StartInfoMember = @"(?i)\$(?<name>\w+)\s*\.\s*(?:FileName|Arguments|ArgumentList|Environment\w*)\b";

    private sealed record StartInfoRead(int At, int End, string File, string Arguments);

    private static Dictionary<string, StartInfoRead> StartInfos(string command)
    {
        var infos = new Dictionary<string, StartInfoRead>(StringComparer.OrdinalIgnoreCase);
        if (command.IndexOf("ProcessStartInfo", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return infos;
        }

        var changed = Ps.RxMatches(command, StartInfoMember).Select(m => m.Groups["name"].Value)
            .Concat(Ps.RxMatches(command, RefVariable).Select(m => m.Groups["name"].Value)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Ps.RxMatches(command, StartInfoNew))
        {
            var name = m.Groups["name"].Value;
            if (!changed.Contains(name) && !SetOtherwise(command, name) &&
                // Quoted text counts here, as it does for the start reading: a here-string body may run.
                Ps.RxMatches(command, Assignment).Count(a => a.Groups["name"].Value.Equals(name, StringComparison.OrdinalIgnoreCase)) == 1)
            {
                infos[name] = new StartInfoRead(m.Index, m.Index + m.Length, m.Groups["file"].Value, m.Groups["args"].Value);
            }
        }

        return infos;
    }

    // The words of a start-information argument text: quotes and backtick escapes undone, a word
    // holding a value the guard cannot read written as $expr.
    private static List<string> InfoArguments(string text, Dictionary<string, string?> values)
    {
        var body = text.Length >= 2 ? text[1..^1] : text;
        if (text.StartsWith('"'))
        {
            body = Ps.Replace(body, @"`(.)", "$1");
        }

        var words = new List<string>();
        foreach (Match w in Ps.RxMatches(body, @"""[^""]*""|'[^']*'|\S+"))
        {
            var word = w.Value.Trim('"', '\'');
            words.Add(word.IndexOf('$') < 0 ? word : ResolvedWord("\"" + word + "\"", values) is { } known && known.IndexOf('$') < 0 ? known : "$expr");
        }

        return words;
    }

    private static IEnumerable<string> StartedArguments(string word, Dictionary<string, string?> values)
    {
        foreach (var part in TopLevelParts(word))
        {
            var p = part.Trim();
            if (p.Length == 0)
            {
                continue;
            }

            if (StartedValue(p, values) is not { } value)
            {
                yield return "$expr";
                continue;
            }

            foreach (var piece in value.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
            {
                yield return piece;
            }
        }
    }

    // The parts of a text at its commas outside quotes and brackets.
    private static List<string> TopLevelParts(string text)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '\'' or '"')
            {
                var end = QuoteEnd(text, i);
                i = end < 0 ? text.Length - 1 : end;
                continue;
            }

            if (c is '(' or '{' or '[')
            {
                depth++;
            }
            else if (c is ')' or '}' or ']')
            {
                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                parts.Add(text[start..i]);
                start = i + 1;
            }
        }

        parts.Add(text[start..]);
        return parts;
    }
}
