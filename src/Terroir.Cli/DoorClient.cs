using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using Terroir.Core.Platform;

namespace Terroir.Cli;

/// <summary>
/// The elevated caller of the nonce door (design, slice (c) 2). It writes the nonce file in the
/// install's nonce folder, which only an elevated process can write, then sends the one call with
/// <see cref="NonceDoor.Header"/>. The nonce lives only in that file and that header: never on a
/// command line, never in an environment variable. A failed call deletes the file it wrote.
/// </summary>
internal static partial class DoorClient
{
    /// <summary>For tests: whether this async flow counts as elevated. Null means ask the OS.</summary>
    internal static readonly AsyncLocal<bool?> ElevationOverride = new();

    /// <summary>
    /// For tests: the install the door client talks to, in place of the layout's. Null means the
    /// layout. The environment never moves it (see <see cref="Target"/>).
    /// </summary>
    internal static readonly AsyncLocal<DoorTarget?> TargetOverride = new();

    /// <summary>For tests: what fchown does (descriptor, uid; its result), in place of libc's. Null means libc.</summary>
    internal static readonly AsyncLocal<Func<int, uint, int>?> FchownOverride = new();

    /// <summary>Where each operation lives on the service: its method and route.</summary>
    private static (HttpMethod Method, string Route) RouteOf(string operation) => operation switch
    {
        "audit.read" => (HttpMethod.Get, "/audit"),
        "access.check" => (HttpMethod.Get, "/access"),
        "control.read" => (HttpMethod.Get, "/control"),
        "secret.set" => (HttpMethod.Post, "/secrets"),
        "secret.remove" => (HttpMethod.Delete, "/secrets"),
        "secret.list" => (HttpMethod.Get, "/secrets"),
        _ => throw new ArgumentException($"unknown door operation '{operation}'", nameof(operation)),
    };

    /// <summary>True when this process is elevated (an administrator's full token, root).</summary>
    public static bool IsElevated() => ElevationOverride.Value ?? Environment.IsPrivilegedProcess;

    /// <summary>
    /// The install the elevated client writes its nonce for and sends it to: the layout's config
    /// file, nonce folder and socket, never TERROIR_SOCKET or TERROIR_SERVICE_CONFIG. A session can set
    /// those in the user's environment, which an elevated terminal inherits; honouring them would
    /// write a real nonce and send it to the session's own listener, which could replay it. Null when
    /// the layout cannot be told (Windows without ProgramData).
    /// </summary>
    internal static DoorTarget? Target(IHostEnvironment host)
    {
        if (TargetOverride.Value is { } target)
        {
            return target;
        }

        if (InstallLayout.ServicePaths(host) is not { } paths)
        {
            return null;
        }

        var socket = paths.SocketPath;
        // POSIX only: the account that must own the socket and the nonce file (Windows checks the
        // folder's owner and access list, and gives the nonce file to Administrators).
        var account = host.Os == HostOs.Windows ? null : InstallLayout.For(host).Account;
        Func<uint?>? serviceUid = account is null ? null : () => SystemDoctorProbes.AccountUid(account);
        return new DoorTarget(
            paths.ConfigFile,
            socket,
            () => SystemNonceFileFacts.SocketProblem(socket, serviceUid?.Invoke()),
            ServiceUid: serviceUid,
            AdministratorsOwn: host.Os == HostOs.Windows);
    }

