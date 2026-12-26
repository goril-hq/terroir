using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Terroir.Cli;
using Terroir.Core.Control;
using Terroir.Core.Platform;

namespace Terroir.Tests;

/// <summary>A clock the test sets.</summary>
internal sealed class FakeClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>File facts the test sets; records every path it was asked about.</summary>
internal sealed class FakeNonceFacts : INonceFileFacts
{
    public bool Owned { get; set; } = true;

    public bool Link { get; set; }

    public bool Writable { get; set; }

    public List<string> Asked { get; } = [];

    public bool OwnedByAdministrators(string path)
    {
        Asked.Add(path);
        return Owned;
    }

    public bool IsLink(string path)
    {
        Asked.Add(path);
        return Link;
    }

    public bool UserCanWrite(string path)
    {
        Asked.Add(path);
        return Writable;
    }

    public bool Readable { get; set; }

    public bool UserCanRead(string path)
    {
        Asked.Add(path);
        return Readable;
    }
}

/// <summary>The elevated door (design, slice (c) 2): owner, no link, no user write, expiry, operation, arguments, body, single use.</summary>
public sealed class NonceDoorTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
    private readonly TempDir _dir = new();
    private readonly FakeNonceFacts _facts = new();
    private readonly FakeClock _clock = new(Now);
    private readonly NonceDoor _door;

    public NonceDoorTests() => _door = new NonceDoor(_dir.Path, _facts, _clock);

    public void Dispose() => _dir.Dispose();

    internal static string NewName() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    internal static string Hash(byte[] body) => Convert.ToHexStringLower(SHA256.HashData(body));

    internal static string WriteNonce(string dir, string name, string operation, IReadOnlyDictionary<string, string> args, DateTimeOffset expires, byte[]? body = null)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name + ".json");
        var argsJson = string.Join(",", args.Select(a => $"\"{a.Key}\":{System.Text.Json.JsonSerializer.Serialize(a.Value, NonceTestJson.Default.String)}"));
        File.WriteAllText(path, $$"""{"operation":"{{operation}}","args":{{{argsJson}}},"bodySha256":"{{Hash(body ?? [])}}","expires":"{{expires.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture)}}"}""");
        return path;
    }

    private static readonly Dictionary<string, string> NoArgs = [];

    private string Write(string name, string operation = "audit.read", IReadOnlyDictionary<string, string>? args = null, DateTimeOffset? expires = null, byte[]? body = null) =>
        WriteNonce(_dir.Path, name, operation, args ?? NoArgs, expires ?? Now.AddSeconds(30), body);

    [Fact]
    public void A_fresh_matching_file_opens_and_is_gone_afterwards()
    {
        var name = NewName();
        var path = Write(name, args: new Dictionary<string, string> { ["since"] = "2026-12-01" });

        var result = _door.Open(name, "audit.read", new Dictionary<string, string> { ["since"] = "2026-12-01" }, []);

        Assert.Equal(NonceResult.Ok, result);
        Assert.False(File.Exists(path));
        Assert.Empty(Directory.GetFiles(_dir.Path));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void No_nonce_is_missing(string? nonce)
    {
        Assert.Equal(NonceResult.Missing, _door.Open(nonce, "audit.read", NoArgs, []));
    }

    [Fact]
    public void An_unknown_name_is_missing()
    {
        Assert.Equal(NonceResult.Missing, _door.Open(NewName(), "audit.read", NoArgs, []));
    }

    [Fact]
    public void The_same_nonce_opens_once()
    {
        var name = NewName();
        Write(name);

        Assert.Equal(NonceResult.Ok, _door.Open(name, "audit.read", NoArgs, []));
        Assert.Equal(NonceResult.Missing, _door.Open(name, "audit.read", NoArgs, []));
    }

    [Fact]
    public void Expired_one_millisecond_after_and_open_at_the_instant()
    {
        var late = NewName();
        Write(late, expires: Now);
        var onTime = NewName();
        Write(onTime, expires: Now);

        Assert.Equal(NonceResult.Ok, _door.Open(onTime, "audit.read", NoArgs, []));
        _clock.Now = Now.AddMilliseconds(1);
        Assert.Equal(NonceResult.Expired, _door.Open(late, "audit.read", NoArgs, []));
    }

    [Fact]
    public void An_expiry_beyond_sixty_seconds_is_refused()
    {
        var name = NewName();
        Write(name, expires: Now.AddSeconds(61));

        Assert.Equal(NonceResult.Expired, _door.Open(name, "audit.read", NoArgs, []));
    }

    [Fact]
    public void Another_operation_is_wrong()
    {
        var name = NewName();
        Write(name, operation: "control.read");

        Assert.Equal(NonceResult.WrongOperation, _door.Open(name, "audit.read", NoArgs, []));
    }

    [Theory]
    [InlineData("{\"path\":\"/x\"}", "{\"path\":\"/y\"}")]
    [InlineData("{\"path\":\"/x\"}", "{\"path\":\"/X\"}")]
    [InlineData("{\"path\":\"/x\"}", "{\"Path\":\"/x\"}")]
    [InlineData("{\"path\":\"/x\"}", "{}")]
    [InlineData("{}", "{\"path\":\"/x\"}")]
    [InlineData("{\"path\":\"/x\"}", "{\"path\":\"/x\",\"more\":\"1\"}")]
    public void Arguments_must_be_exactly_the_same(string inFile, string asked)
    {
        var name = NewName();
        Write(name, operation: "access.check", args: Parse(inFile));

        Assert.Equal(NonceResult.WrongArguments, _door.Open(name, "access.check", Parse(asked), []));
    }

    private static Dictionary<string, string> Parse(string json) =>
        System.Text.Json.JsonDocument.Parse(json).RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);

    [Fact]
    public void Another_body_is_wrong_and_an_empty_body_hashes_the_empty_string()
    {
        var name = NewName();
        Write(name, body: Encoding.UTF8.GetBytes("{\"a\":1}"));
        Assert.Equal(NonceResult.WrongBody, _door.Open(name, "audit.read", NoArgs, Encoding.UTF8.GetBytes("{\"a\":2}")));

        var empty = NewName();
        var path = Write(empty);
        Assert.Contains("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", File.ReadAllText(path));
        Assert.Equal(NonceResult.Ok, _door.Open(empty, "audit.read", NoArgs, []));
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("link")]
    [InlineData("writable")]
    [InlineData("readable")]
    public void A_file_failing_any_fact_is_untrusted(string fact)
    {
        _facts.Owned = fact != "owner";
        _facts.Link = fact == "link";
        _facts.Writable = fact == "writable";
        _facts.Readable = fact == "readable";
        var name = NewName();
        Write(name);

        Assert.Equal(NonceResult.Untrusted, _door.Open(name, "audit.read", NoArgs, [], out var check));
        Assert.Equal(fact switch { "writable" => "user write", "readable" => "user read", _ => fact }, check);
        _facts.Owned = true;
        _facts.Link = false;
        _facts.Writable = false;
        _facts.Readable = false;
        Assert.Equal(NonceResult.Missing, _door.Open(name, "audit.read", NoArgs, []));
    }

    [Fact]
    public void An_unreadable_file_is_untrusted()
    {
        var name = NewName();
        File.WriteAllText(Path.Combine(_dir.Path, name + ".json"), "{ not json");

        Assert.Equal(NonceResult.Untrusted, _door.Open(name, "audit.read", NoArgs, []));
    }

    [Fact]
    public void An_operation_outside_the_list_is_refused_before_any_file_is_read()
    {
        var name = NewName();
        var path = Write(name, operation: "control.write");

        Assert.Equal(NonceResult.WrongOperation, _door.Open(name, "control.write", NoArgs, []));
        Assert.True(File.Exists(path));
        Assert.Empty(_facts.Asked);
        Assert.Equal(["audit.read", "access.check", "control.read", "secret.set", "secret.remove", "secret.list"], NonceDoor.Operations);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../../etc/passwd")]
    [InlineData("..\\..\\x")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcde")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0")]
    [InlineData("0123456789ABCDEF0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcde/")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcde\\")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdeg")]
    [InlineData(" 0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    public void A_name_that_is_not_64_lower_case_hex_is_refused_before_any_path_is_built(string nonce)
    {
        // A file the traversal would reach, one folder up, which must stay untouched.
        var outside = Path.Combine(Path.GetDirectoryName(_dir.Path)!, "terroir-nonce-outside-" + NewName()[..8] + ".json");
        var inside = Path.Combine(_dir.Path, "sub");
        var door = new NonceDoor(inside, _facts, _clock);

        Assert.Equal(NonceResult.Untrusted, door.Open(nonce, "audit.read", NoArgs, []));
        Assert.Empty(_facts.Asked);
        Assert.False(File.Exists(outside));
    }

    [Fact]
    public void Expired_files_in_the_folder_are_removed_on_every_call()
    {
        var stale = Write(NewName(), expires: Now.AddSeconds(-1));
        var staleToo = Write(NewName(), expires: Now.AddMinutes(-10));
        var fresh = Write(NewName());

        // A call that opens nothing (no header) still sweeps.
        Assert.Equal(NonceResult.Missing, _door.Open(null, "audit.read", NoArgs, []));

        Assert.False(File.Exists(stale));
        Assert.False(File.Exists(staleToo));
        Assert.True(File.Exists(fresh));

        _clock.Now = Now.AddSeconds(31);
        Assert.Equal(NonceResult.Missing, _door.Open(NewName(), "control.read", NoArgs, []));
        Assert.False(File.Exists(fresh));
    }

    [Fact]
    public void A_missing_folder_is_missing()
    {
        var door = new NonceDoor(Path.Combine(_dir.Path, "absent"), _facts, _clock);

        Assert.Equal(NonceResult.Missing, door.Open(NewName(), "audit.read", NoArgs, []));
    }

    [Fact]
    public void The_nonce_folder_is_beside_the_service_settings()
    {
        Assert.Equal("/etc/terroir/nonce", InstallLayout.For(new FakeHost(HostOs.Linux, "/home/someone")).NonceDir);
        Assert.Equal("/Library/Application Support/terroir/config/nonce", InstallLayout.For(new FakeHost(HostOs.MacOS, "/Users/someone")).NonceDir);
        var windows = new FakeHost(HostOs.Windows, @"C:\Users\someone", new() { ["ProgramFiles"] = @"C:\Program Files", ["ProgramData"] = @"C:\ProgramData" });
        Assert.Equal(@"C:\ProgramData\terroir\config\nonce", InstallLayout.For(windows).NonceDir);
    }

    // The OS facts on a file the test (an ordinary user) wrote: on Windows not owned by administrators;
    // on POSIX the test's uid is the process's own, which the owner rule takes (see the POSIX tests).
    [Fact]
    public void System_facts_do_not_trust_a_file_the_user_wrote()
    {
        var path = Write(NewName());
        var facts = new SystemNonceFileFacts();

        Assert.False(facts.IsLink(path));
        if (OperatingSystem.IsWindows() && !Environment.IsPrivilegedProcess)
        {
            Assert.False(facts.OwnedByAdministrators(path));
        }

        if (!OperatingSystem.IsWindows())
        {
            // The owner as statx or lstat reads it, against the id program's.
            using var id = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("id", "-u") { RedirectStandardOutput = true })!;
            var uid = id.StandardOutput.ReadToEnd().Trim();
            id.WaitForExit();
            Assert.Equal(uid, SystemNonceFileFacts.OwnerId(path)?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }


    // The folder-level check doctor runs on the nonce folder, from the same facts the door uses.
    [Fact]
    public void Folder_problem_names_a_missing_folder()
    {
        Assert.NotNull(SystemNonceFileFacts.FolderProblem(Path.Combine(_dir.Path, "no-such-folder")));
    }

    [PosixFact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void Folder_problem_on_posix_wants_the_service_account_as_owner_and_no_group_or_other_bit()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir.Path, "private")).FullName;
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var owner = SystemNonceFileFacts.OwnerId(folder);
        Assert.NotNull(owner);

        // The service account's own folder, 0700: right, whoever the checker runs as (root included).
        Assert.Null(SystemNonceFileFacts.FolderProblem(folder, owner));
        // Owned by someone else than the service account (root, or any other uid): refused. The
        // service's uid is neither 0 nor the checker's euid here.
        Assert.NotNull(SystemNonceFileFacts.FolderProblem(folder, owner + 1));
        // An account that cannot be resolved is a problem, not a pass.
        Assert.NotNull(SystemNonceFileFacts.FolderProblem(folder, null));

        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
        Assert.NotNull(SystemNonceFileFacts.FolderProblem(folder, owner));
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static System.Security.AccessControl.DirectorySecurity DesignedAcl()
    {
        var security = new System.Security.AccessControl.DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var (sid, rights) in new[]
        {
            ("S-1-5-32-544", System.Security.AccessControl.FileSystemRights.FullControl),
            ("S-1-5-18", System.Security.AccessControl.FileSystemRights.FullControl),
            ("S-1-5-80-3035041428-3774866122-2653868220-2715525614-1088668436", System.Security.AccessControl.FileSystemRights.Modify),
        })
        {
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(new System.Security.Principal.SecurityIdentifier(sid), rights,
                System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
                System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
        }

        return security;
    }

    [WindowsFact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void Windows_acl_with_exactly_the_three_designed_entries_is_right()
    {
        Assert.Null(SystemNonceFileFacts.WindowsAclProblem(DesignedAcl(), "nonce"));
    }

    // The door renames and deletes each nonce as NT SERVICE\terroir: a folder without its Modify entry
    // refuses every nonce, so doctor must not call it right.
    [WindowsFact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void Windows_acl_without_the_services_modify_entry_is_a_problem()
    {
        var service = new System.Security.Principal.SecurityIdentifier("S-1-5-80-3035041428-3774866122-2653868220-2715525614-1088668436");
        var inherit = System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit;

        var missing = DesignedAcl();
        missing.PurgeAccessRules(service);
        Assert.Contains("Modify", SystemNonceFileFacts.WindowsAclProblem(missing, "nonce"));

        var readOnly = DesignedAcl();
        readOnly.PurgeAccessRules(service);
        readOnly.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(service, System.Security.AccessControl.FileSystemRights.ReadAndExecute, inherit,
            System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
        Assert.NotNull(SystemNonceFileFacts.WindowsAclProblem(readOnly, "nonce"));

        var notForFiles = DesignedAcl();
        notForFiles.PurgeAccessRules(service);
        notForFiles.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(service, System.Security.AccessControl.FileSystemRights.Modify,
            System.Security.AccessControl.InheritanceFlags.ContainerInherit, System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
        Assert.NotNull(SystemNonceFileFacts.WindowsAclProblem(notForFiles, "nonce"));

        var denied = DesignedAcl();
        denied.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(service, System.Security.AccessControl.FileSystemRights.Delete, inherit,
            System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Deny));
        Assert.NotNull(SystemNonceFileFacts.WindowsAclProblem(denied, "nonce"));
    }

    [WindowsFact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void Windows_acl_refuses_users_and_the_callers_own_account()
    {
        var users = DesignedAcl();
        users.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinUsersSid, null),
            System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Allow));
        Assert.NotNull(SystemNonceFileFacts.WindowsAclProblem(users, "nonce"));

        // The account doctor (and a session) runs as is not exempt: the door, running as the service, refuses it.
        var me = DesignedAcl();
        using (var identity = System.Security.Principal.WindowsIdentity.GetCurrent())
        {
            me.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(identity.User!,
                System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Allow));
        }

        Assert.NotNull(SystemNonceFileFacts.WindowsAclProblem(me, "nonce"));
    }

    [SymlinkFact]
    public void System_facts_see_a_link()
    {
        var target = Write(NewName());
        var link = Path.Combine(_dir.Path, NewName() + ".json");
        File.CreateSymbolicLink(link, target);

        Assert.True(new SystemNonceFileFacts().IsLink(link));
    }

    [Theory]
    [InlineData("2026-12-09 10:00:30")]
    [InlineData("2026-12-09T10:00:30")]
    [InlineData("12/09/2026 10:00:30")]
    public void An_expiry_not_in_the_round_trip_format_is_untrusted(string expires)
    {
        var name = NewName();
        File.WriteAllText(Path.Combine(_dir.Path, name + ".json"),
            $$"""{"operation":"audit.read","args":{},"bodySha256":"{{Hash([])}}","expires":"{{expires}}"}""");

        Assert.Equal(NonceResult.Untrusted, _door.Open(name, "audit.read", NoArgs, []));
    }

    // Windows: a folder of the test's own whose only entry is the test user, full control, inherited
    // (the test user plays the service, which the facts exclude); then one entry added per case.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private (string Folder, string File) PrivateWindowsFolder()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir.Path, "private")).FullName;
        var info = new DirectoryInfo(folder);
        var security = new System.Security.AccessControl.DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        using (var me = System.Security.Principal.WindowsIdentity.GetCurrent())
        {
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(me.User!, System.Security.AccessControl.FileSystemRights.FullControl,
                System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
                System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
        }

        info.SetAccessControl(security);
        var file = Path.Combine(folder, NewName() + ".json");
        File.WriteAllText(file, "{}");
        return (folder, file);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void Allow(FileSystemInfo target, System.Security.Principal.WellKnownSidType who, System.Security.AccessControl.FileSystemRights rights)
    {
        var sid = new System.Security.Principal.SecurityIdentifier(who, null);
        var rule = new System.Security.AccessControl.FileSystemAccessRule(sid, rights, System.Security.AccessControl.AccessControlType.Allow);
        if (target is DirectoryInfo d)
        {
            var s = d.GetAccessControl();
            s.AddAccessRule(rule);
            d.SetAccessControl(s);
        }
        else
        {
            var f = (FileInfo)target;
            var s = f.GetAccessControl();
            s.AddAccessRule(rule);
            f.SetAccessControl(s);
        }
    }

    [WindowsFact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void Windows_facts_a_private_folder_is_neither_readable_nor_writable()
    {
        var (_, file) = PrivateWindowsFolder();
        var facts = new SystemNonceFileFacts();

        Assert.False(facts.UserCanRead(file));
        Assert.False(facts.UserCanWrite(file));
    }

    [WindowsFact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void Windows_facts_a_folder_users_can_list_is_readable()
    {
        var (folder, file) = PrivateWindowsFolder();
        Allow(new DirectoryInfo(folder), System.Security.Principal.WellKnownSidType.BuiltinUsersSid, System.Security.AccessControl.FileSystemRights.ListDirectory);

        Assert.True(new SystemNonceFileFacts().UserCanRead(file));
    }

    [WindowsFact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void Windows_facts_a_file_users_can_read_is_readable()
    {
        var (_, file) = PrivateWindowsFolder();
        Allow(new FileInfo(file), System.Security.Principal.WellKnownSidType.AuthenticatedUserSid, System.Security.AccessControl.FileSystemRights.ReadData);

        Assert.True(new SystemNonceFileFacts().UserCanRead(file));
        Assert.False(new SystemNonceFileFacts().UserCanWrite(file));
    }

    [WindowsFact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void Windows_facts_a_folder_users_can_write_is_writable()
    {
        var (folder, file) = PrivateWindowsFolder();
        Allow(new DirectoryInfo(folder), System.Security.Principal.WellKnownSidType.WorldSid, System.Security.AccessControl.FileSystemRights.CreateFiles);

        Assert.True(new SystemNonceFileFacts().UserCanWrite(file));
    }

    [WindowsUnelevatedFact]
    [Trait("Category", "WindowsUnelevated")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void Windows_facts_a_folder_a_user_owns_is_not_trusted()
    {
        var (folder, file) = PrivateWindowsFolder();

        Assert.False(SystemNonceFileFacts.FolderOwnerTrusted(folder));
        Assert.False(new SystemNonceFileFacts().OwnedByAdministrators(file));
    }

    // POSIX: a folder 0700 and a file 0600 of the test user (the service's own uid stands for the
    // service user the ruling allows), then one mode per case.
    [PosixTheory]
    [InlineData("700", "600", false, false)]
    [InlineData("750", "600", true, true)]
    [InlineData("710", "600", true, true)]
    [InlineData("701", "600", true, true)]
    [InlineData("770", "600", true, true)]
    [InlineData("700", "640", true, false)]
    [InlineData("700", "604", true, false)]
    [InlineData("700", "620", false, true)]
    [InlineData("700", "602", false, true)]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void Posix_facts_any_group_or_other_bit_on_the_folder_and_read_or_write_on_the_file(string folderMode, string fileMode, bool readable, bool writable)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir.Path, "private")).FullName;
        var file = Path.Combine(folder, NewName() + ".json");
        File.WriteAllText(file, "{}");
        File.SetUnixFileMode(file, (UnixFileMode)Convert.ToInt32(fileMode, 8));
        File.SetUnixFileMode(folder, (UnixFileMode)Convert.ToInt32(folderMode, 8));
        var facts = new SystemNonceFileFacts();
        try
        {
            Assert.Equal(readable, facts.UserCanRead(file));
            Assert.Equal(writable, facts.UserCanWrite(file));
            Assert.True(SystemNonceFileFacts.FolderOwnerTrusted(folder));
        }
        finally
        {
            File.SetUnixFileMode(folder, (UnixFileMode)Convert.ToInt32("700", 8));
        }
    }

    // POSIX owner rule for the nonce file and its folder: root, or the service's own effective uid
    // (the elevated client creates the file as root and hands it to the service). Pure: runs everywhere.
    [Theory]
    [InlineData(0u, 998u, true)]
    [InlineData(998u, 998u, true)]
    [InlineData(1000u, 998u, false)]
    [InlineData(999u, 998u, false)]
    [InlineData(null, 998u, false)]
    public void Posix_owner_rule_trusts_root_and_the_service_alone(uint? owner, uint self, bool trusted)
    {
        Assert.Equal(trusted, SystemNonceFileFacts.PosixOwnerTrusted(owner, self));
    }

    // A file the test wrote in its own 0700 folder: the test's uid stands for the service's, so the
    // owner rule takes it, as the door takes a file the client handed to the service.
    [PosixFact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void Posix_facts_trust_a_file_owned_by_the_service_own_uid()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir.Path, "owned")).FullName;
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var file = Path.Combine(folder, NewName() + ".json");
        DoorClient.WriteNew(file, "{}"u8.ToArray());

        Assert.True(new SystemNonceFileFacts().OwnedByAdministrators(file));
    }

    [WindowsUnelevatedFact]
    [Trait("Category", "WindowsUnelevated")]
    public void Windows_facts_do_not_trust_a_file_the_user_owns()
    {
        var file = Write(NewName());

        Assert.False(new SystemNonceFileFacts().OwnedByAdministrators(file));
        Assert.Equal("owner", SystemNonceFileFacts.FileProblem(file));
    }

    // Root may give a file to any uid: one handed (by the door client's own fchown) to a uid that is
    // neither root nor this process's is refused by the owner rule. Root only, so it runs in the
    // Linux service-install CI job (the test job is not root); a real skip elsewhere.
    [PosixRootFact]
    [Trait("Category", "Root")]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void Posix_facts_do_not_trust_a_file_handed_to_another_uid()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir.Path, "root-owned")).FullName;
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var used = File.ReadAllLines("/etc/passwd").Select(l => l.Split(':')).Where(f => f.Length > 2).Select(f => f[2]).ToHashSet(StringComparer.Ordinal);
        var unused = Enumerable.Range(54321, 1000).Select(u => (uint)u).First(u => !used.Contains(u.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var handed = Path.Combine(folder, NewName() + ".json");
        var kept = Path.Combine(folder, NewName() + ".json");

        DoorClient.WriteNew(handed, "{}"u8.ToArray(), owner: unused);
        DoorClient.WriteNew(kept, "{}"u8.ToArray());

        Assert.Equal(unused, SystemNonceFileFacts.OwnerId(handed));
        Assert.False(new SystemNonceFileFacts().OwnedByAdministrators(handed));
        Assert.Equal("owner", SystemNonceFileFacts.FileProblem(handed));
        Assert.Equal(0u, SystemNonceFileFacts.OwnerId(kept));
        Assert.True(new SystemNonceFileFacts().OwnedByAdministrators(kept));
        Assert.Null(SystemNonceFileFacts.FileProblem(kept));
    }

    // A header alone (no file the door could claim) is what any local caller can send: Debug, below
    // the service's minimum level, so it cannot flood the log. A claimed file failing a check: Warning.
    [Fact]
    public void A_refusal_any_caller_can_cause_is_logged_at_debug_and_a_claimed_files_at_warning()
    {
        string?[] unclaimed =
        [
            CheckOf(NewName(), "resume"),
            CheckOf(null, "audit.read"),
            CheckOf("../../x", "audit.read"),
            CheckOf(NewName(), "audit.read"),
            "more than one nonce header",
            "args given twice",
            "body too large",
        ];
        Assert.All(unclaimed, c => Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Debug, Service.DoorLogLevel(c)));

        var claimed = new List<string?>();
        var name = NewName();
        Write(name, args: new Dictionary<string, string> { ["since"] = "2026-12-01" });
        claimed.Add(CheckOf(name, "audit.read"));
        name = NewName();
        File.WriteAllText(Path.Combine(_dir.Path, name + ".json"), "{ not json");
        claimed.Add(CheckOf(name, "audit.read"));
        name = NewName();
        Write(name);
        _facts.Owned = false;
        claimed.Add(CheckOf(name, "audit.read"));
        claimed.Add(null);
        Assert.Equal(["args", "parse", "owner", null], claimed);
        Assert.All(claimed, c => Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, Service.DoorLogLevel(c)));

        string? CheckOf(string? nonce, string operation)
        {
            _door.Open(nonce, operation, NoArgs, [], out var check);
            return check;
        }
    }

    // A POSIX door runs as root or as the service account; any other uid would trust a file it wrote itself.
    [Fact]
    public void The_door_runs_only_as_root_or_the_service_account()
    {
        Assert.Null(NonceDoor.IdentityProblem(0, () => throw new InvalidOperationException("not asked for root"), "terroir"));
        Assert.Null(NonceDoor.IdentityProblem(998, () => 998, "terroir"));
        Assert.Contains("neither root nor the service account terroir (uid 998)", NonceDoor.IdentityProblem(1000, () => 998, "terroir"));
        Assert.Contains("(unknown)", NonceDoor.IdentityProblem(1000, () => null, "terroir"));
    }

    // What the service logs: the check that refused, never the nonce.
    [Fact]
    public void The_door_names_the_check_that_refused()
    {
        var name = NewName();
        Write(name, args: new Dictionary<string, string> { ["since"] = "2026-12-01" });
        Assert.Equal(NonceResult.WrongArguments, _door.Open(name, "audit.read", NoArgs, [], out var args));
        Assert.Equal("args", args);

        name = NewName();
        Write(name, body: "x"u8.ToArray());
        Assert.Equal(NonceResult.WrongBody, _door.Open(name, "audit.read", NoArgs, [], out var body));
        Assert.Equal("body hash", body);

        name = NewName();
        Write(name, expires: Now.AddMinutes(5));
        Assert.Equal(NonceResult.Expired, _door.Open(name, "audit.read", NoArgs, [], out var expiry));
        Assert.Equal("expiry", expiry);

        name = NewName();
        File.WriteAllText(Path.Combine(_dir.Path, name + ".json"), "{ not json");
        Assert.Equal(NonceResult.Untrusted, _door.Open(name, "audit.read", NoArgs, [], out var parse));
        Assert.Equal("parse", parse);

        name = NewName();
        Write(name);
        Assert.Equal(NonceResult.Ok, _door.Open(name, "audit.read", NoArgs, [], out var none));
        Assert.Null(none);
        Assert.DoesNotContain(name, string.Join(" ", args, body, expiry, parse));
    }
}

