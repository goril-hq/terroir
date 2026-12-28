namespace Terroir.Tests;

/// <summary>
/// A temp folder whose path holds no link. On macOS the temp folder is under <c>/var</c>, a link to
/// <c>/private/var</c>: terroir follows links before it judges a path, and refuses a folder reached through
/// one, so a test that compares paths needs the real one.
/// </summary>
internal static class TestTemp
{
    public static string Create(string prefix) => Real(Directory.CreateTempSubdirectory(prefix).FullName);

    /// <summary>
    /// The path with each link on the way replaced by its target. Written here, not taken from the
    /// product, whose own resolution the tests check.
    /// </summary>
    internal static string Real(string path)
    {
        var real = Path.GetPathRoot(path)!;
        foreach (var part in path[real.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            real = Path.Combine(real, part);
            if (new DirectoryInfo(real).ResolveLinkTarget(returnFinalTarget: true) is { } target)
            {
                real = Real(target.FullName);
            }
        }

        return real;
    }
}
