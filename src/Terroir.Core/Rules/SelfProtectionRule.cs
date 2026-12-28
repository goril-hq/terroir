using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Projects;
using Terroir.Core.Shell;

namespace Terroir.Core.Rules;

/// <summary>
/// The guard protects itself (core.self-protection). A session never writes the system's own records
/// (the data root: audit, control, claims): refused. What decides the guard (a Project's
/// <c>.agentic/</c>, Claude Code's settings and plugins, the service's <c>.env</c>, the service's
/// container and the engine under it) changes only with the user's yes in Claude Code's own prompt,
/// which a session cannot answer: asked. The native service install is guarded the same way (design
/// of the native service install, sections 1, 2a and 7): its data root refused; its binary,
/// configuration and socket folders, its service registration, the plugin's hook script, elevation
/// launchers and the commands that loosen the kill switch or a revocation asked. Reading any of it passes.
/// </summary>
public sealed class SelfProtectionRule : IRule
{
    // The patterns below know the product as terroir. Its name before v0.4.0, apdlc, is read only
    // where data is: an old data root still holds audit history, and may be live.

    // The data root, by its default host location (ADR 0004, 0008). The terroir form reads it only
    // under the parents a data root has (DataRoot, InstallLayout: %LOCALAPPDATA%, $XDG_DATA_HOME or
    // ~/.local/share, Application Support, ProgramData; /var/lib is ServiceDataRoot), since a Project
    // may call its own folder terroir, as a clone of this repository does. The apdlc form is there for
    // the data written before the rename: a container's .env may still point at that folder, wherever
    // the user put it, so it reads any apdlc/data folder.
    private const string DataRoot =
        @"(?i)(^|[\\/])apdlc[\\/]data([\\/]|$|[\s""';&|)])|" +
        @"(\b(AppData[\\/]Local|LOCALAPPDATA[%}]?|ProgramData[%}]?|XDG_DATA_HOME[%}]?)|[\\/]\.local[\\/]share|[\\/]Application\\? Support)[\\/]terroir[\\/]data([\\/]|$|[\s""';&|)])";

    // The service install's own data root on Linux (the Windows and macOS ones end in
    // <product>/data), under both names for the same reason.
    private const string ServiceDataRoot = @"(?i)(^|[^\w.-])/var/lib/(apdlc|terroir)([\\/]|$|[\s""';&|)])";

    // A data root the migration script set aside (service script migrate): apdlc.migrated-<stamp>, the
    // audit apdlc recorded, and terroir.rolled-back-<stamp>, what terroir recorded before an undo. It
    // stands beside the service's data root (ProgramData, /var/lib, Application Support), so only there:
    // elsewhere the name is a Project's own. A wildcard may stand for the stamp.
    private const string SetAsideData =
        @"(?i)(\bProgramData[%}]?|[\\/]Application\\? Support|(^|[^\w.-])/var/lib)[\\/](apdlc\.migrated|terroir\.rolled-back)[-*?]";

    // The service install's binary, configuration and socket folders, by their OS locations, written
    // as a path or through the variable that names them (%ProgramData%, $env:ProgramFiles).
    private const string ServiceInstall =
        @"(?i)(\b(ProgramData|ProgramFiles|Program Files)[%}]?|[\\/]Library[\\/]Application Support)[\\/]terroir([\\/]|$|[\s""';&|)])|" +
        @"(^|[^\w.-])/(opt|etc|run|var/run|usr/local/libexec)/terroir([\\/]|$|[\s""';&|)])";

    // The plugin's hook script and its transport file, in the plugin's source.
    private const string PluginHooks = @"(?i)(^|[\\/\s""'])plugins[\\/]terroir-core[\\/]hooks([\\/]|$)";

    // Service management that stops, removes or reconfigures the terroir service. A service name held
    // in a variable cannot be read, so it counts (fail closed); a piped service cmdlet has no name to read.
    private const string ServiceTarget = @"(?=[^;&|\r\n]*(\bterroir\b|\s[""']?[$%]))";

