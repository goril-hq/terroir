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
/// That reading only tightens: a target outside every root by its text keeps an enforced global mode,
/// wherever a link leads. The roots' real places are looked up once, when this is built.
/// </summary>
public sealed class ProjectModes
{
    private readonly DispatchMode _global;
    private readonly IPathResolver _paths;
    private readonly (string Root, DispatchMode Mode)[] _roots;
    private readonly bool _mixed;
    private readonly (string Root, DispatchMode Mode)[] _realRoots;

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

        // Once, here: a slow or absent root must never cost a call. One that cannot be looked up keeps its text.
        _realRoots = _mixed ? [.. _roots.Select(r => (Real(r.Root) ?? r.Root, r.Mode))] : [];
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

        var named = targets.SelectMany(t => new[] { t.Path, t.MainCheckout }).Distinct().ToArray();
        var written = StrictestOf(named, _roots);
        if ((written ?? _global) == DispatchMode.Enforce)
        {
            return DispatchMode.Enforce;
        }

        return Strictest(written, StrictestOf(named.SelectMany(RealPlaces), _realRoots)) ?? _global;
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
        catch (Exception e) when (e is not (OutOfMemoryException or DeadlineExceededException))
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
