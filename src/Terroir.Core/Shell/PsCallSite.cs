using System.Text;
using System.Text.RegularExpressions;

namespace Terroir.Core.Shell;

/// <summary>
/// The call-site check (controller ruling D-a to D-d, 2026-12-16): a PowerShell call whose program
/// word the guard does not know (not a built-in cmdlet or alias, not a known program, not a literal
/// path to a script it reads) is judged as if its program were each guarded program, with the
/// arguments it is given. After anything in the command that can define a command (a signal), every
/// call is judged that way, known names included. A definition is then read only for its body: one
/// the guard cannot read is refused. An argument holding a value the guard cannot read is passed on
/// as a variable, so the rules judge it as a verb they cannot read.
/// </summary>
public static partial class PsIndirection
{
    /// <summary>The programs core.remote-writes and its packs key on, judged at the call site.</summary>
    public static IReadOnlyList<string> RemoteWritePrograms { get; } =
        ["git", "gh", "az", "glab", "tf", "Invoke-RestMethod", "Invoke-WebRequest", "curl", "wget", "Start-Process"];

    /// <summary>
    /// The programs whose verb the autonomy rows (deploy, restricted) read, judged at the call site
    /// (task 4c). The cmdlets those rows key on by name alone (New-AzResourceGroupDeployment,
    /// Remove-Az...) are not: any arguments would read as one; a call through one is resolved or refused.
    /// </summary>
    public static IReadOnlyList<string> AutonomyProgramList { get; } =
    [
        "terraform", "tofu", "terragrunt", "pulumi", "kubectl", "oc", "helm", "az", "func", "msdeploy", "aws", "sam", "eb", "cdk",
        "serverless", "sls", "gcloud", "firebase", "netlify", "fly", "flyctl", "vercel", "wrangler", "cf", "docker", "sqlcmd", "osql",
        "psql", "mysql", "mariadb", "sqlite3", "duckdb", "dotnet", "Invoke-Sqlcmd",
    ];

    /// <summary>The same, as a set (any case).</summary>
    public static IReadOnlySet<string> AutonomyPrograms { get; } = new HashSet<string>(AutonomyProgramList, StringComparer.OrdinalIgnoreCase);

    /// <summary>The programs core.self-protection keys on by name, judged at the call site.</summary>
    public static IReadOnlyList<string> SelfProtectionPrograms { get; } =
    [
        "git", "docker", "wsl", "claude", "sc.exe", "net", "systemctl", "launchctl", "service", "apdlc", "terroir", "Stop-Process",
        "Set-Content", "Copy-Item", "Move-Item", "Remove-Item", "New-Item",
    ];

    // The guarded programs that are cmdlets: a name defined outside the command is not judged as one.
    private static readonly string[] Cmdlets =
        ["Set-Content", "Copy-Item", "Move-Item", "Remove-Item", "New-Item", "Stop-Process", "Start-Process", "Invoke-RestMethod", "Invoke-WebRequest"];

    // At most this much argument text (each distinct call once) is judged; more is refused.
    private const int MaxCallSiteText = 32 * 1024;

    // Built-in cmdlets and their aliases (PowerShell 7 and Windows PowerShell 5.1), the programs a
    // development session runs, and the guarded programs themselves (judged by the rules as written).
    private static readonly HashSet<string> KnownCommands = new(BuiltInCommands().Concat(KnownPrograms()), StringComparer.OrdinalIgnoreCase);

    // The commands of the module that is always loaded, and its aliases: neither the search path nor
    // the module path shadows them. Every other built-in cmdlet comes from a module loaded on first
    // use, after PATH is searched (fix round 2, N1).
    private static readonly string[] CoreCommands =
    [
        "ForEach-Object", "Where-Object", "Get-Command", "Import-Module", "Get-Module", "Remove-Module", "Invoke-Command", "Get-Help",
        "Out-Default", "Out-Host", "Out-Null", "%", "?", "foreach", "where", "gcm", "ipmo", "gmo", "rmo", "icm", "oh",
    ];

    private static IEnumerable<string> BuiltInCommands() =>
    [
        // Cmdlets.
        "Add-Content", "Add-Member", "Add-Type", "Clear-Content", "Clear-Host", "Clear-Item", "Clear-Variable", "Compare-Object",
        "Compress-Archive", "Convert-Path", "ConvertFrom-Csv", "ConvertFrom-Json", "ConvertFrom-StringData", "ConvertTo-Csv",
        "ConvertTo-Html", "ConvertTo-Json", "ConvertTo-Xml", "Copy-Item", "Copy-ItemProperty", "Expand-Archive", "Export-Clixml",
        "Export-Csv", "Export-ModuleMember", "ForEach-Object", "Format-Custom", "Format-Hex", "Format-List", "Format-Table",
        "Format-Wide", "Get-Acl", "Get-Alias", "Get-ChildItem", "Get-CimInstance", "Get-Clipboard", "Get-Command", "Get-ComputerInfo",
        "Get-Content", "Get-Credential", "Get-Culture", "Get-Date", "Get-Error", "Get-EventLog", "Get-ExecutionPolicy", "Get-FileHash",
        "Get-Counter", "Get-FormatData", "Get-Help", "Get-History", "Get-Host", "Get-InstalledModule", "Get-Item", "Get-ItemProperty",
        "Get-ItemPropertyValue", "Get-Job", "Get-Location", "Get-Member", "Get-Module", "Get-NetIPAddress", "Get-NetTCPConnection",
        "Get-Package", "Get-Process", "Get-PSCallStack", "Get-PSDrive", "Get-PSProvider", "Get-Random", "Get-Service", "Get-TimeZone",
        "Get-TypeData", "Get-Unique", "Get-Uptime", "Get-Variable", "Get-Verb", "Get-WinEvent", "Get-WmiObject", "Group-Object",
        "Import-Clixml", "Import-Csv", "Import-Module", "Invoke-Command", "Invoke-Expression", "Invoke-Item", "Invoke-Pester",
        "Invoke-RestMethod", "Invoke-WebRequest", "Join-Path", "Join-String", "Measure-Command", "Measure-Object", "Move-Item", "New-Alias",
        "New-Guid", "New-Item", "New-ItemProperty", "New-Object", "New-PSDrive", "New-TemporaryFile", "New-TimeSpan", "New-Variable",
        "Out-Default", "Out-File", "Out-GridView", "Out-Host", "Out-Null", "Out-String", "Pop-Location", "Push-Location", "Read-Host",
        "Receive-Job", "Remove-Item", "Remove-ItemProperty", "Remove-Job", "Remove-Module", "Remove-PSDrive", "Remove-Variable",
        "Rename-Item", "Resolve-DnsName", "Resolve-Path", "Restart-Service", "Select-Object", "Select-String", "Select-Xml",
        "Set-Alias", "Set-Clipboard", "Set-Content", "Set-ExecutionPolicy", "Set-Item", "Set-ItemProperty", "Set-Location",
        "Set-PSDebug", "Set-StrictMode", "Set-Variable", "Sort-Object", "Split-Path", "Start-Job", "Start-Process", "Start-Service",
        "Start-Sleep", "Start-Transcript", "Stop-Job", "Stop-Process", "Stop-Service", "Stop-Transcript", "Tee-Object",
        "Test-Connection", "Test-Json", "Test-NetConnection", "Test-Path", "Unblock-File", "Update-Help", "Wait-Event", "Wait-Job",
        "Wait-Process", "Where-Object", "Write-Debug", "Write-Error", "Write-Host", "Write-Information", "Write-Output",
        "Write-Progress", "Write-Verbose", "Write-Warning",
        // Their aliases, and the functions a session defines by default.
        "%", "?", "ac", "cat", "cd", "chdir", "clc", "clear", "cls", "copy", "cp", "cpi", "cpp", "cvpa", "del", "diff", "dir", "echo",
        "epcsv", "erase", "fc", "fhx", "fl", "foreach", "ft", "fw", "gal", "gc", "gci", "gcm", "gcs", "gdr", "ghy", "gi", "gjb", "gl",
        "gm", "gmo", "gp", "gps", "gpv", "group", "gsv", "gu", "gv", "h", "history", "icm", "iex", "ii", "ipcsv", "ipmo", "irm",
        "iwr", "kill", "ls", "man", "md", "measure", "mi", "mkdir", "mount", "move", "mp", "mv", "nal", "ndr", "ni", "nv",
        "oh", "popd", "ps", "pushd", "pwd", "rd", "rdr", "ren", "ri", "rjb", "rm", "rmdir", "rmo", "rni", "rnp", "rp", "rv", "rvpa",
        "sajb", "sal", "saps", "sasv", "select", "set", "si", "sl", "sleep", "sls", "sort", "sp", "spjb", "spps", "spsv", "start",
        "sv", "tee", "type", "where", "wjb", "write", "help", "prompt", "pause",
    ];

    private static IEnumerable<string> KnownPrograms() =>
    [
        // Programs a development session runs.
        "dotnet", "npm", "npx", "node", "yarn", "pnpm", "bun", "deno", "tsc", "eslint", "prettier", "python", "python3", "py", "pip",
        "pip3", "uv", "pytest", "cargo", "rustc", "rustup", "go", "java", "javac", "mvn", "gradle", "make", "cmake", "msbuild",
        "nuget", "vswhere", "ruby", "gem", "bundle", "rg", "jq", "fd", "findstr", "whoami", "hostname", "tar", "zip", "unzip", "code",
        "pwsh", "powershell", "cmd", "bash", "sh",
        // Programs of Windows that PowerShell 7 has no alias for (sc.exe, more.com).
        "sc", "more",
        // The guarded programs: the rules judge them as written.
        "git", "gh", "az", "glab", "tf", "curl", "wget", "docker", "wsl", "claude", "net", "systemctl", "launchctl", "service",
        "sudo", "gsudo", "runas", "doas", "apdlc", "terroir", "taskkill", "pkill", "killall",
        // The row programs of the autonomy rows (final review fix wave, 3c): those rows read them
        // with their own arguments (a word they cannot read where a verb may stand is refused there),
        // so they are no unknown program to judge as git. Not sls: it is Select-String's alias.
        "terraform", "tofu", "terragrunt", "pulumi", "kubectl", "oc", "helm", "func", "msdeploy", "aws", "sam", "eb", "cdk",
        "serverless", "gcloud", "firebase", "netlify", "fly", "flyctl", "vercel", "wrangler", "cf", "sqlcmd", "osql", "psql",
        "mysql", "mariadb", "sqlite3", "duckdb",
    ];

    // Keywords that start a statement that is no call; return and throw take a pipeline.
    private static readonly string[] StatementKeywords =
    [
        "if", "elseif", "else", "while", "for", "foreach", "switch", "do", "until", "try", "catch", "finally", "trap", "param",
        "begin", "process", "end", "dynamicparam", "clean", "class", "enum", "using", "data", "function", "filter", "workflow",
        "configuration", "break", "continue", "exit", "in",
    ];

