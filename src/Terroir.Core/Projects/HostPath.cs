namespace Terroir.Core.Projects;

/// <summary>
/// Host paths as text, the same on any OS the service runs on (the container reads Windows host
/// paths): the Git Bash form <c>/d/x</c> becomes <c>D:\x</c>, separators follow the path's own
/// kind, <c>.</c> and <c>..</c> are resolved, no trailing separator. The first Project's
/// ConvertTo-WinPath, without touching the file system.
/// </summary>
public static class HostPath
{
    public static string? Normalise(string? path, string? cwd)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var p = path.Trim().Trim('"', '\'');
        if (p.Length >= 2 && p[0] == '/' && char.IsLetter(p[1]) && (p.Length == 2 || p[2] == '/'))
        {
            p = char.ToUpperInvariant(p[1]) + ":" + (p.Length > 2 ? p[2..] : "\\");
        }

        if (!IsRooted(p))
        {
            var baseDir = Normalise(cwd, null);
            if (baseDir is null)
            {
                return null;
            }

            p = baseDir + Separator(baseDir) + p;
        }

        var windows = p.Length >= 2 && p[1] == ':';
        var sep = windows ? '\\' : '/';
        var head = windows ? char.ToUpperInvariant(p[0]) + ":" : "";
        var parts = new List<string>();
        foreach (var part in (windows ? p[2..] : p).Split('\\', '/'))
        {
            if (part is "" or ".")
            {
                continue;
            }

            if (part == "..")
            {
                if (parts.Count > 0)
                {
                    parts.RemoveAt(parts.Count - 1);
                }

                continue;
            }

            parts.Add(part);
        }

        return head + sep + string.Join(sep, parts);
    }

    public static string Join(string dir, string relative) => dir.TrimEnd('\\', '/') + Separator(dir) + relative.Replace('/', Separator(dir));

    public static string? Parent(string path)
    {
        var trimmed = path.TrimEnd('\\', '/');
        var i = trimmed.LastIndexOfAny(['\\', '/']);
        if (i < 0 || trimmed.Length <= 3 && trimmed.Contains(':'))
        {
            return null;
        }

        var parent = trimmed[..i];
        if (parent.Length == 0)
        {
            return trimmed == "" ? null : "/";
        }

        return parent.EndsWith(':') ? parent + "\\" : parent;
    }

    /// <summary>The path relative to <paramref name="root"/>, with forward slashes; "" for the root; null outside it.</summary>
    public static string? Relative(string? full, string? root)
    {
        if (full is null || root is null)
        {
            return null;
        }

        var f = full.TrimEnd('\\', '/');
        var r = root.TrimEnd('\\', '/');
        if (string.Equals(f, r, StringComparison.OrdinalIgnoreCase))
        {
            return "";
        }

        if (f.Length > r.Length + 1 && f.StartsWith(r, StringComparison.OrdinalIgnoreCase) && f[r.Length] is '\\' or '/')
        {
            return f[(r.Length + 1)..].Replace('\\', '/');
        }

        return null;
    }

    /// <summary>
    /// True when <paramref name="dir"/> is <paramref name="root"/> or lies below it (both normalised):
    /// a drive path compares without case, a POSIX one with it.
    /// </summary>
    public static bool Within(string dir, string root)
    {
        var comparison = root.Length > 1 && root[1] == ':' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(dir, root, comparison))
        {
            return true;
        }

        var prefix = root.TrimEnd('\\', '/');
        return dir.Length > prefix.Length + 1 && dir.StartsWith(prefix, comparison) && dir[prefix.Length] is '\\' or '/';
    }

    public static bool IsRooted(string p) => p.StartsWith('/') || p.StartsWith('\\') || (p.Length >= 2 && char.IsLetter(p[0]) && p[1] == ':');

    private static char Separator(string p) => p.Length >= 2 && p[1] == ':' ? '\\' : '/';
}
