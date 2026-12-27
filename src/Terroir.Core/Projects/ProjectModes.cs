using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Rules;

namespace Terroir.Core.Projects;

/// <summary>
/// Shadow or enforce per registered Project (CTRL-06). The mode of a call is the strictest among the
/// registered roots its targets lie under (<see cref="ProjectResolver"/>'s own targets, a linked
/// worktree's main checkout included): the most specific root when roots nest, and the global mode
/// for a root without a mode of its own. A call whose targets lie under no registered root has the
/// global mode. It is read from the targets, not from the Project found, so a call that touches an
/// enforced Project is enforced even when its Project cannot be told. When the text of no target is
/// enforced, the places the targets and the roots really are count too (links, short names, trailing dots).
/// </summary>
public sealed class ProjectModes
{
    private readonly DispatchMode _global;
    private readonly IPathResolver _paths;
    private readonly (string Root, DispatchMode Mode)[] _roots;
    private readonly bool _mixed;

    /// <param name="global">The mode of a call under no registered root, and of a root without its own.</param>
    /// <param name="registeredRoots">The roots, as service.json lists them.</param>
    /// <param name="modes">The roots with a mode of their own, spelled as in <paramref name="registeredRoots"/>.</param>
    /// <param name="paths">Where a host path is on this machine.</param>
    public ProjectModes(DispatchMode global, IReadOnlyList<string> registeredRoots, IReadOnlyDictionary<string, string>? modes, IPathResolver paths)
    {
        _global = global;
        _paths = paths;
        _roots = registeredRoots
            .Select(r => (Root: HostPath.Normalise(r, null), Mode: modes is not null && modes.TryGetValue(r, out var own) ? ServiceMode.Parse(own) : global))
            .Where(r => r.Root is not null)
            .Select(r => (r.Root!, r.Mode))
            .ToArray();
        _mixed = _roots.Any(r => r.Mode != global);
    }

    /// <summary>How many registered roots are enforced, by their own mode or the global one.</summary>
    public int Enforced => _roots.Count(r => r.Mode == DispatchMode.Enforce);

    /// <summary>The mode of a call with these targets.</summary>
    public DispatchMode Of(IReadOnlyCollection<CallTarget> targets)
    {
        // One mode everywhere (most installs): nothing to look up.
        if (!_mixed)
        {
            return _global;
        }

        var named = targets.SelectMany(t => new[] { t.Path, t.MainCheckout }).ToArray();
        var written = StrictestOf(named, _roots);
        if (written == DispatchMode.Enforce)
        {
            return DispatchMode.Enforce;
        }

        var roots = _roots.Select(r => (Root: Real(r.Root), r.Mode)).Where(r => r.Root is not null).Select(r => (r.Root!, r.Mode)).ToArray();
        return Strictest(written, StrictestOf(named.SelectMany(RealPlaces), roots)) ?? _global;
    }

    // The place a path really is, and the main checkout of a linked worktree seen only from there.
    private IEnumerable<string?> RealPlaces(string? path)
    {
        var real = Real(path);
        yield return real;
        if (real is not null && !string.Equals(real, path, StringComparison.Ordinal))
        {
            yield return Real(ProjectResolver.MainCheckout(real, _paths));
        }
    }

    // The path on this machine after every link and short name (GuardPaths.Resolve), read as the guard
    // rules read it. Null when it cannot be told: the text then stands alone. A network path is never opened.
    private string? Real(string? path)
    {
        try
        {
            // Trailing dots and spaces name the same entry on Windows only.
            var spelled = path is [_, ':', ..] ? GuardPaths.Spell(path, null) : path;
            return spelled is not null && _paths.Resolve(spelled, null) is { } local && !NetworkPath.Is(local)
                && GuardPaths.Resolve(local) is var real && !NetworkPath.Is(real) ? HostPath.Normalise(real, null) : null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null;
        }
    }

    // The strictest mode among the paths; null when none lies under a root.
    private static DispatchMode? StrictestOf(IEnumerable<string?> paths, (string Root, DispatchMode Mode)[] roots) =>
        paths.Select(p => ModeAt(p, roots)).Aggregate((DispatchMode?)null, Strictest);

    // The mode of the most specific registered root holding the path; null outside every root.
    private static DispatchMode? ModeAt(string? path, (string Root, DispatchMode Mode)[] roots)
    {
        var depth = -1;
        DispatchMode? found = null;
        foreach (var (root, mode) in roots)
        {
            if (path is null || root.Length < depth || !HostPath.Within(path, root))
            {
                continue;
            }

            // The same folder registered twice (two spellings): the strictest.
            found = root.Length == depth ? Strictest(found, mode) : mode;
            depth = root.Length;
        }

        return found;
    }

    private static DispatchMode? Strictest(DispatchMode? a, DispatchMode? b) =>
        a == DispatchMode.Enforce || b == DispatchMode.Enforce ? DispatchMode.Enforce : a ?? b;
}
