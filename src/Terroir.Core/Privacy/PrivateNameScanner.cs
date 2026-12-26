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

    public static IReadOnlyList<PrivateNameFinding> Scan(string root, IReadOnlyCollection<string> names) =>
        Scan(root, names, null, out _);

    /// <summary>
    /// Scans <paramref name="only"/> when given: root-relative paths, typically the files Git could
    /// commit (<c>git ls-files -co --exclude-standard</c>), so a git-ignored local file is not reported.
    /// A listed file that no longer exists is skipped; a path outside the root is an error.
    /// </summary>
    public static IReadOnlyList<PrivateNameFinding> Scan(
        string root, IReadOnlyCollection<string> names, IReadOnlyCollection<string>? only, out int filesScanned)
    {
        var findings = new List<PrivateNameFinding>();
        filesScanned = 0;
        var files = only is null ? EnumerateFiles(root) : Listed(root, only);
        foreach (var file in files)
        {
            if (IsBinary(file))
            {
                continue;
            }

            filesScanned++;
            if (names.Count == 0)
            {
                continue;
            }

            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            var lineNumber = 0;
            foreach (var line in File.ReadLines(file))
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
        }

        return findings;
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

    // A NUL byte in the first 8 KB marks a binary file.
    private static bool IsBinary(string file)
    {
        Span<byte> buffer = stackalloc byte[8192];
        using var stream = File.OpenRead(file);
        var read = stream.Read(buffer);
        return buffer[..read].Contains((byte)0);
    }
}
