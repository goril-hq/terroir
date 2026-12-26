namespace Terroir.Core.Rules;

/// <summary>What an app tool does, where its profile alone does not say how it is judged.</summary>
public enum AppAction
{
    /// <summary>Judged by its profile alone (a schedule tool: a change).</summary>
    Other,

    /// <summary>Only reads (a browser page or tab list, a schedule list, the terminal panel).</summary>
    Read,

    /// <summary>Acts on a browser page: passes in the pane, asked in Chrome.</summary>
    Act,

    /// <summary>A browser's <c>computer</c> tool: a read or an act by its <c>action</c> input.</summary>
    Pointer,

    /// <summary>Opens a browser target read from its <c>url</c> input (<see cref="AppTargets"/>).</summary>
    Navigate,

    /// <summary>Runs a script in a page: asked.</summary>
    Script,

    /// <summary>A browser batch: every item judged.</summary>
    Batch,

    /// <summary>A terminal tool that runs its <c>command</c> input (judged as a shell command).</summary>
    Run,
}

/// <summary>An app tool and its profile (<see cref="AppProfile"/>): what the app table says of a server's tool.</summary>
public sealed record AppTool(string Profile, string Server, string Tool, AppAction Action = AppAction.Other);

/// <summary>
/// The tools core.tools knows (guard hardening design, slice (a)): Claude Code's built-in tools that
/// pass on to the other rules, and the app's own servers by profile (tables of 2026-12-10). A name not
/// here is refused. Server and MCP tool names compare ignoring case, exactly, never by prefix.
/// </summary>
public static class ToolTables
{
    // Built-in tools that pass on to the rules that judge them (tables of 2026-12-10). Left out on
    // purpose, so refused like an unknown tool: PublishPlugin, ShareOnboardingGuide, RemoteTrigger and
    // DesignSync (they put content on a remote service), ListMcpResourcesTool, ReadMcpResourceTool and
    // ReadMcpResourceDirTool (they read any server's resources around the MCP classification).
    // Compared with their exact case: the shell rules select Bash and PowerShell by their exact
    // names, so a name in another case must not pass here and then escape them (fail closed).
    private static readonly HashSet<string> BuiltIns = new(
    [
        // Seen in the audit since 2026-11-29.
        "Agent", "AskUserQuestion", "Bash", "Edit", "EnterWorktree", "Glob", "Grep", "ListAgents",
        "Monitor", "PowerShell", "PushNotification", "Read", "ReadNotifications", "SendMessage", "SendUserFile", "Skill",
        "SubagentHandback", "TaskStop", "ToolSearch", "WebFetch", "WebSearch", "Write",

        // In Claude Code's tool list on 2026-12-10, not yet seen in the audit.
        "BashOutput", "CronCreate", "CronDelete", "CronList", "EnterPlanMode", "ExitPlanMode", "ExitWorktree", "KillShell",
        "ListPlugins", "ListSkills", "LS", "McpTaskCheck", "MultiEdit", "NotebookEdit", "NotebookRead", "ReportFindings",
        "ScheduleWakeup", "SearchPlugins", "SearchSkills", "SlashCommand", "SuggestPluginInstall", "SuggestSkills", "Task",
        "TaskCreate", "TaskGet", "TaskList", "TaskOutput", "TaskUpdate", "TodoWrite", "Workflow",
    ], StringComparer.Ordinal);

