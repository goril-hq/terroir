using Apdlc.Core.Platform;

namespace Apdlc.Core.Hooks;

/// <summary>Everything a rule may read: the payload, how to reach files, the secrets to watch, options.</summary>
public sealed class HookContext(HookPayload payload, IPathResolver paths, ISecretSource secrets, RuleOptions options, Projects.ProjectContext? project = null)
{
    /// <summary>The Project the call belongs to (its .agentic/project.json), or null outside any Project.</summary>
    public Projects.ProjectContext? Project { get; } = project;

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

/// <summary>The secret values to watch for in tool input and output (secret-leak rule).</summary>
public interface ISecretSource
{
    IReadOnlyDictionary<string, string> Secrets { get; }
}

/// <summary>
/// Secrets from this process's environment: variables whose name holds PAT, TOKEN, SECRET, PASSWORD
/// or API_KEY as a word, case-sensitive, with a value of at least 16 characters. In the container
/// they arrive by name from the host environment (compose), never written to a file.
/// </summary>
public sealed class EnvironmentSecretSource : ISecretSource
{
    private static readonly System.Text.RegularExpressions.Regex Name =
        new("(^|_)(PAT|TOKEN|SECRET|PASSWORD|API_?KEY)(_|$)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public EnvironmentSecretSource()
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key && entry.Value is string value && Name.IsMatch(key) && value.Length >= 16)
            {
                found[key] = value;
            }
        }

        Secrets = found;
    }

    public IReadOnlyDictionary<string, string> Secrets { get; }
}

/// <summary>A fixed set of secrets (tests, vectors).</summary>
public sealed class FixedSecretSource(IReadOnlyDictionary<string, string> secrets) : ISecretSource
{
    public IReadOnlyDictionary<string, string> Secrets { get; } = secrets;
}