    // A program as a command: at the start of a stage, bare, quoted or written with its path.
    private const string Program = @"(^|[\s;&|(])[""']?([^\s""';&|]*[\\/])?";
    private const string ServiceManagement =
        @"(?i)" + Program + @"sc(\.exe)?[""']?\s+(\\\\\S+\s+)?(stop|delete|config|create|failure|sdset|pause)\s+[""']?(terroir\b|[$%])|" +
        Program + @"net1?(\.exe)?[""']?\s+(stop|pause)\s+[""']?(terroir\b|[$%])|" +
        @"\b((New|Stop|Set|Remove|Restart|Suspend)-Service|spsv)\b" + ServiceTarget + @"|\|\s*((Stop|Set|Remove|Restart|Suspend)-Service|spsv)\b|" +
        @"\bterroir\b[^;&|\r\n]*\)\.(Stop|Pause)\(\)|" +
        @"\bsystemctl\b(?=[^;&|\r\n]*\s(stop|disable|mask|edit|kill|restart)\b)" + ServiceTarget + "|" +
        @"\blaunchctl\b(?=[^;&|\r\n]*\s(unload|bootout|remove|kill|disable)\b)" + ServiceTarget + "|" +
        Program + @"service[""']?\s+terroir\s+(stop|restart)\b";

    // The words ServiceManagement needs, as whole words where it reads them: a scan that finds none
    // spares a long command the full pattern, whose program prefix is tried at every blank (task 3b:
    // it ran past its time limit on 1 MB of dotnet calls). Every match of ServiceManagement holds one.
    private const string ServiceWords =
        @"(?i)(?<![\w-])(?:sc|net1?|service)(?:\.exe)?[""']?\s|\b(?:systemctl|launchctl|spsv)\b|-Service\b|\)\.(?:Stop|Pause)\(\)";

    // Launchers that raise a command to administrator or root, bare, quoted or by their path.
    private const string Elevation =
        @"(?i)(?<=(^|[\s;&|(`""'])([^\s""';&|]*[\\/])?)(sudo|gsudo|runas|doas)(\.exe)?(\s|$)|" +
        @"(?<=^|[\s;&|(])[""'][^""';&|\r\n]*[\\/](sudo|gsudo|runas|doas)(\.exe)?[""'](\s|$)|-Verb[\s:]+[""']?RunAs\b|\.Verb\s*=\s*[""']RunAs\b";

    // Loosening the kill switch or a revocation (tightening, terroir kill or revoke, passes), the
    // service's configuration, or the secrets the leak detector watches (secret set or remove, also
    // through the door: a removed or replaced secret is no longer caught; secret list reads). The
    // match starts at the verb, so a quoted program path ("...\terroir.exe" resume) still counts as a
    // command. A verb held in a variable cannot be read:
    // asked when terroir is the program run, not a file named as an argument (ls ".../terroir.exe" "$x").
    private const string Loosening =
        @"(?i)(?<=\bterroir(\.exe)?[""']?\s+)(resume\b|restore\b|service\s+config\b|secret\s+(set|remove)\b|door\s+secret\.(set|remove)\b)|" +
        @"(?<=(^|[;&|(\r\n])\s*(&\s*)?[""']?[^\s""';&|]*\bterroir(\.exe)?[""']?\s+)[""']?[$%]";

    // The install script run straight from terroir's output: piped into a shell, or through iex, eval
    // or a process substitution.
    private const string ScriptRun =
        @"(?i)(?<=\bterroir(\.exe)?[""']?\s+)service\s+script\b[^;&\r\n]*\|\s*(sudo\s+)?(sh|bash|zsh|dash|ksh|pwsh|powershell|cmd|iex|Invoke-Expression)(\.exe)?\b|" +
        @"(\biex\b|\bInvoke-Expression\b|\beval\b|<\()[^;&|\r\n]*\bterroir(\.exe)?[""']?\s+service\s+script\b";

    private const string Settings = @"(?i)(^|[\\/])\.claude[\\/](settings(\.local)?\.json|plugins([\\/]|$))|(^|[\\/])managed-(settings|mcp)\.json\b";

    // What runs beside the guard without being a tool call it sees: hooks, the frontmatter hooks of
    // skills and agents, slash commands and launch commands (a Project's or the profile's). No
    // templates exemption: templates/.claude does not exist here, so such a path is asked (fail closed).
    private const string ClaudeRunFolders =
        @"(?i)(^|[\\/])\.claude[\\/](hooks|agents|skills|commands)([\\/]|$)|(^|[\\/])\.claude[\\/]launch\.json$";

