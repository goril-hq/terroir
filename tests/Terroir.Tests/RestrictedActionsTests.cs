using System.Text.Json;
using Terroir.Core.Hooks;
using Terroir.Core.Projects;
using Terroir.Core.Rules;

namespace Terroir.Tests;

/// <summary>
/// R11's Project list (<c>restricted_actions</c> in autonomy-policy.json and client.json, D2): a known
/// name holds its rows at APPROVAL at most, the list only adds, and a name the guard does not know
/// makes the policy unreadable (core.project-access refuses every change until it is fixed).
/// </summary>
public sealed class RestrictedActionsTests : IDisposable
{
    private static readonly string[] Strictness = [AutonomyPolicy.Forbidden, AutonomyPolicy.Approval, AutonomyPolicy.Notify, AutonomyPolicy.Autonomous];

    private static readonly JsonDocumentOptions Options = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private readonly HostFixture _fixture = new("terroir-restricted-");

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public void Every_template_name_is_known()
    {
        var names = new List<string>();
        foreach (var file in new[] { "autonomy-policy.json", "client.json" })
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(CiScripts.RepoRoot(), "templates", ".agentic", file)), Options);
            names.AddRange(doc.RootElement.GetProperty("restricted_actions").EnumerateArray().Select(e => e.GetString()!));
        }

        Assert.NotEmpty(names);
        Assert.All(names, n => Assert.True(RestrictedActions.Fixed.Contains(n) || RestrictedActions.NotRecognisable.Contains(n), n));
    }

    [Fact]
    public void The_vocabulary_holds_the_approved_rows()
    {
        Assert.Equal([("R7", "push")], RestrictedActions.Extensions["push"]);
        Assert.Equal([("R7", "push")], RestrictedActions.Extensions["pull_request"]);
        Assert.Equal([("R7", "local")], RestrictedActions.Extensions["local_commit"]);
        Assert.Equal([("R7", "push"), ("R7", "local")], RestrictedActions.Extensions["history_rewrite"]);
        Assert.Equal([("R2", null), ("R3", null)], RestrictedActions.Extensions["board_write"]);
        Assert.Equal([("R8", null)], RestrictedActions.Extensions["check_in"]);
        Assert.Equal([("R8", null)], RestrictedActions.Extensions["merge"]);
        Assert.Equal([("R9", null), ("R10", null)], RestrictedActions.Extensions["deploy"]);
        Assert.Equal(8, RestrictedActions.Extensions.Count);
        Assert.Equal(3, RestrictedActions.Fixed.Count);
        Assert.Equal(10, RestrictedActions.NotRecognisable.Count);
        Assert.Empty(RestrictedActions.Fixed.Intersect(RestrictedActions.NotRecognisable));
        Assert.Empty(RestrictedActions.Extensions.Keys.Intersect(RestrictedActions.Fixed.Concat(RestrictedActions.NotRecognisable)));
    }

    [Fact]
    public void An_unknown_name_makes_the_policy_unreadable()
    {
        var set = RestrictedActions.Parse("""{ "restricted_actions": ["pushes", "push"] }""", null);

        Assert.Equal(["pushes"], set.Unknown);
        Assert.False(set.Readable);
        // No longer "every extension row": the known name holds its row, the unknown one holds none,
        // and core.project-access refuses every change instead.
        Assert.Equal([("R7", "push")], set.Held);

        var context = Context("u", """{ "matrix": {}, "restricted_actions": ["pushes"] }""");
        var rule = new ProjectAccessRule([], _fixture.Paths);
        var verdict = rule.Evaluate(context);
        Assert.Equal(Decision.Deny, verdict.Decision);
        Assert.Contains("unknown restricted_actions name", verdict.Reason);
        Assert.Contains("terroir doctor", verdict.Reason);
        Assert.DoesNotContain("pushes", verdict.Reason);

        // A read passes.
        Assert.Equal(Decision.None, rule.Evaluate(Context("u", null, command: "git status")).Decision);
    }

    [Fact]
    public void A_list_that_cannot_be_read_makes_the_policy_unreadable()
    {
        Assert.Equal(["autonomy-policy.json"], RestrictedActions.Parse("""{ "restricted_actions": "push" }""", null).Unreadable);
        Assert.Equal(["autonomy-policy.json"], RestrictedActions.Parse("""{ "restricted_actions": [1] }""", null).Unreadable);
        Assert.Equal(["client.json"], RestrictedActions.Parse(null, "{ not json").Unreadable);
        Assert.True(RestrictedActions.Parse(null, null).Readable);
        Assert.True(RestrictedActions.Parse("""{ "matrix": {} }""", """{ "restricted_actions": [] }""").Readable);
        Assert.True(RestrictedActions.Parse("""{ "restricted_actions": null }""", null).Readable);
    }

    [Fact]
    public void NotEnforced_lists_the_declared_names_no_call_shows()
    {
        var set = RestrictedActions.Parse(
            """{ "restricted_actions": ["security_policy_change", "payment_or_pricing_rule_change", "push"] }""",
            """{ "restricted_actions": ["runtime_start", "payment_or_pricing_rule_change"] }""");

        Assert.Equal(["payment_or_pricing_rule_change", "runtime_start"], set.NotEnforced);
        Assert.Empty(set.Unknown);
        Assert.True(set.Readable);
        Assert.Equal([("R7", "push")], set.Held);
    }

    [Fact]
    public void The_client_list_adds_to_the_Project_list()
    {
        var set = RestrictedActions.Parse("""{ "restricted_actions": ["push"] }""", """{ "restricted_actions": ["Board_Write"] }""");

        Assert.Equal([("R2", null), ("R3", null), ("R7", "push")], set.Held.OrderBy(h => h.Row, StringComparer.Ordinal));
    }

    // D2: the list only adds. For every row the guard reads, every level a Project may set and every
    // name of the vocabulary, the level with the name listed is never less strict than without it,
    // and a held row is never above APPROVAL.
    [Fact]
    public void The_list_never_lowers_a_level()
    {
        var rows = new (string Row, string? Part, string Key, string? Sub)[]
        {
            ("R2", null, "R2_create_board_tasks", null),
            ("R3", null, "R3_modify_existing_tasks", null),
            ("R7", "push", "R7_branch_commit_pr", "push_and_open_pr"),
            ("R7", "local", "R7_branch_commit_pr", "local_branch_and_commit"),
            ("R8", null, "R8_merge", null),
            ("R9", null, "R9_deploy_non_prod", null),
            ("R10", null, "R10_deploy_prod", null),
        };
        var names = RestrictedActions.Extensions.Keys.Concat(RestrictedActions.Fixed).Concat(RestrictedActions.NotRecognisable).ToArray();
        var n = 0;
        foreach (var (row, part, key, sub) in rows)
        {
            foreach (var level in Strictness)
            {
                var value = sub is null ? $"\"{level}\"" : $"{{ \"{sub}\": \"{level}\" }}";
                var matrix = $"\"matrix\": {{ \"{key}\": {value} }}";
                var without = MatrixRows.Level(Context("w" + n++, "{ " + matrix + " }"), row, part);
                foreach (var name in names)
                {
                    var with = MatrixRows.Level(Context("l" + n++, "{ " + matrix + $", \"restricted_actions\": [\"{name}\"] }}"), row, part);
                    Assert.True(Array.IndexOf(Strictness, with) <= Array.IndexOf(Strictness, without), $"{row} {part} {level} {name}: {with} is looser than {without}");
                    var held = RestrictedActions.Extensions.TryGetValue(name, out var holds) && holds.Contains((row, part));
                    Assert.Equal(held ? AutonomyPolicy.Stricter(without, AutonomyPolicy.Approval) : without, with);
                }
            }
        }

        // R8 FORBIDDEN with merge listed stays FORBIDDEN.
        Assert.Equal(AutonomyPolicy.Forbidden,
            MatrixRows.Level(Context("f", """{ "matrix": { "R8_merge": "FORBIDDEN" }, "restricted_actions": ["merge"] }"""), "R8"));
    }

    [Fact]
    public void The_set_follows_a_changed_file()
    {
        var before = RestrictedActions.For(Context("c", """{ "restricted_actions": ["push"] }"""));
        Assert.Equal([("R7", "push")], before.Held);

        _fixture.Write("c/.agentic/autonomy-policy.json", """{ "restricted_actions": ["merge", "deploy"] }""");
        var after = RestrictedActions.For(Context("c", null));

        Assert.Equal([("R8", null), ("R9", null), ("R10", null)], after.Held.OrderBy(h => h.Row.Length).ThenBy(h => h.Row, StringComparer.Ordinal));
    }

    [Fact]
    public void A_file_that_cannot_be_read_now_is_read_again_on_the_next_call()
    {
        Context("lock", """{ "restricted_actions": ["push"] }""");
        var file = Path.Combine(_fixture.Local, "lock", ".agentic", "autonomy-policy.json");

        RestrictedSet locked;
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            locked = RestrictedActions.For(Context("lock", null));
        }

        // Same file, same stamp: a failed read is not cached, so the next call reads it.
        var released = RestrictedActions.For(Context("lock", null));

        Assert.Equal(["autonomy-policy.json"], locked.Unreadable);
        Assert.False(locked.Readable);
        Assert.True(released.Readable);
        Assert.Equal([("R7", "push")], released.Held);
    }

    [Fact]
    public void The_policy_reason_names_both_files_and_every_cause()
    {
        _fixture.Write("cj/.agentic/client.json", "{ not json");
        var verdict = new ProjectAccessRule([], _fixture.Paths).Evaluate(Context("cj", null));

        Assert.Equal(Decision.Deny, verdict.Decision);
        Assert.Equal(ProjectAccessRule.PolicyReason, verdict.Reason);
        Assert.Contains("autonomy policy or client.json cannot be read", verdict.Reason);
        Assert.Contains("not JSON", verdict.Reason);
        Assert.Contains("unknown restricted_actions name", verdict.Reason);
        Assert.Contains("terroir doctor", verdict.Reason);
        Assert.DoesNotContain("cj", verdict.Reason);
        Assert.DoesNotContain(_fixture.Host("cj"), verdict.Reason);
    }

    // A Project folder under the fixture with the given autonomy policy (null keeps the file as it is),
    // and a hook call in it.
    private HookContext Context(string folder, string? autonomy, string command = "git push origin feature")
    {
        _fixture.Write(folder + "/.agentic/project.json", $$"""{ "project": { "id": "{{folder}}" } }""");
        if (autonomy is not null)
        {
            _fixture.Write(folder + "/.agentic/autonomy-policy.json", autonomy);
        }

        var cwd = _fixture.Host(folder);
        var json = "{\"session_id\":\"s\",\"tool_name\":\"Bash\",\"cwd\":" + JsonSerializer.Serialize(cwd) +
            ",\"tool_input\":{\"command\":" + JsonSerializer.Serialize(command) + "}}";
        return new HookContext(HookPayload.Parse(json, "PreToolUse"), _fixture.Paths, new FixedSecretSource(new Dictionary<string, string>()),
            new RuleOptions(), new ProjectLocator(_fixture.Paths).Find(cwd));
    }
}
