using System.Text.Json;
using Terroir.Core.Hooks;
using Terroir.Core.Projects;
using Terroir.Core.Shell;

namespace Terroir.Core.Rules;

/// <summary>
/// No tool passes unread (core.tools, guard hardening design, slice (a) points 1 and 2). A built-in
/// tool in <see cref="ToolTables"/> passes on to the rules that judge it, except an <c>Agent</c> or
/// <c>Task</c> whose <c>isolation</c> is not absent, null or <c>worktree</c> (judged as sessions-out);
/// any other built-in name is refused. An MCP tool is classified by its server: a server of the app table is judged by the
/// table (profile, the Project's <c>app_tools</c> mode, and for the two browsers the targets a call
/// carries), whatever the Project maps, and a tool the table does not list is refused; a server a
/// pack covers (a known pack's own server name or the Project's <c>mcp_servers</c> map) passes on to
/// core.remote-writes when the pack is enabled and is refused otherwise; a server mapped
/// <c>read-only</c> passes; a server mapped <c>app:&lt;profile&gt;</c> is judged by that profile alone
/// (<c>app:terminal</c>, <c>app:browser-pane</c> and <c>app:chrome</c> are refused, every tool of
/// them); anything else is refused, with the fix in the reason. Outside any Project the map is empty,
/// <c>app_tools</c> is <c>refuse</c> and the packs are the service's.
/// </summary>
public sealed class ToolsRule(RemoteWritePolicy policy) : IRule
{
    private const string MappingFix =
        "The fix is a line in \"mcp_servers\" of .agentic/project.json naming this server, with a pack name (" +
        "{0}), \"read-only\" (a documentation server whose every tool only reads) or \"app:<profile>\"; only the user writes that file. Tell the user.";

    public string Id => "core.tools";

    public IReadOnlyCollection<string> Events { get; } = ["PreToolUse"];

    public bool FailClosed => true;

    public RuleVerdict Evaluate(HookContext context)
    {
        var payload = context.Payload;
        var name = payload.ToolName;
        var mode = context.Project?.Config.AppTools ?? AppToolsMode.Refuse;
        if (!name.StartsWith("mcp__", StringComparison.OrdinalIgnoreCase))
        {
            if (!ToolTables.IsBuiltIn(name))
            {
                return Deny($"the tool \"{AppTargets.Shown(name)}\" is not in terroir's built-in tool table, so no rule reads it. A new Claude Code tool needs a line in that table " +
                    "(ToolTables) and its vectors before it runs. Do not retry it under another name; tell the user.");
            }

            // An agent started remote runs in the cloud, where its calls never reach the hooks:
            // judged as sessions-out, like start_session to the cloud.
            return name is "Agent" or "Task" && Isolation(payload.ToolInput) is { } isolation
                ? JudgeProfile(AppProfile.SessionsOut, $"the tool {name} with isolation {isolation}", mode)
                : RuleVerdict.None(Id);
        }

        if (McpTool.Split(name) is not var (server, tool))
        {
            return Deny($"the MCP tool name \"{AppTargets.Shown(name)}\" does not split into mcp__<server>__<tool>, so its server cannot be read. Tell the user.");
        }

        var map = context.Project?.Config.McpServers ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        map.TryGetValue(server, out var mapped);

        // (a) A server of the app table: judged by the table, whatever the Project maps (a mapping
        // must not loosen a tool the table refuses in every mode).
        if (ToolTables.IsAppServer(server))
        {
            return ToolTables.App(server, tool) is { } app
                ? JudgeApp(app, payload, mode)
                : Deny($"the app server \"{AppTargets.Shown(server)}\" has no tool {AppTargets.Shown(tool)} in terroir's app table, so no rule reads it; it is refused in every mode. " +
                    "A new app tool needs a line in that table (ToolTables) and its vectors before it runs. Do not retry it under another name; tell the user.");
        }

        // (b) A server a pack covers: by a known pack's own server names, exactly (never by prefix),
        // or by the Project's map. Every covering pack must be enabled for the call.
        var covering = RemoteWritePolicy.KnownPacks.Values.Where(p => Ps.In(server, p.McpServers)).Select(p => p.Name).ToList();
        if (mapped is not null && RemoteWritePolicy.KnownPacks.TryGetValue(mapped, out var mappedPack))
        {
            covering.Add(mappedPack.Name);
        }

        if (covering.Count > 0)
        {
            // A Project's own pack list wins over the service default (ADR 0002), as in core.remote-writes.
            var effective = context.Project is { } project && project.Config.Packs.Count > 0 ? RemoteWritePolicy.ForPacks(project.Config.Packs) : policy;
            var off = covering.FirstOrDefault(c => !effective.Packs.Any(p => Ps.Eq(p.Name, c)));
            return off is null
                ? RuleVerdict.None(Id)
                : Deny($"the MCP server \"{AppTargets.Shown(server)}\" belongs to the pack {off}, which is not enabled here. To use it, enable the pack {off} in " +
                    ".agentic/project.json (\"packs\"), which is the user's write: tell the user.");
        }

        // (c) A server the user states only reads.
        if (mapped is not null && Ps.Eq(mapped, "read-only"))
        {
            return RuleVerdict.None(Id);
        }

        // (d) A server the Project maps to an app profile (a connector with an opaque name).
        if (mapped is not null && mapped.StartsWith("app:", StringComparison.OrdinalIgnoreCase) &&
            AppProfile.All.FirstOrDefault(p => Ps.Eq(p, mapped[4..])) is { } profile)
        {
            return JudgeMapped(profile, server, tool, mode);
        }

        // (e) Any other server: nobody mapped it.
        return Deny($"the MCP server \"{AppTargets.Shown(server)}\" (tool {AppTargets.Shown(tool)}) is not covered by any pack, not mapped in \"mcp_servers\" of .agentic/project.json, " +
            "and not an app server terroir knows, so no rule reads it. " +
            string.Format(System.Globalization.CultureInfo.InvariantCulture, MappingFix, string.Join(", ", RemoteWritePolicy.KnownPacks.Keys)));
    }

