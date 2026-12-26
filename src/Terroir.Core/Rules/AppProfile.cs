namespace Terroir.Core.Rules;

/// <summary>
/// The profiles of the Claude app's own tool servers (and of a connector a Project maps with
/// <c>"app:&lt;profile&gt;"</c> in <c>mcp_servers</c>). A name here is a valid mapping value.
/// </summary>
public static class AppProfile
{
    public const string Ui = "ui";
    public const string Sessions = "sessions";
    public const string SessionsOut = "sessions-out";
    public const string GuardLoosening = "guard-loosening";
    public const string Terminal = "terminal";
    public const string BrowserPane = "browser-pane";
    public const string Chrome = "chrome";
    public const string Schedule = "schedule";
    public const string Publish = "publish";
    public const string Desktop = "desktop";

    public static IReadOnlyList<string> All { get; } =
        [Ui, Sessions, SessionsOut, GuardLoosening, Terminal, BrowserPane, Chrome, Schedule, Publish, Desktop];
}
