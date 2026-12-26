namespace Terroir.Core.Platform;

/// <summary>
/// The product's first name, where the program must still know it: its service and its plugin (doctor
/// reports one left behind) and its variables. The rename kept no alias, so a variable that is still
/// set would be ignored and leave the user on a mode, a data root or a socket they did not choose: the program
/// refuses to run instead (kill and revoke on an install only warn). The hook script
/// (<c>send.sh</c>) makes the same check.
/// </summary>
public static class LegacyNames
{
    /// <summary>The service's name before the rename: on Windows, systemd and launchd.</summary>
    public const string Service = "apdlc";

    /// <summary>The Claude Code plugin's name before the rename; its hook posts to the old service.</summary>
    public const string Plugin = "apdlc-core";

    /// <summary>
    /// What registers a service of the old name on <paramref name="os"/>: a file (systemd, launchd),
    /// or on Windows its key under HKEY_LOCAL_MACHINE. Every account may read either.
    /// </summary>
    public static string Registration(HostOs os) => os switch
    {
        HostOs.Windows => $@"SYSTEM\CurrentControlSet\Services\{Service}",
        HostOs.MacOS => $"/Library/LaunchDaemons/{Service}.plist",
        _ => $"/etc/systemd/system/{Service}.service",
    };

    private const string OldPrefix = "APDLC_";
    private const string NewPrefix = "TERROIR_";

    /// <summary>
    /// Null when no variable named <c>APDLC_*</c> (any case) is set, else one line that names each of
    /// them, in ordinal order, with its replacement. Values are never read, so none can be shown.
    /// </summary>
    public static string? Refusal(IHostEnvironment host)
    {
        var names = host.VariableNames
            .Where(name => name.StartsWith(OldPrefix, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .Select(name => $"{name} (now {NewPrefix}{name[OldPrefix.Length..].ToUpperInvariant()})")
            .ToList();
        return names.Count == 0
            ? null
            : $"variables from before the rename to terroir are still set; rename or remove them: {string.Join(", ", names)}";
    }
}
