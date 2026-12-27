using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Terroir.Core.Platform;

/// <summary>
/// Archives the data root (ADR 0008, I07 of the first Project). Run on the user's word; the target is
/// a host folder mounted for it. Projects' repositories without a remote are added in a later
/// increment, once the Project registry exists.
/// The service may write at the same time. Its lock and temp files (<c>*.lock</c>, <c>*.tmp</c>) hold
/// no data and are left out, and a file gone since the listing is skipped. Anything else that cannot
/// be archived fails the backup and is named: a backup never misses data in silence. A failed one
/// leaves no archive behind.
/// </summary>
public static partial class Backup
{
    // A file being replaced is refused for a moment on Windows: tried again, up to this long.
    private static readonly TimeSpan ReadWait = TimeSpan.FromSeconds(1);

    public static string CreateArchive(string dataRoot, string targetDirectory, DateTimeOffset now) =>
        CreateArchive(dataRoot, targetDirectory, now, listed: null);

    /// <summary>As above; <paramref name="listed"/> runs between the listing and the first read (tests).</summary>
    internal static string CreateArchive(string dataRoot, string targetDirectory, DateTimeOffset now, Action? listed)
    {
        if (!Directory.Exists(dataRoot))
        {
            throw new DirectoryNotFoundException($"data root not found: {dataRoot}");
        }

        Directory.CreateDirectory(targetDirectory);
        var archive = Path.Combine(targetDirectory, $"terroir-data-{now.UtcDateTime:yyyyMMdd-HHmmss}Z.zip");
        if (File.Exists(archive))
        {
            throw new IOException($"archive already exists: {archive}");
        }

        // Listed before the archive exists: a target inside the data root must not archive itself.
        var found = new List<(string Path, string Name)>();
        List(new DirectoryInfo(dataRoot), "", found);
        listed?.Invoke();

        var file = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            // Closed only when whole: closing it after a failure could throw over the first error.
            var zip = new ZipArchive(file, ZipArchiveMode.Create);
            foreach (var (path, name) in found)
            {
                Add(zip, path, name);
            }

            zip.Dispose();
            return archive;
        }
        catch (Exception e)
        {
            // What is written so far may open as a valid archive with files missing.
            if (!Discard(file, archive))
            {
                throw new IOException($"{e.Message}; the unfinished archive could not be deleted, delete it: {archive}", e);
            }

            throw;
        }
    }

    // Closes and deletes the partial archive; false when it is still there.
    private static bool Discard(FileStream file, string archive)
    {
        try
        {
            file.Dispose();
        }
        catch (IOException)
        {
            // What it still held could not be written (a full disk): it is deleted anyway.
        }

        try
        {
            File.Delete(archive);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // The files under a folder and the folders with nothing to archive, by their name in the archive
    // (a folder's ends with a slash).
    private static void List(DirectoryInfo folder, string prefix, List<(string Path, string Name)> found)
    {
        FileSystemInfo[] items;
        try
        {
            items = folder.GetFileSystemInfos();
        }
        catch (DirectoryNotFoundException) when (prefix != "")
        {
            return;
        }
        catch (Exception e) when (prefix != "" && e is (IOException or UnauthorizedAccessException))
        {
            // The data root itself keeps its own error: the command then says to run it elevated.
            throw CannotRead(prefix, e);
        }

        var before = found.Count;
        foreach (var item in items)
        {
            var name = prefix + item.Name;
            if (item is FileInfo && item.Extension is ".lock" or ".tmp")
            {
                continue;
            }

            // A link can lead out of the data root, and leaving it out would miss what it holds.
            if (item.LinkTarget is not null)
            {
                throw new IOException($"{name} is a link, which a backup does not follow: put the data itself in the data root, or remove the link");
            }

            if (item is DirectoryInfo sub)
            {
                List(sub, name + "/", found);
            }
            else
            {
                found.Add((item.FullName, name));
            }
        }

        if (found.Count == before && prefix != "")
        {
            found.Add((folder.FullName, prefix));
        }
    }

    private static void Add(ZipArchive zip, string path, string name)
    {
        if (name.EndsWith('/'))
        {
            zip.CreateEntry(name);
            return;
        }

        // Before the open, which on Linux and macOS waits for a writer when the file is a fifo.
        if (!OperatingSystem.IsWindows() && !IsRegularFile(path, name))
        {
            throw new IOException($"{name} is not a regular file (a fifo, a socket or a device), so no backup was made: remove it from the data root");
        }

        using var source = Open(path, name);
        if (source is null)
        {
            return;
        }

        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        var written = File.GetLastWriteTime(source.SafeFileHandle);

        // The dates a zip can hold.
        entry.LastWriteTime = written.Year is >= 1980 and <= 2107 ? written : new DateTime(1980, 1, 1, 0, 0, 0);
        if (!OperatingSystem.IsWindows())
        {
            // The mode of a regular file, where unzip programs read it. Assigned: CreateEntry has set
            // 0644 there, which would give a private file back readable by all.
            entry.ExternalAttributes = (0x8000 | (int)File.GetUnixFileMode(source.SafeFileHandle)) << 16;
        }

        using var target = entry.Open();
        var buffer = new byte[81920];
        while (true)
        {
            int read;
            try
            {
                read = source.Read(buffer);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw CannotRead(name, e);
            }

            if (read == 0)
            {
                return;
            }

            target.Write(buffer, 0, read);
        }
    }

    // The file, shared with whoever writes, replaces or deletes it; null when it is gone.
    private static FileStream? Open(string path, string name)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (watch.Elapsed >= ReadWait)
                {
                    throw CannotRead(name, e);
                }

                Thread.Sleep(20);
            }
        }
    }

    // True for a regular file, and for one that is gone (the open then finds nothing). Links were
    // refused by the listing and are not followed here either.
    private static bool IsRegularFile(string path, string name)
    {
        const int typeMask = 0xF000, regular = 0x8000, noEntry = 2, notDirectory = 20;
        int result, mode;
        if (OperatingSystem.IsMacOS())
        {
            var buffer = new MacStatBuffer();
            result = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? lstat_inode64(path, ref buffer) : lstat(path, ref buffer);
            mode = buffer.Mode;
        }
        else
        {
            const int atFdCwd = -100, atSymlinkNoFollow = 0x100;
            const uint statxType = 0x1;
            var buffer = new StatxBuffer();
            result = statx(atFdCwd, path, atSymlinkNoFollow, statxType, ref buffer);
            mode = buffer.Mode;
        }

        if (result != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            return error is noEntry or notDirectory ? true : throw CannotRead(name, new IOException(Marshal.GetPInvokeErrorMessage(error)));
        }

        return (mode & typeMask) == regular;
    }

    // struct statx: the same layout on every Linux architecture (stx_mode at 28).
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct StatxBuffer
    {
        [FieldOffset(28)] public ushort Mode;
    }

    // struct stat with 64-bit inodes (macOS): st_mode at 4; 144 bytes, padded.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct MacStatBuffer
    {
        [FieldOffset(4)] public ushort Mode;
    }

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int statx(int dirfd, string path, int flags, uint mask, ref StatxBuffer buffer);

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int lstat(string path, ref MacStatBuffer buffer);

    [LibraryImport("libc", EntryPoint = "lstat$INODE64", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int lstat_inode64(string path, ref MacStatBuffer buffer);

    private static IOException CannotRead(string name, Exception e) =>
        new($"{name} cannot be read ({e.GetType().Name}), so no backup was made", e);
}
