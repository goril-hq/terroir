namespace Terroir.Core.Platform;

/// <summary>
/// Paths a hook call must never make the service open. On Windows a path that starts with two
/// separators is a UNC share (<c>\\host\share</c>, <c>//host/share</c>), a WebDAV share
/// (<c>\\host@80\x</c>, <c>\\host@SSL\x</c>), or a device or extended path (<c>\\.\</c>,
/// <c>\\?\</c>, <c>\\?\UNC\host\share</c>); <c>\??\</c> is the NT object prefix .NET also passes
/// through. Opening a share makes the service authenticate on the network as the machine account, so
/// such a path is unreadable to every rule, whatever it names, and a rule that must read it refuses.
/// </summary>
public static class NetworkPath
{
    public static bool Is(string? path)
    {
        if (path is null)
        {
            return false;
        }

        var p = path.Trim().Trim('"', '\'');
        if (p.Length >= 2 && Separator(p[0]) && Separator(p[1]))
        {
            return true;
        }

        return p.Length >= 4 && Separator(p[0]) && p[1] == '?' && p[2] == '?' && Separator(p[3]);
    }

    private static bool Separator(char c) => c is '\\' or '/';
}
