using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Terroir.Core.Platform;

namespace Terroir.Cli;

/// <summary>
/// Who owns the control files an elevated resume or restore writes on a Windows service install:
/// BUILTIN\Administrators, as the install and uninstall scripts require. The owner an elevated token
/// gives by default may be the administrator's own account (the built-in Administrator's always is),
/// which those scripts refuse.
/// </summary>
internal static class ControlOwner
{
    /// <summary>For tests: what sets the owner of a file, in place of Windows. Null means Windows.</summary>
    internal static readonly AsyncLocal<Action<string>?> Override = new();

    /// <summary>
    /// What gives a control file its owner, or null when files stay as created: on Linux and macOS,
    /// where the scripts trust root's files, and in any data root but the installed service's own (a
    /// hand-run service's files are its user's, who need not be elevated).
    /// </summary>
    public static Action<string>? For(IHostEnvironment host, string dataRoot)
    {
        if (host.Os != HostOs.Windows || InstallLayout.ServicePaths(host) is not { } paths
            || !string.Equals(dataRoot, paths.DataRoot, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return Override.Value ?? (OperatingSystem.IsWindows() ? GiveToAdministrators : null);
    }

    [SupportedOSPlatform("windows")]
    internal static void GiveToAdministrators(string path) =>
        SetOwner(path, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));

    /// <summary>
    /// Changes the owner alone. The access list is not written, so it stays the one inherited from the
    /// data root, by which the service reads and replaces the file.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static void SetOwner(string path, SecurityIdentifier owner)
    {
        var security = new FileSecurity();
        security.SetOwner(owner);
        new FileInfo(path).SetAccessControl(security);
    }
}
