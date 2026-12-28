using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Terroir.Core.Platform;

/// <summary>
/// Opens a file that is there, and only that file: never what a link in its place leads
/// to, which .NET cannot ask for. For root in a folder another account owns, on Linux and macOS.
/// It never creates a file, and never waits on a pipe put there. One method follows links, for a
/// folder where they are legitimate and only the wait is not.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal static partial class NoFollow
{
    /// <summary>The file for reading, from its start.</summary>
    public static FileStream OpenRead(string path) => Regular(Handle(path, 0), FileAccess.Read);

    /// <summary>
    /// The file for reading, or the one a link there leads to. As every .NET read, it shares the file and fails
    /// while a program holds it for itself (<see cref="FileShare.None"/>): it may be half written.
    /// </summary>
    public static FileStream OpenReadThroughLinks(string path)
    {
        var handle = Handle(path, 0, followLinks: true);
        const int sharedNoWait = 0x1 | 0x4;
        if (!Lock(handle, sharedNoWait))
        {
            handle.Dispose();
            throw new IOException("another program holds it", SharingViolation);
        }

        return Regular(handle, FileAccess.Read);
    }

    /// <summary>What Windows answers for a file another program holds; used here for the same case.</summary>
    internal const int SharingViolation = unchecked((int)0x80070020);

    /// <summary>
    /// The file for writing, at its end; null when <paramref name="exclusive"/> is asked and another holder has
    /// it (the lock .NET takes for <see cref="FileShare.None"/>, so the two exclude each other).
    /// </summary>
    public static FileStream? Open(string path, bool exclusive)
    {
        // The system's own append, not a seek: .NET takes a file opened not to wait for an asynchronous one,
        // and on Unix writes to it where the system stands, whatever the stream's position.
        var mac = OperatingSystem.IsMacOS();
        const int writeOnly = 0x1;
        var append = mac ? 0x8 : 0x400;
        var handle = Handle(path, writeOnly | append);

        const int exclusiveNoWait = 0x2 | 0x4;
        if (exclusive && !Lock(handle, exclusiveNoWait))
        {
            handle.Dispose();
            return null;
        }

        return Regular(handle, FileAccess.Write);
    }

    // False only when another holder has it: a file system without locks is no reason to stop, as for .NET.
    private static bool Lock(SafeFileHandle handle, int operation) =>
        flock(handle, operation) == 0 || Marshal.GetLastPInvokeError() != (OperatingSystem.IsMacOS() ? 35 : 11);

    private static SafeFileHandle Handle(string path, int access, bool followLinks = false)
    {
        var mac = OperatingSystem.IsMacOS();
        var noFollow = followLinks ? 0 : mac ? 0x100 : RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 0x8000 : 0x20000;
        var nonBlock = mac ? 0x4 : 0x800;
        var closeOnExec = mac ? 0x1000000 : 0x80000;

        var handle = new SafeFileHandle(open(path, access | noFollow | nonBlock | closeOnExec), ownsHandle: true);
        if (handle.IsInvalid)
        {
            var errno = Marshal.GetLastPInvokeError();
            handle.Dispose();
            const int noFile = 2;
            const int noAccess = 13;
            var isLink = mac ? 62 : 40;
            throw errno switch
            {
                noAccess => new UnauthorizedAccessException($"access to {path} is denied"),
                noFile => new FileNotFoundException(Marshal.GetPInvokeErrorMessage(errno), path),
                _ => new IOException(errno == isLink ? "it is a link" : Marshal.GetPInvokeErrorMessage(errno)),
            };
        }

        return handle;
    }

    private static FileStream Regular(SafeFileHandle handle, FileAccess access)
    {
        var file = new FileStream(handle, access);
        if (!file.CanSeek)
        {
            // A pipe opens, for reading or once it has a reader: found here, before the caller has changed anything.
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