    // A guard folder as a whole: a copy that names one may write anything in it.
    private const string GuardFolder = @"(?i)(^|[\\/])(\.claude|\.agentic|\.git|\.git[\\/]hooks)$";

    // MCP servers, enabled servers and trust answers: wherever the file sits.
    private const string McpConfig = @"(?i)(^|[\\/])(\.mcp\.json|\.claude\.json)$";

    // The plugin's manifest and marketplace files: wherever they sit.
    private const string PluginManifests = @"(?i)(^|[\\/])(plugin|marketplace|known_marketplaces|installed_plugins)\.json$";

    // A Project's own configuration; the copy under templates/ is the system's sample.
    private const string Agentic = @"(?i)(?<!templates)[\\/]\.agentic[\\/]|^\.agentic[\\/]|(^|[\s""'=])\.agentic[\\/]";

    // Docker verbs that stop, replace or enter a running service.
    private const string DockerLifecycle =
        @"(?i)\bdocker(\.exe)?\s+(compose\b[^;&|\r\n]*?\s(down|stop|rm|kill|restart|pause|up|create|build)\b|(container\s+)?(stop|kill|rm|restart|pause|update|rename|exec)\b)";

    private const string EngineStop =
        @"(?i)\bwsl(\.exe)?\s+(--shutdown|--terminate|-t)\b|\b(stop-process|spps|taskkill|kill|pkill|killall)\b[^;&|\r\n]*(docker|com\.docker|vmmem)";

    private const string HookSwitch = @"(?i)disableAllHooks|\bclaude(\.exe)?\s+(plugin\s+(disable|uninstall|remove)|plugin\s+marketplace\s+remove|config\s+set)\b";

    // Git hooks run code on a later, harmless-looking commit or checkout: planting one, or pointing
    // git at another hooks folder, is asked.
    private const string GitHooks = @"(?i)(^|[\\/\s""'])\.git[\\/]hooks[\\/]";
    // Setting or unsetting it, for one command (-c) or for good (git config); reading it passes.
    private const string HooksPath =
        @"(?i)\s-c\s*core\.hooksPath\s*=|\bgit\b[^;&|\r\n]*\bconfig\b(?![^;&|\r\n]*\s--get)[^;&|\r\n]*\bcore\.hooksPath\b";

    // The literal each pattern above needs, searched first.
    private static readonly System.Buffers.SearchValues<string> HooksPathWords = Ps.Words("hooksPath");
    private static readonly System.Buffers.SearchValues<string> DockerWords = Ps.Words("docker");
    private static readonly System.Buffers.SearchValues<string> EngineStopWords = Ps.Words("wsl", "stop-process", "spps", "taskkill", "kill");
    private static readonly System.Buffers.SearchValues<string> HookSwitchWords = Ps.Words("disableAllHooks", "claude");

    // The guard files this rule asks about as a whole (slice b), on a spelled path.
    private static bool IsGuardFile(string? p) => Ps.Match(p, ClaudeRunFolders) || Ps.Match(p, McpConfig) || Ps.Match(p, PluginManifests);

    // A path the service cannot resolve (UNC, WebDAV, device, extended): it could reach a guard file.
    private static bool Unresolvable(string? p) => NetworkPath.Is(p);

    public string Id => "core.self-protection";

    public IReadOnlyCollection<string> Events { get; } = ["PreToolUse"];

    public bool FailClosed => true;

