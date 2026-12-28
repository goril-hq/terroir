using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Terroir.Core.Hooks;
using Terroir.Core.Rules;
using Terroir.Core.Shell;
using Terroir.Core.Platform;

namespace Terroir.Core.Projects;

/// <summary>
/// One authorized repository (B01): its name, its remote URL, and whether it may be written.
/// <paramref name="UrlRecorded"/> is false when the entry gives no URL at all (the key missing or
/// empty): its remote is then unknown. <c>"url": null</c> records a local repository with no remote.
/// </summary>
public sealed record AuthorizedRepository(string Name, string? Url, bool Writable, bool UrlRecorded = true);

/// <summary><c>app_tools</c> in project.json: <c>"refuse"</c> or <c>"by-target"</c>.</summary>
public enum AppToolsMode { Refuse, ByTarget }

/// <summary>
/// A Project's <c>.agentic/project.json</c> (JSON with comments and trailing commas, decision of
/// 2026-11-28): the parts the system reads. Parsed by hand from a JsonDocument, so native AOT needs
/// no serializer metadata.
/// </summary>
public sealed class ProjectConfig
{
    public const string RelativePath = ".agentic/project.json";

    private static readonly JsonDocumentOptions Options = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public string Id { get; private init; } = "";

    /// <summary>The Project root as the host writes it (payload paths are host paths).</summary>
    public string Root { get; private init; } = "";

    public IReadOnlyList<string> Packs { get; private init; } = [];

    public IReadOnlyList<string> PrivateNames { get; private init; } = [];

    /// <summary>
    /// The Project's MCP servers judged by a pack, by server name (the part of
    /// <c>mcp__&lt;server&gt;__&lt;tool&gt;</c>): <c>"mcp_servers": { "ado-main": "azure-devops" }</c>. Server
    /// names are the Project's own choice, so the pack cannot know them.
    /// </summary>
    public IReadOnlyDictionary<string, string> McpServers { get; private init; } = new Dictionary<string, string>();

    /// <summary>How the Claude app's own tools are judged: refused, or by the target they act on. Default refuse.</summary>
    public AppToolsMode AppTools { get; private init; } = AppToolsMode.Refuse;

    /// <summary>
    /// The authorized repositories (B01, POL-05): <c>"repositories": [{ "name", "url", "path", "access" }]</c>.
    /// An entry with neither a name nor a URL (the template's blank) is left out.
    /// </summary>
    public IReadOnlyList<AuthorizedRepository> Repositories { get; private init; } = [];

    public ProjectRules Rules { get; private init; } = new();

    public static ProjectConfig Parse(string json)
    {
        using var doc = JsonDocument.Parse(json, Options);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("project.json must hold an object");
        }

