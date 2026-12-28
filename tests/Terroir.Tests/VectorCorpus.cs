using System.Text.Json;
using System.Text.RegularExpressions;
using Terroir.Core.Control;
using Terroir.Core.Hooks;
using Terroir.Core.Projects;
using Terroir.Core.Rules;
using Terroir.Core.Shell;

namespace Terroir.Tests;

/// <summary>One call-level vector, ready to post: <paramref name="Json"/> is the hook payload, its placeholders filled in.</summary>
internal sealed record VectorCall(string Id, string Json, string Cwd, string Expect)
{
    public string Name { get; init; } = "";

    /// <summary>The whole service's verdict, for a vector where it differs from its own rule's.</summary>
    public string? Service { get; init; }
}

/// <summary>A verdict as <see cref="VectorCorpus.Verdict"/> writes it, with every reason given.</summary>
internal readonly record struct VectorVerdict(string Text, string Reasons = "")
{
    /// <summary>
    /// True for a refusal that says a time limit was met, not what the call does: a pattern's, the
    /// evaluation's, or the wait for the claims lock. A loaded machine gives them by design.
    /// </summary>
    public bool IsTimeLimit =>
        Reasons.Contains(RemoteWriteAnalyzer.FailedReason(new RegexMatchTimeoutException()).TrimEnd('.'), StringComparison.Ordinal)
        || Reasons.Contains(nameof(RegexMatchTimeoutException), StringComparison.Ordinal)
        || Reasons.Contains("[core.deadline]", StringComparison.Ordinal)
        || (Reasons.Contains("[core.claims]", StringComparison.Ordinal) && Reasons.Contains("could not be recorded", StringComparison.Ordinal));
}

/// <summary>What the service judges a vector file's calls with: its rules and its Project lookup.</summary>
internal sealed record VectorService(IReadOnlyList<IRule> Rules, ProjectResolver Resolver);

/// <summary>
/// The call-level vector files (kind <c>call</c>) and the service each vector file assumes: its packs,
/// its registered Projects, its fixtures. Shared by the tests that replay them, so all judge the same
/// calls the same way.
/// </summary>
internal static class VectorCorpus
{
    // The pack list each file's remote-write vectors assume; every other file runs with the core only.
    private static readonly Dictionary<string, string> FilePacks = new(StringComparer.Ordinal)
    {
        ["core/forbidden-r8.json"] = "azure-devops,tfvc,github,gitlab",
        ["core/r8-calls.json"] = "azure-devops,tfvc,github,gitlab",
        ["packs/azure-devops/cli.json"] = "azure-devops",
        ["packs/azure-devops/repository-scope.json"] = "azure-devops",
        ["packs/github/pr-flow.json"] = "github",
        ["packs/tfvc/server.json"] = "azure-devops,tfvc",
        ["core/autonomy-levels.json"] = "azure-devops,tfvc,github,gitlab",
        ["core/restricted-extensions.json"] = "github",
        ["core/repository-scope.json"] = "azure-devops,tfvc,github,gitlab",
        ["core/network-paths.json"] = "azure-devops,tfvc,github,gitlab",
        ["core/here-strings.json"] = "azure-devops,tfvc,github,gitlab",
        ["packs/azure-devops/remote-writes.json"] = "azure-devops",
        ["packs/azure-devops/guard-parity.json"] = "azure-devops",
        ["packs/tfvc/remote-writes.json"] = "azure-devops,tfvc",
        ["packs/github/remote-writes.json"] = "github",
        ["packs/gitlab/remote-writes.json"] = "gitlab",
    };

    // The Project roots each file's vectors assume registered in service.json ({fixture-root} names
    // the fixture folder); every other file runs with none, as a service with no Project list.
    private static readonly Dictionary<string, string[]> FileRegistered = new(StringComparer.Ordinal)
    {
        ["core/project-scope.json"] = ["{fixture-root}/proj", "{fixture-root}/bare"],
    };