    public RuleVerdict Evaluate(HookContext context)
    {
        var payload = context.Payload;
        if (payload.ToolName is "Write" or "Edit" or "MultiEdit" or "NotebookEdit")
        {
            var path = payload.Input("file_path") is { Length: > 0 } f ? f : payload.Input("notebook_path");
            var full = GuardPaths.Spell(path, payload.Cwd);
            var verdict = JudgeWrite(context, payload.ToolName!, full, path);
            if (verdict.Decision == Decision.Deny)
            {
                return verdict;
            }

            // A path the guard cannot read: a short name on it could be .claude (R3).
            if (context.Paths.Resolve(path, payload.Cwd) is not { } local)
            {
                return verdict.Decision == Decision.None && GuardPaths.ShortNameReadings(full).Any(r => JudgeWrite(context, payload.ToolName!, r, null).Decision != Decision.None)
                    ? Ask($"{payload.ToolName} of {full}: a short name on its path the guard cannot read could make it a guard file")
                    : verdict;
            }

            // The path as the file system reaches it, through links and short names: the most severe
            // of the two verdicts. A folder the walk could not read is asked when reading it as
            // .claude, .git or .agentic would make the write a guard file.
            var walk = GuardPaths.Walk(local);
            if (walk.Changed)
            {
                var resolved = JudgeWrite(context, payload.ToolName!, GuardPaths.Spell(walk.Path, null), walk.Path);
                verdict = Severity(resolved) > Severity(verdict) ? resolved : verdict;
            }

            return verdict.Decision == Decision.None && GuardPaths.UnsureReadings(walk).Any(r => JudgeWrite(context, payload.ToolName!, GuardPaths.Spell(r, null), null).Decision != Decision.None)
                ? Ask($"{payload.ToolName} of {full}: a folder on its path the guard cannot read (a short name it cannot expand, or a link it cannot follow) could make it a guard file")
                : verdict;
        }

        if (!payload.IsShellTool)
        {
            return RuleVerdict.None(Id);
        }

        // A here-string written to a file is data, not code (task 5c); its path stays and is judged.
        var command = PsIndirection.CommandAsCode(context);
        if (command == "")
        {
            return RuleVerdict.None(Id);
        }

        var shell = payload.ToolName == "PowerShell" ? "powershell" : "bash";
        var judged = JudgeShell(context, command, shell);
        if (judged.Decision == Decision.Deny)
        {
            return judged;
        }

        // The command as it runs through the indirections it sets up for itself (an alias, a call
        // operator on Get-Command or a concatenation of literals, a variable it sets): judged too,
        // the most severe verdict wins (audit SEC-A02).
        foreach (var (other, callSite) in Indirections(context, command, shell))
        {
            var through = JudgeShell(context, other, shell);

            // A verdict from the call-site reading says so: the program named in it is one the call
            // was read as, not one the command names.
            if (callSite && through.Decision != Decision.None)
            {
                through = through with { Reason = "a call of a program the guard does not know (or of one the command may redefine), read at the call site as each program this rule keys on, could be " + through.Reason };
            }
            if (Severity(through) > Severity(judged))
            {
                judged = through;
            }

            if (judged.Decision == Decision.Deny)
            {
                break;
            }
        }

        return judged;
    }

    // The readings of a command through its own indirections: in PowerShell the rewritten command
    // (PsIndirection); in bash the calls as they will run, aliases the command defines and variables
    // it sets put in place (RemoteWriteAnalyzer.PosixRuns). What cannot be read is refused by
    // core.remote-writes.
    private static IEnumerable<(string Text, bool CallSite)> Indirections(HookContext context, string command, string shell)
    {
        if (shell == "powershell")
        {
            // And the call site (rulings D-a, D-b): a program the guard does not know, or any program
            // once the command can define one, read as each program this rule keys on.
            var rewritten = PsIndirection.Rewrite(command, out _);
            var reading = PsIndirection.CallSiteReading(command, PsIndirection.SelfProtectionPrograms, out _, rewritten);
            return (rewritten == command ? Array.Empty<(string, bool)>() : [(rewritten, false)]).Concat(reading is null ? [] : [(reading, true)]);
        }

        if (!Ps.HoldsAny(command, IndirectionWords))
        {
            return [];
        }

        var resolved = new RemoteWriteAnalyzer(p => context.Paths.Resolve(p, context.Payload.Cwd)).PosixRuns(command).Resolved;
        return resolved.Count == 0 ? [] : [(string.Join("\n", resolved), false)];
    }

    private static readonly System.Buffers.SearchValues<string> IndirectionWords = Ps.Words("$", "alias");

