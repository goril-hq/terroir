using Terroir.Core.Control;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Shell;

namespace Terroir.Core.Rules;

/// <summary>
/// The kill switch and revoked integrations (SEC-11, FR-029), checked before every other rule
/// (ADR 0005). While the switch is on, for every session or for the call's Project, a tool call is
/// refused unless it only reads: the read tools, or a shell command the analysis proves read-only.
/// A revoked integration (a pack, or an MCP server as <c>mcp:&lt;server&gt;</c>) is refused for the
/// Project that revoked it. A call whose Project cannot be told is judged for every Project it may
/// belong to (<see cref="Projects.ProjectScope"/>); a refusal for a Project it is not known to touch
/// says neither which one nor why that one was stopped. Lifting the switch or restoring an integration is the user's own act,
/// never a session's: those commands, and any change to the control files, are refused here.
/// Ending the processes of system-started runs comes with them (I3). A rule error refuses the call.
/// </summary>
public sealed class KillSwitchRule(Func<ControlState> control) : IRule, IEnforcedInShadow
{
    /// <summary>Tools that only read, allowed while the switch is on.</summary>
    public static readonly string[] ReadTools = ["Read", "Glob", "Grep", "LS", "NotebookRead", "TodoWrite", "ToolSearch", "AskUserQuestion"];