    private static readonly string[] PipelineKeywords = ["return", "throw"];

    private const string ProgramExtension = @"(?i)\.(exe|com)$";
    // A number (with a multiplier or type suffix, hexadecimal) or a range: an expression, no call.
    private const string NumberLike = @"(?i)^(?:\d+(?:\.\d+)?(?:e[+-]?\d+)?(?:[kmgtp]b)?[ld]?|0x[\da-f]+|\d+\.\..*)$";

    // Signals (ruling D-b): what can define a command. Text naming the drives once quotes and
    // backticks are removed; the script API and dynamic member access; imports and Invoke-Expression.
    private const string ApiSignal =
        @"(?i)\b(?:ExecutionContext|SessionState|SessionStateProxy|InvokeProvider|InvokeCommand|DefaultRunspace|Runspace)\b";
    private const string ImportSignal =
        @"(?i)(?<![\w$-])(?:Import-Module|ipmo|Add-Type|Import-Alias|ipal)(?![\w-])|\busing\s+module\b";
    private const string InvokeSignal = @"(?i)(?<![\w$-])(?:Invoke-Expression|iex)(?![\w-])";
    // The program search path and the module path written (I4): a known name may then run anything.
    private const string SearchPathWrite =
        @"(?i)\$\{?env:(?:PATH|PATHEXT|PSModulePath)\}?\s*[+]?=(?!=)|(?<![$\w])env:[\\/]?(?:PATH|PATHEXT|PSModulePath)\b|SetEnvironmentVariable\s*\(\s*['""]?(?:PATH|PATHEXT|PSModulePath)\b";

    // A trap: it runs before the statements written above it.
    private const string TrapKeyword = @"(?i)(?<![\w$.-])trap(?:\s*\[[^\]]*\])?\s*\{";

    private const string DriveText =
        @"(?i)a[`'""]*l[`'""]*i[`'""]*a[`'""]*s[`'""]*:|f[`'""]*u[`'""]*n[`'""]*c[`'""]*t[`'""]*i[`'""]*o[`'""]*n[`'""]*:";
    private const string FunctionKeyword = @"(?i)(?<![\w$.-])(?:function|filter)\s+(?=\S)";
    private const string DynamicMember = @"(?<=[\w)\]}])\.(?<open>[(""'])";
    private const string DriveAssignment = @"(?i)\$(?:\{(?:alias|function):[^}]*\}|(?:alias|function):[\w.-]+)\s*=(?!=)";

    // The member names of the script API, refused when a dynamic member access reaches one.
    private const string ApiMember =
        @"(?i)^(?:InvokeProvider|SessionState|SessionStateProxy|InvokeCommand|Invoke|InvokeScript|InvokeReturnAsIs|NewScriptBlock|Create|AddScript)$";

    /// <summary>
    /// The calls of a PowerShell command judged at the call site (ruling D-a): each call whose
    /// program word the guard does not know or names a command the command defines, and, once the
    /// command holds something that can define a command whatever its name (D-b), every call after
    /// it or inside a block (a loop or a function body may run after it); the definition's own words
    /// are not a call. Each is written once for each program in <paramref name="programs"/> with its
    /// arguments, the calls separated by <c>;</c> and a line break, each distinct call once. An
    /// argument the guard cannot read (a variable it does not set to a literal, a splat, an
    /// expression) is written as a variable; the arguments a function passes on (<c>@args</c>) are
    /// judged where it is called, so they are left out. The command is read as written and, when
    /// given, as its indirections resolve it (<paramref name="rewritten"/>). Null when no call needs it.
    /// <paramref name="unreadable"/> is set when there are more such calls than the guard judges.
    /// </summary>
    public static string? CallSiteReading(string command, IReadOnlyList<string> programs, out string? unreadable, string? rewritten = null) =>
        CallSiteReading(command, programs, null, out unreadable, rewritten);

    /// <summary>
    /// <see cref="CallSiteReading(string, IReadOnlyList{string}, out string?, string?)"/> for a rule
    /// that reads no script body (core.autonomy, task 4c): a call whose program word is a literal name
    /// the command does not define, with no signal before it (ruling D-a, an unknown name), is judged
    /// only when that name is one of <paramref name="ownPrograms"/>, and then as that program alone:
    /// judging it as each program would only refuse ordinary calls (poetry run). After a signal every
    /// call is judged as each of <paramref name="programs"/> (D-b, the coordinator's ruling of
    /// 2026-12-17), as are a program word that is a value and a name the command defines. A call of
    /// one of <paramref name="ownPrograms"/> the guard knows (az, dotnet, docker) given a word it cannot
    /// read is judged too, as itself; the other rules do not see those calls.
    /// </summary>
    public static string? CallSiteReading(string command, IReadOnlyList<string> programs, IReadOnlySet<string>? ownPrograms, out string? unreadable,
        string? rewritten = null)
    {
        unreadable = null;
        var found = CallSiteCalls(command, rewritten);
        if (found.Lines is not { } lines || ownPrograms is not null && found.RowTooMany)
        {
            unreadable = TooManyCalls;
            return null;
        }

        // A program the search path may shadow with a script the guard cannot read (B2).
        if (found.Shadowed is { } shadowed)
        {
            unreadable = string.Format(System.Globalization.CultureInfo.InvariantCulture, ShadowedCall, shadowed);
        }

        if (lines.Count == 0)
        {
            return null;
        }

        var reading = new StringBuilder();

        foreach (var line in lines)
        {
            if (ownPrograms is null && !line.Legacy)
            {
                continue;
            }

            var args = line.Args;
            // A name the command does not define, with no signal before it (D-a), is judged as each
            // guarded native program, not as each guarded cmdlet: a helper defined outside the command
            // takes named parameters as a cmdlet does (-Name, -Path, -Out), which read as that cmdlet's
            // would only refuse it (gate of 2026-12-18; docs/known-gaps.md section 1).
            IEnumerable<string> those = ownPrograms is null
                ? line.General ? programs : line.Unknown ? programs.Where(p => !Ps.In(p, Cmdlets)).Concat(line.Self) : line.Self
                : line.General ? programs : line.Own.Where(ownPrograms.Contains);
            foreach (var p in those)
            {
                if (reading.Length > 0)
                {
                    reading.Append(";\n");
                }

                reading.Append(p);
                if (args.Length > 0)
                {
                    reading.Append(' ').Append(args);
                }
            }
        }

        return reading.ToString();
    }

    // The distinct calls of the command and its rewrite the call site judges; null when they pass
    // MaxCallSiteText. Both rules read the same command: the last reading is kept and reused.
    private static CallSiteMemo CallSiteCalls(string command, string? rewritten)
    {
        if (_lastCallSite is { } memo && string.Equals(memo.Command, command, StringComparison.Ordinal) &&
            string.Equals(memo.Rewritten, rewritten, StringComparison.Ordinal))
        {
            return memo;
        }

        var seen = new Dictionary<string, CallLine>(StringComparer.Ordinal);
        List<CallLine>? lines = [];
        string? shadowed = null;
        var size = 0;
        var rowSize = 0;
        // Code taken from script files is read as those files (PsFileCode): the command as read.
        var read = FileCode(command);
        foreach (var text in rewritten is null || rewritten == read ? [read] : new[] { read, rewritten })
        {
            if (!CallSiteLines(text, seen, lines, ref shadowed, ref size, ref rowSize))
            {
                lines = null;
                break;
            }
        }

        var result = new CallSiteMemo(command, rewritten, lines, shadowed, rowSize > MaxCallSiteText);
        _lastCallSite = result;
        return result;
    }

    private sealed record CallSiteMemo(string Command, string? Rewritten, IReadOnlyList<CallLine>? Lines, string? Shadowed, bool RowTooMany);

    // The arguments of a distinct call: whether a call with them is judged for any reason but a
    // literal name the command does not define, with no signal before it (General); the names judged
    // only as themselves (Own); and whether the other rules judge it (Legacy: a call of a row program
    // the guard knows, given a word it cannot read, is judged for the autonomy rows alone, task 4c).
    private sealed class CallLine(string args)
    {
        public string Args { get; } = args;

        public bool General { get; set; }

        public bool Legacy { get; set; }

        public HashSet<string> Own { get; } = new(StringComparer.OrdinalIgnoreCase);

        // A program word the guard does not know, with no signal before it (D-a): judged as each program.
        public bool Unknown { get; set; }