    private RuleVerdict JudgeShell(HookContext context, string command, string shell)
    {
        var payload = context.Payload;
        // Bash removes a line continuation inside a word too (git con\<newline>fig is git config):
        // the checks below read the text as written and its joinings (ShellParser.Joinings: the join,
        // and, when it differs, the text with every backslash-newline pair removed).
        string[] readings = shell == "bash"
            ? ShellParser.Joinings(command, quotedHeredocs: true).Prepend(command).Distinct(StringComparer.Ordinal).ToArray()
            : [command];
        // The service: its folder, its name, or a compose file named with -f that runs it.
        var service = IsServiceFolder(context, payload.Cwd) || readings.Any(r => Ps.Match(r, @"(?i)terroir")) ||
            // Each folder looked at once: a long command of many -f words named the same few (task 5b).
            readings.SelectMany(r => Ps.RxMatches(r, @"(?:\s-f|--file)[\s=]+[""']?([^\s""';&|]+)"))
                .Select(m => HostPath.Normalise(m.Groups[1].Value, payload.Cwd) is { } f ? HostPath.Parent(f) : null)
                .Where(d => d is not null).Distinct(StringComparer.Ordinal)
                .Any(d => IsServiceFolder(context, d));
        bool Holds(System.Buffers.SearchValues<string> words, string pattern) =>
            readings.Any(r => Ps.HoldsAny(r, words) && Ps.Match(r, pattern));
        if (Holds(HooksPathWords, HooksPath))
        {
            return Ask("a command that points git at another hooks folder (core.hooksPath)");
        }
        if (Holds(DockerWords, DockerLifecycle) && service)
        {
            return Ask("a Docker command that stops, replaces or enters the terroir service");
        }

        if (Holds(EngineStopWords, EngineStop))
        {
            return Ask("a command that stops Docker or its VM, and the terroir service with it");
        }

        if (Holds(HookSwitchWords, HookSwitch))
        {
            return Ask("a command that turns hooks or plugins off");
        }

        // What the command writes, removes or moves: reading a protected file passes. ShellWrites
        // reads a command with a backslash both ways (PowerShell's ".claude\" ends at its quote; the
        // bash -c "echo \"a\" > x" a PowerShell command runs keeps the bash escape).
        var removals = ShellWrites.Removals(command);
        var touched = ShellWrites.Targets(command).Concat(removals).ToList();
        // Each target as written and as the guard spells it (trailing dots and spaces dropped).
        // Any word of a copy, move, link or install may be what it writes (R14c); a cd before the write
        // moves what a relative target means.
        var bases = GuardShellTargets.CdBases(command, payload.Cwd, out var cdUnplaced, shell == "powershell");
        // Every word of a PowerShell write cmdlet counts the same way: ShellWrites reads only its first.
        var copied = GuardShellTargets.CopyWords(command, payload.Cwd, bases, shell == "powershell")
            .Concat(GuardShellTargets.WriteWords(command)).Distinct(StringComparer.Ordinal).ToList();
        // Each spelling also as the file system reaches it, through links and short names (R9); a
        // folder the walk could not read gives the spellings it would have as .claude, .git or
        // .agentic, which only ask.
        var walks = new Dictionary<string, GuardPaths.Resolution?>(StringComparer.Ordinal);
        var unsureSeen = new List<string>();
        var tooMany = false;
        var throughNetwork = false;
        // Each word also as the shell joins it (bash .cl\aude, .cl''aude; PowerShell .cl`aude; cmd
        // .cl^aude inside cmd /c): every spelling is judged, the most severe wins.
        string[] joiners = Ps.Match(command, @"(?i)\bcmd(\.exe)?\b") ? [shell, "cmd"] : [shell];
        IEnumerable<string> Joinings(string p) => joiners.Select(j => GuardPaths.Joined(p, j)).Prepend(p).Distinct(StringComparer.Ordinal);
        List<string> Spellings(IEnumerable<string> paths)
        {
            var found = new List<string>();
            foreach (var t in paths.SelectMany(Joinings))
            {
                found.Add(t);
                found.Add(GuardPaths.Spell(t, payload.Cwd));
                if (!HostPath.IsRooted(t) && !t.StartsWith('~') && !t.StartsWith('$') && !t.StartsWith('%'))
                {
                    found.AddRange(bases.Select(b => GuardPaths.Spell(t, b)));
                }
            }

            found = found.Where(t => t != "").Distinct(StringComparer.Ordinal).ToList();
            foreach (var t in found.ToList())
            {
                if (Walked(t) is { } walk)
                {
                    if (walk.Changed)
                    {
                        found.Add(GuardPaths.Spell(walk.Path, null));
                        throughNetwork |= Unresolvable(walk.Path);
                    }

                    unsureSeen.AddRange(GuardPaths.UnsureReadings(walk).Select(r => GuardPaths.Spell(r, null)));
                }
                else if (HostPath.IsRooted(t) && !walks.ContainsKey(t) || walks.TryGetValue(t, out var none) && none is null)
                {
                    // Not readable here: a short name on it cannot be expanded (R3).
                    unsureSeen.AddRange(GuardPaths.ShortNameReadings(t));
                }
            }

            return found.Distinct(StringComparer.Ordinal).ToList();
        }

        // A rooted path the guard can read, walked once per call; a variable or a wildcard is not a path to read.
        GuardPaths.Resolution? Walked(string spelled)
        {
            if (!HostPath.IsRooted(spelled) || spelled.IndexOfAny(['$', '%', '`', '*', '?']) >= 0)
            {
                return null;
            }

            if (walks.TryGetValue(spelled, out var known))
            {
                return known;
            }

            if (walks.Count >= MaxWalks)
            {
                tooMany = true;
                return null;
            }

            var local = context.Paths.Resolve(spelled, null);
            return walks[spelled] = local is null ? null : GuardPaths.Walk(local);
        }

        // Targets feed every check; the words of a copy (any of them may be the destination) only the
        // asks about guard files, never the data-root refusal.
        var seen = Spellings(touched);
        var copySeen = Spellings(copied);
        // git told to run a program on a later call: a key, a variable; the files git config -f writes.
        var gitConfig = GitRunConfig.ShellReason(command, shell, out var configFiles);
        var configSeen = Spellings(configFiles);
        // The targets of the links the command creates (ln, New-Item, mklink, fsutil hardlink).
        var links = GuardShellTargets.LinkTargets(command).SelectMany(Joinings).Distinct(StringComparer.Ordinal).ToList();
        // A flag word of a copy (-t, -r) is not a path; the path it carries is its own word.
        if (cdUnplaced && touched.Concat(links).Concat(copied.Where(c => !c.StartsWith('-'))).Any(t => !HostPath.IsRooted(t) && !t.StartsWith('~') && !t.StartsWith('$') && !t.StartsWith('%')))
        {
            return Ask("a command that changes folder to one the guard cannot place and then writes a relative path: it could be a guard file");
        }
        if (seen.Concat(configSeen).Any(t => InDataRoot(t)) || (touched.Count > 0 && InDataRoot(payload.Cwd)))
        {
            return Deny("a command that writes in the terroir data root");
        }

        if (seen.Any(t => Ps.Match(t, ServiceInstall)) || (touched.Count > 0 && Ps.Match(payload.Cwd, ServiceInstall)))
        {
            return Ask("a command that writes the terroir service's binary, configuration or socket");
        }

        if (seen.Any(t => Ps.Match(t, PluginHooks)))
        {
            return Ask("a command that writes the plugin's hook script");
        }

        // Each pattern below needs one of these words: the literal check spares a long command a scan.
        var lower = command.ToLowerInvariant();
        if (Names(lower, "sc", "service", "systemctl", "launchctl", "net", "spsv", ".stop(", ".pause(") && Ps.Match(command, ServiceWords) &&
            Commands(command, ServiceManagement))
        {
            return Ask("a command that stops, removes or reconfigures the terroir service");
        }

        var namesTerroir = Names(lower, "terroir");
        if (namesTerroir && Commands(command, ScriptRun))
        {
            return Ask("a command that runs a terroir service script straight from its output");
        }

        if (namesTerroir && Commands(command, Loosening))
        {
            return Ask("a command that lifts the kill switch or a revocation, changes the service's configuration, or changes the secrets the leak detector watches");
        }

        if (Names(lower, "sudo", "runas", "doas") && Commands(command, Elevation))
        {
            return Ask("a command that raises itself to administrator or root (the OS prompt is one gesture, this prompt the other)");
        }

        if (seen.Concat(copySeen).Concat(configSeen).Any(t => Ps.Match(t, GitHooks)))
        {
            return Ask("a command that writes a git hook: it runs on a later commit or checkout");
        }

        if (gitConfig is not null)
        {
            return Ask(gitConfig);
        }

        // A git configuration file, or a file the repository's configuration includes.
        var written = seen.Concat(copySeen).ToList();
        // A .git file written (not removed) points git at a repository folder the guard did not read.
        var gitDirWrites = Spellings(touched.Except(removals));
        if (written.Any(GitRunConfig.IsConfigFile) || gitDirWrites.Concat(copySeen).Any(GitRunConfig.IsGitDirPointer) ||
            (written.Count > 0 && GitRunConfig.IncludedFor(context, payload.Cwd) is { Count: > 0 } included && written.Any(t => GitRunConfig.IsIncluded(GuardPaths.Spell(t, payload.Cwd), included))))
        {
            return Ask("a command that writes a git configuration: it can make a later git call run a program");
        }

        // git config -f writing any key into a guard file.
        if (configSeen.Any(t => Ps.Match(t, Settings) || Ps.Match(t, Agentic) || IsGuardFile(t)))
        {
            return Ask("a git config -f that writes a file that decides the guard or runs beside it");
        }

        // Removing or moving the whole folder that holds the settings or the Project's configuration.
        if (Spellings(removals).Any(t => Ps.Match(t, @"(?i)(^|[\\/])\.(claude|agentic)[\\/]?$")))
        {
            return Ask("a command that removes or moves a whole .claude or .agentic folder");
        }

        if (seen.Any(t => Ps.Match(t, Settings) || Ps.Match(t, Agentic) || (service && Ps.Match(t, @"(^|[\\/])\.env$"))) ||
            copySeen.Any(t => Ps.Match(t, Settings) || Ps.Match(t, Agentic)))
        {
            return Ask("a command that changes what decides the guard (a Project's .agentic, Claude Code settings or plugins, the service .env)");
        }

        if (seen.Concat(copySeen).Any(IsGuardFile) || copySeen.Any(t => Ps.Match(t, GuardFolder)))
        {
            return Ask("a command that changes a file that runs programs or decides what runs beside the guard (hooks, agents, skills, commands, launch, MCP servers, plugin manifests)");
        }

        // A link onto a guard path or a folder above one: a write through it would change a guard file.
        if (links.Count > MaxLinks)
        {
            return Ask($"a command that creates links onto more than {MaxLinks} targets: the guard does not judge them all");
        }

        foreach (var target in links)
        {
            var relative = !HostPath.IsRooted(target) && !target.StartsWith('~') && !target.StartsWith('$') && !target.StartsWith('%');
            if (new[] { payload.Cwd }.Concat(relative ? bases : []).Any(b => GuardPaths.IsGuardOrAbove(target, b, p => context.Paths.Resolve(p, null), context.Project?.HostRoot, IsGuardPath)))
            {
                return Ask($"a command that creates a link onto {target}, a guard path, a folder above one or a target the guard cannot read: a write through the link would change a guard file");
            }
        }

        if (unsureSeen.Any(IsGuardPath))
        {
            return Ask("a command that writes through a folder the guard cannot read (a short name it cannot expand, or a link it cannot follow): it could be a guard file");
        }

        if (tooMany)
        {
            return Ask($"a command that writes more than {MaxWalks} paths: the guard does not follow links on all of them");
        }

        if (touched.Any(Unresolvable) || throughNetwork)
        {
            return Ask("a command that writes a network or device path: the guard cannot resolve it and it could reach a guard file");
        }

        return RuleVerdict.None(Id);
    }