        var project = Obj(root, "project");
        return new ProjectConfig
        {
            Id = project is { } p ? Str(p, "id") ?? "" : "",
            Root = project is { } q ? Str(q, "root") ?? "" : "",
            Packs = Strings(root, "packs"),
            PrivateNames = Strings(root, "private_names").Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            McpServers = McpServerMap(root),
            AppTools = AppToolsOf(root),
            Repositories = Objects(root, "repositories")
                .Select(x => new AuthorizedRepository(Str(x, "name") ?? "", Str(x, "url"), !Ps.Eq(Str(x, "access"), "read-only"),
                    x.TryGetProperty("url", out var u) && (u.ValueKind == JsonValueKind.Null || !string.IsNullOrWhiteSpace(Str(x, "url")))))
                .Where(x => x.Name != "" || !string.IsNullOrWhiteSpace(x.Url))
                .ToArray(),
            Rules = Obj(root, "rules") is { } r ? ProjectRules.From(r) : new ProjectRules(),
        };
    }

    /// <summary>
    /// <c>mcp_servers</c>, every value checked: a known pack name, <c>read-only</c> or <c>app:&lt;profile&gt;</c>
    /// (ignoring case). Anything else, a non-string included, fails the load (fail closed).
    /// </summary>
    private static IReadOnlyDictionary<string, string> McpServerMap(JsonElement root)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!root.TryGetProperty("mcp_servers", out var m) || m.ValueKind == JsonValueKind.Null)
        {
            return map;
        }

        if (m.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("mcp_servers must be an object of server name to value");
        }

        foreach (var x in m.EnumerateObject())
        {
            var value = x.Value.ValueKind == JsonValueKind.String ? x.Value.GetString()! : null;
            var valid = value is not null && (RemoteWritePolicy.KnownPacks.ContainsKey(value) || Ps.Eq(value, "read-only") ||
                (value.StartsWith("app:", StringComparison.OrdinalIgnoreCase) && AppProfile.All.Any(p => string.Equals("app:" + p, value, StringComparison.OrdinalIgnoreCase))));
            if (!valid)
            {
                var seen = value is null ? $"a {x.Value.ValueKind} value" : $"\"{value}\"";
                throw new FormatException($"mcp_servers: the server \"{x.Name}\" has {seen}; use a pack name ({string.Join(", ", RemoteWritePolicy.KnownPacks.Keys)}), \"read-only\", or \"app:<profile>\" ({string.Join(", ", AppProfile.All)})");
            }

            map[x.Name] = value!;
        }

        return map;
    }

    private static AppToolsMode AppToolsOf(JsonElement root)
    {
        if (!root.TryGetProperty("app_tools", out var v) || v.ValueKind == JsonValueKind.Null)
        {
            return AppToolsMode.Refuse;
        }

        // Ignoring case, like the mcp_servers values.
        return v.ValueKind == JsonValueKind.String ? v.GetString()!.ToLowerInvariant() switch
        {
            "refuse" => AppToolsMode.Refuse,
            "by-target" => AppToolsMode.ByTarget,
            _ => throw new FormatException($"app_tools must be \"refuse\" or \"by-target\", not \"{v.GetString()}\""),
        } : throw new FormatException($"app_tools must be \"refuse\" or \"by-target\", not a {v.ValueKind} value");
    }

    internal static JsonElement? Obj(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    internal static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    internal static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;

    internal static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    internal static IReadOnlyList<string> Strings(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null)
        {
            return [];
        }

        if (v.ValueKind != JsonValueKind.Array || v.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String))
        {
            throw new FormatException($"{name} must be a list of strings");
        }

        return v.EnumerateArray().Select(x => x.GetString()!).ToArray();
    }

    internal static IEnumerable<JsonElement> Objects(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).ToArray()
            : [];

    /// <summary>A pattern from the configuration, matched ignoring case.</summary>
    internal static Regex Pattern(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>One template, or a list tried in order: the first whose named groups all matched.</summary>
    internal static IReadOnlyList<string?> Templates(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v))
        {
            return [];
        }

        return v.ValueKind switch
        {
            JsonValueKind.String => [v.GetString()],
            JsonValueKind.Null => [null],
            JsonValueKind.Array => v.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : null).ToArray(),
            _ => throw new FormatException($"{name} must be a string, a list of strings or null"),
        };
    }
}

/// <summary>The Project's own policy rules (the <c>rules</c> section).</summary>
public sealed class ProjectRules
{
    public IReadOnlyList<Regex> WriteOnce { get; private init; } = [];

    public IReadOnlyList<Regex> CardReferenceRepositories { get; private init; } = [];

    public ClaimsConfig? Claims { get; private init; }

    /// <summary>Text a commit must not carry in given files of given repositories (a mock switch left on, for example).</summary>
    public IReadOnlyList<CommitForbidden> CommitForbidden { get; private init; } = [];

    internal static ProjectRules From(JsonElement r) => new()
    {
        CommitForbidden = r.TryGetProperty("commit_forbidden", out var cf) && cf.ValueKind == JsonValueKind.Array
            ? cf.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).Select(Terroir.Core.Projects.CommitForbidden.From).ToArray()
            : [],
        WriteOnce = ProjectConfig.Strings(r, "write_once").Select(ProjectConfig.Pattern).ToArray(),
        CardReferenceRepositories = ProjectConfig.Strings(r, "card_reference_repositories").Select(ProjectConfig.Pattern).ToArray(),
        Claims = ProjectConfig.Obj(r, "claims") is { } c ? ClaimsConfig.From(c) : null,
    };
}

/// <summary>
/// One <c>rules.commit_forbidden</c> entry: in a repository whose root-relative path matches
/// <c>repositories</c>, a commit is refused while one of <c>files</c> (relative to that repository)
/// has a line matching <c>pattern</c>.
/// </summary>
public sealed record CommitForbidden(Regex Repositories, IReadOnlyList<string> Files, Regex Pattern, string Reason)
{
    internal static CommitForbidden From(JsonElement e) => new(
        ProjectConfig.Pattern(ProjectConfig.Str(e, "repositories") ?? throw new FormatException("commit_forbidden needs repositories")),
        ProjectConfig.Strings(e, "files"),
        ProjectConfig.Pattern(ProjectConfig.Str(e, "pattern") ?? throw new FormatException("commit_forbidden needs pattern")),
        ProjectConfig.Str(e, "reason") ?? "");
}