    /// <summary>
    /// One call through the door: the answer's body, or null after one line on <paramref name="error"/>
    /// saying why. Refuses unless elevated (<paramref name="elevated"/> overrides the OS's answer for
    /// a caller that already knows it), and never creates the nonce folder: install does.
    /// </summary>
    public static async Task<string?> Call(IHostEnvironment host, string operation, IReadOnlyDictionary<string, string> args, byte[] body, TextWriter error, bool? elevated = null)
    {
        if (!NonceDoor.Operations.Contains(operation, StringComparer.Ordinal))
        {
            error.WriteLine($"{Terroir.Core.ProductInfo.Name}: door: unknown operation '{operation}' (the door serves {string.Join(", ", NonceDoor.Operations)})");
            return null;
        }

        if (!(elevated ?? IsElevated()))
        {
            error.WriteLine($"{Terroir.Core.ProductInfo.Name}: door {operation}: run elevated (an administrator terminal, or sudo): only an elevated process can write the nonce the service asks for");
            return null;
        }

        if (Target(host) is not { } target || !File.Exists(target.ConfigFile))
        {
            error.WriteLine($"{Terroir.Core.ProductInfo.Name}: door {operation}: there is no service install here, so there is no door (a container or a hand-run serve has no tier-3 route)");
            return null;
        }

        // Before any nonce exists: a socket a session could have put in place would receive it.
        if (target.SocketProblem() is { } problem)
        {
            error.WriteLine($"{Terroir.Core.ProductInfo.Name}: door {operation}: {problem}; no nonce was written (run terroir doctor)");
            return null;
        }

        using (var client = ServiceClient.Installed(target.SocketPath))
        {
            var folder = target.NonceDir;
            if (!Directory.Exists(folder))
            {
                error.WriteLine($"{Terroir.Core.ProductInfo.Name}: door {operation}: the nonce folder {folder} does not exist: run the upgrade script (terroir service script upgrade) elevated, which creates it");
                return null;
            }

            // POSIX: the file goes to the service account, or the service (not root) could not read it.
            // Unknown account, no file: the door would refuse it anyway (fail closed).
            uint? owner = null;
            if (target.ServiceUid is { } resolve)
            {
                if (resolve() is not { } uid)
                {
                    error.WriteLine($"{Terroir.Core.ProductInfo.Name}: door {operation}: the service account is unknown, so the nonce file cannot be handed to it; no nonce was written (run terroir doctor)");
                    return null;
                }

                owner = uid;
            }

            var nonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            var file = Path.Combine(folder, nonce + ".json");
            try
            {
                Write(file, operation, args, body, owner, target.AdministratorsOwn);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                error.WriteLine($"{Terroir.Core.ProductInfo.Name}: door {operation}: cannot write the nonce file in {folder}: {e.Message}");
                Delete(file);
                return null;
            }

            try
            {
                var query = args.Count == 0
                    ? ""
                    : "?" + string.Join('&', args.Select(a => $"{Uri.EscapeDataString(a.Key)}={Uri.EscapeDataString(a.Value)}"));
                // The body is sent as the very bytes the nonce file hashed (a JSON body, or none).
                var (method, route) = RouteOf(operation);
                var answer = await client.SendAsync(method, route + query, nonce: nonce, body: body.Length == 0 ? null : body);
                if (answer.Status is >= 200 and < 300)
                {
                    return answer.Body;
                }

                error.WriteLine($"{Terroir.Core.ProductInfo.Name}: door {operation}: the service answered HTTP {answer.Status.ToString(CultureInfo.InvariantCulture)}: {ServiceClient.Short(answer.Body, 400)}{Cleanup(file)}");
                return null;
            }
            catch (ServiceUnavailableException e)
            {
                error.WriteLine($"{Terroir.Core.ProductInfo.Name}: {e.Message}{Cleanup(file)}");
                return null;
            }
        }
    }

    private static string Cleanup(string file)
    {
        Delete(file);
        return File.Exists(file) ? "; the nonce file could not be deleted, it expires within 60 seconds" : "; the nonce file was deleted";
    }

