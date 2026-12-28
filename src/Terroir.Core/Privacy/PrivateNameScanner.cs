using Terroir.Core.Platform;

namespace Terroir.Core.Privacy;

/// <summary>One occurrence of a private name in a file of the system repository.</summary>
public sealed record PrivateNameFinding(string RelativePath, int Line, string Name);

/// <summary>
/// Scans a directory tree for private names (UR-06). Case-insensitive, plain substring, like the
/// grep it replaces. Binary files and build or VCS folders are skipped.
/// </summary>
public static class PrivateNameScanner
{
    private static readonly HashSet<string> SkippedDirectories =
        new(StringComparer.OrdinalIgnoreCase) { ".git", "bin", "obj", "artifacts", "TestResults", "node_modules", ".vs", ".idea" };

    // Local-only files, never committed: .env (git-ignored by design) holds the host's real paths for
    // compose; its committed template, .env.example, is scanned like any file. .git is a file, not a
    // folder, in a linked worktree or a submodule: Git's pointer to the repository's real path.
    private static readonly HashSet<string> SkippedFiles = new(StringComparer.OrdinalIgnoreCase) { ".env", ".git" };

    /// <summary>Scans the whole tree; a file that cannot be read is an <see cref="IOException"/>.</summary>
    public static IReadOnlyList<PrivateNameFinding> Scan(string root, IReadOnlyCollection<string> names)
    {
        var findings = Scan(root, names, null, out _, out var unread);
        return unread.Count == 0 ? findings : throw new IOException($"{unread[0]} cannot be read");
    }

    /// <summary>
    /// Scans <paramref name="only"/> when given: root-relative paths, typically the files Git could
    /// commit (<c>git ls-files -co --exclude-standard</c>), so a git-ignored local file is not reported.
    /// A listed file that no longer exists is skipped; a path outside the root is an error.
    /// <paramref name="unread"/> are the files that could not be read to their end (a pipe, a file held by
    /// another program): they may hold a name, so a scan that has one is not clean.
    /// </summary>
    public static IReadOnlyList<PrivateNameFinding> Scan(
        string root, IReadOnlyCollection<string> names, IReadOnlyCollection<string>? only, out int filesScanned, out IReadOnlyList<string> unread)
    {
        var findings = new List<PrivateNameFinding>();
        var notRead = new List<string>();
        unread = notRead;
        filesScanned = 0;
        var files = only is null ? EnumerateFiles(root) : Listed(root, only);
        foreach (var file in files)
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            try
            {
                if (ScanFile(file, relative, names, findings))
                {
                    filesScanned++;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                notRead.Add(relative);
            }
        }

        return findings;
    }

    // False for a binary file: a NUL byte in its first 8 KB.
    private static bool ScanFile(string file, string relative, IReadOnlyCollection<string> names, List<PrivateNameFinding> findings)
    {
        // Opened again for its lines: this stream only goes forward.
        using (var stream = PlainFile.Open(file))
        {
            Span<byte> head = stackalloc byte[8192];
            if (head[..stream.Read(head)].Contains((byte)0))
            {
                return false;
            }
        }

        var lineNumber = 0;
        foreach (var line in names.Count == 0 ? [] : PlainFile.ReadLines(file))
        {
            lineNumber++;
            foreach (var name in names)
            {
                if (line.Contains(name, StringComparison.OrdinalIgnoreCase))
                {
                    findings.Add(new PrivateNameFinding(relative, lineNumber, name));
                }
            }
        }

        return true;
    }

    private static IEnumerable<string> Listed(string root, IReadOnlyCollection<string> relativePaths)
    {
        var full = Path.GetFullPath(root);
        var prefix = full.EndsWith(Path.DirectorySeparatorChar) ? full : full + Path.DirectorySeparatorChar;
        var checkedPaths = new List<string>();
        foreach (var relative in relativePaths)
        {
            var path = Path.GetFullPath(Path.Combine(full, relative));
            if (Path.IsPathRooted(relative) || !path.StartsWith(prefix, StringComparison.Ordinal))
            {
                throw new ArgumentException($"listed path outside the repository: {relative}");
            }

            checkedPaths.Add(path);
        }

        return checkedPaths.Where(File.Exists).Order(StringComparer.Ordinal);
    }

    private static IEnumerable<string> EnumerateFiles(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(directory).Order(StringComparer.Ordinal))
        {
            if (!SkippedFiles.Contains(Path.GetFileName(file)))
            {
                yield return file;
            }
        }

        foreach (var sub in Directory.EnumerateDirectories(directory).Order(StringComparer.Ordinal))
        {
            if (SkippedDirectories.Contains(Path.GetFileName(sub)))
            {
                continue;
            }

            foreach (var file in EnumerateFiles(sub))
            {
                yield return file;
            }
        }
    }
}
