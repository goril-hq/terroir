using System.IO.Compression;

namespace Terroir.Core.Platform;

/// <summary>
/// Archives the data root (ADR 0008, I07 of the first Project). Run on the user's word; the target is
/// a host folder mounted for it. Projects' repositories without a remote are added in a later
/// increment, once the Project registry exists.
/// </summary>
public static class Backup
{
    public static string CreateArchive(string dataRoot, string targetDirectory, DateTimeOffset now)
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

        ZipFile.CreateFromDirectory(dataRoot, archive, CompressionLevel.Optimal, includeBaseDirectory: false);
        return archive;
    }
}
