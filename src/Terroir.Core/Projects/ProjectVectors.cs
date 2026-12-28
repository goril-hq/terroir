using System.Text;
using System.Text.Json;
using Terroir.Core.Hooks;
using Terroir.Core.Rules;

namespace Terroir.Core.Projects;

/// <summary>One vector's outcome.</summary>
public sealed record VectorOutcome(string File, string Id, string Name, string Got, string Expect)
{
    public bool Ok => Got == Expect;
}

/// <summary>
/// Replays a Project's own vectors (format apdlc-vectors/1, layer project) against its
/// configuration, so a Project proves its rules on its own files: they name its client, so they stay
/// in the Project, never in the system repository. Rules that need the host's process list are host
/// rules (ADR 0011) and are reported as skipped.
/// </summary>
public static class ProjectVectors
{
    public static readonly string[] HostRules = ["stop-leftover-runtime"];

    /// <summary>The outcomes of one file; null when its rule is a host rule.</summary>
    public static List<VectorOutcome>? Run(string fileName, string json, ProjectContext project, IPathResolver paths)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var rule = root.GetProperty("rule").GetString() ?? "";
        if (HostRules.Contains(rule))
        {
            return null;
        }

        var claims = new Dictionary<string, Claim>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("fixtures", out var fixtures))
        {
            foreach (var f in fixtures.EnumerateArray().Where(f => f.GetProperty("path").GetString() == "{claims}"))
            {
                using var c = JsonDocument.Parse(f.GetProperty("content").GetString()!);
                foreach (var p in c.RootElement.EnumerateObject())
                {
                    var session = p.Value.TryGetProperty("session", out var s) ? s.GetString() ?? "" : "";
                    var detail = p.Value.TryGetProperty("detail", out var d) ? d.GetString() ?? "" : "";
                    claims[p.Name] = new Claim(p.Name, session, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, detail);
                }
            }
        }

        var outcomes = new List<VectorOutcome>();
        foreach (var v in root.GetProperty("vectors").EnumerateArray())
        {
            var input = v.GetProperty("input");
            var kind = v.GetProperty("kind").GetString() ?? "";
            var expect = v.GetProperty("expect");
            var want = expect.ValueKind == JsonValueKind.String ? expect.GetString()! : expect.GetRawText();
            string got;
            try
            {
                got = Evaluate(rule, kind, input, project, paths, claims);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                got = $"exception: {e.GetType().Name}: {e.Message}";
            }

            outcomes.Add(new VectorOutcome(fileName, v.GetProperty("id").GetString() ?? "", v.GetProperty("name").GetString() ?? "", got, want));
        }

        return outcomes;
    }

    private static string S(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string Evaluate(string rule, string kind, JsonElement input, ProjectContext project, IPathResolver paths, Dictionary<string, Claim> claims)
    {
        var claimsConfig = project.Config.Rules.Claims;
        switch (rule, kind)
        {
            case ("commit-message", "repo-kind"):
                return CommitMessageRule.RequiresCard(project, HostPath.Normalise(S(input, "Path"), null)) ? "card" : "any";

            case ("parallel", "edit-resource"):
                return ClaimsAnalysis.ResourceOf(claimsConfig!, HostPath.Normalise(S(input, "Path"), null), project.HostRoot).Resource ?? "";

            case ("parallel", "shell-resource"):
                return ClaimsAnalysis.Analyse(claimsConfig!, project.HostRoot, S(input, "Cmd"), CwdOf(input, project)).Resource ?? "";

            case ("parallel", "docs-commit"):
                var (problem, _) = ClaimsAnalysis.SharedRepositoryCheck(claimsConfig!, project.HostRoot, S(input, "Cmd"), CwdOf(input, project),
                    res => claims.GetValueOrDefault(res));
                return problem is null ? "ok" : "refuse";

            case ("written-text", "edit"):
            {
                var json = Payload(S(input, "Tool"), CwdOf(input, project), input.GetProperty("In").GetRawText());
                return Through(json, project, paths) == Decision.Deny ? "deny" : "allow";
            }

            // A payload as sent, through the dispatcher. "e2e" is the kind's name before 2026-12-27, still in Projects' own files.
            case ("written-text", "dispatch" or "e2e"):
                try
                {
                    return Through(S(input, "Json"), project, paths) == Decision.Deny ? "2" : "0";
                }
                catch (JsonException)
                {
                    return "2"; // an unreadable payload fails closed (ADR 0011)
                }

            default:
                return $"unknown rule or kind: {rule}/{kind}";
        }
    }

    private static string CwdOf(JsonElement input, ProjectContext project) => S(input, "Cwd") is { Length: > 0 } c ? c : project.HostRoot;

    private static Decision Through(string json, ProjectContext project, IPathResolver paths)
    {
        var payload = HookPayload.Parse(json, "PreToolUse");
        var context = new HookContext(payload, paths, new FixedSecretSource(new Dictionary<string, string>()), new RuleOptions(), project);
        return new Dispatcher([new WriteOnceRule(), new EmDashRule()], new NullAuditSink()).Evaluate(context).Decision;
    }

    private static string Payload(string tool, string cwd, string toolInputJson)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("session_id", "vector");
            w.WriteString("tool_name", tool);
            w.WriteString("cwd", cwd);
            w.WritePropertyName("tool_input");
            w.WriteRawValue(toolInputJson);
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
