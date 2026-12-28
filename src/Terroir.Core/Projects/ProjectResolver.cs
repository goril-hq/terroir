using Terroir.Core.Hooks;
using Terroir.Core.Shell;

namespace Terroir.Core.Projects;

/// <summary>
/// The Project a call belongs to, or why it cannot be told (<see cref="ProjectResolver.Look"/>).
/// <paramref name="Scope"/> is every Project it may belong to, null when that is <paramref name="Project"/>
/// alone. <paramref name="Failure"/> is what a configuration that cannot be parsed threw.
/// </summary>
public sealed record ProjectResolution(ProjectContext? Project, string? Problem, ProjectScope? Scope = null, Exception? Failure = null);

/// <summary>
/// One place a call names: a normalised host path, or null for a <c>-C</c> directory that cannot be
/// read before the call runs. Its main checkout is looked up once, when first asked for.
/// </summary>
public sealed class CallTarget(string? path, bool isCwd, IPathResolver paths)
{
    private readonly Lazy<string?> _main = new(() => path is null ? null : ProjectResolver.MainCheckout(path, paths));

    public string? Path { get; } = path;

    public bool IsCwd { get; } = isCwd;

    /// <summary>
    /// True for a git call that cannot be read (an alias defined on the line, options in a variable): it may
    /// hold a <c>-C</c> of its own. It has no path, and counts for the kill switch alone (<see cref="ProjectScope"/>).
    /// </summary>
    public bool UnreadCall { get; init; }

    /// <summary>The main checkout of the linked worktree holding the path (<see cref="ProjectResolver.MainCheckout"/>), or null.</summary>
    public string? MainCheckout => _main.Value;
}

/// <summary>
/// The Project of a call from every target it names (SEC-A04): its working directory, each git
/// call's <c>-C</c> directory, and the file of an edit. A target in a linked worktree belongs to the
/// Project of its main checkout. D3, narrow reading: a call is refused (<c>core.project-scope</c>)
/// only when it touches two Projects, when one of its targets (or the main checkout of a linked
/// worktree it names) lies under a registered Project root whose configuration cannot be found or
/// read, or when, Projects being registered, a <c>-C</c> directory is built when the call runs; a
/// call whose targets lie outside every registered root keeps the core rules only. A
/// <c>project.json</c> that cannot be parsed throws, as <see cref="ProjectLocator.Find"/> does (the
/// service answers HTTP 500 when enforcing).
/// </summary>
public sealed class ProjectResolver(ProjectLocator locator, IReadOnlyList<string> registeredRoots, IPathResolver paths, Func<string, string?>? unreadableRoot = null)
{
    /// <summary>The problem of a call whose targets lie in two Projects or more.</summary>
    public const string TwoProjects = "this call touches two Projects; run it once per Project.";

    /// <summary>The problem of a call with a target under a registered root and no configuration found for it.</summary>
    public const string Unconfigured =
        "this call works in a registered Project whose configuration terroir cannot find (.agentic/project.json): ask the user to run terroir doctor.";

    /// <summary>
    /// The problem of a call whose <c>git -C</c> directory is built when it runs (a variable, a
    /// substitution), while Projects are registered: its Project cannot be told before it runs.
    /// </summary>
    public const string DirectoryBuiltAtRunTime =
        "this call gives git -C a directory built when it runs (a variable or a substitution), so terroir cannot tell which Project it works in: write the directory literally.";

    private readonly string[] _roots = registeredRoots.Select(r => HostPath.Normalise(r, null)).OfType<string>().ToArray();

    // The tools whose input names the file they change.
    private static readonly string[] FileTools = ["Edit", "Write", "MultiEdit", "NotebookEdit"];

    public ProjectResolution Resolve(HookPayload payload)
    {
        var resolution = Look(payload, []);
        if (resolution.Failure is { } failure)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }

        return resolution;
    }

    /// <summary>
    /// The same without throwing: a target that cannot be looked up gives the resolution its failure (it
    /// then names no Project), and the others are still looked up. The call's targets are added to
    /// <paramref name="targets"/>: the caller knows what the call touches (<see cref="ProjectModes"/>).
    /// </summary>
    public ProjectResolution Look(HookPayload payload, ICollection<CallTarget> targets)
    {
        Exception? failure = null;
        // For the scope: a target in a Project whose id cannot be read, and one that may lie anywhere.
        var unidentified = false;
        var anywhere = false;
        try
        {
            foreach (var target in Targets(payload))
            {
                targets.Add(target);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The targets not read may lie anywhere.
            failure = e;
            anywhere = true;
        }

        var found = new Dictionary<string, ProjectContext>(StringComparer.OrdinalIgnoreCase);
        var touched = new Dictionary<string, ProjectContext>(StringComparer.OrdinalIgnoreCase);
        var unconfigured = false;
        var builtAtRunTime = false;
        foreach (var named in targets)
        {
            if (named.Path is not { } target)
            {
                // A -C directory built when the call runs: it may lie under any registered root.
                builtAtRunTime |= _roots.Length > 0 && !named.UnreadCall;
                anywhere = true;
                continue;
            }

            ProjectContext? project;
            string? main;
            try
            {
                // A registered root the service cannot read is not looked up (reading it would fail):
                // the cwd there is core.project-access's to judge; any other target there is unknown.
                if (unreadableRoot?.Invoke(target) is not null)
                {
                    unconfigured |= !named.IsCwd;
                    unidentified = true;
                    continue;
                }

                project = locator.Find(target);
                if (project is not null)
                {
                    // Before the checkout is looked at: it may be out of reach.
                    touched.TryAdd(project.HostRoot, project);
                }

                // The main checkout of a linked worktree is a target too: the root checks below hold for
                // it as for the path as written (a worktree outside every root, its checkout inside one).
                main = project is null || _roots.Length > 0 ? named.MainCheckout : null;
                if (main is not null && unreadableRoot?.Invoke(main) is not null)
                {
                    unconfigured = true;
                    unidentified = true;
                    continue;
                }

                project ??= main is not null ? locator.Find(main) : null;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                failure ??= e;
                unidentified = true;
                continue;
            }

            if (project is not null)
            {
                found.TryAdd(project.HostRoot, project);
                touched.TryAdd(project.HostRoot, project);
                unidentified |= project.Config.Id.Length == 0;
            }

            // A worktree in the folder of one Project whose checkout is in another touches both. When the
            // checkout cannot be told (its root is out of reach), the git folder the worktree names lies in it.
            if ((main ?? (_roots.Length > 0 ? Link(target, paths)?.Folders.GitDir : null)) is { } place)
            {
                try
                {
                    var other = locator.Find(place);
                    if (other is not null)
                    {
                        touched.TryAdd(other.HostRoot, other);
                    }

                    unidentified |= InLostRoot(place, other);
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    unidentified = true;
                }
            }

            // Under a registered root, the target's Project must be that root's own (at or below it),
            // not one above it that a root without its own project.json would fall back to.
            unconfigured |= NotOwn(target, project) || (main is not null && NotOwn(main, project));
            unidentified |= InLostRoot(target, project);
        }

        var scope = touched.Count > 1 || unidentified || anywhere
            ? new ProjectScope([.. touched.Values], unidentified, anywhere, ReadableIds)
            : null;
        if (failure is not null)
        {
            return new ProjectResolution(null, null, scope, failure);
        }

        if (found.Count > 1)
        {
            return new ProjectResolution(null, TwoProjects, scope);
        }

        return new ProjectResolution(found.Values.FirstOrDefault(), unconfigured ? Unconfigured : builtAtRunTime ? DirectoryBuiltAtRunTime : null, scope);
    }

    // The ids of the registered Projects that can be read now. A root the service cannot list gives
    // none, even when its project.json opens: a call there counts as one whose Project has no id.
    private HashSet<string> ReadableIds()
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in _roots)
        {
            try
            {
                if (unreadableRoot?.Invoke(root) is null && locator.FindOwn(root)?.Config.Id is { Length: > 0 } id)
                {
                    ids.Add(id);
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // Not read: no id.
            }
        }

        return ids;
    }

    // True when the path lies under a registered root and the Project found is not that root's own.
    private bool NotOwn(string path, ProjectContext? project)
    {
        var roots = _roots.Where(r => HostPath.Within(path, r)).ToArray();
        return roots.Length > 0 && (project is null || !roots.Any(r => HostPath.Within(project.HostRoot, r)));
    }

    // True when the most specific registered root holding the path has no Project of its own. Stricter
    // than NotOwn when roots nest: there, the Project of the outer root answers for the inner one.
    private bool InLostRoot(string path, ProjectContext? project) =>
        _roots.Where(r => HostPath.Within(path, r)).MaxBy(r => r.Length) is { } root && (project is null || !HostPath.Within(project.HostRoot, root));

    // The call's targets, the working directory first.
    private IEnumerable<CallTarget> Targets(HookPayload payload)
    {
        if (HostPath.Normalise(payload.Cwd, null) is { } cwd)
        {
            yield return new CallTarget(cwd, true, paths);
        }

        if (payload.IsShellTool)
        {
            var shell = payload.ToolName == "PowerShell" ? "powershell" : "bash";
            // A call in text no shell runs as such (a string given to perl or python) is not a target.
            foreach (var call in GitCallAnalysis.Calls(payload.Input("command"), shell).Where(c => !c.Foreign))
            {
                if (call.Unreadable is not null)
                {
                    yield return new CallTarget(null, false, paths) { UnreadCall = true };
                }

                if (call.DirectoryUnreadable)
                {
                    yield return new CallTarget(null, false, paths);
                }
                else if (call.Directory is { } d && HostPath.Normalise(d, payload.Cwd) is { } dir)
                {
                    yield return new CallTarget(dir, false, paths);
                }
            }
        }
        else if (FileTools.Contains(payload.ToolName, StringComparer.Ordinal))
        {
            foreach (var field in (string[])["file_path", "notebook_path"])
            {
                if (HostPath.Normalise(payload.Input(field), payload.Cwd) is { } file)
                {
                    yield return new CallTarget(file, false, paths);
                }
            }
        }
    }

    /// <summary>
    /// The main working tree of the linked worktree holding <paramref name="hostDirectory"/>: the
    /// nearest <c>.git</c> at or above it is a file whose common folder is a <c>.git</c> folder, and
    /// the main checkout is that folder's parent (<see cref="WorktreeLink"/>). Null for a main
    /// checkout, a bare repository's worktree, a folder in no repository, or a network or device path.
    /// </summary>
    public static string? MainCheckout(string hostDirectory, IPathResolver paths) => Linked(hostDirectory, paths)?.Main;

    /// <summary>
    /// <paramref name="full"/> relative to the Project's root, with forward slashes; a path in a linked
    /// worktree of a checkout of the Project is taken at its place in that checkout
    /// (<c>{worktree}/src/a.cs</c> is <c>repos/example/src/a.cs</c>). Null outside the Project.
    /// </summary>
    public static string? ProjectRelative(ProjectContext project, string? full, IPathResolver paths)
    {
        if (full is null)
        {
            return null;
        }

        // The linked worktree first: one inside the Project's root (repos/example/.worktrees/x) is
        // taken at its place in the main checkout too, not at its own path.
        if (Linked(full, paths) is var (top, main) && HostPath.Relative(full, top) is { } inner &&
            HostPath.Relative(inner == "" ? main : HostPath.Join(main, inner), project.HostRoot) is { } mapped)
        {
            return mapped;
        }

        return HostPath.Relative(full, project.HostRoot);
    }

    // The top of the linked worktree holding the path, and its main checkout.
    private static (string Top, string Main)? Linked(string hostPath, IPathResolver paths)
    {
        if (Link(hostPath, paths) is not var (dir, folders))
        {
            return null;
        }

        var name = folders.CommonDir.TrimEnd('\\', '/');
        return name.EndsWith(".git", StringComparison.OrdinalIgnoreCase) && name.Length > 4 && name[^5] is '\\' or '/' &&
               HostPath.Parent(name) is { } main
            ? (dir, main)
            : null;
    }

    // The nearest folder at or above the path whose .git is a file, and the folders that file names.
    private static (string Top, WorktreeLink.Folders Folders)? Link(string hostPath, IPathResolver paths)
    {
        string? Resolve(string p) => paths.Resolve(p, null);
        try
        {
            var dir = HostPath.Normalise(hostPath, null);
            for (var level = 0; dir is not null && level < 32; level++, dir = HostPath.Parent(dir))
            {
                var dotGit = HostPath.Join(dir, ".git");
                if (Resolve(dotGit) is not { } local || Directory.Exists(local))
                {
                    return null;
                }

                if (!File.Exists(local))
                {
                    continue;
                }

                return WorktreeLink.Read(dotGit, dir, Resolve) is { } folders ? (dir, folders) : null;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Not read: no main checkout.
        }

        return null;
    }
}