    // What an edit tool writing `full` (as the guard spells it) decides; `raw` is the path as given, for the network check.
    private RuleVerdict JudgeWrite(HookContext context, string tool, string full, string? raw)
    {
        var payload = context.Payload;
        return InDataRoot(full) ? Deny(full)
            : Ps.Match(full, Settings) || Ps.Match(full, Agentic) || IsServiceEnv(context, full) ? Ask($"{tool} of {full}")
            : Ps.Match(full, ServiceInstall) ? Ask($"{tool} of {full}, in the terroir service install")
            : Ps.Match(full, PluginHooks) ? Ask($"{tool} of {full}, the plugin's hook script")
            : Ps.Match(full, GitHooks) ? Ask($"{tool} of a git hook, {full}: it runs on a later commit or checkout")
            : IsGuardFile(full) ? Ask($"{tool} of {full}, a file that runs programs or decides what runs beside the guard (hooks, agents, skills, commands, launch, MCP servers, plugin manifests)")
            : GitRunConfig.IsConfigFile(full) || GitRunConfig.IsGitDirPointer(full) || GitRunConfig.IsIncluded(full, GitRunConfig.IncludedFor(context, payload.Cwd))
                ? Ask($"{tool} of {full}, a git configuration: it can make a later git call run a program")
            : Unresolvable(raw) ? Ask($"{tool} of {raw}: the guard cannot resolve a network or device path and it could reach a guard file")
            : RuleVerdict.None(Id);
    }

