using System.Text.RegularExpressions;
using Terroir.Core.Platform;

namespace Terroir.Core.Projects;

/// <summary>
/// What a linked worktree's <c>.git</c> file names: its own git folder (<c>gitdir:</c>) and the
/// repository's common folder (that folder's <c>commondir</c>, or the git folder itself when it has
/// none). Relative values are resolved against their own file's folder, as git does (git 2.48
/// <c>worktree add --relative-paths</c> writes both relative). Both are file content: a network or
/// device path in either is never opened, and every read goes through the path resolver. One
/// reader for the Project resolver, the remotes of the repository scope and the included
/// configuration of git's run-time settings.
/// </summary>
public static class WorktreeLink
{
    /// <summary>A linked worktree's git folder and the repository's common folder, as host paths.</summary>
    public sealed record Folders(string GitDir, string CommonDir);

    /// <summary>
    /// The folders the <c>.git</c> file at <paramref name="dotGit"/> (in <paramref name="folder"/>)
    /// names; null when it cannot be read, names no git folder, or names a network or device path.
    /// </summary>
    public static Folders? Read(string dotGit, string folder, Func<string, string?> resolve)
    {
        if (ReadText(dotGit, resolve) is not { } text || Regex.Match(text, @"(?m)^gitdir:\s*(.+?)\s*$") is not { Success: true } g)
        {
            return null;
        }

        var value = g.Groups[1].Value;
        if (NetworkPath.Is(value) || HostPath.Normalise(value, folder) is not { } gitdir)
        {
            return null;
        }

        var common = ReadText(HostPath.Join(gitdir, "commondir"), resolve)?.Trim();
        if (string.IsNullOrEmpty(common))
        {
            return new Folders(gitdir, gitdir);
        }

        return NetworkPath.Is(common) || HostPath.Normalise(common, gitdir) is not { } commonDir ? null : new Folders(gitdir, commonDir);
    }

    // A small text file through the resolver; null when it is absent, too large or cannot be read.
    private static string? ReadText(string hostPath, Func<string, string?> resolve)
    {
        try
        {
            var local = resolve(hostPath);
            if (local is null || !File.Exists(local) || new FileInfo(local).Length > 1024 * 1024)
            {
                return null;
            }

            return PlainFile.ReadText(local);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