    /// <summary>What a revoked pack covers in a command or in a script it runs.</summary>
    public static readonly IReadOnlyDictionary<string, string> PackIntegrations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["azure-devops"] = AzureDevOpsPack.Host + "|" + AzureDevOpsPack.AzCall,
        ["tfvc"] = @"(?i)\btf(\.exe)?[""']?\s|_apis/tfvc|tfvc-checkin|\btfvc\b",
        ["github"] = GitHubPack.GhCall + "|" + GitHubPack.Host,
        ["gitlab"] = GitLabPack.GlabCall + "|" + GitLabPack.Host,
    };

    // The verb right after the program, as run (a quoted path to terroir.exe included); text that only
    // names it (grep, echo, a commit message, a note written by heredoc) is not a lift. A folder that
    // ends in the name before a verb (git -C D:/x/terroir restore) reads as the program too: a known
    // false deny (docs/known-gaps.md), still open: its fix is planned as its own rule slice.
    private const string LiftCommand = @"(?i)(?<=\bterroir(\.exe)?[""']?\s+)(resume|restore)\b";
    // The control files, under the name before v0.4.0 too: an old data root may still be the live one.
    private const string ControlFile = @"(?i)[\\/](apdlc|terroir)[\\/]data[\\/]control(\.json|\.lock|\.kill|-log\.jsonl)\b";

    public string Id => "core.kill-switch";

    public IReadOnlyCollection<string> Events { get; } = ["PreToolUse"];

    public bool FailClosed => true;

    public RuleVerdict Evaluate(HookContext context)
    {
        var payload = context.Payload;
        var command = payload.IsShellTool ? payload.Input("command") : "";
        var shell = payload.ToolName == "PowerShell" ? "powershell" : "bash";
        var analyser = new RemoteWriteAnalyzer(path => context.Paths.Resolve(path, payload.Cwd));

        // Lifting is the user's act, in their own terminal (the tower later, I5).
        if (SelfProtectionRule.Commands(command, LiftCommand) ||
            (Ps.Match(command, ControlFile) && !analyser.IsStrictlyReadOnly(command, shell)) ||
            (payload.ToolName is "Edit" or "Write" or "MultiEdit" && Ps.Match(payload.Input("file_path"), ControlFile)))
        {
            return new RuleVerdict(Id, Decision.Deny,
                "Lifting the kill switch or restoring an integration is the user's own act: they run terroir resume or terroir restore themselves, in their own terminal (elevated on a service install). A session never does, and never edits the control files.");
        }

        var state = control();
        var scope = context.ProjectScope;

        // The Projects the call touches for certain come first: their refusal says who stopped them and why.
        foreach (var project in state.Revoked.Keys.Where(scope.MayBe).OrderBy(id => scope.Touched(id) is null))
        {
            var touched = scope.Touched(project);
            foreach (var (integration, entry) in state.RevokedFor(project))
            {
                if (UsesIntegration(integration, payload, command, shell, analyser, touched?.Config.McpServers) ||
                    (touched is null && scope.Unidentified && MayBeMapped(integration, payload)))
                {
                    return new RuleVerdict(Id, Decision.Deny, touched is not null
                        ? $"The integration {integration} is revoked for this Project (by {entry.SetBy}, {entry.SetAt:o}: {entry.Reason}). It may not be used until the user restores it."
                        : $"The integration {integration} is revoked for a Project this call may belong to. {CannotTell}");
                }
            }
        }

        var kill = state.KillAll ?? state.KillProjects.Where(k => scope.Touched(k.Key) is not null).Select(k => k.Value).FirstOrDefault();
        if (kill is null && state.KillProjects.Keys.Any(scope.MayBe) && !OnlyReads(payload, command, shell, analyser))
        {
            return new RuleVerdict(Id, Decision.Deny,
                $"The kill switch is on for a Project this call may belong to: only reads are allowed there. {CannotTell}");
        }

        if (kill is not null && !OnlyReads(payload, command, shell, analyser))
        {
            return new RuleVerdict(Id, Decision.Deny,
                kill.SetAt == DateTimeOffset.MinValue
                    ? $"The kill switch is on: {kill.Reason} Only reads are allowed meanwhile. Stop the work in progress and tell the user."
                    : $"The kill switch is on (by {kill.SetBy}, {kill.SetAt:o}: {kill.Reason}). Only reads are allowed until the user lifts it. Stop the work in progress and tell the user where it stands.");
        }

        return RuleVerdict.None(Id);
    }

    // What to do about a refusal for a Project the call is not known to touch.
    private const string CannotTell =
        "terroir cannot tell which Project the call works in: write the directory of a git -C literally; if there is none to write, ask the user to run terroir doctor.";

    // The configuration that maps MCP servers to packs cannot be read: a server no pack knows may be
    // one the revoked pack covers.
    private static bool MayBeMapped(string integration, HookPayload payload) =>
        RemoteWritePolicy.KnownPacks.ContainsKey(integration) && McpTool.Split(payload.ToolName) is var (server, _) &&
        !RemoteWritePolicy.KnownPacks.Values.Any(p => Ps.In(server, p.McpServers));

    private static bool OnlyReads(HookPayload payload, string command, string shell, RemoteWriteAnalyzer analyser) =>
        ReadTools.Contains(payload.ToolName, StringComparer.Ordinal) ||
        (payload.IsShellTool && command != "" && analyser.IsStrictlyReadOnly(command, shell));

    private static bool UsesIntegration(string integration, HookPayload payload, string command, string shell, RemoteWriteAnalyzer analyser,
        IReadOnlyDictionary<string, string>? projectServers)
    {
        if (integration.StartsWith("mcp:", StringComparison.OrdinalIgnoreCase))
        {
            return payload.ToolName.StartsWith("mcp__" + integration[4..] + "__", StringComparison.OrdinalIgnoreCase);
        }

        // A revoked pack covers the MCP servers it judges too.
        if (McpTool.Split(payload.ToolName) is var (server, _) &&
            RemoteWritePolicy.KnownPacks.TryGetValue(integration, out var pack) &&
            (Ps.In(server, pack.McpServers) || (projectServers is not null && projectServers.TryGetValue(server, out var mapped) && Ps.Eq(mapped, pack.Name))))
        {
            return true;
        }

        if (!PackIntegrations.TryGetValue(integration, out var pattern) || command == "")
        {
            return false;
        }

        if (Ps.Match(command, pattern))
        {
            return true;
        }

        // A script the command runs counts too.
        foreach (var script in analyser.ScriptsToScan(command, shell))
        {
            if (analyser.ExistingFile(script) is { } local)
            {
                try
                {
                    if (Ps.Match(PlainFile.ReadChecked(local), pattern))
                    {
                        return true;
                    }
                }
                catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
                {
                    // Gone since: nothing runs.
                }
                catch (UnauthorizedAccessException)
                {
                    return true; // there and not read: it may use the integration (fail closed)
                }
                catch (IOException)
                {
                    // The same, unless it is a program, or data another program holds.
                    if (!RemoteWritesRule.TryNamedText(local, out _))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }
}