    // A data root, live or set aside: only the service writes there.
    private static bool InDataRoot(string? p) => Ps.Match(p, DataRoot) || Ps.Match(p, ServiceDataRoot) || Ps.Match(p, SetAsideData);

    // Every pattern of a path this rule protects, as the guard spells it: what a link must not reach.
    private static bool IsGuardPath(string p) =>
        InDataRoot(p) || Ps.Match(p, ServiceInstall) || Ps.Match(p, PluginHooks) || Ps.Match(p, Settings) ||
        Ps.Match(p, Agentic) || Ps.Match(p, GitHooks) || Ps.Match(p, GuardFolder) || IsGuardFile(p) || GitRunConfig.IsConfigFile(p);

    // The write paths one call may walk (each a few file-system reads per component).
    private const int MaxWalks = 256;

    private static int Severity(RuleVerdict v) => v.Decision switch { Decision.Deny => 2, Decision.Ask => 1, _ => 0 };

    // The link targets one call may judge (each may walk a path and read a folder).
    private const int MaxLinks = 64;

    // The pattern names a command, not text a command only prints or searches (an echo, a commit message).
    /// <summary>True when <paramref name="pattern"/> matches as a command that runs: outside quoted text and outside a heredoc no shell reads.</summary>
    internal static bool Commands(string command, string pattern)
    {
        if (!Ps.Match(command, pattern))
        {
            return false;
        }

        return TextHeredocs.Readings(command).Any(text => Ps.Match(text, pattern) && !ShellWrites.AllInsideQuotes(text, pattern));
    }