/// <summary>A pattern and the resource template(s) it gives (<c>${group}</c> takes a named group).</summary>
public sealed record ResourceMapping(Regex Match, IReadOnlyList<string?> Resource, int? TtlMinutes, bool Sanitize, bool SingleWriterFile)
{
    /// <summary>The resource when the pattern matches: null for "no resource"; Matched false when it does not match.</summary>
    public (bool Matched, string? Resource) Apply(string text)
    {
        var m = Match.Match(text);
        if (!m.Success)
        {
            return (false, null);
        }

        foreach (var template in Resource)
        {
            if (template is null)
            {
                return (true, null);
            }

            var groups = Regex.Matches(template, @"\$\{(\w+)\}").Select(g => g.Groups[1].Value).ToList();
            if (groups.Any(g => !m.Groups[g].Success))
            {
                continue;
            }

            var value = Regex.Replace(template, @"\$\{(\w+)\}", g =>
            {
                var v = m.Groups[g.Groups[1].Value].Value;
                return Sanitize ? Regex.Replace(v, @"[^\w.-]", "_") : v;
            });
            return (true, value);
        }

        return (true, null);
    }

    internal static ResourceMapping From(JsonElement e) => new(
        ProjectConfig.Pattern(ProjectConfig.Str(e, "match") ?? throw new FormatException("a resource mapping needs match")),
        ProjectConfig.Templates(e, "resource"),
        ProjectConfig.Int(e, "ttl_minutes"),
        ProjectConfig.Bool(e, "sanitize"),
        ProjectConfig.Bool(e, "single_writer_file"));
}

public sealed record AskResource(Regex Match, string Reason);

/// <summary>
/// A command of the Project that writes to a checkout. The resource comes from the named groups of
/// <see cref="ResourceMatch"/> when given, else of <see cref="Match"/>; else <see cref="DefaultResource"/>.
/// </summary>
public sealed record WriteCommand(Regex Match, string Kind, Regex? ResourceMatch, IReadOnlyList<string?> Resource, string? DefaultResource);

public sealed record Launch(Regex Match, string RuntimeResource, int? TtlMinutes, string Reason, bool DenyWhenForeign);

public sealed record ToolWrite(Regex Tool, string? PathField, string? DefaultPath);

public sealed record ToolAsk(Regex Tool, string Reason);

/// <summary>One writer per checkout (core.claims), as the Project configures it.</summary>
public sealed class ClaimsConfig
{
    /// <summary>Where a script is run from: the target of -File, the start of a stage, or the opening quote of a command body.</summary>
    public const string RunAt =
        @"(?:-File\s+|(?:^|[;&|(\r\n]|\s-Command\s+[""']|\b(?:bash|sh|pwsh|powershell)(?:\.exe)?\b[^\r\n;&|""']*?\s-c\s+[""']|\b(?:iex|Invoke-Expression)\s+[""'])\s*(?:\.\s+)?)";

    public IReadOnlyList<ResourceMapping> Resources { get; private init; } = [];
    public int DefaultTtlMinutes { get; private init; } = 240;
    public IReadOnlyList<AskResource> AskResources { get; private init; } = [];
    public IReadOnlyList<string> SharedRepositories { get; private init; } = [];
    public IReadOnlyList<WriteCommand> WriteCommands { get; private init; } = [];
    public IReadOnlyList<ResourceMapping> WorktreeResources { get; private init; } = [];
    public IReadOnlyList<ResourceMapping> TextResources { get; private init; } = [];
    public IReadOnlyList<Launch> Launches { get; private init; } = [];
    public IReadOnlyList<ToolWrite> ToolWrites { get; private init; } = [];
    public IReadOnlyList<ToolAsk> ToolAsks { get; private init; } = [];

    /// <summary>A claims folder the Project already keeps (its older hooks), read during the migration.</summary>
    public string? LegacyClaimsDir { get; private init; }

    private static Regex WithRunAt(string pattern) => ProjectConfig.Pattern(pattern.Replace("{run}", RunAt, StringComparison.Ordinal));