        // The guarded programs judged as themselves only (written as called).
        public HashSet<string> Self { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static CallSiteMemo? _lastCallSite;

    // The arguments of each call of `command` the call site judges, added to `lines` once; false
    // when they pass MaxCallSiteText. A program the search path may shadow sets `shadowed`.
    private static bool CallSiteLines(string command, Dictionary<string, CallLine> seen, List<CallLine> lines, ref string? shadowed, ref int size,
        ref int rowSize)
    {
        if (command.Length == 0)
        {
            return true;
        }

        var quoted = QuotedMask(command);
        var signals = Signals(command, quoted);
        var depths = signals.FirstEnd < int.MaxValue ? BlockDepths(command, quoted) : null;
        var values = VariableValues(command);
        Dictionary<string, string>? leaves = null;
        HashSet<string>? blocks = null;
        Dictionary<string, List<List<string>>>? splats = null;
        foreach (var (at, written, wasDynamic, argsAt) in Calls(command, quoted))
        {
            // A program in a variable the command sets to a literal (`$h = 'tool.ps1'; & $h -Action a`)
            // is that literal, read as a program written out (gate of 2026-12-18).
            var program = written;
            var dynamic = wasDynamic;
            var located = false;
            // A path with a blank in it is held whole by its variable ($tf = 'C:\Program Files\...\TF.exe').
            if (dynamic && (ResolvedWord(written, values) ?? (Ps.RxMatch(written, @"^\$(?<name>\w+)$") is { Success: true } plain &&
                    values.TryGetValue(plain.Groups["name"].Value, out var whole) ? whole : null)) is { Length: > 0 } resolved && resolved.IndexOf('$') < 0)
            {
                program = resolved;
                dynamic = false;
            }
            else if (dynamic && Ps.RxMatch(written, PathMember) is { Success: true } variable &&
                     (leaves ??= ProgramLeaves(command)).TryGetValue(variable.Groups["name"].Value, out var leaf))
            {
                // A program named in a path from a folder known only when it runs: read by its name.
                program = leaf;
                dynamic = false;
                located = true;
            }
            else if (dynamic && ReplacedLiteral(written, values) is { } replaced)
            {
                // ($s -replace 'old', 'new'), $s a literal: the path it makes, a program written out.
                program = replaced;
                dynamic = false;
            }
            else if (dynamic && (JoinPathLeaf(written) ?? PathLeaf(written)) is { } joined)
            {
                program = joined;
                dynamic = false;
                located = true;
            }

            // A script block the command writes and holds in a variable, passing on nothing it is given:
            // judged where it is written (PlainBlockVariables), its call read like a defined function's.
            var block = dynamic && Ps.RxMatch(written, @"^\$(?<name>\w+)$") is { Success: true } held &&
                (blocks ??= PlainBlockVariables(command)).Contains(held.Groups["name"].Value);
            if (block)
            {
                program = written[1..];
                dynamic = false;
            }

            var harmless = block || Known(program) || signals.Plain.Contains(program);

            // After the first signal statement (the calls in its own arguments run before it), or in a
            // block (a loop or a function body may run after it); a path cmdlet in a signal statement's
            // own arguments (Set-Location (Join-Path ...)) only computes its path.
            var afterSignal = depths is not null && (at >= signals.FirstEnd || depths[at] > 0) &&
                !(Ps.In(program, PathCmdlets) && signals.Spans.Any(s => at > s.Start && at < s.End));
            var afterStrong = afterSignal && signals.StrongEnd < int.MaxValue && (at >= signals.StrongEnd || depths![at] > 0);

            // After a write of the search path, a program it can find there, or a program in a variable
            // or an expression (& $_ after Get-Command dotnet), unless that is a literal path with a folder:
            // refused, whatever the command writes (fix round 1, C2 and C3: a script body the command
            // writes may not be the one that runs).
            if (depths is not null && (at >= signals.SearchEnd || signals.SearchEnd < int.MaxValue && depths[at] > 0) &&
                !located && (dynamic ? !FolderPath(program, values) : Shadowable(program, signals)))
            {
                shadowed ??= program;
            }

            // An output cmdlet's arguments are data only when no signal comes before it (nor may, from a
            // block): a signal may have redefined the cmdlet (B1; fix round 1, C4: an import too).
            var data = Ps.In(program, DataCmdlets) && !signals.Named.Contains(program) &&
                (signals.FirstEnd == int.MaxValue || at < signals.FirstEnd && (depths is null || depths[at] == 0));

            // A guarded program given a splat or an expression (git @a, git ('pu'+'sh')): it may hold
            // any verb, so it is judged too.
            var legacy = located || !(!afterSignal && !dynamic && !signals.Named.Contains(program) && harmless &&
                !(Guarded(program) && CallRest(command, argsAt) is { } own && Ps.CMatch(own, DynamicArgument)));

            // A row program the guard knows (az, dotnet, docker) given a word it cannot read: judged
            // for the autonomy rows alone (task 4c, C2), on a budget of its own.
            if (!legacy && !(AutonomyPrograms.Contains(LeafName(program)) && rowSize <= MaxCallSiteText &&
                             CallRest(command, argsAt) is { } mine && mine.AsSpan().IndexOfAny('$', '(', '@') >= 0))
            {
                continue;
            }

            if (StatementRest(command, argsAt, MaxCallSiteText - (legacy ? size : rowSize), call: true) is not { } rest)
            {
                if (legacy)
                {
                    return false;
                }

                rowSize = MaxCallSiteText + 1;
                continue;
            }

            // A literal program name the command does not define, with no signal before it: judged by a
            // rule that reads no script body only as itself (task 4c; after a signal every call is
            // judged as each program, the coordinator's ruling of 2026-12-17).
            var bareOnly = !afterSignal && !dynamic && !signals.Named.Contains(program);

            // Such a program the guard does not know (a script, a function from a file the command
            // dot-sources, a tool) is read for its literal words only (gate of 2026-12-18): a value it
            // cannot read is an argument, not a verb hidden in a variable. What the command defines, a
            // program held in a value, and every call after a signal keep the strict reading.
            // After a weak signal only, every call but a guarded program and a name the command defines
            // is read the same way.
            var opaque = !dynamic && !signals.Named.Contains(program) && !afterStrong && (bareOnly ? !harmless : !Guarded(program));

            // After a weak signal only, a guarded program written out (`& $tf vc undo $f`, $tf a literal
            // path) is judged as itself on its own words, and as every program on words it cannot read
            // read as values: a file a weak write may put in its place runs what it holds, whatever
            // words it is given (gate of 2026-12-18).
            var split = afterSignal && !afterStrong && !dynamic && !located && !signals.Named.Contains(program) && Guarded(program);
            (bool Opaque, bool SelfOnly)[] ways = split ? [(false, true), (true, false)] : [(opaque, false)];

            // A splat of an array of words the guard reads (git @g log), each array a loop takes
            // (foreach ($a in @(@('-C', $r, 'status'), ...)) { git @a }): judged as those words.
            foreach (var one in SplatExpansions(rest, splats ??= SplatAlternatives(command, values)))
            foreach (var (opaqueWords, selfOnly) in ways)
            {
                var args = CallSiteArguments(one, values, data, opaqueWords);
                if (seen.TryGetValue(args, out var line))
                {
                    // Charged to the other rules' budget the first time they judge it.
                    if (legacy && !line.Legacy)
                    {
                        size += args.Length + 2;
                        if (size > MaxCallSiteText)
                        {
                            return false;
                        }
                    }

                    Mark(line, selfOnly);
                    continue;
                }

                if (legacy)
                {
                    size += args.Length + 2;
                    if (size > MaxCallSiteText)
                    {
                        return false;
                    }
                }
                else
                {
                    rowSize += args.Length + 2;
                    if (rowSize > MaxCallSiteText)
                    {
                        continue;
                    }
                }

                line = new CallLine(args);
                Mark(line, selfOnly);
                seen.Add(args, line);
                lines.Add(line);
            }

            void Mark(CallLine l, bool selfOnly)
            {
                l.Legacy |= legacy;
                if (bareOnly || selfOnly)
                {
                    l.Own.Add(LeafName(program));

                    // A known program, judged only because a guarded one is given a word the guard
                    // cannot read (git @a, Invoke-RestMethod -Body (...)): judged as itself, not as
                    // each guarded program (gate of 2026-12-18). An unknown name is judged as each.
                    if (harmless)
                    {
                        l.Self.Add(located ? LeafName(program) : program);
                    }
                    else
                    {
                        l.Unknown = true;
                    }
                }
                else
                {
                    l.General = true;
                }
            }
        }

        return true;
    }

    // At most this many readings of one call through the arrays its splats may stand for.
    private const int MaxSplatReadings = 16;

    // A call's argument text with each splat of an array the guard reads put in place, once per array
    // it may stand for; the text itself when it splats none (a splat it cannot read stays, and is
    // judged as a word it cannot read).
    private static List<string> SplatExpansions(string rest, Dictionary<string, List<List<string>>> splats)
    {
        List<string> readings = [rest];
        if (splats.Count == 0 || rest.IndexOf('@') < 0)
        {
            return readings;
        }

        foreach (Match m in Ps.RxMatches(rest, @"(?<![^\s])@(?<name>\w+)(?=\s|$)").Reverse())
        {
            if (!splats.TryGetValue(m.Groups["name"].Value, out var alternatives) || alternatives.Count * readings.Count > MaxSplatReadings)
            {
                continue;
            }

            readings = [.. readings.SelectMany(r => alternatives.Select(words =>
                r[..m.Index] + string.Join(' ', words.Select(Quoted)) + r[(m.Index + m.Length)..]))];
        }

        return readings;
    }

    // The arrays of words a splat stands for (gate of 2026-12-18): a variable the command assigns
    // once with =, and sets no other way, to a list of words it reads (`$g = @('-C', "$root\docs")`),
    // or a foreach variable, set no other way, over a list of such lists (each one a reading).
    private static Dictionary<string, List<List<string>>> SplatAlternatives(string command, Dictionary<string, string?> values)
    {
        var splats = new Dictionary<string, List<List<string>>>(StringComparer.OrdinalIgnoreCase);
        if (command.IndexOf('@') < 0)
        {
            return splats;
        }

        var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        VariableValues(command, touched);
        var assigned = Assignments(command).GroupBy(m => m.Groups["name"].Value, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var loops = Ps.RxMatches(command, ForeachVariable).GroupBy(m => m.Groups["name"].Value, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        foreach (var (name, sets) in assigned)
        {
            if (sets.Count == 1 && sets[0].Groups["op"].Value == "=" && !touched.Contains(name) && !loops.ContainsKey(name) && !Changed(command, name) &&
                StatementRest(command, sets[0].Index + sets[0].Length, MaxCallText) is { } rhs && ArrayWords(rhs, values) is { } words)
            {
                splats[name] = [words];
            }
        }

        foreach (var (name, each) in loops)
        {
            if (each.Count != 1 || assigned.ContainsKey(name) || Changed(command, name) || ForeachList(command, each[0]) is not { } list)
            {
                continue;
            }

            var items = SplitTopLevel(Ps.RxMatch(list, @"^@\((?<inner>[\s\S]*)\)$") is { Success: true } a ? a.Groups["inner"].Value : list);
            var alternatives = new List<List<string>>();
            foreach (var item in items.Select(i => i.Trim()).Where(i => i.Length > 0))
            {
                if ((item.StartsWith("@(", StringComparison.Ordinal) ? ArrayWords(item, values) : ArrayWords("@(" + item + ")", values)) is not { } words)
                {
                    alternatives = null;
                    break;
                }

                alternatives.Add(words);
            }

            if (alternatives is { Count: > 0 })
            {
                splats[name] = alternatives;
            }
        }

        return splats;
    }

    // Whether the command may change an array in place: an item assigned (`$g[1] = 'push'`), a method
    // called on it, the array given to a static method ([array]::Reverse($g)).
    private static bool Changed(string command, string name) =>
        Ps.RxMatches(command, ChangedArray).Any(m => m.Groups["name"].Value.Equals(name, StringComparison.OrdinalIgnoreCase));

    private const string ChangedArray =
        @"(?i)\$(?:\w+:)?(?<name>\w+)\s*(?:\[[^\]]*\]\s*[+*/%-]?=(?!=)|\.\s*\w+\s*\()|::\s*\w+\s*\([^)]*\$(?:\w+:)?(?<name>\w+)\b";

    // The collection a foreach loop walks, as written between in and its closing parenthesis.
    private static string? ForeachList(string command, Match loop)
    {
        var open = command.LastIndexOf('(', loop.Index + loop.Length - 1);
        var close = open < 0 ? -1 : Closing(command, open);
        return close < 0 ? null : command[(loop.Index + loop.Length)..close].Trim();
    }

    // The words of a literal array (@('a', "$r\x", 'b') or 'a', 'b'), each one the guard reads; null
    // otherwise.
    private static List<string>? ArrayWords(string value, Dictionary<string, string?> values)
    {
        var text = value.Trim();
        if (text.StartsWith("@(", StringComparison.Ordinal))
        {
            if (Closing(text, 1) != text.Length - 1)
            {
                return null;
            }

            text = text[2..^1];
        }

        var words = new List<string>();
        foreach (var item in SplitTopLevel(text.Replace('\n', ',').Replace('\r', ',')).Select(i => i.Trim()).Where(i => i.Length > 0))
        {
            if (ResolvedWord(item, values) is not { } word || word.IndexOf('$') >= 0)
            {
                return null;
            }

            words.Add(word);
        }

        return words.Count > 0 ? words : null;
    }

    // Whether a program in a variable or an expression resolves to a literal path with a folder (the
    // search path does not find it).
    private static bool FolderPath(string program, Dictionary<string, string?> values) =>
        ResolvedWord(program, values) is { } path && path.IndexOfAny(['\\', '/']) >= 0;

    // A program after a write of the search path that a script or module there could stand in for: a
    // bare name the command does not define itself and not a command of the always-loaded module.
    private static bool Shadowable(string program, SignalFacts signals) =>
        program.Length > 0 && program.IndexOfAny(['\\', '/']) < 0 && !signals.Named.Contains(program) && !Ps.In(program, CoreCommands);

    private const string ShadowedCall =
        "a call of {0} after the command changes the program search path (PATH, PATHEXT or PSModulePath): a script or module there may stand in for it, and the guard cannot read it before it runs. Call the program by its full path, or leave the search path as it is.";

    // For each position, how many braces enclose it (outside quotes).
    private static int[] BlockDepths(string command, bool[] quoted)
    {
        var depths = new int[command.Length + 1];
        var depth = 0;
        for (var i = 0; i < command.Length; i++)
        {
            if (!quoted[i] && command[i] == '}' && depth > 0)
            {
                depth--;
            }

            depths[i] = depth;
            if (!quoted[i] && command[i] == '{')
            {
                depth++;
            }
        }

        depths[command.Length] = depth;
        return depths;
    }

    // Each distinct call is judged once per guarded program (10 for core.remote-writes, 16 for
    // core.self-protection): 32 KB of arguments is about half a megabyte of judged text per rule,
    // what the 2 s budget holds. More is refused (fail closed), and the reason says to split the command.
    private const string TooManyCalls =
        "a command with more calls of programs the guard does not know (or of names the command may redefine) than it judges: they cannot be read before they run. Run them in smaller commands.";

    // A splat other than the arguments a function passes on, a parenthesised expression or a
    // subexpression, as one of a call's own words.
    private const string DynamicArgument = @"(?i)(?:^|\s)(?:@(?!(?:args|PSBoundParameters)\b)\w+(?=\s|$)|\$?\(|@\()";

    // The cmdlets that only compute a path, in a signal statement's own arguments.
    private static readonly string[] PathCmdlets = ["Join-Path", "Split-Path", "Resolve-Path", "Convert-Path", "Get-Location", "Test-Path", "gl", "pwd", "rvpa", "cvpa"];

    // The cmdlets whose arguments are data to show (a variable there is no verb).
    private static readonly string[] DataCmdlets =
        ["Write-Output", "Write-Host", "Write-Verbose", "Write-Warning", "Write-Information", "Write-Debug", "Out-Host", "Out-String", "echo", "write"];

    // An option written the PowerShell way (one dash, a name of two characters or more): git and the
    // other guarded programs have no such switch, so the word after it is its value, not a verb.
    private const string NamedOption = @"^-[A-Za-z][A-Za-z0-9]+$";

    // The programs whose verb the rules read, besides the remote-write ones (the file cmdlets take paths).
    private static readonly string[] VerbPrograms = ["irm", "iwr", "docker", "wsl", "claude", "sc.exe", "net", "systemctl", "launchctl", "service", "apdlc", "terroir"];

    // Whether a program word names a guarded program whose verb the rules read (by its own name, or by path with .exe).
    private static bool Guarded(string program)
    {
        var leaf = program[(program.LastIndexOfAny(['\\', '/']) + 1)..];
        if (Ps.Match(leaf, ProgramExtension))
        {
            leaf = leaf[..^4];
        }

        return RemoteWritePrograms.Where(p => p != "Start-Process").Concat(VerbPrograms).Contains(leaf, StringComparer.OrdinalIgnoreCase);
    }

    // A program word's name: its last path part, .exe or .com dropped.
    private static string LeafName(string program)
    {
        var leaf = program[(program.LastIndexOfAny(['\\', '/']) + 1)..];
        return Ps.Match(leaf, ProgramExtension) ? leaf[..^4] : leaf;
    }

    // Whether a program word names a command the guard knows: a built-in or a known program, by its
    // own name, module-qualified or by path (.exe dropped). A script is not known (I5): no rule reads
    // it with the arguments of the call, so its call is judged here like any unknown program.
    private static bool Known(string program)
    {
        var leaf = program[(program.LastIndexOfAny(['\\', '/']) + 1)..];
        if (Ps.Match(leaf, ProgramExtension))
        {
            leaf = leaf[..^4];
        }

        return leaf.Length > 0 && KnownCommands.Contains(leaf);
    }

    // The arguments of one call as the guarded programs would get them: a value the command sets to a
    // literal in place of its variable (quoted), anything else the guard cannot read as a variable. A
    // variable after a named option is that option's value (-Path:$x); the arguments of an output
    // cmdlet are data (`data`: no signal the command writes comes before it).
    private static string CallSiteArguments(string rest, Dictionary<string, string?> values, bool data, bool opaque = false)
    {
        var mapped = CallSiteWords(rest, values, data);
        if (opaque)
        {
            for (var i = 0; i < mapped.Count; i++)
            {
                mapped[i] = OpaqueWord(mapped[i]);
            }
        }

        return string.Join(' ', mapped);
    }

    // A word the guard cannot read, as an argument of a program defined outside the command (gate of
    // 2026-12-18): a plain value, its option's name kept.
    private static string OpaqueWord(string word)
    {
        var colon = word.StartsWith('-') ? word.IndexOf(':', StringComparison.Ordinal) : -1;
        var value = colon > 0 ? word[(colon + 1)..] : word;
        if (value.Length == 0 || !(value[0] is '$' or '@' or '(' or '{' || value[0] == '"' && value.IndexOf('$') >= 0))
        {
            return word;
        }

        return (colon > 0 ? word[..(colon + 1)] : "") + OpaqueValue;
    }

    private const string OpaqueValue = "'value'";

    private static List<string> CallSiteWords(string rest, Dictionary<string, string?> values, bool data)
    {
        var words = Words(rest);
        var mapped = new List<string>(words.Count);
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];

            // What a function passes on is judged where the function is called.
            if (Ps.Match(w, ForwardedArguments))
            {
                continue;
            }

            // A redirection is no argument (2>$null, *>&1, > out.txt): the program never gets it.
            if (Ps.CMatch(w, @"^[1-6*]?>>?(?:&[1-6])?$"))
            {
                i += w.Contains('&', StringComparison.Ordinal) ? 0 : 1;
                continue;
            }

            if (Ps.CMatch(w, @"^[1-6*]?>>?\S+$"))
            {
                continue;
            }

            var word = CallSiteWord(w, values);
            if (data && word.StartsWith('$'))
            {
                word = "data";
            }

            if (Ps.CMatch(w, NamedOption) && i + 1 < words.Count && words[i + 1] is { Length: > 0 } next && next[0] is '$' or '(' or '@')
            {
                mapped.Add(w + ":" + CallSiteWord(next, values));
                i++;
                continue;
            }

            mapped.Add(word);
        }

        return mapped;
    }

    private static string CallSiteWord(string w, Dictionary<string, string?> values)
    {
        if (w.Length == 0 || Ps.CMatch(w, BareWord))
        {
            return w;
        }

        if ((w[0] == '$' || w[0] == '@') && Ps.CMatch(w[1..], @"^(?:\{\w+\}|\w+)$"))
        {
            var name = w[1..].Trim('{', '}');
            return values.TryGetValue(name, out var value) && value is not null ? Quoted(value) : "$" + name;
        }

        if (w[0] == '(' || w.StartsWith("$(", StringComparison.Ordinal) || w.StartsWith("@(", StringComparison.Ordinal) || w[0] == '@')
        {
            return StaticString(w) is { } literal ? Quoted(literal) : "$expr";
        }

        return w;
    }

    private const string ForwardedArguments = @"(?i)^[$@](?:args|input|PSBoundParameters)$";

    private static string Quoted(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    // Each call in the command: where its program word is, the word (unquoted, or the variable or expression it is),
    // whether that word is a value rather than a name, and where its arguments start. A statement
    // starts at the start, after ; | & a line break, an opening bracket or brace, an assignment's =,
    // and after return or throw; quoted text is no call, a subexpression inside double quotes is.
    private static IEnumerable<(int At, string Program, bool Dynamic, int ArgsAt)> Calls(string command, bool[] quoted)
    {
        for (var i = -1; i < command.Length; i++)
        {
            if (i >= 0)
            {
                if (quoted[i])
                {
                    continue;
                }

                var c = command[i];
                if (c == '`')
                {
                    i++;
                    continue;
                }

                // ${name} is a variable, not a block.
                if (!(c is ';' or '|' or '\r' or '\n' or '(' or '&' || c == '{' && (i == 0 || command[i - 1] != '$') || c == '=' && AssignmentEquals(command, i)))
                {
                    continue;
                }
            }

            if (Head(command, i + 1, 0) is { } call)
            {
                yield return call;
            }
        }
    }

    // The call starting at `at` (past blanks), if the statement there is one.
    private static (int At, string Program, bool Dynamic, int ArgsAt)? Head(string command, int at, int depth)
    {
        var j = SkipBlanks(command, at);
        if (j >= command.Length || depth > 2)
        {
            return null;
        }

        var callOperator = false;
        if (command[j] == '&')
        {
            if (j + 1 < command.Length && command[j + 1] == '&')
            {
                return null;
            }

            callOperator = true;
            j = SkipBlanks(command, j + 1);
        }
        else if (command[j] == '.' && j + 1 < command.Length && char.IsWhiteSpace(command[j + 1]))
        {
            callOperator = true;
            j = SkipBlanks(command, j + 1);
        }

        if (j >= command.Length)
        {
            return null;
        }

        var c = command[j];
        if (c is '$' or '(' or '{' or '\'' or '"' or '@')
        {
            if (!callOperator || c is '{' or '@')
            {
                // foreach ($f in <pipeline>): the pipeline after in is a statement.
                if (c == '$' && Ps.RxMatch(command[j..Math.Min(command.Length, j + 256)], @"^\$[\w:]+\s+in\s+") is { Success: true } loop)
                {
                    return Head(command, j + loop.Length, depth + 1);
                }

                return null;
            }

            var end = WordEnd(command, j);
            var word = command[j..end];
            if (c is '\'' or '"' && StaticString(word) is { } literal)
            {
                return (j, literal, false, end);
            }

            if (c == '"' && word.IndexOfAny(['$', '`']) < 0 || c == '\'')
            {
                return (j, Ps.Unquote(word), false, end);
            }

            return (j, word, true, end);
        }

        if (!(char.IsLetterOrDigit(c) || c is '_' or '.' or '\\' or '/' or '~' or '%' or '?'))
        {
            return null;
        }

        var stop = j;
        while (stop < command.Length && !char.IsWhiteSpace(command[stop]) && command[stop] is not (';' or '|' or '&' or '(' or ')' or '{' or '}' or '=' or ',' or '\'' or '"' or '<' or '>'))
        {
            stop++;
        }

        var name = command[j..stop].Replace("`", "", StringComparison.Ordinal);
        if (name.Length == 0 || Ps.CMatch(name, NumberLike))
        {
            return null;
        }

        // A hashtable key or an assignment to a bare name is no call.
        var next = SkipBlanks(command, stop);
        if (next < command.Length && command[next] == '=' && (next + 1 >= command.Length || command[next + 1] != '='))
        {
            return null;
        }

        if (PipelineKeywords.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return Head(command, stop, depth + 1);
        }

        if (StatementKeywords.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        return (j, name, false, stop);
    }

    // The end of the word starting at `at`: blanks, ; | and closing brackets outside quotes and brackets end it.
    private static int WordEnd(string s, int at)
    {
        var depth = 0;
        for (var i = at; i < s.Length; i++)
        {
            var c = s[i];
            if (c is '\'' or '"')
            {
                var end = QuoteEnd(s, i);
                if (end < 0)
                {
                    return s.Length;
                }

                i = end;
            }
            else if (c == '`')
            {
                i++;
            }
            else if (c is '(' or '{' or '[')
            {
                depth++;
            }
            else if (c is ')' or '}' or ']')
            {
                if (--depth < 0)
                {
                    return i;
                }
            }
            else if (depth == 0 && (char.IsWhiteSpace(c) || c is ';' or '|' or '&'))
            {
                return i;
            }
        }

        return s.Length;
    }

    // An = that assigns: after a variable (members, indexes, a compound operator) or after a blank
    // (a hashtable key), not inside a word (--author=x, -p:Configuration=Release).
    private static bool AssignmentEquals(string s, int i)
    {
        if (i + 1 < s.Length && s[i + 1] == '=' || i > 0 && s[i - 1] == '=')
        {
            return false;
        }

        var k = i - 1;
        // A compound operator: +=, -=, ??= and the like.
        for (var ops = 0; ops < 2 && k >= 0 && s[k] is '+' or '-' or '*' or '/' or '%' or '?'; ops++)
        {
            k--;
        }

        if (k >= 0 && char.IsWhiteSpace(s[k]))
        {
            return true;
        }

        while (k >= 0 && (char.IsLetterOrDigit(s[k]) || s[k] is '_' or ':' or '.' or '[' or ']' or '{' or '}'))
        {
            k--;
        }

        return k >= 0 && s[k] == '$';
    }

    // What in the command can define a command (ruling D-b): where the first signal statement ends
    // (int.MaxValue: none; 0 with a trap, which runs before the statements written above it), the
    // span of each signal statement, and the names the command defines in a form the guard reads (an
    // alias or a function name written out), judged wherever they are called. A later signal statement
    // is itself a call after a signal: an earlier one may have redefined its cmdlet (C1).
    private static SignalFacts Signals(string command, bool[] quoted)
    {
        var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var plain = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var spans = new List<(int Start, int End)>();
        var firstEnd = int.MaxValue;
        var strongEnd = int.MaxValue;
        void At(int at, bool weak = false)
        {
            var end = at + (StatementRest(command, at, MaxCallText, call: true)?.Length ?? command.Length - at);
            spans.Add((at, end));
            firstEnd = Math.Min(firstEnd, end);
            if (!weak)
            {
                strongEnd = Math.Min(strongEnd, end);
            }
        }

        var aliases = Aliases(command);
        foreach (var name in aliases.Keys)
        {
            if (name != "*")
            {
                named.Add(name);
            }
        }

        // Aliases the guard does not read by name (a variable, on the drive, imported) or whose target it does not read, a trap: from the start.
        if (aliases.ContainsKey("*") || aliases.Values.Any(v => v.Length == 0) || Ps.RxMatches(command, TrapKeyword).Any(m => !quoted[m.Index]))
        {
            firstEnd = 0;
            strongEnd = 0;
        }

        foreach (Match m in Ps.RxMatches(command, AliasDefinition))
        {
            if (AliasWords(m.Groups["rest"].Value).Name is null)
            {
                At(m.Index);
            }
        }

        // A function or filter keyword whose name the guard does not read.
        var defined = new HashSet<int>();
        // A function whose body passes on nothing it was given ($args, $input, the bound parameters, a
        // splat, the invocation) is judged in its body, where its parameters are variables the guard
        // cannot read: its calls are no call of a redefined name (gate of 2026-12-18).
        IReadOnlySet<string>? forwarding = null;
        var invocation = command.Contains("MyInvocation", StringComparison.OrdinalIgnoreCase);
        foreach (Match m in Ps.RxMatches(command, FunctionDefinition))
        {
            if (!quoted[m.Index])
            {
                if (invocation || (forwarding ??= ArgsFunctions(command)).Contains(m.Groups["name"].Value))
                {
                    named.Add(m.Groups["name"].Value);
                }
                else
                {
                    plain.Add(m.Groups["name"].Value);
                }

                defined.Add(m.Index);
            }
        }

        foreach (Match m in Ps.RxMatches(command, FunctionKeyword))
        {
            if (!quoted[m.Index] && !defined.Contains(m.Index))
            {
                At(m.Index);
            }
        }

        // The drives named in any spelling (quotes and backticks inside the word), the script API,
        // imports and Invoke-Expression, dynamic member access, a mapped drive. The program search path
        // (I4) counts below, through SearchPathWrites, which leaves the machine reload out (task 4c,
        // round 1: the reload defines no command, and npm install after it is no helm install).
        foreach (var pattern in new[] { DriveText, ApiSignal, InvokeSignal })
        {
            if (Ps.Matches(command, pattern) is { Success: true } m)
            {
                At(m.Index);
            }
        }

        // The script API, but for the uses that run nothing the guard cannot read (PsScriptApi).
        if (ScriptApiAt(command, quoted) is var api && api >= 0)
        {
            At(api);
        }

        // An import (fix round 1, C4 ruling): a signal, but for an assembly loaded by name
        // (Add-Type -AssemblyName System.Web), which defines no command. A module imported by a shipped
        // name is one (fix round 2, N2: the module path may find another module of that name first).
        foreach (Match m in Ps.RxMatches(command, ImportSignal))
        {
            if (!quoted[m.Index] && !ImportByName(command, m))
            {
                At(m.Index);
            }
        }

        // A member named by a quoted literal that is no script API member ($w.fields.'System.State', a
        // JSON read) names a property: no signal (gate of 2026-12-18).
        foreach (Match m in Ps.RxMatches(command, DynamicMember))
        {
            if (!quoted[m.Index] && !LiteralMember(command, m) && !ComputedRead(command, m))
            {
                At(m.Index);
                break;
            }
        }

        foreach (Match m in Ps.RxMatches(command, DriveCmdlet))
        {
            if (!InQuotedText(command, quoted, m))
            {
                At(m.Index);
            }
        }

        // A location moved to a path that could name the alias: or function: drive; an item cmdlet
        // that may write them.
        // A location moved where the guard cannot tell (fed by the pipeline, no path word, - or +: the
        // location history, B3) or to a path that could name the drives.
        var facts = DefinitionFacts(command);
        foreach (Match m in Ps.RxMatches(command, LocationCmdlet))
        {
            if (InQuotedText(command, quoted, m))
            {
                continue;
            }

            var target = LocationTarget(command, m);
            if (target is null || Literal(target) is null && facts.Risky(target, m.Index))
            {
                At(m.Index, weak: target is not null && WeakPath(target));
            }
        }

        foreach (Match m in Ps.RxMatches(command, ItemCmdlet))
        {
            if (!InQuotedText(command, quoted, m) && ItemDefines(command, m, facts))
            {
                At(m.Index, weak: WeakItem(command, m));
            }
        }

        // The program search path written in any spelling (B2): from there a known name may run a
        // script or a module the command put in its way.
        var searchEnd = int.MaxValue;
        foreach (var at in SearchPathWrites(command, quoted, facts))
        {
            At(at);
            searchEnd = Math.Min(searchEnd, spans[^1].End);
        }

        plain.ExceptWith(named);
        return new SignalFacts(firstEnd, searchEnd, spans, named, plain, strongEnd);
    }

    // A weak signal (gate of 2026-12-18): an item cmdlet or a location move whose only unread paths
    // are variables or double-quoted strings of variables (`Copy-Item $src $d`, `Set-Content $f $t`,
    // `Set-Location $S`), the file work agents do every day. It could name the alias: or function: drive
    // only through a variable set elsewhere; a value it writes is read (UnreadBody). After one, calls are
    // judged for their literal words. A computed path, a script block or splat, the pipeline feeding it,
    // or the drives named in any spelling make a strong one.
    private static bool WeakItem(string command, Match call)
    {
        if (CallRest(command, call.Index + call.Length) is not { } rest || PipedInto(command, call.Index))
        {
            return false;
        }

        // Nested path cmdlets (Join-Path $a (Split-Path $b -Leaf)) are replaced from the inside out.
        var text = rest;
        for (var k = 0; k < 4; k++)
        {
            var next = Ps.Rx(PathSubexpression, false).Replace(text, "$p");
            if (next == text)
            {
                break;
            }

            text = next;
        }
        return text.IndexOfAny(['(', '+', '`', '@', '{']) < 0 && !Ps.Match(text, DriveText) && !Ps.Match(text, @"(?i)(?<![\w$])(?:env|Environment):");
    }

    private static bool WeakPath(string word) =>
        word.IndexOfAny(['(', '+', '`', '@', '{']) < 0 && !Ps.Match(word, DriveText) && (word.StartsWith('$') || word.StartsWith('"'));

    // A Join-Path or Split-Path of plain words, as an item path.
    private const string PathSubexpression = @"(?i)\(\s*(?:Join-Path|Split-Path)\s+[^()+`@{}]*\)";

    // A cmdlet name inside quoted text that is not the quoted program word itself (`"x | AC {6}"`, a
    // format string): no call (gate of 2026-12-18). `& 'Set-Item'` starts its quoted text and stays one.
    // A quoted program word is the whole quoted text: the quote before it opens, the match ends on the
    // closing one (`"AC: x"` starts with a cmdlet's alias but names none).
    private static bool InQuotedText(string command, bool[] quoted, Match m)
    {
        var at = m.Index;
        var end = m.Index + m.Length - 1;
        return quoted[at] && !(at > 0 && command[at - 1] is '\'' or '"' && !quoted[at - 1] && end > at && command[end] == command[at - 1]);
    }

    // What Signals finds: where the first signal statement ends, where the first write of the search
    // path ends (int.MaxValue: none), each signal statement's span, the names defined readably.
    private sealed record SignalFacts(int FirstEnd, int SearchEnd, List<(int Start, int End)> Spans, HashSet<string> Named, HashSet<string> Plain, int StrongEnd);

    // Add-Type with -AssemblyName and bare assembly names only: no command comes from an assembly load.
    private static bool ImportByName(string command, Match import)
    {
        if (!import.Value.Equals("Add-Type", StringComparison.OrdinalIgnoreCase) || CallRest(command, import.Index + import.Length) is not { } rest)
        {
            return false;
        }

        var words = Words(rest);
        if (words.Count >= 2 && Ps.Match(words[0], AssemblyNameOption))
        {
            return Ps.CMatch(string.Join(' ', words.Skip(1)), AssemblyNames);
        }

        // C# source given as text (-TypeDefinition, -MemberDefinition, or the source itself, a quoted
        // string or a here-string, gate of 2026-12-18): it compiles types, and a type is no command until
        // a module import, itself a signal. A file (-Path, -LiteralPath, a bare positional word), an
        // assembly option elsewhere, a splat or the pipeline stay signals.
        return words.Count >= 1 && !PipedInto(command, import.Index) && words.All(w => !IsSplat(w) && !Ps.Match(w, AssemblyNameOption) &&
            !Ps.Match(w, @"(?i)^-(?:pa(?:th?)?|li(?:t(?:e(?:r(?:a(?:l(?:p(?:a(?:th?)?)?)?)?)?)?)?)?)(?::|$)")) &&
            (Ps.Match(words[0], @"(?i)^-(?:t|ty|typ|type|typed\w*|m|me|mem\w*)(?::|$)") || words[0][0] is '\'' or '"' or '@');
    }

    private const string AssemblyNameOption = @"(?i)^-(?:as(?:s(?:e(?:m(?:b(?:l(?:y(?:n(?:a(?:me?)?)?)?)?)?)?)?)?)?|a)$";

    private const string AssemblyNames = @"^[A-Za-z_][\w.]*(?:\s*,\s*[A-Za-z_][\w.]*)*$";

    // A dynamic member access whose name is a quoted literal (no variable, no backtick) other than a
    // script API member, with no call on it.
    private static bool LiteralMember(string command, Match m)
    {
        var open = m.Groups["open"].Index;
        if (command[open] == '(')
        {
            return false;
        }

        var close = QuoteEnd(command, open);
        if (close < 0)
        {
            return false;
        }

        var name = command[(open + 1)..close];
        if (name.IndexOfAny(['$', '`']) >= 0 || Ps.Match(name.Trim(), ApiMember))
        {
            return false;
        }

        var after = SpacesAfter(command, close + 1);
        return after >= command.Length || command[after] != '(';
    }

    // The first position at or after `at` that is no space or tab (a line break ends the statement).
    private static int SpacesAfter(string command, int at)
    {
        while (at < command.Length && command[at] is ' ' or '\t')
        {
            at++;
        }

        return at;
    }

    // A member named by an expression and only read (`$row.($cols[1])`): nothing is called or assigned
    // through it, so it defines no command; one followed by a member access, a call, an index or an
    // assignment stays a signal, and DynamicApiMember still refuses the script API reached that way.
    private static bool ComputedRead(string command, Match m)
    {
        var open = m.Groups["open"].Index;
        var close = command[open] == '(' ? Closing(command, open) : command[open] == '"' ? QuoteEnd(command, open) : -1;
        if (close < 0)
        {
            return false;
        }

        var after = SpacesAfter(command, close + 1);
        return !(after < command.Length && (command[after] is '.' or '(' or '[' || command[after] == '=' && (after + 1 >= command.Length || command[after + 1] != '=')));
    }

    // The script API reached through a dynamic member name: one that reads as an API member, or one
    // the guard cannot read with more member access or a call after it (I-5).
    private static bool DynamicApiMember(string command)
    {
        if (command.IndexOf('.') < 0)
        {
            return false;
        }

        bool[]? quoted = null;
        foreach (Match m in Ps.RxMatches(command, DynamicMember))
        {
            quoted ??= QuotedMask(command);
            if (quoted[m.Index])
            {
                continue;
            }

            var open = m.Groups["open"].Index;
            var close = command[open] == '(' ? Closing(command, open) : QuoteEnd(command, open);
            if (close < 0)
            {
                return true;
            }

            var text = command[open..(close + 1)];
            var name = command[open] == '(' ? StaticString(text)
                : text.IndexOf('$') < 0 ? text[1..^1].Replace("`", "", StringComparison.Ordinal) : null;
            if (name is not null)
            {
                if (Ps.Match(name.Trim(), ApiMember))
                {
                    return true;
                }

                continue;
            }

            var after = SkipBlanks(command, close + 1);
            if (after < command.Length && command[after] is '.' or '(' or '[')
            {
                return true;
            }
        }

        return false;
    }

    // A definition whose body the guard cannot read (round 4): a value-taking item cmdlet that may
    // write the alias: or function: drive with a value that is not a literal (or none given while the
    // pipeline feeds it), a drive variable assigned such a value, an alias with neither name nor
    // target read. What runs through it cannot be judged at the call site, which sees only its arguments.
    private static bool UnreadBody(string command)
    {
        foreach (Match m in Ps.RxMatches(command, AliasDefinition))
        {
            var (name, target) = AliasWords(m.Groups["rest"].Value);
            if (name is null && target is null)
            {
                return true;
            }
        }

        foreach (Match m in Ps.RxMatches(command, DriveAssignment))
        {
            var rhs = StatementRest(command, m.Index + m.Length, MaxCallText)?.Trim();
            if (rhs is null || !ReadableValue(rhs))
            {
                return true;
            }
        }

        var facts = DefinitionFacts(command);
        bool[]? quoted = null;
        foreach (Match m in Ps.RxMatches(command, ItemCmdlet))
        {
            var cmd = m.Groups["cmd"].Value.ToLowerInvariant();
            if (InQuotedText(command, quoted ??= QuotedMask(command), m))
            {
                continue;
            }

            if (cmd is not ("set-item" or "si" or "new-item" or "ni" or "set-content" or "sc" or "add-content" or "ac") ||
                !ItemDefines(command, m, facts))
            {
                continue;
            }

            if (CallRest(command, m.Index + m.Length) is not { } rest)
            {
                return true;
            }

            // No value given while the pipeline feeds the cmdlet: the value comes from it.
            var (values, _) = ItemValues(Words(rest), takesTwo: false);
            if (values.Any(v => !ReadableValue(v)) || values.Count == 0 && PipedInto(command, m.Index))
            {
                return true;
            }
        }

        return false;
    }

    // A value the guard reads: a bare word, one literal, a script block written out.
    private static bool ReadableValue(string value)
    {
        var v = value.Trim();
        // One literal, written out (the rules read the text inside its quotes); a concatenation would
        // have to be judged as the command it makes, so it is not taken as read (C3).
        return Ps.CMatch(v, BareWord) || Ps.RxMatch(v, SingleQuoted).Success || Ps.RxMatch(v, DoubleQuoted).Success ||
            v.Length >= 2 && v[0] == '{' && Closing(v, 0) == v.Length - 1;
    }

    // The value words of an item cmdlet call: -Value and its prefixes, or the positional words past
    // the path; with an option the guard does not know, every word but known options could be the
    // value (and a splat always could).
    private static (List<string> Values, bool Uncertain) ItemValues(List<string> words, bool takesTwo)
    {
        var values = new List<string>();
        var positional = new List<string>();
        var uncertain = false;
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (w.Length > 1 && w[0] == '-' && char.IsLetter(w[1]))
            {
                var colon = w.IndexOf(':');
                var option = (colon < 0 ? w[1..] : w[1..colon]).ToLowerInvariant();
                if (ItemSwitches.Contains(option))
                {
                    continue;
                }

                if (PathOptions.Contains(option) || ValueOptions.Contains(option))
                {
                    var value = colon >= 0 ? w[(colon + 1)..] : i + 1 < words.Count ? words[++i] : "";
                    if (option == "value")
                    {
                        values.Add(value);
                    }

                    continue;
                }

                uncertain = true;
                if (colon >= 0)
                {
                    values.Add(w[(colon + 1)..]);
                }

                continue;
            }

            if (w.StartsWith('@'))
            {
                values.Add(w);
                continue;
            }

            positional.Add(w);
        }

        var paths = takesTwo ? 2 : 1;
        values.AddRange(uncertain ? positional : positional.Skip(paths));
        return (values, uncertain);
    }

    // An environment variable written as a variable ($env:NAME, ${env:NAME}, a backtick inside the braces).
    private const string EnvironmentReference = @"(?i)\$(?:\{env:(?<name>[^}]*)\}|env:(?<name>\w+))";

    // The same variable named as an item of the environment drive (env:PATH, Environment::PATH).
    private const string EnvironmentItemName =
        @"(?i)(?<![\w$:{])(?:env:|(?:Microsoft\.PowerShell\.Core\\)?Environment::)[\\/]?(?<name>PATH|PATHEXT|PSModulePath)\b";

    // A [ref] cast just before a reference: it hands the variable over to be written.
    private const string RefBefore = @"(?i)\[ref\]\s*$";

    // The keyword whose parenthesis holds a condition.
    private const string ConditionBefore = @"(?i)(?<![\w-])(?:if|elseif|while|until|switch)\s*$";

    // The commands an argument of which is only read: the read and output cmdlets, their aliases, return.
    private const string ReadCommand =
        @"(?i)^(?:(?:Get|Write|Out|Test|Select|Where|ForEach|Split|Join|ConvertTo|ConvertFrom|Measure|Sort|Format|Compare|Resolve|Group)-\w+|" +
        @"echo|write|%|\?|where|select|sort|measure|ft|fl|fw|gc|gci|ls|dir|cat|type|gi|gp|gpv|gv|gl|pwd|oh|sls|return)$";

    // A member reached through :: by a name that is not a plain word: quoted, computed, a variable, a
    // backtick inside it (a static method of an environment class the guard cannot name, C1).
    private const string StaticMember = @"::\s*(?<name>[\w`]*)(?<next>.?)";

    // PATH reloaded from the value the machine keeps (I1 ruling; fix round 2, N3: not the user's, which
    // the session can change without elevation): no folder the command chose.
    private const string ReloadPart =
        @"\[(?:System\.)?Environment\]::GetEnvironmentVariable\(\s*(?<q1>['""])Path\k<q1>\s*,\s*(?<q2>['""])Machine\k<q2>\s*\)";
    private const string PathReload = @"(?i)^" + ReloadPart + @"(?:\s*\+\s*(?<q3>['""]);\k<q3>\s*\+\s*" + ReloadPart + @")*$";
    private const string PlainAssignmentAfter = @"^\s*=(?!=)";
    private const string SetEnvironment = @"(?i)SetEnvironmentVariable\s*\(";
    private const string SearchVariableName = @"(?i)^(?:PATH|PATHEXT|PSModulePath)$";
    private static readonly string[] SearchVariables = ["PATH", "PATHEXT", "PSModulePath"];

    // The environment the next sessions start from (fix round 2, N3): the user's and the machine's
    // keys, the commands and APIs that write them.
    private const string EnvironmentKey =
        @"(?i)(?<!\w)(?:HKCU|HKEY_CURRENT_USER)(?::|\\|/)+Environment\b|" +
        @"(?<!\w)(?:HKLM|HKEY_LOCAL_MACHINE)(?::|\\|/)+SYSTEM[\\/]+(?:CurrentControlSet|ControlSet\d+)[\\/]+Control[\\/]+Session Manager[\\/]+Environment\b";
    // A short alias only where a call starts and not as a key being assigned: `$x.Sp = 1`, `@{SP = 1}`
    // and `Measure-Object Sp -Sum` name a property (gate of 2026-12-18).
    private const string PropertyCmdlet =
        @"(?i)(?<![\w$-])(?:Set-ItemProperty|New-ItemProperty|Rename-ItemProperty|Copy-ItemProperty|Move-ItemProperty|" +
        @"(?:sp|rnp|cpp|mp)(?<=(?:^|[;|\r\n{(=]|&&)\s*(?:&\s*|\.\s+)?['""]?(?:sp|rnp|cpp|mp))(?!\s*=(?!=)))(?![\w-])";
    private const string SetxCall = @"(?i)(?<![\w$.-])setx(?:\.exe)?(?![\w-])";
    private const string RegCall = @"(?i)(?<![\w$.-])reg(?:\.exe)?\s+(?<verb>add|delete|copy|import|restore|load)\b(?<rest>[^;|\r\n]*)";
    // A parameter named -RegistryKey is no registry API (gate of 2026-12-18).
    private const string RegistryApi = @"(?i)Microsoft\.Win32\.Registry|(?<![-\w])RegistryKey\b|\b(?:Open|Create)SubKey\b|\bWin32_Environment\b";
    private const string RootedPath = @"(?i)^(?:(?:Microsoft\.PowerShell\.Core\\)?Registry::|[A-Za-z]\w*:)";

    // The first argument of the call whose parenthesis opens at `open`: its literal value, or else the
    // literal text it starts with (GIT_ in 'GIT_' + $x or "GIT_$x").
    private static (string? Name, string Prefix) FirstArgumentName(string command, int open)
    {
        var close = open < command.Length && command[open] == '(' ? Closing(command, open) : -1;
        if (close < 0 || close - open > MaxCallText)
        {
            return (null, "");
        }

        var first = SplitTopLevel(command[(open + 1)..close], ',')[0].Trim();
        if (StaticString(first) is { } name)
        {
            return (name, name);
        }

        var prefix = new StringBuilder();
        foreach (var part in SplitTopLevel(first, '+').Select(p => p.Trim()))
        {
            if (StaticString(part) is { } piece)
            {
                prefix.Append(piece);
                continue;
            }

            // A double-quoted string up to its first expansion.
            if (part.Length > 1 && part[0] == '"')
            {
                var end = part.IndexOfAny(['$', '`', '"'], 1);
                prefix.Append(part[1..(end < 0 ? part.Length : end)]);
            }

            break;
        }

        return (null, prefix.ToString());
    }

    // Whether a name that starts with this literal text could be one of the search path variables.
    private static bool SearchVariablePrefix(string prefix) =>
        SearchVariables.Any(v => v.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    private const string EnvironmentLocation = @"(?i)^(?:env|Environment):";
    private const string EnvironmentItem = @"(?i)^(?:(?:Microsoft\.PowerShell\.Core\\)?Environment::|env:)";
    private const string AnyDrive = @"^(?:[A-Za-z][\w.\\]*::|[A-Za-z]\w*:)";

    // The writes of the program search path, in any spelling (B2, fix rounds 1 and 2):
    // - a reference to $env:PATH, PATHEXT or PSModulePath, or the item env:PATH, that the statement does
    //   not only read (ReadOnly): whatever stands between it and an assignment (a comment, a cast, a
    //   list, parentheses, a line continuation), a foreach variable, a [ref], a command that is no read;
    // - a static member reached by a name that is not a plain word; SetEnvironmentVariable with a name
    //   that is not one other literal, or with a target other than the process;
    // - an item cmdlet whose path could name one of them on the environment drive; a location moved
    //   onto that drive;
    // - a write of the environment the next sessions start from (registry keys, setx, reg, the
    //   registry API), which a reload puts on PATH.
    // PATH set to exactly the machine reload is not one.
    private static IEnumerable<int> SearchPathWrites(string command, bool[] quoted, PathFacts facts)
    {
        var text = Blanked(command);
        var mask = QuotedMask(text);
        foreach (Match m in Ps.RxMatches(text, EnvironmentReference))
        {
            var name = m.Groups["name"].Value.Replace("`", "", StringComparison.Ordinal);
            if (mask[m.Index] || !Ps.Match(name, SearchVariableName) || ReadOnly(text, mask, m.Index, m.Index + m.Length, item: false))
            {
                continue;
            }

            // PATH set to the machine value again (I1 ruling).
            var end = m.Index + m.Length;
            if (name.Equals("PATH", StringComparison.OrdinalIgnoreCase) &&
                Ps.RxMatch(text[end..Math.Min(text.Length, end + MaxCallText)], PlainAssignmentAfter) is { Success: true } plain &&
                StatementRest(text, end + plain.Length, MaxCallText) is { } value && Ps.RxMatch(value.Trim(), PathReload).Success &&
                !Ps.Match(text[Math.Max(0, m.Index - 256)..m.Index], @"[,(\]]\s*$"))
            {
                continue;
            }

            yield return m.Index;
        }

        foreach (Match m in Ps.RxMatches(text, EnvironmentItemName))
        {
            if (!ReadOnly(text, mask, m.Index, m.Index + m.Length, item: true))
            {
                yield return m.Index;
            }
        }

        foreach (Match m in Ps.RxMatches(command, StaticMember))
        {
            if (!quoted[m.Index] && (m.Groups["name"].Value.Contains('`') ||
                m.Groups["name"].Length == 0 && m.Groups["next"].Value is "'" or "\"" or "(" or "$" or "{"))
            {
                yield return m.Index;
            }
        }

        foreach (Match m in Ps.RxMatches(command, SetEnvironment))
        {
            if (quoted[m.Index])
            {
                continue;
            }

            var (name, prefix) = FirstArgumentName(command, m.Index + m.Length - 1);
            if ((name is not null ? Ps.Match(name, SearchVariableName) : SearchVariablePrefix(prefix)) ||
                !ProcessTarget(command, m.Index + m.Length - 1))
            {
                yield return m.Index;
            }
        }

        foreach (Match m in Ps.RxMatches(command, ItemCmdlet))
        {
            // A path the guard cannot place only through variables (a weak item write, `Copy-Item $src $d`)
            // is no search-path write: one written out, or set in the command to a value it reads, still
            // is (ItemSearchWrite gives 1), and one computed in the command is no weak write (gate of 2026-12-18).
            if (!quoted[m.Index] && m.Groups["cmd"].Value.ToLowerInvariant() is not ("set-variable" or "sv" or "new-variable" or "nv") &&
                ItemSearchWrite(command, m, facts) is var kind && kind > 0 && !(kind == 2 && WeakItem(command, m)))
            {
                yield return m.Index;
            }
        }

        foreach (Match m in Ps.RxMatches(command, LocationCmdlet))
        {
            // A target the guard cannot place is a move onto an unknown drive (DefinitionFacts): the
            // relative item paths after it count above.
            if (!quoted[m.Index] && LocationTarget(command, m) is { } target && facts.Resolved(target) is { } path &&
                Ps.Match(path, EnvironmentLocation))
            {
                yield return m.Index;
            }
        }

        foreach (var at in PersistentEnvironmentWrites(command, text, mask, quoted, facts))
        {
            yield return at;
        }
    }

    // The writes of the user's or the machine's environment (fix round 2, N3): a statement naming one
    // of their keys that is no read, an item property cmdlet on a path the guard cannot place outside
    // them, setx, reg on such a key or on a key or file it cannot read, the registry API.
    private static IEnumerable<int> PersistentEnvironmentWrites(string command, string text, bool[] mask, bool[] quoted, PathFacts facts)
    {
        foreach (Match m in Ps.RxMatches(text, EnvironmentKey))
        {
            if (!ReadOnly(text, mask, m.Index, m.Index + m.Length, item: true))
            {
                yield return m.Index;
            }
        }

        foreach (Match m in Ps.RxMatches(command, PropertyCmdlet))
        {
            if (!quoted[m.Index] && !PlacedProperty(command, m, facts))
            {
                yield return m.Index;
            }
        }

        foreach (Match m in Ps.RxMatches(command, SetxCall))
        {
            if (!quoted[m.Index])
            {
                yield return m.Index;
            }
        }

        foreach (Match m in Ps.RxMatches(command, RegCall))
        {
            if (!quoted[m.Index] && (m.Groups["verb"].Value.ToLowerInvariant() is "import" or "restore" or "load" ||
                Words(m.Groups["rest"].Value).FirstOrDefault() is not { } key || Literal(key) is not { } literal || Ps.Match(literal, EnvironmentKey)))
            {
                yield return m.Index;
            }
        }

        foreach (Match m in Ps.RxMatches(command, RegistryApi))
        {
            if (!quoted[m.Index])
            {
                yield return m.Index;
            }
        }
    }

    // Whether an item property cmdlet's paths are all placed outside the environment keys: literal,
    // rooted on a drive or the registry provider, no .. in them, none naming those keys.
    private static bool PlacedProperty(string command, Match call, PathFacts facts)
    {
        if (CallRest(command, call.Index + call.Length) is not { } rest)
        {
            return false;
        }

        var words = Words(rest);
        if (words.Any(IsSplat))
        {
            return false;
        }

        // The path: -Path, -LiteralPath and their aliases, else the first positional word; the property's
        // own options take a value; any other option leaves the path unread.
        var paths = new List<string>();
        var positional = 0;
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (w.Length > 1 && w[0] == '-' && char.IsLetter(w[1]))
            {
                var colon = w.IndexOf(':');
                var option = (colon < 0 ? w[1..] : w[1..colon]).ToLowerInvariant();
                var value = colon >= 0 ? w[(colon + 1)..] : null;
                if (option is "force" or "passthru" or "whatif" or "confirm" or "verbose" or "debug")
                {
                    continue;
                }

                if (value is null && i + 1 < words.Count)
                {
                    value = words[++i];
                }

                if (option is "path" or "literalpath" or "lp" or "pspath" or "destination")
                {
                    paths.Add(value ?? "");
                }
                else if (option is not ("name" or "value" or "propertytype" or "type" or "newname" or "erroraction" or "ea"))
                {
                    return false;
                }

                continue;
            }

            // Copy-ItemProperty and Move-ItemProperty take the destination second.
            if (positional++ == 0 || positional == 2 && Ps.Match(call.Value, @"(?i)^(?:Copy|Move)-ItemProperty$|^(?:cpp|mp)$"))
            {
                paths.Add(w);
            }
        }

        if (paths.Count == 0)
        {
            return false;
        }

        return paths.All(p => facts.Resolved(p) is { } path && Ps.Match(path, RootedPath) &&
            !path.Contains("..", StringComparison.Ordinal) && !Ps.Match(path, EnvironmentKey));
    }

    // Whether SetEnvironmentVariable's call (parenthesis at `open`) has no third argument, or one that
    // reads as the process.
    private static bool ProcessTarget(string command, int open)
    {
        var close = open < command.Length && command[open] == '(' ? Closing(command, open) : -1;
        if (close < 0 || close - open > MaxCallText)
        {
            return false;
        }

        var args = SplitTopLevel(command[(open + 1)..close], ',');
        if (args.Count < 3)
        {
            return true;
        }

        var target = args[2].Trim();
        return (StaticString(target) ?? target).Trim().Equals("Process", StringComparison.OrdinalIgnoreCase) ||
            Ps.Match(target, @"(?i)^\[(?:System\.)?EnvironmentVariableTarget\]::Process$");
    }

    // The command with comments and line continuations blanked, the same length: what stands between
    // a reference and its assignment cannot hide it (fix round 2, C1).
    private static string Blanked(string command)
    {
        var text = command.ToCharArray();
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '\'' or '"')
            {
                var end = QuoteEnd(command, i);
                if (end < 0)
                {
                    break;
                }

                i = end;
            }
            else if (c == '`')
            {
                if (i + 1 < text.Length && text[i + 1] is '\n' or '\r')
                {
                    text[i] = ' ';
                    text[i + 1] = ' ';
                    if (i + 2 < text.Length && text[i + 1] == ' ' && command[i + 1] == '\r' && text[i + 2] == '\n')
                    {
                        text[i + 2] = ' ';
                    }
                }

                i++;
            }
            else if (c == '<' && i + 1 < text.Length && text[i + 1] == '#')
            {
                var end = command.IndexOf("#>", i + 2, StringComparison.Ordinal);
                end = end < 0 ? text.Length : end + 2;
                for (var j = i; j < end; j++)
                {
                    text[j] = text[j] is '\n' or '\r' ? text[j] : ' ';
                }

                i = end - 1;
            }
            else if (c == '#' && (i == 0 || char.IsWhiteSpace(text[i - 1]) || text[i - 1] is ';' or '(' or '{' or '|'))
            {
                for (; i < text.Length && text[i] is not ('\n' or '\r'); i++)
                {
                    text[i] = ' ';
                }
            }
        }

        return new string(text);
    }