/// <summary>The door on the routes: only the service install has one, and each elevated branch needs its nonce.</summary>
public sealed class NonceRouteTests : IAsyncLifetime
{
    private const string Id = "example-id-xyz";
    private readonly TempDir _dir = new();
    private readonly FakeNonceFacts _facts = new();
    private readonly FakeClock _clock = new(DateTimeOffset.UtcNow);
    private WebApplication? _app;
    private HttpClient? _client;
    private string _nonceDir = "";
    private string _root = "";

    public async Task InitializeAsync()
    {
        _nonceDir = Path.Combine(_dir.Path, "config", "nonce");
        Directory.CreateDirectory(_nonceDir);
        _root = Path.Combine(_dir.Path, "proj-root-xyz");
        Directory.CreateDirectory(_root);
        var data = Path.Combine(_dir.Path, "data");
        new ControlStore(data).Change("kill", Id, null, "someone", "test");
        Directory.CreateDirectory(Path.Combine(data, "audit"));
        File.WriteAllText(Path.Combine(data, "audit", "audit-2026-11-28.jsonl"),
            """{"at":"2026-11-28T09:00:00+00:00","session":"early","tool":"Read"}""" + "\n" +
            """{"at":"2026-11-28T11:00:00+00:00","session":"late","tool":"Edit"}""" + "\n");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var vars = new Dictionary<string, string> { [DataRoot.OverrideVariable] = data };

        _app = Service.Build(new FakeHost(HostOs.Linux, "/home/someone", vars), new ServiceListen(null, $"http://127.0.0.1:{port}"), ServiceInstall.Service, [_root], null,
            new NonceDoor(_nonceDir, _facts, _clock));
        await _app.StartAsync();
        _client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }

