using Terroir.Core.Hooks;
using Terroir.Core.Platform;

namespace Terroir.Core.Projects;

/// <summary>
/// Shadow or enforce per registered Project (CTRL-06). The mode of a call is the strictest among the
/// registered roots its targets lie under (<see cref="ProjectResolver"/>'s own targets, a linked
/// worktree's main checkout included): the most specific root when roots nest, and the global mode
/// for a root without a mode of its own. A call whose targets lie under no registered root has the
/// global mode. It is read from the targets, not from the Project found, so a call that touches an
/// enforced Project is enforced even when its Project cannot be told.
/// </summary>
public sealed class ProjectModes
{
    private readonly DispatchMode _global;
    private readonly (string Root, DispatchMode Mode)[] _roots;
    private readonly bool _mixed;

    /// <param name="global">The mode of a call under no registered root, and of a root without its own.</param>
    /// <param name="registeredRoots">The roots, as service.json lists them.</param>
    /// <param name="modes">The roots with a mode of their own, spelled as in <paramref name="registeredRoots"/>.</param>
    public ProjectModes(DispatchMode global, IReadOnlyList<string> registeredRoots, IReadOnlyDictionary<string, string>? modes)
    {
        _global = global;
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
    public DispatchMode Of(IEnumerable<CallTarget> targets)
    {
        // One mode everywhere (most installs): nothing to look up.
        if (!_mixed)
        {
            return _global;
        }

        var underRoot = false;
        foreach (var target in targets)
        {
            var mode = Strictest(ModeAt(target.Path), ModeAt(target.MainCheckout));
            if (mode == DispatchMode.Enforce)
            {
                return DispatchMode.Enforce;
            }

            underRoot |= mode is not null;
        }

        return underRoot ? DispatchMode.Shadow : _global;
    }

    // The mode of the most specific registered root holding the path; null outside every root.
    private DispatchMode? ModeAt(string? path)
    {
        var depth = -1;
        DispatchMode? found = null;
        foreach (var (root, mode) in _roots)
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