    // Whether the reference at [at, end) is only read where it stands: no assignment after it in its
    // statement (at its own depth or an enclosing one), no [ref] before it, and it sits on the right of
    // an assignment, in a condition, as an argument of a read cmdlet or of a known program, or in an
    // expression statement. `item`: an item name (env:PATH) as an argument, only read by those commands.
    private static bool ReadOnly(string text, bool[] mask, int at, int end, bool item)
    {
        // The statement's start, going back through the brackets that enclose the reference.
        var depth = 0;
        var start = 0;
        var open = -1;
        for (var i = at - 1; i >= 0; i--)
        {
            if (mask[i] && !item)
            {
                continue;
            }

            var c = text[i];
            if (mask[i])
            {
                continue;
            }

            if (c is ')' or ']')
            {
                depth++;
            }
            else if (c is '(' or '[')
            {
                if (depth > 0)
                {
                    depth--;
                }
                else if (c == '(' && open < 0)
                {
                    open = i;
                }
            }
            else if (depth == 0 && c is ';' or '\n' or '\r' or '{' or '}' or '|')
            {
                start = i + 1;
                break;
            }
        }

        // An assignment after it, up to the statement's end.
        depth = 0;
        for (var j = end; j < text.Length; j++)
        {
            if (mask[j])
            {
                continue;
            }

            var c = text[j];
            if (c is '(' or '[' || c == '{' && depth > 0)
            {
                depth++;
            }
            else if (c is ')' or ']' || c == '}' && depth > 0)
            {
                depth--;
            }
            else if (depth <= 0 && c is ';' or '\n' or '\r' or '|' or '{' or '}')
            {
                break;
            }
            else if (depth <= 0 && c == '=' && AssignmentEquals(text, j))
            {
                return false;
            }
        }

        if (Ps.Match(text[Math.Max(0, at - 64)..at], RefBefore))
        {
            return false;
        }

        var head = text[start..at];
        var first = Words(head.TrimStart().TrimStart('&', '.').TrimStart()).FirstOrDefault() ?? "";
        var command = first.Length > 0 && (char.IsLetter(first[0]) || first[0] is '%' or '?') ? first : null;
        var leaf = command?[(command.LastIndexOfAny(['\\', '/']) + 1)..];
        if (leaf is not null && Ps.Match(leaf, ProgramExtension))
        {
            leaf = leaf[..^4];
        }

        var argument = leaf is not null && (Ps.Match(leaf, ReadCommand) || KnownPrograms().Contains(leaf, StringComparer.OrdinalIgnoreCase));
        if (item)
        {
            return argument;
        }

        var assignedBefore = Enumerable.Range(start, at - start).Any(i => !mask[i] && text[i] == '=' && AssignmentEquals(text, i));
        // In a condition, or in the collection of a foreach loop (after its in, not its variable).
        var condition = open >= 0 && (Ps.Match(text[Math.Max(0, open - 64)..open], ConditionBefore) ||
            Ps.Match(text[Math.Max(0, open - 64)..open], @"(?i)(?<![\w-])foreach\s*$") && Ps.Match(text[open..at], @"(?i)\sin\s"));
        var expression = command is null && head.TrimStart() is var h && (h.Length == 0 || h[0] is '$' or '(' or '@' or '[');
        return assignedBefore || condition || argument || expression;
    }

