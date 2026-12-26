namespace Terroir.Core.Platform;

/// <summary>
/// Translates host paths, as hook payloads carry them, into the paths the container sees (ADR 0011).
/// Rules come from <c>TERROIR_PATH_MAP</c>: <c>host=container</c> pairs separated by <c>;</c>, for
/// example <c>D:\clients=/work/d/clients;C:\Users\someone\.claude\projects=/claude-transcripts</c>.
/// Host paths are accepted in Windows form (<c>D:\x</c>, <c>D:/x</c>) and Git Bash form (<c>/d/x</c>).
/// </summary>
public sealed class PathMap
{
    public const string Variable = "TERROIR_PATH_MAP";

    private readonly (string Host, string Container)[] _rules;

    public PathMap(IEnumerable<(string Host, string Container)> rules)
    {
        // Longest host prefix first, so a nested mount wins over its parent.
        _rules = rules
            .Select(r => (Host: Normalise(r.Host), Container: r.Container.TrimEnd('/')))
            .OrderByDescending(r => r.Host.Length)
            .ToArray();
    }

    public static PathMap FromEnvironment(IHostEnvironment host) => Parse(host.GetVariable(Variable));

    public static PathMap Parse(string? spec)
    {
        var rules = new List<(string, string)>();
        foreach (var pair in (spec ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = pair.LastIndexOf('=');
            if (eq <= 0 || eq == pair.Length - 1)
            {
                throw new FormatException($"{Variable}: '{pair}' is not host=container");
            }

            rules.Add((pair[..eq].Trim(), pair[(eq + 1)..].Trim()));
        }

        return new PathMap(rules);
    }

    public int Count => _rules.Length;

    /// <summary>The container path, or null when no rule covers the host path (not mounted).</summary>
    public string? ToContainer(string hostPath)
    {
        var normalised = Normalise(hostPath);
        foreach (var (host, container) in _rules)
        {
            if (normalised.Equals(host, StringComparison.OrdinalIgnoreCase))
            {
                return container;
            }

            if (normalised.StartsWith(host + "/", StringComparison.OrdinalIgnoreCase))
            {
                return container + normalised[host.Length..];
            }
        }

        return null;
    }

    // D:\a\b, D:/a/b and /d/a/b all become d:/a/b; other paths keep their slashes, trailing one removed.
    internal static string Normalise(string path)
    {
        var p = path.Trim().Replace('\\', '/');
        if (p.Length >= 3 && p[0] == '/' && char.IsLetter(p[1]) && p[2] == '/')
        {
            p = $"{char.ToLowerInvariant(p[1])}:{p[2..]}";
        }
        else if (p.Length >= 2 && char.IsLetter(p[0]) && p[1] == ':')
        {
            p = char.ToLowerInvariant(p[0]) + p[1..];
        }

        return p.Length > 1 ? p.TrimEnd('/') : p;
    }
}
