using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Terroir.Core.Platform;

/// <summary>
/// Opens a file that is there for writing, and only that file: never what a link in its place leads
/// to, which .NET cannot ask for. For root in a folder another account owns, on Linux and macOS.
/// It never creates a file, and never waits on a pipe put there. What is written goes at the end.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal static partial class NoFollow
{
    /// <summary>
    /// The file; null when <paramref name="exclusive"/> is asked and another holder has
    /// it (the lock .NET takes for <see cref="FileShare.None"/>, so the two exclude each other).
    /// </summary>
    public static FileStream? Open(string path, bool exclusive)
    {
        var mac = OperatingSystem.IsMacOS();
        const int writeOnly = 0x1;
        var noFollow = mac ? 0x100 : RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 0x8000 : 0x20000;
        var nonBlock = mac ? 0x4 : 0x800;
        // The system's own append, not a seek: .NET takes a file opened not to wait for an asynchronous one,
        // and on Unix writes to it where the system stands, whatever the stream's position.
        var append = mac ? 0x8 : 0x400;
        var closeOnExec = mac ? 0x1000000 : 0x80000;

        var handle = new SafeFileHandle(open(path, writeOnly | noFollow | nonBlock | append | closeOnExec), ownsHandle: true);
        if (handle.IsInvalid)
        {
            var errno = Marshal.GetLastPInvokeError();
            handle.Dispose();
            const int noAccess = 13;
            var isLink = mac ? 62 : 40;
            throw errno == noAccess
                ? new UnauthorizedAccessException($"access to {path} is denied")
                : new IOException(errno == isLink ? "it is a link" : Marshal.GetPInvokeErrorMessage(errno));
        }

        const int exclusiveNoWait = 0x2 | 0x4;
        if (exclusive && flock(handle, exclusiveNoWait) != 0 && Marshal.GetLastPInvokeError() == (mac ? 35 : 11))
        {
            handle.Dispose();
            return null;
        }

        var file = new FileStream(handle, FileAccess.Write);
        if (!file.CanSeek)
        {
            // A pipe with a reader opens: found here, before the caller has changed anything.
            file.Dispose();
            throw new IOException("it is not a regular file");
        }

        return file;
    }

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int open(string path, int flags);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int flock(SafeFileHandle file, int operation);
}