    // How an item cmdlet call may write the search path (0 not, 1 PATH or PATHEXT, 2 the module path
    // or a name the guard cannot read): read as ItemDefines reads a path.
    private static int ItemSearchWrite(string command, Match call, PathFacts facts)
    {
        if (CallRest(command, call.Index + call.Length) is not { } rest)
        {
            return 2;
        }

        var words = Words(rest);
        if (words.Any(IsSplat))
        {
            return 2;
        }

        // New-Item with no value given (no -Value or -Target, nothing piped in): on the environment
        // drive it sets an empty value, which names no folder (`New-Item -ItemType Directory (Split-Path
        // $p)`, gate of 2026-12-18).
        if (call.Groups["cmd"].Value.ToLowerInvariant() is "new-item" or "ni" && !words.Any(w => Ps.Match(w, NewItemValueOption)) &&
            !PipedInto(command, call.Index))
        {
            return 0;
        }

        var (paths, candidates, certain) = ItemPaths(words, TakesTwo(call));
        if (paths.Count == 0 && (!certain || PipedInto(command, call.Index)))
        {
            return 2;
        }

        // A copy or a move to a file-system path (a drive letter or a known folder, through the
        // command's variables) writes no environment item, whatever its source: across providers
        // it fails (gate of 2026-12-18).
        if (TakesTwo(call) && Destination(words) is { } destination && facts.IsFileSystemPath(destination))
        {
            return 0;
        }

        var kind = 0;
        var judged = certain ? paths : candidates;

        // A copy, move or rename from the environment drive: a destination with no drive of its own is
        // on that drive (Rename-Item env:XYZ PATH writes env:PATH, fix round 1, C1).
        if (TakesTwo(call) && judged.Any(p => facts.Resolved(p) is { } from && Ps.Match(from, EnvironmentItem)))
        {
            foreach (var p in judged)
            {
                if (facts.Resolved(p) is not { } to)
                {
                    return 2;
                }

                if (!Ps.CMatch(to, AnyDrive))
                {
                    kind = Math.Max(kind, SearchName("env:" + ItemName(to)));
                }
            }
        }

        foreach (var p in judged)
        {
            // On a drive the guard cannot place (a mapped one, a relative path after a move it cannot
            // place), the item's own name tells: PATH there may be the search path.
            if (facts.MapsDrive || call.Index > facts.MovedAt && !facts.IsRooted(p))
            {
                kind = Math.Max(kind, facts.Resolved(p) is { } path ? SearchName("env:" + ItemName(path)) : 2);
                continue;
            }

            kind = Math.Max(kind, facts.SearchRisky(p, call.Index));
        }

        return kind;
    }