    /// <summary>Every file that holds call vectors, found by their kind, relative to tests/vectors.</summary>
    public static IReadOnlyList<string> CallFiles()
    {
        var root = Root();
        return Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
            .Where(relative => Load(relative).GetProperty("vectors").EnumerateArray().Any(v => v.GetProperty("kind").GetString() == "call"))
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Writes the file's fixtures under <paramref name="fixture"/> and gives its calls.</summary>
    public static IEnumerable<VectorCall> Calls(string relative, HostFixture fixture)
    {
        var doc = Load(relative);
        foreach (var f in doc.GetProperty("fixtures").EnumerateArray())
        {
            // {fixture-root} in a fixture's content names the folder, as in an input (a commondir).
            fixture.Write(f.GetProperty("path").GetString()!, Subst(f.GetProperty("content").GetString()!, fixture));
        }

        return doc.GetProperty("vectors").EnumerateArray().Select(v =>
        {
            var input = v.GetProperty("input");
            var cwd = Subst(input.GetProperty("Cwd").GetString()!, fixture);
            var json = "{\"session_id\":\"vector\",\"tool_name\":\"" + JsonEncodedText.Encode(input.GetProperty("Tool").GetString()!) +
                "\",\"cwd\":\"" + JsonEncodedText.Encode(cwd) + "\",\"tool_input\":" + Subst(input.GetProperty("In").GetRawText(), fixture, json: true) + "}";
            return new VectorCall(v.GetProperty("id").GetString()!, json, cwd, v.GetProperty("expect").GetString()!)
            {
                Name = v.GetProperty("name").GetString()!,
                Service = ServiceField(v),
            };
        }).ToArray();
    }

    /// <summary>The core and the packs the file's remote-write vectors assume.</summary>
    public static RemoteWritePolicy Policy(string relative) => RemoteWritePolicy.FromList(FilePacks.GetValueOrDefault(relative, ""));

    /// <summary>The rules the service runs (<see cref="ServiceRules.Build"/>) with the file's packs and Projects, its state in <paramref name="dataRoot"/>.</summary>
    public static VectorService Service(string relative, HostFixture fixture, string dataRoot)
    {
        var registered = FileRegistered.GetValueOrDefault(relative, []).Select(r => Subst(r, fixture)).ToArray();
        var access = new ProjectAccessRule(registered, fixture.Paths);
        var claims = new FileClaimStore(Path.Combine(dataRoot, "claims"));
        var rules = ServiceRules.Build(new ControlStore(dataRoot).Read, access, Policy(relative), _ => claims);
        return new VectorService(rules, new ProjectResolver(new ProjectLocator(fixture.Paths), registered, fixture.Paths, access.UnreadableRoot));
    }

    /// <summary>
    /// True when the whole service's annotated verdict is the one the vector states: it starts with
    /// <paramref name="service"/> when the vector has that field, and its first word is exactly
    /// <paramref name="expect"/> (<c>allow</c>, <c>ask</c> or <c>deny</c>) otherwise. A stated verdict
    /// whose first word is none of the three (an empty one included) is a mistake, never a match.
    /// </summary>
    public static bool ServiceGives(string whole, string expect, string? service) =>
        service is null
            ? whole.Split(' ')[0] == expect
            : service.Split(' ')[0] is "allow" or "ask" or "deny" && whole.StartsWith(service, StringComparison.Ordinal);

    /// <summary>The verdict on one call: <c>allow</c>, <c>ask</c> or <c>deny</c>, with the rules that gave it when <paramref name="annotate"/>.</summary>
    public static string Verdict(IReadOnlyList<IRule> rules, string json, ProjectResolver resolver, HostFixture fixture, bool annotate = false) =>
        Judge(rules, json, resolver, fixture, annotate).Text;

    /// <summary><see cref="Verdict"/>, with the reasons.</summary>
    public static VectorVerdict Judge(IReadOnlyList<IRule> rules, string json, ProjectResolver resolver, HostFixture fixture, bool annotate = false)
    {
        try
        {
            var payload = HookPayload.Parse(json, "PreToolUse");
            ProjectResolution resolution;
            try
            {
                resolution = resolver.Resolve(payload);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // A project.json the service cannot load (a bad mcp_servers value, for example): the
                // hook route answers HTTP 500 when enforcing and the shim exits 2, a refusal of every
                // call (Service.cs). Judged here as that enforcing answer.
                return new(annotate ? "deny by the project.json load (" + e.GetType().Name + ")" : "deny", e.GetType().Name);
            }

            var context = new HookContext(payload, fixture.Paths, new FixedSecretSource(new Dictionary<string, string>()), new RuleOptions(), resolution.Project, resolution.Problem);
            var result = new Dispatcher(rules, new NullAuditSink()).Evaluate(context);
            var got = result.Decision.ToString().ToLowerInvariant();
            return new(got == "none" ? "allow" : !annotate ? got : got + " by " + string.Join(",", result.Verdicts.Where(v => v.Decision != Decision.None).Select(v => v.RuleId)), result.Reasons);
        }
        catch (Exception e)
        {
            return new("exception: " + e.GetType().Name + ": " + e.Message, e.GetType().Name);
        }
    }

    /// <summary>The vector's optional <c>service</c> field: the start of the whole service's verdict, where it differs from its own rule's or to pin the rules that give it. A <c>null</c> is a mistake, read as empty.</summary>
    public static string? ServiceField(JsonElement vector) => vector.TryGetProperty("service", out var service) ? service.GetString() ?? "" : null;

    private static string Subst(string text, HostFixture fixture, bool json = false) =>
        text.Replace("{fixture-root}", json ? JsonEncodedText.Encode(fixture.HostRoot).ToString() : fixture.HostRoot, StringComparison.Ordinal);

    private static JsonElement Load(string relative)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root(), relative)));
        return doc.RootElement.Clone();
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "terroir.slnx")))
        {
            dir = dir.Parent;
        }

        return Path.Combine(dir!.FullName, "tests", "vectors");
    }
}