        _dir.Dispose();
    }

    private async Task<(HttpStatusCode Status, string Body)> Get(string uri, string? nonce = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (nonce is not null)
        {
            request.Headers.Add(NonceDoor.Header, nonce);
        }

        using var response = await _client!.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private string Nonce(string operation, Dictionary<string, string>? args = null)
    {
        var name = NonceDoorTests.NewName();
        NonceDoorTests.WriteNonce(_nonceDir, name, operation, args ?? [], _clock.GetUtcNow().AddSeconds(30));
        return name;
    }

    [Fact]
    public async Task Audit_without_a_nonce_is_refused()
    {
        var (status, body) = await Get("/audit?since=2026-11-28T10:00:00Z");

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Contains("terroir door audit.read", body);
        Assert.DoesNotContain("late", body);
    }

    [Fact]
    public async Task Audit_with_a_valid_nonce_answers_the_lines_once()
    {
        var nonce = Nonce("audit.read", new() { ["since"] = "2026-11-28T10:00:00Z" });

        var (status, body) = await Get("/audit?since=2026-11-28T10:00:00Z", nonce);
        var (replay, _) = await Get("/audit?since=2026-11-28T10:00:00Z", nonce);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("\"late\"", body);
        Assert.DoesNotContain("\"early\"", body);
        Assert.Equal(HttpStatusCode.Forbidden, replay);
        Assert.Empty(Directory.GetFiles(_nonceDir));
    }

    [Fact]
    public async Task Audit_with_a_nonce_for_other_arguments_or_operation_is_refused()
    {
        var (otherSince, _) = await Get("/audit?since=2026-11-28T10:00:00Z", Nonce("audit.read", new() { ["since"] = "2026-11-01" }));
        var (otherOperation, _) = await Get("/audit?since=2026-11-28T10:00:00Z", Nonce("control.read", new() { ["since"] = "2026-11-28T10:00:00Z" }));
        var (repeated, _) = await Get("/audit?since=2026-11-28T10:00:00Z&since=2026-11-01", Nonce("audit.read", new() { ["since"] = "2026-11-28T10:00:00Z" }));

        Assert.Equal(HttpStatusCode.Forbidden, otherSince);
        Assert.Equal(HttpStatusCode.Forbidden, otherOperation);
        Assert.Equal(HttpStatusCode.Forbidden, repeated);
    }

    [Fact]
    public async Task Full_control_state_needs_a_control_read_nonce()
    {
        var (refused, refusedBody) = await Get("/control");
        var (status, body) = await Get("/control", Nonce("control.read"));

        Assert.Equal(HttpStatusCode.Forbidden, refused);
        Assert.DoesNotContain(Id, refusedBody);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(Id, body);
    }

    [Fact]
    public async Task Access_check_outside_the_roots_needs_an_access_check_nonce_holding_the_path()
    {
        var outside = Path.Combine(_dir.Path, "elsewhere");
        Directory.CreateDirectory(outside);
        var uri = "/access?path=" + Uri.EscapeDataString(outside);

        var (refused, _) = await Get(uri);
        var (wrongPath, _) = await Get(uri, Nonce("access.check", new() { ["path"] = _dir.Path }));
        var (status, body) = await Get(uri, Nonce("access.check", new() { ["path"] = outside }));

        Assert.Equal(HttpStatusCode.Forbidden, refused);
        Assert.Equal(HttpStatusCode.Forbidden, wrongPath);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("\"readable\":true", body);
        Assert.Contains(System.Text.Json.JsonSerializer.Serialize(outside, NonceTestJson.Default.String), body);
    }

    [Fact]
    public async Task Access_with_an_access_check_nonce_names_the_registered_paths()
    {
        var (status, body) = await Get("/access", Nonce("access.check"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("proj-root-xyz", body);
    }

    [Fact]
    public async Task A_nonce_in_a_folder_users_can_read_is_refused()
    {
        _facts.Readable = true;

        var (status, body) = await Get("/control", Nonce("control.read"));
        var (audit, _) = await Get("/audit?since=2026-11-28T10:00:00Z", Nonce("audit.read", new() { ["since"] = "2026-11-28T10:00:00Z" }));

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.DoesNotContain(Id, body);
        Assert.Contains("untrusted", body);
        Assert.Equal(HttpStatusCode.Forbidden, audit);
    }

    [Fact]
    public async Task The_control_and_access_branches_open_once()
    {
        var control = Nonce("control.read");
        var access = Nonce("access.check");

        Assert.Equal(HttpStatusCode.OK, (await Get("/control", control)).Status);
        var (replayed, replayBody) = await Get("/control", control);
        Assert.Equal(HttpStatusCode.OK, (await Get("/access", access)).Status);
        var (accessReplayed, accessBody) = await Get("/access", access);

        Assert.Equal(HttpStatusCode.Forbidden, replayed);
        Assert.DoesNotContain(Id, replayBody);
        Assert.Equal(HttpStatusCode.Forbidden, accessReplayed);
        Assert.DoesNotContain("proj-root-xyz", accessBody);
    }

    [Fact]
    public async Task An_untrusted_nonce_file_is_refused()
    {
        _facts.Writable = true;

        var (status, _) = await Get("/control", Nonce("control.read"));

        Assert.Equal(HttpStatusCode.Forbidden, status);
    }

    private const string FakeSecret = "fake-secret-value-0123456789";

    private static byte[] ValueBody(string value) => Encoding.UTF8.GetBytes($$"""{"value":"{{value}}"}""");

    private async Task<(HttpStatusCode Status, string Body)> Send(HttpMethod method, string uri, string? nonce, byte[]? body = null)
    {
        using var request = new HttpRequestMessage(method, uri);
        if (nonce is not null)
        {
            request.Headers.Add(NonceDoor.Header, nonce);
        }

        if (body is not null)
        {
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        }

        using var response = await _client!.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private string BodyNonce(string operation, Dictionary<string, string> args, byte[] body)
    {
        var name = NonceDoorTests.NewName();
        NonceDoorTests.WriteNonce(_nonceDir, name, operation, args, _clock.GetUtcNow().AddSeconds(30), body);
        return name;
    }

    [Fact]
    public async Task Door_secret_set_list_and_remove_need_their_nonce_and_never_answer_the_value()
    {
        var body = ValueBody(FakeSecret);
        var name = new Dictionary<string, string> { ["name"] = "FAKE_A_PAT" };

        var (refused, _) = await Send(HttpMethod.Post, "/secrets?name=FAKE_A_PAT", null, body);
        var (otherName, _) = await Send(HttpMethod.Post, "/secrets?name=FAKE_A_PAT", BodyNonce("secret.set", new() { ["name"] = "FAKE_B_PAT" }, body), body);
        var (otherBody, _) = await Send(HttpMethod.Post, "/secrets?name=FAKE_A_PAT", BodyNonce("secret.set", name, ValueBody("another-fake-value-000")), body);
        var (set, setBody) = await Send(HttpMethod.Post, "/secrets?name=FAKE_A_PAT", BodyNonce("secret.set", name, body), body);
        var (listRefused, _) = await Send(HttpMethod.Get, "/secrets", null);
        var (list, listBody) = await Send(HttpMethod.Get, "/secrets", Nonce("secret.list"));
        var (health, healthBody) = await Get("/health");

        Assert.Equal(HttpStatusCode.Forbidden, refused);
        Assert.Equal(HttpStatusCode.Forbidden, otherName);
        Assert.Equal(HttpStatusCode.Forbidden, otherBody);
        Assert.Equal(HttpStatusCode.OK, set);
        Assert.Equal(HttpStatusCode.Forbidden, listRefused);
        Assert.Equal(HttpStatusCode.OK, list);
        Assert.Contains("FAKE_A_PAT", listBody);
        Assert.Equal(HttpStatusCode.OK, health);
        Assert.Contains("\"secrets\":1", healthBody);
        Assert.DoesNotContain("FAKE_A_PAT", healthBody);
        Assert.DoesNotContain(FakeSecret, setBody + listBody + healthBody);

        var (removed, _) = await Send(HttpMethod.Delete, "/secrets?name=FAKE_A_PAT", Nonce("secret.remove", name));
        var (again, againBody) = await Send(HttpMethod.Delete, "/secrets?name=FAKE_A_PAT", Nonce("secret.remove", name));

        Assert.Equal(HttpStatusCode.OK, removed);
        Assert.Equal(HttpStatusCode.NotFound, again);
        Assert.Contains("not registered", againBody);
        Assert.DoesNotContain("FAKE_A_PAT", againBody);
        Assert.Contains("\"secrets\":0", (await Get("/health")).Body);
    }

    [Fact]
    public async Task Door_secret_routes_on_a_corrupt_store_answer_503_with_the_remedy()
    {
        File.WriteAllText(Path.Combine(_dir.Path, "data", "secrets.json"), "{ not json");
        var body = ValueBody(FakeSecret);

        var (set, setBody) = await Send(HttpMethod.Post, "/secrets?name=FAKE_A_PAT", BodyNonce("secret.set", new() { ["name"] = "FAKE_A_PAT" }, body), body);
        var (list, listBody) = await Send(HttpMethod.Get, "/secrets", Nonce("secret.list"));
        var (_, healthBody) = await Get("/health");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, set);
        Assert.Contains("removing the file", setBody);
        Assert.DoesNotContain(FakeSecret, setBody);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, list);
        Assert.Contains("secrets.json cannot be read", listBody);
        Assert.Contains("\"secrets\":-1", healthBody);
        Assert.Equal("{ not json", File.ReadAllText(Path.Combine(_dir.Path, "data", "secrets.json")));
    }

    [Theory]
    [InlineData("lower_case", """{"value":"fake-secret-value-0123456789"}""")]
    [InlineData("FAKE_A_PAT", """{"value":"too-short"}""")]
    [InlineData("FAKE_A_PAT", """{"value":"fake-secret-value-0123456789","extra":"x"}""")]
    [InlineData("FAKE_A_PAT", """["fake-secret-value-0123456789"]""")]
    public async Task Door_secret_set_refuses_a_bad_name_or_body_without_echoing_the_value(string secretName, string json)
    {
        var body = Encoding.UTF8.GetBytes(json);

        var (status, answer) = await Send(HttpMethod.Post, "/secrets?name=" + secretName, BodyNonce("secret.set", new() { ["name"] = secretName }, body), body);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.DoesNotContain("fake-secret-value", answer);
        Assert.DoesNotContain("too-short", answer);
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(string))]
internal sealed partial class NonceTestJson : System.Text.Json.Serialization.JsonSerializerContext;
