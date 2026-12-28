using System.Text;
using System.Text.RegularExpressions;

namespace Terroir.Core.Platform;

/// <summary>
/// The text of a file someone else can replace: as <see cref="File.ReadAllText(string)"/>, links
/// followed and the encoding told by its mark, but it never waits on a pipe put there (Linux and
/// macOS) and never reads more than <see cref="MaxBytes"/>. Both are an <see cref="IOException"/>:
/// there and unreadable, which is not the same as absent.
/// </summary>
public static class PlainFile
{
    /// <summary>Counted as it is read: a device has no length, and a file can grow.</summary>
    public const int MaxBytes = 16 * 1024 * 1024;

    /// <summary>
    /// The most of a file a rule must check to its end: a log or an installer passes 16 MB on an ordinary
    /// day. Only for a file that has that length; one that states none (a device) stops at <see cref="MaxBytes"/>.
    /// </summary>
    internal const int MaxCheckedBytes = 256 * 1024 * 1024;

    public static string ReadText(string path, FileShare share = FileShare.Read)
    {
        using var file = Open(path, share);
        return ReadRest(file, [], MaxBytes);
    }

    /// <summary>The text of a file a rule must check, up to <see cref="MaxCheckedBytes"/>.</summary>
    internal static string ReadChecked(string path)
    {
        using var file = Open(path);
        return ReadRest(file, [], MaxCheckedBytes);
    }

    /// <summary>The file, to read forward only. <paramref name="share"/> is what Windows lets others do meanwhile.</summary>
    internal static FileStream Open(string path, FileShare share = FileShare.Read) => OperatingSystem.IsWindows()
        ? new FileStream(path, FileMode.Open, FileAccess.Read, share)
        : NoFollow.OpenReadThroughLinks(path);

    /// <summary>Another program holds the file for itself: a sharing or a lock violation (elsewhere than on Windows, <see cref="NoFollow"/> says the same).</summary>
    internal static bool IsHeld(IOException e) => e.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021);

    /// <summary>
    /// A stream of whoever opens it (<c>/dev/stdin</c>, a descriptor, the terminal): here the service's own,
    /// never the call's.
    /// </summary>
    internal static bool IsOwnStream(string path) => OwnStream.IsMatch(path);

    private static readonly Regex OwnStream = new(@"^/(?:dev/(?:stdin|tty|fd/\d+)|proc/self/fd/\d+)$", RegexOptions.CultureInvariant);

    /// <summary>
    /// The lines of a file whose first bytes, <paramref name="head"/>, are already read. One that states its
    /// length is read to its end, however long, a line at a time; one that states none (a device) stops at
    /// <see cref="MaxBytes"/>.
    /// </summary>
    internal static IEnumerable<string> ReadLines(FileStream file, byte[] head)
    {
        var stated = file.Length > 0;
        if (stated)
        {
            file.Position = 0;
        }

        using TextReader reader = stated
            ? new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true)
            : new StringReader(ReadRest(file, head, MaxBytes));
        while (reader.ReadLine() is { } line)
        {
            yield return line;
        }
    }

    /// <summary>The text of <paramref name="head"/>, the bytes already read, and of what follows them.</summary>
    internal static string ReadRest(FileStream file, ReadOnlySpan<byte> head, int max)
    {
        // Longer than allowed is told at once; a log may grow a little while it is read.
        var length = file.Length;
        var most = length > max ? 0 : Math.Min(max, length + MaxBytes);
        using var text = new MemoryStream();
        text.Write(head);
        var chunk = new byte[16 * 1024];
        int n;
        while ((n = file.Read(chunk, 0, chunk.Length)) > 0)
        {
            if (text.Length + n > most)
            {
                throw new IOException("it is too big");
            }

            text.Write(chunk, 0, n);
        }

        text.Position = 0;
        using var reader = new StreamReader(text, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}