    private RuleVerdict Deny(string reason) => new(Id, Decision.Deny, reason);

    private RuleVerdict Ask(string reason) => new(Id, Decision.Ask, reason);

    private RuleVerdict Verdict(Decision decision, string reason) => decision == Decision.None ? RuleVerdict.None(Id) : new(Id, decision, reason);

    private const string OptIn =
        "The Project may opt in with \"app_tools\": \"by-target\" in .agentic/project.json, which is the user's write: tell the user.";

    // A tool of the app table, by its profile and the Project's app_tools mode.
    private RuleVerdict JudgeApp(AppTool app, HookPayload payload, AppToolsMode mode)
    {
        var input = payload.ToolInput;
        var what = $"the app tool {app.Tool} of \"{app.Server}\"";
        var profile = app.Profile;
        if (Ps.Eq(app.Server, "ccd_session") && Ps.Eq(app.Tool, "start_session") && StartsElsewhere(input) is { } where)
        {
            profile = AppProfile.SessionsOut;
            what += $" (it names another place: {where})";
        }

        switch (profile)
        {
            case AppProfile.Terminal:
                return JudgeTerminal(app, input, payload.Cwd);
            case AppProfile.BrowserPane or AppProfile.Chrome:
                if (mode != AppToolsMode.ByTarget)
                {
                    return Deny($"{what} drives a browser ({profile}), refused while app_tools is \"refuse\" (the default). " + OptIn);
                }

                var (decision, reason) = JudgeBrowser(app, input, 0);
                return Verdict(decision, $"{what} ({profile}): {reason}");
            case AppProfile.Schedule when app.Action == AppAction.Read:
                return mode == AppToolsMode.ByTarget
                    ? RuleVerdict.None(Id)
                    : Deny($"{what} lists scheduled tasks (schedule), refused while app_tools is \"refuse\" (the default). " + OptIn);
            default:
                return JudgeProfile(profile, what, mode);
        }
    }

