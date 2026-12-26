using System.Text.RegularExpressions;

namespace Terroir.Core.Shell;

/// <summary>
/// The uses of the PowerShell script API that run no code the guard cannot read (gate of
/// 2026-12-18): <c>.Invoke()</c> on a UI Automation invoke pattern (it presses a button of a window),
/// <c>.Invoke(</c> on a method named by a literal, of a type named by a literal, from an assembly
/// loaded from a file (it runs that method of the user's own library, as calling a program by its
/// name runs that program), and any of the API's words in quoted text or a comment. Every other use
/// stays code built at run time.
/// </summary>
public static partial class PsIndirection
{
    // A UI Automation invoke pattern bound to a variable: through [ref] in TryGetCurrentPattern, or
    // assigned from GetCurrentPattern.
    private const string PatternByRef =
        @"(?i)\.TryGetCurrentPattern\(\s*\[(?:System\.Windows\.Automation\.)?InvokePattern\]::Pattern\s*,\s*\[ref\]\s*\$(?<name>\w+)\s*\)";
    private const string PatternAssigned =
        @"^\s*\$?[\w.]*\.GetCurrentPattern\(\s*\[(?:System\.Windows\.Automation\.)?InvokePattern\]::Pattern\s*\)\s*$";

    // A method named by a literal, of a variable: what .Invoke( is called on.
    private const string LiteralMethodBefore = @"(?i)\$(?<type>\w+)\s*\.\s*GetMethod\(\s*'[^'$]*'\s*(?:,[^()]*)?\)\s*$";
    private const string LiteralTypeOf = @"(?i)^\s*\$(?<assembly>\w+)\s*\.\s*GetType\(\s*'[^'$]*'\s*\)\s*$";
    private const string AssemblyFromFile = @"(?i)^\s*\[(?:System\.)?Reflection\.Assembly\]::(?:LoadFile|LoadFrom)\(\s*(?:'[^'$]*'|""[^""$`]*"")\s*\)\s*$";

    private const string VariableBefore = @"\$(?<name>\w+)\s*$";

    // Where the command uses the script API in a way the guard cannot read; -1 when it does not.
    private static int ScriptApiAt(string command, bool[] quoted)
    {
        foreach (Match m in Ps.RxMatches(command, ScriptApi))
        {
            if (quoted[m.Index])
            {
                continue;
            }

            if (m.Value.StartsWith(".Invoke(", StringComparison.OrdinalIgnoreCase) && ReadInvoke(command, m.Index))
            {
                continue;
            }

            return m.Index;
        }

        return -1;
    }

    // Whether the .Invoke( at `at` is one of the readings above.
    private static bool ReadInvoke(string command, int at)
    {
        var before = command[Math.Max(0, at - 512)..at];
        if (Ps.RxMatch(before, VariableBefore) is { Success: true } variable)
        {
            var name = variable.Groups["name"].Value;
            var bound = Ps.RxMatches(command, PatternByRef).Any(b => b.Groups["name"].Value.Equals(name, StringComparison.OrdinalIgnoreCase));
            var sets = Assignments(command).Where(s => s.Groups["name"].Value.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
            var plain = sets.All(s => s.Groups["op"].Value == "=" && StatementRest(command, s.Index + s.Length, MaxCallText) is { } value &&
                (value.Trim().Equals("$null", StringComparison.OrdinalIgnoreCase) || Ps.CMatch(value, PatternAssigned)));
            var assignedPattern = sets.Any(s => StatementRest(command, s.Index + s.Length, MaxCallText) is { } value && Ps.CMatch(value, PatternAssigned));
            // Every [ref] to it is the pattern lookup's.
            var refs = Ps.RxMatches(command, RefVariable).Count(r => r.Groups["name"].Value.Equals(name, StringComparison.OrdinalIgnoreCase));
            var lookups = Ps.RxMatches(command, PatternByRef).Count(b => b.Groups["name"].Value.Equals(name, StringComparison.OrdinalIgnoreCase));
            return plain && (bound || assignedPattern) && refs == lookups && !SetOtherwise(command, name);
        }

        return Ps.RxMatch(before, LiteralMethodBefore) is { Success: true } method && FileAssemblyType(command, method.Groups["type"].Value);
    }

    /// <summary>
    /// Whether the GetMethod( at <paramref name="at"/> names a method by a literal, of a variable that
    /// holds a type named by a literal, from an assembly loaded from a file: the reflection the
    /// started-process reading lets pass (the method of the user's own library, not a process start).
    /// </summary>
    internal static bool FileAssemblyMethod(string command, int at) =>
        Ps.RxMatch(command[Math.Max(0, at - 128)..at], @"\$(?<type>\w+)\s*\.\s*$") is { Success: true } owner &&
        Ps.Match(command[at..], @"(?i)^GetMethod\(\s*'[^'$]*'\s*(?:,[^()]*)?\)") &&
        FileAssemblyType(command, owner.Groups["type"].Value);

    private static bool FileAssemblyType(string command, string variable) =>
        Assigned(command, variable) is { } typeSource && !SetOtherwise(command, variable) &&
        Ps.RxMatch(typeSource, LiteralTypeOf) is { Success: true } type &&
        Assigned(command, type.Groups["assembly"].Value) is { } assemblySource && !SetOtherwise(command, type.Groups["assembly"].Value) &&
        Ps.CMatch(assemblySource, AssemblyFromFile);

    // Whether a variable is set some other way than an assignment: a foreach, a cmdlet, the variable
    // drive, a list assignment (a [ref] to it counts only for the invoke pattern, read above).
    private static bool SetOtherwise(string command, string name)
    {
        foreach (var pattern in new[] { ForeachVariable, BracedAssignment, CommonVariableParameter, VariableDrive })
        {
            if (Ps.RxMatches(command, pattern).Any(m => m.Groups["name"].Value.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return Ps.RxMatches(command, VariableCmdlet).Any(m => Words(m.Groups["rest"].Value).Any(w =>
                   (Literal(w) ?? w).Equals(name, StringComparison.OrdinalIgnoreCase))) ||
               Ps.RxMatches(command, MultipleAssignment).Any(m => Ps.RxMatches(m.Groups["list"].Value, VariableName)
                   .Any(v => v.Groups["name"].Value.Equals(name, StringComparison.OrdinalIgnoreCase))) ||
               Ps.RxMatch(command, VariableObject).Success;
    }
}
