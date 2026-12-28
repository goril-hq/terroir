using System.Text;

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

    public static string ReadText(string path, FileShare share = FileShare.Read)
    {
        using var file = Open(path, share);
        return ReadRest(file, []);
    }

    /// <summary>The file, to read forward only. <paramref name="share"/> is what Windows lets others do meanwhile.</summary>
    internal static FileStream Open(string path, FileShare share = FileShare.Read) => OperatingSystem.IsWindows()
        ? new FileStream(path, FileMode.Open, FileAccess.Read, share)
        : NoFollow.OpenReadThroughLinks(path);

    /// <summary>The text of <paramref name="head"/>, the bytes already read, and of what follows them.</summary>
    internal static string ReadRest(FileStream file, ReadOnlySpan<byte> head)
    {
        using var text = new MemoryStream();
        text.Write(head);
        var chunk = new byte[16 * 1024];
        int n;
        while ((n = file.Read(chunk, 0, chunk.Length)) > 0)
        {
            if (text.Length + n > MaxBytes)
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