    private static bool Names(string lower, params string[] words) => words.Any(w => lower.Contains(w, StringComparison.Ordinal));

    private RuleVerdict Deny(string what) => new(Id, Decision.Deny,
        $"{what}: the terroir data root holds the audit, the kill switch and the claims, and only the service writes there. " +
        "No session changes it; the user uses terroir commands in their own terminal.");

    private RuleVerdict Ask(string what) => new(Id, Decision.Ask,
        $"{what}. This changes what the guard decides or whether it runs. Only the user approves it, here, in this prompt.");

    // A .env beside a compose file that runs the terroir service.
    private static bool IsServiceEnv(HookContext context, string full) =>
        Ps.Match(full, @"(^|[\\/])\.env$") && HostPath.Parent(full) is { } dir && IsServiceFolder(context, dir);

    private static bool IsServiceFolder(HookContext context, string? dir)
    {
        if (string.IsNullOrEmpty(dir))
        {
            return false;
        }

        // Each look reaches the disk: past the evaluation's deadline, no more.
        Deadline.ThrowIfExpired();
        foreach (var name in new[] { "compose.yaml", "compose.yml", "docker-compose.yml" })
        {
            var local = context.Paths.Resolve(HostPath.Join(dir, name), null);
            try
            {
                if (local is not null && File.Exists(local) && Ps.Match(PlainFile.ReadText(local), @"(?i)\bterroir\b"))
                {
                    return true;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return true; // cannot be read: treat as the service (fail closed)
            }
        }

        return false;
    }
}
