using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;

namespace Terroir.Cli;

/// <summary>What the door found for a call.</summary>
public enum NonceResult
{
    Ok,
    Missing,
    Expired,
    WrongOperation,
    WrongArguments,
    WrongBody,
    Untrusted,
}

/// <summary>What the OS says of a nonce file. Injected, so tests use a fake.</summary>
public interface INonceFileFacts
{
    /// <summary>
    /// The file and its folder owned by Administrators or SYSTEM (Windows), by root or the service's
    /// own user (POSIX; the elevated client hands the file it creates as root to the service).
    /// </summary>
    bool OwnedByAdministrators(string path);

    /// <summary>The file, or its folder, is a link or reparse point.</summary>
    bool IsLink(string path);

    /// <summary>Anyone but administrators and the service could write, delete or re-permission the file or its folder.</summary>
    bool UserCanWrite(string path);

    /// <summary>
    /// Anyone but administrators and the service could read the file or list its folder: a session
    /// that sees a nonce's name could send the call before the elevated caller does.
    /// </summary>
    bool UserCanRead(string path);
}

/// <summary>
/// The tier-3 door (design, slice (c) 2; wall design, section 1). Only an elevated process can write
/// in the nonce folder, so a nonce file proves the caller is elevated. <c>terroir door</c> writes
/// <c>&lt;nonce&gt;.json</c> (<c>{ "operation", "args", "bodySha256", "expires" }</c>) and sends the
/// call with <see cref="Header"/>. The door claims the file (an atomic rename, so two calls cannot
/// both use it), checks the OS facts, reads and deletes it, and only then compares operation,
/// arguments, body hash and expiry. A presented nonce is used up whatever the outcome.
/// </summary>
public sealed class NonceDoor(string nonceDir, INonceFileFacts facts, TimeProvider clock)
{
    public const string Header = "X-Terroir-Nonce";

    /// <summary>The fixed list of operations the door serves; anything else is refused unread.</summary>
    public static readonly string[] Operations = ["audit.read", "access.check", "control.read", "secret.set", "secret.remove", "secret.list"];

    /// <summary>The longest a nonce lives: an expiry further ahead is refused.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    private const int MaxFile = 64 * 1024;
    private const string Claimed = ".claimed";

    // The checks a call fails before the door claims a file. Any local caller reaches them with a
    // header and no file, so the service logs them at Debug only: at Warning a session could flood
    // the log (the Windows Application log, the journal). Every other check failed on a file the
    // door claimed, which only an elevated process could have written: those stay at Warning.
    private const string NotServed = "operation not served";
    private const string NoNonce = "no nonce";
    private const string NotAName = "name not 64 lower-case hex";
    private const string NoSuchFile = "no such nonce file";

    /// <summary>The checks refused before any file is claimed (see the constants above): logged at Debug.</summary>
    public static readonly IReadOnlySet<string> BeforeClaim = new HashSet<string>(StringComparer.Ordinal) { NotServed, NoNonce, NotAName, NoSuchFile };

    public string Folder => nonceDir;

    /// <summary>
    /// The door of an installed service: its layout's nonce folder, the OS facts, the system clock.
    /// Null, with the reason in <paramref name="refused"/>, on POSIX when this process runs as neither
    /// root nor the layout's service account: the door trusts a file its own uid owns, so a service
    /// run by hand as a user would take a nonce that user wrote. Windows needs no such check (the
    /// door trusts Administrators and SYSTEM alone, never the process's own account).
    /// </summary>
    public static NonceDoor? ForInstall(Terroir.Core.Platform.IHostEnvironment host, out string? refused)
    {
        var layout = Terroir.Core.Platform.InstallLayout.For(host);
        refused = OperatingSystem.IsWindows()
            ? null
            : IdentityProblem(SystemNonceFileFacts.EffectiveUid(), () => SystemDoctorProbes.AccountUid(layout.Account), layout.Account);
        return refused is null ? new(layout.NonceDir, new SystemNonceFileFacts(), TimeProvider.System) : null;
    }

