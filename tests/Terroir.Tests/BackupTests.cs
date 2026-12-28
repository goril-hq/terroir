using System.Diagnostics;
using System.IO.Compression;
using System.Security.AccessControl;
using System.Security.Principal;
using Terroir.Core.Platform;
using Terroir.Core.Projects;

namespace Terroir.Tests;

/// <summary>
/// <c>terroir backup</c> runs beside a service that writes: its locks and temp files neither stop
/// the backup nor enter it, data that cannot be read fails it, and a failed one leaves no archive.
/// </summary>
public sealed class BackupTests : IDisposable
{
    private readonly TempDir _data = new();
    private readonly TempDir _target = new();

    public void Dispose()
    {
        _data.Dispose();
        _target.Dispose();
    }

    [Fact]
    public void A_backup_holds_what_the_framework_archived()
    {
        _data.Write("control.json", "{}");
        _data.Write("audit/audit-2026-12-26.jsonl", string.Concat(Enumerable.Repeat("{\"decision\":\"none\"}\n", 5000)));
        _data.Write("claims/sample/checkout-app.json", "{ \"session\": \"one\" }");
        _data.Write("empty.txt", "");
        _data.Write("claims/notes.lock.txt", "not a lock");
        Directory.CreateDirectory(Path.Combine(_data.Path, "folder", "empty"));
        var hidden = _data.Write(".hidden", "h");
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.System);
        }
        else
        {
            // Narrower than the mode an entry gets when it is created.
            File.SetUnixFileMode(hidden, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        File.SetLastWriteTime(Path.Combine(_data.Path, "control.json"), new DateTime(1975, 1, 1, 0, 0, 0, DateTimeKind.Local));
        var before = Path.Combine(_target.Path, "before.zip");
        ZipFile.CreateFromDirectory(_data.Path, before, CompressionLevel.Optimal, includeBaseDirectory: false);

        var entries = Entries(Create());

        Assert.Equal(Entries(before), entries);
        Assert.Contains(entries, e => e.Name == "folder/empty/");
        Assert.Contains(entries, e => e.Compressed);
    }

    [Fact]
    public void Lock_and_temp_files_are_left_out_even_while_held()
    {
        var store = new FileClaimStore(Path.Combine(_data.Path, "claims", "sample"));
        store.Write(new Claim("checkout-app", "one", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "Edit a.cs"));
        _data.Write("control.0123.tmp", "half");
        Directory.CreateDirectory(Path.Combine(_data.Path, "claims", "other"));

        using (FileLock.Acquire(Path.Combine(_data.Path, "claims", "sample", "claims.lock"), TimeSpan.Zero))
        using (FileLock.Acquire(Path.Combine(_data.Path, "claims", "other", "claims.lock"), TimeSpan.Zero))
        {
            // A folder that holds only a lock is kept, as an empty one is.
            Assert.Equal(["claims/other/", "claims/sample/checkout-app.json"], Entries(Create()).Select(e => e.Name));
        }
    }

    [Fact]
    public void A_backup_beside_a_service_that_writes_claims_is_whole()
    {
        var store = new FileClaimStore(Path.Combine(_data.Path, "claims"));
        var claim = new Claim("checkout-app", "one", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "Edit a.cs");
        store.Write(claim);
        var done = false;
        Exception? failed = null;
        var writer = new Thread(() =>
        {
            try
            {
                while (!Volatile.Read(ref done))
                {
                    store.Write(claim);
                    Thread.Sleep(1);
                }
            }
            catch (Exception e)
            {
                failed = e;
            }
        });

        writer.Start();
        try
        {
            for (var i = 0; i < 40; i++)
            {
                var entry = Assert.Single(Entries(Create(i)));
                Assert.Equal("claims/checkout-app.json", entry.Name);
                Assert.EndsWith("}", entry.Text, StringComparison.Ordinal);
            }
        }
        finally
        {
            Volatile.Write(ref done, true);
            writer.Join();
        }

        Assert.Null(failed);
    }

    [WindowsFact]
    public void A_file_that_cannot_be_read_fails_the_backup_and_leaves_no_archive()
    {
        _data.Write("a.json", "{}");
        var held = _data.Write("claims/checkout-app.json", "{}");
        using var alone = new FileStream(held, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var e = Assert.Throws<IOException>(() => Create());

        Assert.Contains("claims/checkout-app.json", e.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(_target.Path));
    }

    [Fact]
    public void A_link_in_the_data_root_is_not_followed()
    {
        _data.Write("a.json", "{}");
        using var outside = new TempDir();
        outside.Write("private.txt", "outside");
        var link = DirLink(Path.Combine(_data.Path, "audit"), outside.Path);
        try
        {
            var e = Assert.Throws<IOException>(() => Create());

            Assert.Contains("audit is a link", e.Message, StringComparison.Ordinal);
            Assert.Empty(Directory.GetFileSystemEntries(_target.Path));
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public void A_data_root_that_is_itself_a_link_is_archived()
    {
        _data.Write("claims/checkout-app.json", "{}");
        using var other = new TempDir();
        var link = DirLink(Path.Combine(other.Path, "data"), _data.Path);
        try
        {
            var archive = Backup.CreateArchive(link, _target.Path, DateTimeOffset.UtcNow);

            Assert.Equal(["claims/checkout-app.json"], Entries(archive).Select(e => e.Name));
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public void A_folder_named_like_a_lock_or_a_temp_file_is_archived()
    {
        _data.Write("x.tmp/a.json", "a");
        _data.Write("x.lock/b.json", "b");
        _data.Write("x.lock/claims.lock", "");

        Assert.Equal([("x.lock/b.json", "b"), ("x.tmp/a.json", "a")], Entries(Create()).Select(e => (e.Name, e.Text)));
    }

    [Fact]
    public void A_file_gone_since_the_listing_is_skipped()
    {
        _data.Write("a.json", "a");
        var gone = _data.Write("b.json", "b");
        var folder = Path.GetDirectoryName(_data.Write("claims/c.json", "c"))!;
        _data.Write("d.json", "d");

        var archive = Backup.CreateArchive(_data.Path, _target.Path, DateTimeOffset.UtcNow, () =>
        {
            File.Delete(gone);
            Directory.Delete(folder, recursive: true);
        });

        Assert.Equal([("a.json", "a"), ("d.json", "d")], Entries(archive).Select(e => (e.Name, e.Text)));
    }

    [Fact]
    public void A_file_held_for_a_moment_is_waited_for()
    {
        var path = _data.Write("a.json", "a");
        FileStream? held = null;
        Thread? letGo = null;
        try
        {
            var archive = Backup.CreateArchive(_data.Path, _target.Path, DateTimeOffset.UtcNow, () =>
            {
                held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                // Its own thread: a timer runs on the thread pool, which the other tests can keep busy for longer
                // than the backup waits.
                letGo = new Thread(() =>
                {
                    Thread.Sleep(100);
                    held.Dispose();
                });
                letGo.Start();
            });

            Assert.Equal([("a.json", "a")], Entries(archive).Select(e => (e.Name, e.Text)));
        }
        finally
        {
            letGo?.Join();
            held?.Dispose();
        }
    }

    [PosixUnprivilegedFact]
    public void A_file_its_mode_forbids_to_read_fails_the_backup_and_is_named()
    {
        _data.Write("a.json", "{}");
        var secret = _data.Write("claims/checkout-app.json", "{}");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(secret, UnixFileMode.None);
        }

        var e = Assert.Throws<IOException>(() => Create());

        Assert.Contains("claims/checkout-app.json", e.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(_target.Path));
    }

    [PosixUnprivilegedFact]
    public void A_folder_its_mode_forbids_to_read_fails_the_backup_and_is_named()
    {
        var folder = Path.GetDirectoryName(_data.Write("claims/checkout-app.json", "{}"))!;
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(folder, UnixFileMode.None);
        }

        try
        {
            var e = Assert.Throws<IOException>(() => Create());

            Assert.Contains("claims/ cannot be read", e.Message, StringComparison.Ordinal);
            Assert.Empty(Directory.GetFileSystemEntries(_target.Path));
        }
        finally
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
    }

    [WindowsUnelevatedFact]
    [Trait("Category", "WindowsUnelevated")]
    public void A_folder_an_access_list_forbids_to_read_fails_the_backup_and_is_named()
    {
        var folder = Path.GetDirectoryName(_data.Write("claims/checkout-app.json", "{}"))!;
        using var denied = OperatingSystem.IsWindows() ? new Denied(folder, FileSystemRights.ListDirectory, InheritanceFlags.None) : null;

        var e = Assert.Throws<IOException>(() => Create());

        Assert.Contains("claims/ cannot be read", e.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(_target.Path));
    }

    [WindowsUnelevatedFact]
    [Trait("Category", "WindowsUnelevated")]
    public void An_unfinished_archive_that_cannot_be_deleted_is_named_with_the_first_error()
    {
        var held = _data.Write("a.json", "{}");
        using var alone = new FileStream(held, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var denied = OperatingSystem.IsWindows()
            ? new Denied(_target.Path, FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles, InheritanceFlags.ObjectInherit)
            : null;

        var e = Assert.Throws<IOException>(() => Create());

        var left = Assert.Single(Directory.GetFiles(_target.Path));
        Assert.Contains("a.json cannot be read", e.Message, StringComparison.Ordinal);
        Assert.Contains(left, e.Message, StringComparison.Ordinal);
        Assert.Contains("a.json cannot be read", e.InnerException?.Message, StringComparison.Ordinal);
    }

    [PosixFact]
    public async Task A_fifo_is_refused_by_name_and_never_waited_for()
    {
        _data.Write("a.json", "{}");
        using (var mkfifo = Process.Start("mkfifo", [Path.Combine(_data.Path, "pipe")]))
        {
            await mkfifo.WaitForExitAsync();
            Assert.Equal(0, mkfifo.ExitCode);
        }

        // Opening it would wait for a writer that never comes: the limit ends the test, not the run.
        var e = await Assert.ThrowsAsync<IOException>(() => Task.Run(() => Create()).WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.Contains("pipe is not a regular file", e.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(_target.Path));
    }

    [Fact]
    public void An_archive_already_there_is_kept()
    {
        _data.Write("a.json", "{}");
        var archive = Create();
        var bytes = File.ReadAllBytes(archive);

        Assert.Throws<IOException>(() => Create());

        Assert.Equal(bytes, File.ReadAllBytes(archive));
    }

    [Fact]
    public void A_target_inside_the_data_root_does_not_archive_itself()
    {
        _data.Write("a.json", "{}");

        var archive = Backup.CreateArchive(_data.Path, Path.Combine(_data.Path, "backups"), DateTimeOffset.UtcNow);

        Assert.DoesNotContain(Entries(archive), e => e.Name.EndsWith(".zip", StringComparison.Ordinal));
    }

    // A folder link: a junction on Windows (a symbolic link needs a privilege), a symbolic link elsewhere.
    private static string DirLink(string link, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target]) { RedirectStandardOutput = true, UseShellExecute = false })!;
            mklink.WaitForExit();
            Assert.Equal(0, mklink.ExitCode);
        }
        else
        {
            Directory.CreateSymbolicLink(link, target);
        }

        return link;
    }

    // Rights refused to this account on a folder while the object lives.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private sealed class Denied : IDisposable
    {
        private readonly DirectoryInfo _folder;
        private readonly FileSystemAccessRule _rule;

        public Denied(string folder, FileSystemRights rights, InheritanceFlags inherit)
        {
            using var me = WindowsIdentity.GetCurrent();
            _folder = new DirectoryInfo(folder);
            _rule = new FileSystemAccessRule(me.User!, rights, inherit, PropagationFlags.None, AccessControlType.Deny);
            var security = _folder.GetAccessControl();
            security.AddAccessRule(_rule);
            _folder.SetAccessControl(security);
        }

        public void Dispose()
        {
            var security = _folder.GetAccessControl();
            security.RemoveAccessRule(_rule);
            _folder.SetAccessControl(security);
        }
    }

    private string Create(int second = 0) =>
        Backup.CreateArchive(_data.Path, _target.Path, new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero).AddSeconds(second));

    private sealed record Entry(string Name, string Text, DateTime Written, int Attributes, bool Compressed);

    private static List<Entry> Entries(string archive)
    {
        using var zip = ZipFile.OpenRead(archive);
        return [.. zip.Entries.OrderBy(e => e.FullName, StringComparer.Ordinal).Select(e =>
        {
            using var reader = new StreamReader(e.Open());

            // A folder's entry carries a time and mode of no use to a restore: names only.
            var folder = e.FullName.EndsWith('/');
            return new Entry(e.FullName, reader.ReadToEnd(), folder ? default : e.LastWriteTime.DateTime, folder ? 0 : e.ExternalAttributes, e.CompressedLength < e.Length);
        })];
    }
}