    // A server the Project maps app:<profile>: no tool name of it is known, so the profile alone decides.
    private RuleVerdict JudgeMapped(string profile, string server, string tool, AppToolsMode mode)
    {
        var what = $"the tool {AppTargets.Shown(tool)} of \"{AppTargets.Shown(server)}\", which .agentic/project.json maps app:{profile},";
        return profile switch
        {
            // An IDE's terminal: HookPayload has no Project, so nothing reads its commands as shell
            // commands yet, and any tool name or input key could carry one.
            AppProfile.Terminal => Deny($"{what} is refused: a terminal mapped in mcp_servers is not judged yet (its commands are not read as shell " +
                "commands). Use Bash or PowerShell, or the app's own terminal."),
            AppProfile.BrowserPane or AppProfile.Chrome => Deny($"{what} is refused in every mode: the browser rules judge a call by the known tool " +
                "names of the app's own browser servers, and a mapped server's tool names are not known. Use the app's own browser, or tell the user."),
            _ => JudgeProfile(profile, what, mode),
        };
    }

    // The verdicts by profile (tables of 2026-12-10); a schedule tool here is a change.
    private RuleVerdict JudgeProfile(string profile, string what, AppToolsMode mode)
    {
        switch (profile)
        {
            case AppProfile.Ui or AppProfile.Sessions:
                return RuleVerdict.None(Id);
            case AppProfile.GuardLoosening:
                return Deny($"{what} loosens the guard (guard-loosening: permission mode, settings, connectors, auto-merge, the session's folder), " +
                    "so it is refused in every mode. The user does it in the app themself: tell the user what you need.");
        }

        var does = profile switch
        {
            AppProfile.SessionsOut => "starts, moves or ends work outside this session (sessions-out)",
            AppProfile.Schedule => "creates, changes or runs a scheduled task (schedule)",
            AppProfile.Publish => "puts content on a remote service or reads one (publish)",
            _ => "acts on the computer outside the session's tools (desktop)",
        };
        return mode == AppToolsMode.ByTarget
            ? Ask($"{what} {does}; the user decides.")
            : Deny($"{what} {does}, refused while app_tools is \"refuse\" (the default). " + OptIn);
    }

    // The app's terminal panel: a command is judged as a shell command (HookPayload.IsShellTool), which
    // reads a non-empty string under the key "command" only. run_in_terminal must carry one; a
    // command of another kind, or under another key, would run unread. The shell rules and the
    // Project lookup read the hook's cwd, so a tab opened in another folder (input cwd) is refused.
    private RuleVerdict JudgeTerminal(AppTool app, JsonElement input, string hookCwd)
    {
        if (app.Action != AppAction.Run)
        {
            return RuleVerdict.None(Id);
        }

        // Every key named cwd in any case, duplicates included: any one naming another folder is refused.
        if (input.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in input.EnumerateObject())
            {
                var cwd = p.Value;
                if (Ps.Eq(p.Name, "cwd") &&
                    !(cwd.ValueKind == JsonValueKind.String && (cwd.GetString()!.Length == 0 || SameFolder(cwd.GetString()!, hookCwd))))
                {
                    var seen = cwd.ValueKind == JsonValueKind.String ? $"the folder \"{AppTargets.Shown(cwd.GetString()!)}\"" : $"a cwd that is not a string ({cwd.ValueKind})";
                    return Deny($"the terminal tool {app.Tool} opens its tab in {seen}, not the session's folder, where the shell rules and the Project " +
                        "would not apply. Drop cwd (the tab opens in the session's folder), or ask the user first.");
                }
            }
        }

        var command = default(JsonElement);
        var has = input.ValueKind == JsonValueKind.Object && input.TryGetProperty("command", out command);
        if (has && command.ValueKind != JsonValueKind.String)
        {
            return Deny($"the terminal tool {app.Tool} carries a command that is not a string ({command.ValueKind}), so it cannot be read as a shell " +
                "command. Send the command as a string, or run it with Bash or PowerShell.");
        }