    internal static ClaimsConfig From(JsonElement c) => new()
    {
        Resources = ProjectConfig.Objects(c, "resources").Select(ResourceMapping.From).ToArray(),
        DefaultTtlMinutes = ProjectConfig.Int(c, "default_ttl_minutes") ?? 240,
        AskResources = ProjectConfig.Objects(c, "ask_resources")
            .Select(a => new AskResource(ProjectConfig.Pattern(ProjectConfig.Str(a, "match") ?? ""), ProjectConfig.Str(a, "reason") ?? "")).ToArray(),
        SharedRepositories = ProjectConfig.Strings(c, "shared_repositories"),
        WriteCommands = ProjectConfig.Objects(c, "write_commands").Select(w =>
        {
            var rm = ProjectConfig.Str(w, "resource_match");
            return new WriteCommand(
                WithRunAt(ProjectConfig.Str(w, "match") ?? throw new FormatException("a write command needs match")),
                ProjectConfig.Str(w, "kind") ?? "write",
                rm is null ? null : ProjectConfig.Pattern(rm),
                ProjectConfig.Templates(w, "resource"),
                ProjectConfig.Str(w, "default_resource"));
        }).ToArray(),
        WorktreeResources = ProjectConfig.Objects(c, "worktree_resources").Select(ResourceMapping.From).ToArray(),
        TextResources = ProjectConfig.Objects(c, "text_resources").Select(ResourceMapping.From).ToArray(),
        Launches = ProjectConfig.Objects(c, "launches").Select(l => new Launch(
            WithRunAt(ProjectConfig.Str(l, "match") ?? throw new FormatException("a launch needs match")),
            ProjectConfig.Str(l, "runtime_resource") ?? "runtime",
            ProjectConfig.Int(l, "ttl_minutes"),
            ProjectConfig.Str(l, "reason") ?? "This starts an application on the user's PC.",
            ProjectConfig.Bool(l, "deny_when_foreign"))).ToArray(),
        ToolWrites = ProjectConfig.Objects(c, "tool_writes").Select(t => new ToolWrite(
            ProjectConfig.Pattern(ProjectConfig.Str(t, "tool") ?? ""), ProjectConfig.Str(t, "path_field"), ProjectConfig.Str(t, "default_path"))).ToArray(),
        ToolAsks = ProjectConfig.Objects(c, "tool_asks").Select(t => new ToolAsk(
            ProjectConfig.Pattern(ProjectConfig.Str(t, "tool") ?? ""), ProjectConfig.Str(t, "reason") ?? "")).ToArray(),
        LegacyClaimsDir = ProjectConfig.Str(c, "legacy_claims_dir"),
    };

    /// <summary>The idle time after which a claim on <paramref name="resource"/> lapses.</summary>
    public int TtlFor(string resource)
    {
        foreach (var l in Launches)
        {
            if (string.Equals(l.RuntimeResource, resource, StringComparison.OrdinalIgnoreCase))
            {
                return l.TtlMinutes ?? 60;
            }
        }

        foreach (var r in Resources)
        {
            if (r.TtlMinutes is { } t && r.Resource.Any(template => template is not null && TemplateMatches(template, resource)))
            {
                return t;
            }
        }

        return DefaultTtlMinutes;
    }

    private static bool TemplateMatches(string template, string resource)
    {
        var pattern = "^" + Regex.Replace(Regex.Escape(template), @"\\\$\\\{\w+}", ".+") + "$";
        return Regex.IsMatch(resource, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}

/// <summary>The Project a hook call belongs to: its configuration and where its root is on the host.</summary>
public sealed record ProjectContext(ProjectConfig Config, string HostRoot);

/// <summary>
/// Finds the Project of a host path: the nearest folder at or above it holding
/// <c>.agentic/project.json</c>, read through the path resolver (the container's mounts). Parsed
/// once per file version.
/// </summary>
public sealed class ProjectLocator(IPathResolver paths)
{
    private readonly ConcurrentDictionary<string, (DateTime Stamp, ProjectConfig Config)> _cache = new(StringComparer.Ordinal);

    /// <summary>
    /// The Project of <paramref name="root"/>'s own configuration: null for a root without one, which does
    /// not take the Project above it. Throws as <see cref="Find"/> does.
    /// </summary>
    public ProjectContext? FindOwn(string root) =>
        Find(root) is { } project && HostPath.Normalise(root, null) is { } r && HostPath.Within(project.HostRoot, r) ? project : null;

    public ProjectContext? Find(string? hostPath)
    {
        if (string.IsNullOrWhiteSpace(hostPath))
        {
            return null;
        }

        for (var dir = HostPath.Normalise(hostPath, null); dir is not null; dir = HostPath.Parent(dir))
        {
            var local = paths.Resolve(HostPath.Join(dir, ProjectConfig.RelativePath), null);
            if (local is null || !File.Exists(local))
            {
                continue;
            }

            var stamp = File.GetLastWriteTimeUtc(local);
            ProjectConfig config;
            if (_cache.TryGetValue(local, out var hit) && hit.Stamp == stamp)
            {
                config = hit.Config;
            }
            else
            {
                config = ProjectConfig.Parse(PlainFile.ReadText(local));
                _cache[local] = (stamp, config);
            }

            return new ProjectContext(config, dir);
        }

        return null;
    }
}
