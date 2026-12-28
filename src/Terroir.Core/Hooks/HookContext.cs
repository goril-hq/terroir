using Terroir.Core.Platform;

namespace Terroir.Core.Hooks;

/// <summary>Everything a rule may read: the payload, how to reach files, the secrets to watch, options.</summary>
public sealed class HookContext(HookPayload payload, IPathResolver paths, ISecretSource secrets, RuleOptions options, Projects.ProjectContext? project = null, string? projectProblem = null, Projects.ProjectScope? projectScope = null)
{
    /// <summary>The Project the call belongs to (its .agentic/project.json), or null outside any Project.</summary>
    public Projects.ProjectContext? Project { get; } = project;

    /// <summary>
    /// Why the Project of the call cannot be told (two Projects, or a registered root without its
    /// configuration: <see cref="Projects.ProjectResolver"/>), or null. core.project-scope refuses a
    /// call that can change something while it is set.
    /// </summary>
    public string? ProjectProblem { get; } = projectProblem;

    /// <summary>
    /// Every Project the call may belong to, for a rule that must act even when it cannot be told (the
    /// kill switch): <see cref="Project"/> alone when it can.
    /// </summary>
    public Projects.ProjectScope ProjectScope { get; } = projectScope ?? Projects.ProjectScope.Of(project);

    public HookPayload Payload { get; } = payload;

    public IPathResolver Paths { get; } = paths;

    public ISecretSource Secrets { get; } = secrets;

    public RuleOptions Options { get; } = options;

    /// <summary>What one rule computed about this call and another may reuse (the parsed rule text). Per call, never shared.</summary>
    public Dictionary<string, object> Memo { get; } = new(StringComparer.Ordinal);
}

/// <summary>Per-Project switches the core rules read (loaded from the Project's configuration).</summary>
public sealed record RuleOptions(bool RequireCardReference = false);

/// <summary>Where a host path (as payloads carry it) can be read from this process.</summary>
public interface IPathResolver
{
    /// <summary>The local path for a host path, relative paths resolved against <paramref name="baseHostDirectory"/>; null when not reachable.</summary>
    string? Resolve(string hostPath, string? baseHostDirectory);
}

/// <summary>
/// Resolves through the path map inside the container (ADR 0011); on a native host, reads the path
/// directly, accepting the Git Bash form (<c>/d/x</c>) on Windows. A network, device or extended
/// path (<see cref="NetworkPath"/>) on a Windows host is not reachable: null.
/// </summary>
public sealed class DefaultPathResolver(PathMap map, HostOs os) : IPathResolver
{
    public string? Resolve(string hostPath, string? baseHostDirectory)
    {
        if (string.IsNullOrWhiteSpace(hostPath))
        {
            return null;
        }

        var path = hostPath.Trim().Trim('"', '\'');
        if (!IsRooted(path))
        {
            if (string.IsNullOrWhiteSpace(baseHostDirectory))
            {
                return null;
            }

            path = baseHostDirectory.TrimEnd('\\', '/') + "/" + path;
        }

        // A network, device or extended path, the payload's own or its working directory's, is never
        // opened: the service would authenticate on the network as the machine account.
        if (os == HostOs.Windows && NetworkPath.Is(path))
        {
            return null;
        }

        if (map.Count > 0)
        {
            return map.ToContainer(path);
        }

        var normalised = PathMap.Normalise(path);
        return os == HostOs.Windows ? normalised.Replace('/', '\\') : normalised;
    }

    private static bool IsRooted(string p) =>
        p.StartsWith('/') || p.StartsWith('\\') || (p.Length >= 2 && char.IsLetter(p[0]) && p[1] == ':');
}

/// <summary>
/// The secrets the leak rule watches for. It answers with names, never a value: on a service the
/// store keeps only hashes of each form (<see cref="SecretStore"/>), so no value is ever held.
/// </summary>
public interface ISecretSource
{
    /// <summary>How many secrets are watched.</summary>
    int Count { get; }

    /// <summary>The names of the secrets whose value appears in <paramref name="text"/> in any form, sorted ordinal.</summary>
    IReadOnlyList<string> Find(string text);

    /// <summary>
    /// The secrets as they are now, read once: a call scans every view of its payload against the same
    /// set, and the store's file is looked at once per call, not once per view.
    /// </summary>
    ISecretSource Current();
}

/// <summary>A fixed set of secrets by value (tests, vectors, a Project's own vector run).</summary>
public sealed class FixedSecretSource(IReadOnlyDictionary<string, string> secrets) : ISecretSource
{
    public int Count => secrets.Count;

    public IReadOnlyList<string> Find(string text) => Rules.SecretLeakRule.Find(text, secrets);

    public ISecretSource Current() => this;
}