        return Ps.Eq(app.Tool, "run_in_terminal") && (!has || command.GetString()!.Length == 0)
            ? Deny("the terminal tool run_in_terminal carries no non-empty string under the key \"command\" (missing, empty, or under a key in " +
                "another case), so the command it runs cannot be read. Send the command as \"command\", or run it with Bash or PowerShell.")
            : RuleVerdict.None(Id);
    }

    // start_session stays in this session's place only when every key of its input is a known
    // harmless one, target is absent, empty or local, and a place key (cwd, host, preset, environment,
    // repository) is absent or empty. Any other key, compared ignoring case, counts as another place
    // (fail closed); so does an input that is not an object.
    private static string? StartsElsewhere(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object)
        {
            return "an input that is not an object";
        }

        foreach (var p in input.EnumerateObject())
        {
            var empty = p.Value.ValueKind == JsonValueKind.Null || (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString()!.Length == 0);
            if (Ps.Eq(p.Name, "target"))
            {
                if (!empty && !(p.Value.ValueKind == JsonValueKind.String && Ps.Eq(p.Value.GetString(), "local")))
                {
                    return $"target {AppTargets.Shown(p.Value.GetRawText())}";
                }
            }
            else if (PlaceKeys.Any(k => Ps.Eq(k, p.Name)))
            {
                if (!empty)
                {
                    return p.Name;
                }
            }
            else if (!HarmlessKeys.Any(k => Ps.Eq(k, p.Name)))
            {
                return $"the key {AppTargets.Shown(p.Name)}, which terroir does not know";
            }
        }

        return null;
    }

    private static readonly string[] PlaceKeys = ["cwd", "host", "preset", "environment", "repository"];

    // start_session keys that do not move the work elsewhere (decision log, 2026-12-10).
    private static readonly string[] HarmlessKeys =
    [
        "title", "prompt", "background", "context", "initiation", "name", "model", "effort", "use_worktree", "branch_name",
        "source_branch", "permission_mode", "proposal_id", "wake_when_done",
    ];

    // An Agent or Task isolation other than absent, null or "worktree" (exactly), as a reason shows
    // it; null when the agent stays on this computer. The key compares ignoring case, and an input
    // that is not an object cannot be read (fail closed).
    private static string? Isolation(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object)
        {
            return "unknown (an input that is not an object)";
        }

        foreach (var p in input.EnumerateObject())
        {
            if (Ps.Eq(p.Name, "isolation") && p.Value.ValueKind != JsonValueKind.Null &&
                !(p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() == "worktree"))
            {
                return AppTargets.Shown(p.Value.GetRawText());
            }
        }

        return null;
    }

    // The same folder by the host's path rules, read from the hook's cwd. On a Windows drive path
    // (X:\ or X:/), both separators are one and case is ignored, and the input must be a drive path
    // too: a bare X: or X:folder names the parent process's current folder on that drive. Anything
    // else (POSIX) compares as it is, apart from one trailing /; a backslash there is a name character.
    private static bool SameFolder(string input, string hookCwd)
    {
        if (Drive(hookCwd) is { } hook)
        {
            return Drive(input) is { } other && string.Equals(other, hook, StringComparison.OrdinalIgnoreCase);
        }

        static string Posix(string p) => p.Length > 1 && p.EndsWith('/') ? p[..^1] : p;
        return string.Equals(Posix(input), Posix(hookCwd), StringComparison.Ordinal);
    }

    // A Windows drive path with its separators as /, trailing ones trimmed but the root's kept (X:/); null otherwise.
    private static string? Drive(string p)
    {
        if (p.Length < 3 || !char.IsAsciiLetter(p[0]) || p[1] != ':' || p[2] is not ('\\' or '/'))
        {
            return null;
        }

        var n = p.Replace('\\', '/').TrimEnd('/');
        return n.Length == 2 ? n + "/" : n;
    }

    // Batches nested deeper than this are refused (the app itself does not nest them).
    private const int MaxBatchDepth = 4;

    // A browser tool under app_tools "by-target" (tables of 2026-12-10, browser actions).
    private static (Decision Decision, string Reason) JudgeBrowser(AppTool app, JsonElement input, int depth)
    {
        switch (app.Action)
        {
            case AppAction.Read:
                return (Decision.None, "");
            case AppAction.Script:
                return (Decision.Ask, "javascript_tool runs a script in the page, which can navigate and act on any page; the user decides.");
            case AppAction.Act:
                return Acts(app);
            case AppAction.Pointer:
                var action = input.ValueKind == JsonValueKind.Object && input.TryGetProperty("action", out var a) && a.ValueKind == JsonValueKind.String
                    ? a.GetString()! : "";
                return PointerReads.Contains(action) ? (Decision.None, "") : Acts(app, $"computer {(action.Length == 0 ? "with no action" : AppTargets.Shown(action))}");
            case AppAction.Navigate:
                foreach (var url in AppTargets.Urls(app.Tool, input))
                {
                    if (!AppTargets.IsLocal(url))
                    {
                        var seen = url is "back" or "forward" ? $"{url}, whose target is unknown" :
                            url.Length == 0 ? "a url that cannot be read" : $"\"{AppTargets.Shown(url)}\", not a local http or https target";
                        return (Decision.Ask, $"{app.Tool} opens {seen}; the user decides. A local target (localhost, *.localhost, *.test, a loopback address) passes.");
                    }
                }

                return Ps.Eq(app.Tool, "preview_start") && !(input.ValueKind == JsonValueKind.Object && input.TryGetProperty("url", out _)) &&
                    !(input.ValueKind == JsonValueKind.Object && input.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String && n.GetString()!.Length > 0)
                    ? (Decision.Ask, "preview_start names neither a url nor a launch configuration, so what it opens cannot be read; the user decides.")
                    : (Decision.None, "");
            case AppAction.Batch:
                return JudgeBatch(app, input, depth);
            default:
                return (Decision.Deny, $"{app.Tool} has no browser judgement. Tell the user.");
        }
    }

    // Every item judged by its name (a tool of the same browser) and input; the strictest wins.
    private static (Decision Decision, string Reason) JudgeBatch(AppTool app, JsonElement input, int depth)
    {
        if (depth >= MaxBatchDepth)
        {
            return (Decision.Deny, $"browser_batch is nested more than {MaxBatchDepth} deep, refused. Send the actions in one batch.");
        }

        if (input.ValueKind != JsonValueKind.Object || !input.TryGetProperty("actions", out var actions) || actions.ValueKind != JsonValueKind.Array)
        {
            return (Decision.Deny, "browser_batch carries no \"actions\" array, so its actions cannot be read. Send them as \"actions\": [{ \"name\", \"input\" }].");
        }

        var worst = (Decision: Decision.None, Reason: "");
        var index = 0;
        foreach (var item in actions.EnumerateArray())
        {
            index++;
            var verdict = Item(app, item, depth, index);
            if (verdict.Decision > worst.Decision)
            {
                worst = verdict;
            }
        }

        return worst;
    }

    private static (Decision Decision, string Reason) Item(AppTool app, JsonElement item, int depth, int index)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String)
        {
            return (Decision.Deny, $"browser_batch item {index} has no tool name, so it cannot be read. Give each item a \"name\" and an \"input\" object.");
        }

        var input = item.TryGetProperty("input", out var i) ? i : default;
        if (input.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined))
        {
            return (Decision.Deny, $"browser_batch item {index} ({AppTargets.Shown(name.GetString()!)}) has an input that is not an object, so it cannot be read. " +
                "Pass each item's input as an object of that tool's parameters, or ask the user first.");
        }

        if (ToolTables.App(app.Server, name.GetString()!) is not { } tool)
        {
            return (Decision.Deny, $"browser_batch item {index} names \"{AppTargets.Shown(name.GetString()!)}\", not a tool of \"{app.Server}\" in terroir's app table, so it is refused. " +
                "Name only this browser's own tools, by their short names.");
        }

        var (decision, reason) = JudgeBrowser(tool, input, depth + 1);
        return (decision, decision == Decision.None ? "" : $"browser_batch item {index}: {reason}");
    }

    // A page action: passes in the pane, asked in Chrome (the user's real browser and sign-ins).
    private static (Decision Decision, string Reason) Acts(AppTool app, string? what = null) =>
        app.Profile == AppProfile.BrowserPane
            ? (Decision.None, "")
            : (Decision.Ask, $"{what ?? app.Tool} acts on a page in Chrome, which holds the user's sign-ins; the user decides.");

    // computer actions that do not change a page's data.
    private static readonly HashSet<string> PointerReads = new(["screenshot", "zoom", "scroll", "scroll_to", "hover", "wait"], StringComparer.Ordinal);
}
