using System.Diagnostics;

namespace Terroir.Core.Platform;

/// <summary>
/// A lock across processes (the CLI and the service): a lock file opened with
/// <see cref="FileShare.None"/>, held while the returned handle lives. Another holder makes the
/// open fail with a sharing violation; the open is retried every 20 ms until
/// <paramref name="timeout"/>, then <see cref="TimeoutException"/>. A missing right is not a
/// held lock: it propagates at once.
/// </summary>
public static class FileLock
{
    private const int RetryMs = 20;

    public static IDisposable Acquire(string lockPath, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            if (Path.GetDirectoryName(Path.GetFullPath(lockPath)) is { Length: > 0 } folder)
            {
                Directory.CreateDirectory(folder);
            }

            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException e) when (e is not (DirectoryNotFoundException or PathTooLongException) && watch.Elapsed < timeout)
            {
                Thread.Sleep(RetryMs);
            }
            catch (IOException e) when (e is not (DirectoryNotFoundException or PathTooLongException))
            {
                throw new TimeoutException($"{Path.GetFileName(lockPath)} is held by another process (waited {timeout.TotalSeconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} s); try again.", e);
            }
        }
    }

    /// <summary>
    /// Writes <paramref name="content"/> to <paramref name="path"/> atomically: a temp file named with a
    /// GUID in the same folder (never ending in <c>.json</c>), then a rename over the target. A reader
    /// sees the old file or the new one, never a part. The temp file is deleted when the rename fails.
    /// With <paramref name="stampAfter"/> (the replaced file's last write time), the new file's is set
    /// later than it, so a reader that caches by size and time sees the change even when two writes
    /// of the same size fall in one tick of the file system's clock. A rename that keeps failing is
    /// retried for 2 seconds, or for what is left of the request (<see cref="Deadline"/>) when less.
    /// </summary>
    public static void WriteAtomic(string path, byte[] content, DateTime? stampAfter = null)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? throw new IOException($"no folder above {path}");
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, Path.GetFileNameWithoutExtension(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(temp, content);
            if (stampAfter is { } previous)
            {
                var now = DateTime.UtcNow;
                File.SetLastWriteTimeUtc(temp, now > previous.AddMilliseconds(1) ? now : previous.AddMilliseconds(1));
            }

            // A reader holding the target without FileShare.Delete makes the rename fail for a moment.
            var pause = 10;
            var most = Deadline.Left(TimeSpan.FromSeconds(2));
            var watch = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    File.Move(temp, path, overwrite: true);
                    return;
                }
                catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && watch.Elapsed < most)
                {
                    Thread.Sleep(pause);
                    pause = Math.Min(pause * 2, 200);
                }
            }
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Best effort: a leftover temp file holds no more than its target and is never read.
            }
        }
    }
}