    // The destination of a copy, a move or a rename: -Destination (or -NewName), else the second
    // positional word; null when an option the guard does not know leaves it uncertain.
    private static string? Destination(List<string> words)
    {
        string? destination = null;
        var positional = 0;
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (w.Length > 1 && w[0] == '-' && char.IsLetter(w[1]))
            {
                var colon = w.IndexOf(':');
                var option = (colon < 0 ? w[1..] : w[1..colon]).ToLowerInvariant();
                if (ItemSwitches.Contains(option))
                {
                    continue;
                }

                if (!PathOptions.Contains(option) && !ValueOptions.Contains(option))
                {
                    return null;
                }

                var value = colon >= 0 ? w[(colon + 1)..] : i + 1 < words.Count ? words[++i] : null;
                if (option is "destination" or "newname")
                {
                    destination = value;
                }

                continue;
            }

            if (positional++ == 1)
            {
                destination ??= w;
            }
        }

        return destination;
    }

    private const string NewItemValueOption = @"(?i)^-(?:va(?:l(?:ue?)?)?|ta(?:r(?:g(?:et?)?)?)?)(?::|$)";

    // The last name of an item path, past its drive and folders.
    private static string ItemName(string path)
    {
        var name = path[(path.LastIndexOf(':') + 1)..];
        return name[(name.LastIndexOfAny(['\\', '/']) + 1)..];
    }

    // A word's literal value, with the variables the command sets to a literal put in place; null otherwise.
    private static string? ResolvedWord(string word, Dictionary<string, string?> values)
    {
        if (Literal(word) is { } literal)
        {
            return literal;
        }

        if (word.IndexOf('$') < 0)
        {
            return null;
        }

        var spelled = Ps.Rx(PathVariable, false).Replace(word, v =>
            !v.Groups["scope"].Value.Equals("env:", StringComparison.OrdinalIgnoreCase) &&
            values.TryGetValue(v.Groups["name"].Value, out var known) && known is not null ? known.Replace("'", "''", StringComparison.Ordinal) : v.Value);
        return spelled.IndexOf('$') < 0 ? Literal(spelled) : null;
    }
}