    // The app table: server, then tool, then profile and action. A server listed here with a tool it
    // does not list is refused in every mode.
    private static readonly Dictionary<string, Dictionary<string, AppTool>> Servers = Build(
    [
        ("ccd_turn", AppProfile.Ui, AppAction.Other, ["update_plan", "wrap_up"]),
        ("ccd_view", AppProfile.Ui, AppAction.Other, ["show_pane", "close_pane", "get_layout", "set_transcript_view"]),
        ("ccd_window", AppProfile.Ui, AppAction.Other, ["open_session_in", "close_split", "get_window_layout", "set_sidebar_collapsed"]),
        ("ccd_sidebar", AppProfile.Ui, AppAction.Other,
            ["create_group", "create_section", "delete_group", "delete_section", "list_groups", "list_sections", "mark_completed",
             "move_sessions", "rename_group", "rename_section", "set_pinned", "set_unread", "set_view"]),
        ("ccd_session", AppProfile.Ui, AppAction.Other, ["mark_chapter", "read_widget_context"]),

        // start_session is sessions-out when its input names another place (ToolsRule).
        ("ccd_session", AppProfile.Sessions, AppAction.Other, ["dismiss_task", "list_start_targets", "start_session"]),
        ("ccd_session", AppProfile.SessionsOut, AppAction.Other, ["hand_off_to_session", "move_to_cloud"]),
        ("ccd_session_mgmt", AppProfile.Sessions, AppAction.Other,
            ["list_sessions", "get_session", "list_events", "search_session_transcripts", "get_usage", "send_message", "archive_session",
             "unarchive_session", "set_session_title", "stop_session", "export_transcript", "set_session_model", "set_session_effort",
             "set_session_fast_mode", "set_session_output_style"]),
        ("ccd_session_mgmt", AppProfile.SessionsOut, AppAction.Other, ["clear_session", "delete_session", "detach_session"]),
        ("ccd_session_mgmt", AppProfile.GuardLoosening, AppAction.Other, ["set_session_permission_mode", "set_remote_control"]),
        ("ccd_pr", AppProfile.Ui, AppAction.Other, ["get_status", "bind_pr", "unbind_pr", "set_monitor"]),
        ("ccd_pr", AppProfile.GuardLoosening, AppAction.Other, ["set_auto_merge"]),
        ("ccd_settings", AppProfile.Ui, AppAction.Other, ["get_settings"]),
        ("ccd_settings", AppProfile.GuardLoosening, AppAction.Other, ["set_setting"]),
        ("ccd_connectors", AppProfile.Ui, AppAction.Other, ["session_connectors_status", "reconnect_session_connector"]),
        ("ccd_connectors", AppProfile.GuardLoosening, AppAction.Other, ["set_session_connector_enabled"]),
        ("ccd_directory", AppProfile.GuardLoosening, AppAction.Other, ["change_directory", "request_directory"]),
        ("ccd_host", AppProfile.Desktop, AppAction.Other,
            ["reveal_path", "open_in_editor", "get_storage_usage", "request_keep_awake", "clean_up_worktrees", "discard_kept_worktree"]),
        ("visualize", AppProfile.Ui, AppAction.Other, ["read_me", "show_widget"]),
        ("terminal", AppProfile.Terminal, AppAction.Run, ["run_in_terminal", "open_terminal_tab"]),
        ("terminal", AppProfile.Terminal, AppAction.Read, ["read_terminal", "list_terminal_tabs", "stop_terminal_tab"]),

        // The built-in browser pane.
        ("Claude_Browser", AppProfile.BrowserPane, AppAction.Navigate, ["navigate", "preview_start", "tabs_create"]),
        ("Claude_Browser", AppProfile.BrowserPane, AppAction.Script, ["javascript_tool"]),
        ("Claude_Browser", AppProfile.BrowserPane, AppAction.Batch, ["browser_batch"]),
        ("Claude_Browser", AppProfile.BrowserPane, AppAction.Pointer, ["computer"]),
        ("Claude_Browser", AppProfile.BrowserPane, AppAction.Read,
            ["get_page_text", "read_page", "find", "read_console_messages", "read_network_requests", "tabs_context", "preview_list",
             "preview_logs", "tabs_close", "tabs_select", "preview_stop"]),
        ("Claude_Browser", AppProfile.BrowserPane, AppAction.Act, ["form_input", "resize_window"]),

        // Claude in Chrome: the user's real browser and sign-ins.
        ("claude-in-chrome", AppProfile.Chrome, AppAction.Navigate, ["navigate", "tabs_create_mcp"]),
        ("claude-in-chrome", AppProfile.Chrome, AppAction.Script, ["javascript_tool"]),
        ("claude-in-chrome", AppProfile.Chrome, AppAction.Batch, ["browser_batch"]),
        ("claude-in-chrome", AppProfile.Chrome, AppAction.Pointer, ["computer"]),
        ("claude-in-chrome", AppProfile.Chrome, AppAction.Read,
            ["get_page_text", "read_page", "find", "read_console_messages", "read_network_requests", "tabs_context_mcp",
             "list_connected_browsers", "tabs_close_mcp", "select_browser", "switch_browser"]),
        ("claude-in-chrome", AppProfile.Chrome, AppAction.Act, ["form_input", "resize_window", "gif_creator", "upload_image", "file_upload"]),

        ("scheduled-tasks", AppProfile.Schedule, AppAction.Read, ["list_scheduled_tasks", "list_task_runs"]),
        ("scheduled-tasks", AppProfile.Schedule, AppAction.Other,
            ["create_scheduled_task", "update_scheduled_task", "delete_scheduled_task", "run_scheduled_task"]),
    ]);

    // Servers whose every tool has one profile.
    private static readonly Dictionary<string, string> EveryTool = new(StringComparer.OrdinalIgnoreCase)
    {
        ["claude-artifacts"] = AppProfile.Publish,
        ["mcp-registry"] = AppProfile.Publish,
        ["computer-use"] = AppProfile.Desktop,
    };

    /// <summary>True for a built-in tool in the table (exact name).</summary>
    public static bool IsBuiltIn(string tool) => BuiltIns.Contains(tool);

    /// <summary>True for a server of the app table (its tools are judged by the table, whatever a Project maps).</summary>
    public static bool IsAppServer(string server) => Servers.ContainsKey(server) || EveryTool.ContainsKey(server);

    /// <summary>True for a terminal server's tool that runs its <c>command</c> input.</summary>
    public static bool IsTerminal(string server, string tool) => App(server, tool) is { Profile: AppProfile.Terminal, Action: AppAction.Run };

    /// <summary>The app table's entry for a server's tool, or null when the table does not list it.</summary>
    public static AppTool? App(string server, string tool) =>
        EveryTool.TryGetValue(server, out var profile) ? new AppTool(profile, server, tool)
        : Servers.TryGetValue(server, out var tools) && tools.TryGetValue(tool, out var app) ? app
        : null;

    private static Dictionary<string, Dictionary<string, AppTool>> Build(
        IEnumerable<(string Server, string Profile, AppAction Action, string[] Tools)> rows)
    {
        var servers = new Dictionary<string, Dictionary<string, AppTool>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (server, profile, action, tools) in rows)
        {
            if (!servers.TryGetValue(server, out var byTool))
            {
                servers[server] = byTool = new Dictionary<string, AppTool>(StringComparer.OrdinalIgnoreCase);
            }

            foreach (var tool in tools)
            {
                byTool.Add(tool, new AppTool(profile, server, tool, action));
            }
        }

        return servers;
    }
}