    private static void Delete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Best effort: the door sweeps an expired file at its next call.
        }
    }

    // { "operation", "args", "bodySha256", "expires" }, the format the door reads.
    private static void Write(string file, string operation, IReadOnlyDictionary<string, string> args, byte[] body, uint? owner, bool administratorsOwn)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("operation", operation);
            w.WriteStartObject("args");
            foreach (var (key, value) in args)
            {
                w.WriteString(key, value);
            }

            w.WriteEndObject();
            w.WriteString("bodySha256", Convert.ToHexStringLower(SHA256.HashData(body)));
            w.WriteString("expires", DateTimeOffset.UtcNow.Add(NonceDoor.Lifetime).ToString("O", CultureInfo.InvariantCulture));
            w.WriteEndObject();
        }

        WriteNew(file, stream.ToArray(), owner, administratorsOwn);
    }

    /// <summary>
    /// Creates the file the door will trust. POSIX: for its owner alone (0600; the door refuses a
    /// nonce any group or other can read, and the process umask, 0022 under sudo, would leave 0644),
    /// then, given <paramref name="owner"/>, handed on its open descriptor to that uid (the service
    /// account): the service, not root, reads it, and a root-owned 0600 file is closed to it.
    /// Windows, with <paramref name="administratorsOwn"/>: created with its security descriptor in
    /// one step, owner BUILTIN\Administrators (the owner an elevated token gives by default depends
    /// on a local policy, and may be the admin's own account, which the door refuses), access list
    /// protected: Administrators and SYSTEM Full, NT SERVICE\terroir Modify (read, rename, delete).
    /// Throws on any failure; the caller deletes what may exist and refuses.
    /// </summary>
    internal static void WriteNew(string file, byte[] content, uint? owner = null, bool administratorsOwn = false)
    {
        if (OperatingSystem.IsWindows() && administratorsOwn)
        {
            using var created = new FileInfo(file).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None, 4096, FileOptions.None, NonceFileSecurity());
            created.Write(content);
            return;
        }

        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using var output = new FileStream(file, options);
        if (owner is { } uid && !OperatingSystem.IsWindows())
        {
            GiveTo(output.SafeFileHandle, uid);
        }

        output.Write(content);
    }

    /// <summary>The nonce file's security descriptor on Windows (see <see cref="WriteNew"/>).</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static FileSecurity NonceFileSecurity()
    {
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var security = new FileSecurity();
        security.SetOwner(administrators);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(administrators, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(SystemNonceFileFacts.ServiceAccount), FileSystemRights.Modify, AccessControlType.Allow));
        return security;
    }

    // fchown on the descriptor the file was created on: no path, so no link or rename can redirect it.
    // The group is left as it is (-1): the mode gives the group nothing.
    private static void GiveTo(SafeFileHandle handle, uint uid)
    {
        var added = false;
        try
        {
            handle.DangerousAddRef(ref added);
            var fd = (int)handle.DangerousGetHandle();
            Chown(FchownOverride.Value is { } fake ? () => fake(fd, uid) : () => fchown(fd, uid, uint.MaxValue), uid);
        }
        finally
        {
            if (added)
            {
                handle.DangerousRelease();
            }
        }
    }

    /// <summary>
    /// Runs the fchown <paramref name="call"/> and turns every way it can fail into an
    /// <see cref="IOException"/>, which <see cref="Call"/> catches: it deletes the file and refuses.
    /// A non-zero result is one; a libc or an entry point the native binary cannot bind is the other
    /// (<see cref="DllNotFoundException"/>, <see cref="EntryPointNotFoundException"/>), which would
    /// otherwise escape and leave a root-owned nonce file behind.
    /// </summary>
    internal static void Chown(Func<int> call, uint uid)
    {
        int result;
        try
        {
            result = call();
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            throw new IOException($"cannot hand the nonce file to the service account (uid {uid.ToString(CultureInfo.InvariantCulture)}): fchown is not available ({e.GetType().Name})", e);
        }

        if (result != 0)
        {
            throw new IOException($"cannot hand the nonce file to the service account (uid {uid.ToString(CultureInfo.InvariantCulture)}): errno {Marshal.GetLastPInvokeError().ToString(CultureInfo.InvariantCulture)}");
        }
    }

    [LibraryImport("libc", SetLastError = true)]
    private static partial int fchown(int fd, uint owner, uint group);
}

/// <summary>
/// The install an elevated door client talks to: the service's config file (which marks the
/// install), its socket, and a check of that socket run before any nonce is written (null when it
/// is safe to send to). The nonce folder is <c>nonce</c> beside the config file, as the layout says.
/// Who the nonce file goes to: on POSIX the service account's uid (<paramref name="ServiceUid"/>;
/// null from it means unknown, and no nonce is written), on Windows Administrators
/// (<paramref name="AdministratorsOwn"/>). The layout's target sets them; a test's may leave the
/// file as created.
/// </summary>
internal sealed record DoorTarget(string ConfigFile, string SocketPath, Func<string?> SocketProblem, Func<uint?>? ServiceUid = null, bool AdministratorsOwn = false)
{
    public string NonceDir => InstallLayout.NonceDirOf(ConfigFile);
}
