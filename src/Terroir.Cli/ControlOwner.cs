using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Terroir.Core.Platform;

namespace Terroir.Cli;

/// <summary>
/// Who owns the control files an elevated resume or restore writes on a service install.
/// Windows: BUILTIN\Administrators, as the install and uninstall scripts require. The owner an
/// elevated token gives by default may be the administrator's own account (the built-in
/// Administrator's always is), which those scripts refuse.
/// Linux and macOS: the service account, which is not root. Root's umask may close a new file to it,
/// and a control.json it cannot read acts as the kill switch on.
/// </summary>
internal static class ControlOwner
{
    /// <summary>For tests: what sets the owner of a file, in place of the OS. Null means the OS.</summary>
    internal static readonly AsyncLocal<Action<string, SafeFileHandle?>?> Override = new();

    /// <summary>
    /// What gives a control file its owner, or null when files stay as created: in any data root but
    /// the installed service's own (a hand-run service's files are its user's, who need not be elevated).
    /// </summary>
    public static Action<string, SafeFileHandle?>? For(IHostEnvironment host, string dataRoot)
    {
        var windows = host.Os == HostOs.Windows;
        if (InstallLayout.ServicePaths(host) is not { } paths
            || !string.Equals(dataRoot, paths.DataRoot, windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            return null;
        }

        if (Override.Value is { } fake)
        {
            return fake;
        }

        if (windows)
        {
            return OperatingSystem.IsWindows() ? GiveToAdministrators : null;
        }

        var account = InstallLayout.For(host).Account;
        return (_, created) => GiveToService(created, () => SystemDoctorProbes.AccountUid(account));
    }

    /// <summary>
    /// Hands a file the lift has just created to the service account, open to it alone, whatever
    /// root's umask is. On its descriptor, and never a file that was there (null): the data root
    /// belongs to the service account, which could put a link to any file of the machine under a name
    /// root expects, and root would give that file away.
    /// </summary>
    internal static void GiveToService(SafeFileHandle? created, Func<uint?> serviceUid)
    {
        if (created is null)
        {
            return;
        }

        var uid = serviceUid() ?? throw new InvalidOperationException("the service account is unknown (run terroir doctor)");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(created, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            DoorClient.GiveTo(created, uid);
        }
    }

    [SupportedOSPlatform("windows")]
    internal static void GiveToAdministrators(string path, SafeFileHandle? created = null) =>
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