    /// <summary>
    /// Null when a POSIX door may run as <paramref name="euid"/>: root, or the service account's uid
    /// (asked only when not root). Otherwise why not; an account whose uid cannot be read counts
    /// as not this process's (fail closed).
    /// </summary>
    internal static string? IdentityProblem(uint euid, Func<uint?> accountUid, string account)
    {
        if (euid == 0)
        {
            return null;
        }

        var uid = accountUid();
        return uid == euid
            ? null
            : $"the service runs as uid {euid.ToString(CultureInfo.InvariantCulture)}, which is neither root nor the service account {account} ({(uid is { } known ? "uid " + known.ToString(CultureInfo.InvariantCulture) : "unknown")}); the door trusts a nonce file its own uid owns, so it stays shut and no tier-3 route is served";
    }

    public NonceResult Open(string? nonce, string operation, IReadOnlyDictionary<string, string> args, ReadOnlySpan<byte> body) =>
        Open(nonce, operation, args, body, out _);

    /// <summary>
    /// The same call, with the check that refused it in <paramref name="check"/> (null when the door
    /// opened): what the service logs. It names the check only, never the nonce or the file's content.
    /// </summary>
    public NonceResult Open(string? nonce, string operation, IReadOnlyDictionary<string, string> args, ReadOnlySpan<byte> body, out string? check)
    {
        check = null;

        // The fixed list first, before the file system is touched at all.
        if (!Operations.Contains(operation, StringComparer.Ordinal))
        {
            check = NotServed;
            return NonceResult.WrongOperation;
        }

        // Every call from here, whatever comes of it, clears what has expired, except the file asked
        // for, which is claimed below and so answers Expired rather than Missing.
        var named = IsName(nonce);
        Sweep(named ? nonce + ".json" : null);

        if (string.IsNullOrEmpty(nonce))
        {
            check = NoNonce;
            return NonceResult.Missing;
        }

        // Exactly 64 lower-case hex characters, checked before any path is built: no separator, no dot.
        if (!named)
        {
            check = NotAName;
            return NonceResult.Untrusted;
        }

        var path = Path.Combine(nonceDir, nonce + ".json");
        var claimed = path + "." + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)) + Claimed;
        // One caller wins the rename; a replay or a concurrent second call finds nothing. A sweep of
        // another call may hold the file open for a moment (a sharing violation): one retry.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(path, claimed, overwrite: true);
                break;
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                check = NoSuchFile;
                return NonceResult.Missing;
            }
            catch (IOException) when (attempt == 1)
            {
                Thread.Sleep(20);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                check = $"claim failed ({e.GetType().Name})";
                return NonceResult.Untrusted;
            }
        }

        byte[] content = [];
        string? refused = null;
        try
        {
            refused = facts.IsLink(claimed) ? "link"
                : !facts.OwnedByAdministrators(claimed) ? "owner"
                : facts.UserCanWrite(claimed) ? "user write"
                : facts.UserCanRead(claimed) ? "user read"
                : null;
            if (refused is null)
            {
                if (ReadCapped(claimed) is { } read)
                {
                    content = read;
                }
                else
                {
                    refused = "read failed";
                }
            }
        }
        finally
        {
            // Deleted before the route acts; a file that cannot be deleted is never honoured.
            if (!TryDelete(claimed))
            {
                content = [];
                refused ??= "delete failed";
            }
        }

        if (refused is not null)
        {
            check = refused;
            return NonceResult.Untrusted;
        }

        if (content.Length == 0 || Parse(content) is not { } file)
        {
            check = "parse";
            return NonceResult.Untrusted;
        }

        var now = clock.GetUtcNow();
        if (now > file.Expires || file.Expires - now > Lifetime)
        {
            check = "expiry";
            return NonceResult.Expired;
        }

        if (!string.Equals(file.Operation, operation, StringComparison.Ordinal))
        {
            check = "operation";
            return NonceResult.WrongOperation;
        }

        if (file.Args.Count != args.Count
            || args.Any(a => !file.Args.TryGetValue(a.Key, out var value) || !string.Equals(value, a.Value, StringComparison.Ordinal)))
        {
            check = "args";
            return NonceResult.WrongArguments;
        }

        if (!string.Equals(file.BodySha256, Convert.ToHexStringLower(SHA256.HashData(body)), StringComparison.Ordinal))
        {
            check = "body hash";
            return NonceResult.WrongBody;
        }

        return NonceResult.Ok;
    }

    /// <summary>Exactly 64 characters of 0-9 and a-f.</summary>
    public static bool IsName(string? nonce) =>
        nonce is { Length: 64 } && nonce.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    /// <summary>
    /// Deletes nonce files that expired or claim a life beyond <see cref="Lifetime"/>, links (never
    /// read), and files unreadable or left claimed for longer than a lifetime. It only deletes, so it
    /// asks no trust question. Nothing here may stop the call: a failure leaves the file to the next.
    /// </summary>
    private void Sweep(string? asked)
    {
        var now = clock.GetUtcNow();
        List<string> files;
        try
        {
            if (!Directory.Exists(nonceDir))
            {
                return;
            }

            files = Directory.EnumerateFiles(nonceDir).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var path in files)
        {
            if (string.Equals(Path.GetFileName(path), asked, StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                var info = new FileInfo(path);
                if (info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    TryDelete(path);
                    continue;
                }

                var old = now - new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero) > Lifetime;
                if (path.EndsWith(Claimed, StringComparison.Ordinal))
                {
                    if (old)
                    {
                        TryDelete(path);
                    }

                    continue;
                }

                var file = ReadCapped(path) is { } bytes ? Parse(bytes) : null;
                if (file is null ? old : now > file.Expires || file.Expires - now > Lifetime)
                {
                    TryDelete(path);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Left for the next call.
            }
        }
    }

    private static byte[]? ReadCapped(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var buffer = new byte[MaxFile + 1];
            var total = 0;
            int read;
            while (total < buffer.Length && (read = stream.Read(buffer, total, buffer.Length - total)) > 0)
            {
                total += read;
            }

            return total > MaxFile ? null : buffer[..total];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return !File.Exists(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private sealed record NonceFile(string Operation, Dictionary<string, string> Args, string BodySha256, DateTimeOffset Expires);

    /// <summary>The file's four fields, each of its type; anything else (an extra field, a duplicate key) is null.</summary>
    private static NonceFile? Parse(byte[] content)
    {
        try
        {
            using var doc = JsonDocument.Parse(content);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string? operation = null, hash = null, expires = null;
            Dictionary<string, string>? args = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in root.EnumerateObject())
            {
                if (!seen.Add(p.Name))
                {
                    return null;
                }

                switch (p.Name)
                {
                    case "operation" when p.Value.ValueKind == JsonValueKind.String:
                        operation = p.Value.GetString();
                        break;
                    case "bodySha256" when p.Value.ValueKind == JsonValueKind.String:
                        hash = p.Value.GetString();
                        break;
                    case "expires" when p.Value.ValueKind == JsonValueKind.String:
                        expires = p.Value.GetString();
                        break;
                    case "args" when p.Value.ValueKind == JsonValueKind.Object:
                        args = new Dictionary<string, string>(StringComparer.Ordinal);
                        foreach (var a in p.Value.EnumerateObject())
                        {
                            if (a.Value.ValueKind != JsonValueKind.String || !args.TryAdd(a.Name, a.Value.GetString()!))
                            {
                                return null;
                            }
                        }

                        break;
                    default:
                        return null;
                }
            }

            return operation is null || hash is null || args is null || expires is null
                || !DateTimeOffset.TryParseExact(expires, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
                ? null
                : new NonceFile(operation, args, hash, at);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// The OS facts. Windows: the owner SIDs, reparse points, and the allow entries of the file's and its
/// folder's access lists. POSIX: the owner uids (statx on Linux, lstat on macOS), links, mode bits;
/// the folder carries no group or other bit at all (mode 0700), so neither the clients group nor
/// anyone else can list, read or write it, and root writes in it regardless of mode.
/// Fail closed: anything that cannot be read says "not owned", "a link", "user-writable", "user-readable".
/// </summary>
public sealed partial class SystemNonceFileFacts : INonceFileFacts
{
    private const string Administrators = "S-1-5-32-544";
    private const string LocalSystem = "S-1-5-18";

    // NT SERVICE\terroir (S-1-5-80 and the SHA-1 of the name TERROIR): the account the service runs as, for a caller (doctor) that is not it, and for the access list the elevated door client gives a nonce file.
    internal const string ServiceAccount = "S-1-5-80-3035041428-3774866122-2653868220-2715525614-1088668436";

    private const UnixFileMode GroupOrOther = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    // Access mask bits as numbers (the enum's members are marked Windows-only): WriteData 0x2,
    // AppendData 0x4, DeleteSubdirectoriesAndFiles 0x40, Delete 0x10000, ChangePermissions (write DAC)
    // 0x40000, TakeOwnership (write owner) 0x80000; and GENERIC_WRITE or GENERIC_ALL, as raw entries may hold.
    private const FileSystemRights WriteRights = (FileSystemRights)(0x2 | 0x4 | 0x40 | 0x10000 | 0x40000 | 0x80000 | 0x40000000 | 0x10000000);

    // ReadData on a file, ListDirectory on a folder (the same bit, 0x1); and GENERIC_READ or GENERIC_ALL.
    private const FileSystemRights ReadRights = (FileSystemRights)unchecked((int)(0x1u | 0x80000000u | 0x10000000u));

    // The service's own SID (its virtual account under the Service Control Manager), read once.
    private static readonly string? Self = OperatingSystem.IsWindows() ? CurrentSid() : null;

    public bool OwnedByAdministrators(string path)
    {
        try
        {
            return FileOwnerTrusted(path) && FolderOwnerTrusted(FolderOf(path));
        }
        catch (SystemException)
        {
            return false;
        }
    }

    /// <summary>
    /// The door's checks on the nonce file alone, not on its folder, in the door's order: the first
    /// that fails ("link", "owner", "user write", "user read"), or null when the file passes. The
    /// folder half is <see cref="FolderProblem"/>. For a test of the file the elevated client creates,
    /// in a folder that is not the install's.
    /// </summary>
    internal static string? FileProblem(string path) =>
        FileIsLink(path) ? "link"
        : !FileOwnerTrusted(path) ? "owner"
        : FileUserCanWrite(path) ? "user write"
        : FileUserCanRead(path) ? "user read"
        : null;

    // The file owned by Administrators or SYSTEM (Windows), by root or the service's own user (POSIX).
    private static bool FileOwnerTrusted(string path)
    {
        try
        {
            return OperatingSystem.IsWindows()
                ? WindowsOwnerTrusted(new FileInfo(path).GetAccessControl(AccessControlSections.Owner))
                : PosixOwnerTrusted(OwnerId(path), geteuid());
        }
        catch (SystemException)
        {
            return false;
        }
    }

    private static bool FileIsLink(string path)
    {
        try
        {
            return Linked(new FileInfo(path));
        }
        catch (SystemException)
        {
            return true;
        }
    }

    private static bool FileUserCanWrite(string path)
    {
        try
        {
            return OperatingSystem.IsWindows()
                ? Grants(new FileInfo(path).GetAccessControl(), WriteRights)
                : (File.GetUnixFileMode(path) & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0;
        }
        catch (SystemException)
        {
            return true;
        }
    }

    private static bool FileUserCanRead(string path)
    {
        try
        {
            return OperatingSystem.IsWindows()
                ? Grants(new FileInfo(path).GetAccessControl(), ReadRights)
                : (File.GetUnixFileMode(path) & (UnixFileMode.GroupRead | UnixFileMode.OtherRead)) != 0;
        }
        catch (SystemException)
        {
            return true;
        }
    }

    private static bool Linked(FileSystemInfo info) => !info.Exists || info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint);

    /// <summary>The folder owned by Administrators or SYSTEM (Windows), by root or the service's own user (POSIX).</summary>
    internal static bool FolderOwnerTrusted(string folder)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return WindowsOwnerTrusted(new DirectoryInfo(folder).GetAccessControl(AccessControlSections.Owner));
            }

            return PosixOwnerTrusted(OwnerId(folder), geteuid());
        }
        catch (SystemException)
        {
            return false;
        }
    }

    /// <summary>
    /// POSIX owner rule, the same for the nonce file and its folder: root, or the service's own
    /// effective uid. A file owned by the service is as good as one owned by root: the folder is 0700
    /// and owned by the service, so only root and the service can create a file in it; the elevated
    /// client creates the file as root and hands it to the service, which could not read it otherwise.
    /// An owner that cannot be read is not trusted.
    /// </summary>
    internal static bool PosixOwnerTrusted(uint? owner, uint self) => owner is { } uid && (uid == 0 || uid == self);

    public bool IsLink(string path)
    {
        try
        {
            return FileIsLink(path) || Linked(new DirectoryInfo(FolderOf(path)));
        }
        catch (SystemException)
        {
            return true;
        }
    }

    /// <summary>
    /// What is wrong with the nonce folder itself, by the same rules the door applies to it, or null:
    /// missing, a link, owned by someone it should not be, listable or readable by a user, or
    /// writable by one. Windows: owner Administrators or SYSTEM, and only they and NT SERVICE\terroir (not the caller) may have access.
    /// POSIX: owner exactly <paramref name="serviceUid"/> (the service account's uid; root does not do, the service could not
    /// use the folder), no group or other bit. Anything that cannot be read counts as a problem (fail closed).
    /// </summary>
    internal static string? FolderProblem(string folder, uint? serviceUid = null)
    {
        if (!Directory.Exists(folder))
        {
            return $"{folder} does not exist";
        }

        try
        {
            var info = new DirectoryInfo(folder);
            if (info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return $"{folder} is a link";
            }

            if (!OperatingSystem.IsWindows())
            {
                if (serviceUid is null)
                {
                    return $"the service account is unknown, so who should own {folder} cannot be checked";
                }

                if (OwnerId(folder) != serviceUid)
                {
                    return $"{folder} is not owned by the service account";
                }
            }
            else if (!FolderOwnerTrusted(folder))
            {
                return $"{folder} is owned by an account that is not an administrator, root or the service";
            }

            if (OperatingSystem.IsWindows())
            {
                return WindowsAclProblem(info.GetAccessControl(), folder);
            }

            return (File.GetUnixFileMode(folder) & GroupOrOther) != 0 ? $"{folder} has group or other access (it must be 0700)" : null;
        }
        catch (SystemException e)
        {
            return $"{folder} could not be read: {e.Message}";
        }
    }

    /// <summary>
    /// What is wrong with the service's socket for an elevated door client, or null: the client sends
    /// a real nonce over it, so a socket a session could put in place would let that session replay
    /// it. The socket must exist and not be a link; its folder must not be a link, must be owned by
    /// Administrators or SYSTEM (Windows) or by root or the service account (POSIX), and no one else
    /// may write in it. On POSIX the socket itself is owned by the service account or root. Anything
    /// that cannot be read counts as a problem (fail closed).
    /// </summary>
    internal static string? SocketProblem(string socket, uint? serviceUid)
    {
        try
        {
            var full = Path.GetFullPath(socket);
            var folder = FolderOf(full);
            var file = new FileInfo(full);
            if (!file.Exists)
            {
                return $"the socket {full} does not exist";
            }

            // A Windows AF_UNIX socket is itself a reparse point (its own tag), so only a link target counts there.
            if (file.LinkTarget is not null || (!OperatingSystem.IsWindows() && file.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            {
                return $"the socket {full} is a link";
            }

            var dir = new DirectoryInfo(folder);
            if (dir.LinkTarget is not null || dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return $"the socket's folder {folder} is a link";
            }

            if (OperatingSystem.IsWindows())
            {
                if (!WindowsOwnerTrusted(dir.GetAccessControl(AccessControlSections.Owner)))
                {
                    return $"the socket's folder {folder} is not owned by administrators or SYSTEM";
                }

                return Grants(dir.GetAccessControl(), WriteRights, asService: true)
                    ? $"the socket's folder {folder} can be written by an account other than administrators, SYSTEM and the service"
                    : null;
            }

            if (serviceUid is null)
            {
                return "the service account is unknown, so who should own the socket cannot be checked";
            }

            if (OwnerId(full) is not { } socketOwner || (socketOwner != 0 && socketOwner != serviceUid))
            {
                return $"the socket {full} is not owned by the service account or root";
            }

            if (OwnerId(folder) is not { } folderOwner || (folderOwner != 0 && folderOwner != serviceUid))
            {
                return $"the socket's folder {folder} is not owned by the service account or root";
            }

            return (File.GetUnixFileMode(folder) & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0
                ? $"the socket's folder {folder} can be written by its group or others"
                : null;
        }
        catch (SystemException e)
        {
            return $"the socket {socket} could not be checked: {e.Message}";
        }
    }

    /// <summary>
    /// The access list of the nonce folder against the door's rule: no allow entry that grants list, read,
    /// write, delete or re-permission to anyone but Administrators, SYSTEM and NT SERVICE\terroir. The
    /// caller's own account is not exempt here (the door runs as the service, not as the caller).
    /// And NT SERVICE\terroir must hold Modify on the folder and the files in it, with nothing denied:
    /// the door claims a nonce by renaming it and then deletes it, so without that entry every nonce
    /// is refused while the folder would look right.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static string? WindowsAclProblem(FileSystemSecurity security, string folder)
    {
        if (Grants(security, ReadRights, asService: true))
        {
            return $"{folder} can be listed or read by an account other than administrators, SYSTEM and the service";
        }

        if (Grants(security, WriteRights, asService: true))
        {
            return $"{folder} can be written or re-permissioned by an account other than administrators, SYSTEM and the service";
        }

        return ServiceCanModify(security)
            ? null
            : $"{folder} does not give the service (NT SERVICE\\terroir) Modify on itself and its files, so the door cannot claim or delete a nonce";
    }

    // An allow entry for NT SERVICE\terroir with every Modify bit (or GENERIC_ALL) that applies to the
    // folder itself and is inherited by its files, and no deny entry for it that takes any of them back.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool ServiceCanModify(FileSystemSecurity security)
    {
        const FileSystemRights modify = (FileSystemRights)0x301BF;
        const FileSystemRights genericAll = (FileSystemRights)0x10000000;
        var allowed = false;
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.IdentityReference is not SecurityIdentifier { Value: ServiceAccount })
            {
                continue;
            }

            if (rule.AccessControlType == AccessControlType.Deny)
            {
                if ((rule.FileSystemRights & (modify | genericAll)) != 0)
                {
                    return false;
                }

                continue;
            }

            var full = (rule.FileSystemRights & modify) == modify || (rule.FileSystemRights & genericAll) != 0;
            if (full && !rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly) && rule.InheritanceFlags.HasFlag(InheritanceFlags.ObjectInherit))
            {
                allowed = true;
            }
        }

        return allowed;
    }

    public bool UserCanWrite(string path)
    {
        try
        {
            var folder = FolderOf(path);
            return FileUserCanWrite(path) || (OperatingSystem.IsWindows()
                ? Grants(new DirectoryInfo(folder).GetAccessControl(), WriteRights)
                : (File.GetUnixFileMode(folder) & GroupOrOther) != 0);
        }
        catch (SystemException)
        {
            return true;
        }
    }

    public bool UserCanRead(string path)
    {
        try
        {
            var folder = FolderOf(path);
            return FileUserCanRead(path) || (OperatingSystem.IsWindows()
                ? Grants(new DirectoryInfo(folder).GetAccessControl(), ReadRights)
                : (File.GetUnixFileMode(folder) & GroupOrOther) != 0);
        }
        catch (SystemException)
        {
            return true;
        }
    }

    private static string FolderOf(string path) =>
        Path.GetDirectoryName(Path.GetFullPath(path)) ?? throw new IOException($"no folder above {path}");

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool WindowsOwnerTrusted(FileSystemSecurity security) =>
        security.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier { Value: Administrators or LocalSystem };

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string? CurrentSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value;
    }

    // Any allow entry that grants one of <paramref name="rights"/> to someone other than
    // Administrators, SYSTEM or the service itself (NT SERVICE\terroir always, and this process's own
    // account unless asService, so the door trusts the service whichever SID its token carries).
    // The interactive user's SID cannot be known here,
    // so every other account counts as a user (fail closed). Inherit-only entries apply to children,
    // which are checked on their own.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool Grants(FileSystemSecurity security, FileSystemRights rights, bool asService = false)
    {
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow || rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly)
                || (rule.FileSystemRights & rights) == 0)
            {
                continue;
            }

            if (rule.IdentityReference is not SecurityIdentifier sid || (sid.Value is not (Administrators or LocalSystem or ServiceAccount) && (asService || sid.Value != Self)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The owner uid of <paramref name="path"/>, the link itself if it is one; null when it cannot be read.</summary>
    internal static uint? OwnerId(string path) => Ids(path)?.Uid;

    private static (uint Uid, uint Gid)? Ids(string path)
    {
        if (OperatingSystem.IsLinux())
        {
            const int atFdCwd = -100, atSymlinkNoFollow = 0x100;
            const uint statxUid = 0x8, statxGid = 0x10;
            var buffer = new StatxBuffer();
            return statx(atFdCwd, path, atSymlinkNoFollow, statxUid | statxGid, ref buffer) == 0 && (buffer.Mask & (statxUid | statxGid)) == (statxUid | statxGid)
                ? (buffer.Uid, buffer.Gid)
                : null;
        }

        if (OperatingSystem.IsMacOS())
        {
            var buffer = new MacStatBuffer();
            var result = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? lstat_inode64(path, ref buffer) : lstat(path, ref buffer);
            return result == 0 ? (buffer.Uid, buffer.Gid) : null;
        }

        return null;
    }

    // struct statx: the same layout on every Linux architecture (stx_uid at 20, stx_gid at 24).
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct StatxBuffer
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(20)] public uint Uid;
        [FieldOffset(24)] public uint Gid;
    }

    // struct stat with 64-bit inodes (macOS): st_uid at 16, st_gid at 20; 144 bytes, padded.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct MacStatBuffer
    {
        [FieldOffset(16)] public uint Uid;
        [FieldOffset(20)] public uint Gid;
    }

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int statx(int dirfd, string path, int flags, uint mask, ref StatxBuffer buffer);

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int lstat(string path, ref MacStatBuffer buffer);

    [LibraryImport("libc", EntryPoint = "lstat$INODE64", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int lstat_inode64(string path, ref MacStatBuffer buffer);

    /// <summary>This process's effective uid (POSIX only).</summary>
    internal static uint EffectiveUid() => geteuid();

    [LibraryImport("libc")]
    private static partial uint geteuid();
}
