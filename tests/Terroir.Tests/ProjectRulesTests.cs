using System.Text.Json;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Projects;
using Terroir.Core.Rules;

namespace Terroir.Tests;

/// <summary>
/// The project-layer rules on a neutral sample Project. A real Project proves its own rules with its
/// own vectors (<c>terroir vectors</c>), kept in that Project. These tests run on Windows paths.
/// </summary>
public sealed class ProjectRulesTests : IDisposable
{
    private const string Config = """
        // sample Project
        {
          "project": { "id": "sample", "root": "" },
          "packs": ["azure-devops"],
          "rules": {
            "write_once": ["^docs/[^/]+/sheets/[^/]+\\.md$"],
            "card_reference_repositories": ["^repos/app(-[^/]+)?(/.*)?$"],
            "claims": {
              "resources": [
                { "match": "^repos/(?<name>[^/]+)", "resource": "checkout-${name}" },
                { "match": "^docs/(?<p>[^/]+)/STATUS\\.md$", "resource": "status-${p}", "ttl_minutes": 120, "single_writer_file": true },
              ],
              "ask_resources": [ { "match": "^checkout-lib$", "reason": "shared library" } ],
              "shared_repositories": ["docs"],
              "text_resources": [ { "match": "repos[\\\\/](?<name>[\\w.-]+)", "resource": "checkout-${name}" } ],
              "launches": [ { "match": "\\bApp\\.exe\\b", "runtime_resource": "app-runtime", "reason": "starts the app" } ],
            },
          },
        }
        """;

    private readonly HostFixture _root = new();
    private readonly TempDir _data = new();
    private IPathResolver _paths => _root.Paths;
    private readonly ProjectContext _project;

    public ProjectRulesTests()
    {
        _root.Write(".agentic/project.json", Config);
        _project = new ProjectLocator(_paths).Find(_root.Host("repos", "app"))!;
    }

    public void Dispose()
    {
        _root.Dispose();
        _data.Dispose();
    }

    [Fact]
    public void The_project_is_found_from_a_folder_below_its_root()
    {
        Assert.NotNull(_project);
        Assert.Equal("sample", _project.Config.Id);
        Assert.Equal(HostPath.Normalise(_root.HostRoot, null), _project.HostRoot);
        Assert.Equal(["azure-devops"], _project.Config.Packs);
    }

    [Theory]
    [InlineData("/d/work/x/../y", null, @"D:\work\y")]
    [InlineData("y/z", @"D:\work", @"D:\work\y\z")]
    [InlineData(@"D:\work\", null, @"D:\work")]
    [InlineData("/home/someone/./x", null, "/home/someone/x")]
    public void Host_paths_are_normalised_without_the_file_system(string path, string? cwd, string expected) =>
        Assert.Equal(expected, HostPath.Normalise(path, cwd));

    [Fact]
    public void A_write_onto_an_existing_write_once_file_is_refused()
    {
        _root.Write("docs/a/sheets/s1.md", "applied");
        var existing = _root.Host("docs", "a", "sheets", "s1.md");
        var fresh = _root.Host("docs", "a", "sheets", "s2.md");

        Assert.Equal(Decision.Deny, Run(new WriteOnceRule(), "s", "Write", new() { ["file_path"] = existing, ["content"] = "x" }).Decision);
        Assert.Equal(Decision.None, Run(new WriteOnceRule(), "s", "Write", new() { ["file_path"] = fresh, ["content"] = "x" }).Decision);
        Assert.Equal(Decision.None, Run(new WriteOnceRule(), "s", "Edit", new() { ["file_path"] = existing, ["old_string"] = "a", ["new_string"] = "b" }).Decision);
    }

    [Fact]
    public void Card_reference_follows_the_repository()
    {
        Assert.True(CommitMessageRule.RequiresCard(_project, _root.Host("repos", "app-42")));
        Assert.False(CommitMessageRule.RequiresCard(_project, _root.Host("repos", "tools")));
    }

    [Fact]
    public void One_writer_per_checkout_another_session_is_asked_and_takes_over()
    {
        var rule = Claims();
        var file = _root.Host("repos", "app", "a.cs");

        Assert.Equal(Decision.None, Run(rule, "one", "Edit", new() { ["file_path"] = file }).Decision);
        var asked = Run(rule, "two", "Edit", new() { ["file_path"] = file });
        Assert.Equal(Decision.Ask, asked.Decision);
        Assert.Contains("checkout-app", asked.Reason);

        // Refused (the call never ran, so no PostToolUse): one still holds it, two is asked again.
        Assert.Equal(Decision.None, Run(rule, "one", "Edit", new() { ["file_path"] = file }).Decision);
        Assert.Equal(Decision.Ask, Run(rule, "two", "Edit", new() { ["file_path"] = file }).Decision);

        // Approved: the call ran (PostToolUse), so two holds it now; one is asked in turn.
        Run(rule, "two", "Edit", new() { ["file_path"] = file }, "PostToolUse");
        Assert.Equal(Decision.None, Run(rule, "two", "Edit", new() { ["file_path"] = file }).Decision);
        Assert.Equal(Decision.Ask, Run(rule, "one", "Edit", new() { ["file_path"] = file }).Decision);

        // Released at session end.
        Run(rule, "one", "", [], "SessionEnd");
        Run(rule, "two", "", [], "SessionEnd");
        Assert.Equal(Decision.None, Run(rule, "three", "Edit", new() { ["file_path"] = file }).Decision);
    }

    [Fact]
    public void A_shell_write_claims_the_checkout_it_names()
    {
        var rule = Claims();
        Run(rule, "one", "Bash", new() { ["command"] = "git -C repos/app commit -m x" });

        Assert.Equal(Decision.Ask, Run(rule, "two", "Bash", new() { ["command"] = "dotnet build repos/app/App.sln" }).Decision);
        Assert.Equal(Decision.None, Run(rule, "two", "Bash", new() { ["command"] = "git -C repos/app log -3" }).Decision);
    }

    [Fact]
    public void Shared_repositories_are_staged_and_committed_by_named_path()
    {
        var rule = Claims();

        Assert.Equal(Decision.Deny, Run(rule, "one", "Bash", new() { ["command"] = "git -C docs add -A" }).Decision);
        Assert.Equal(Decision.Deny, Run(rule, "one", "Bash", new() { ["command"] = "git -C docs add -- a/x.md && git -C docs commit -m x" }).Decision);
        Assert.Equal(Decision.None, Run(rule, "one", "Bash", new() { ["command"] = "git -C docs add -- a/STATUS.md && git -C docs commit -m x -- a/STATUS.md" }).Decision);
        Assert.Equal(Decision.Deny, Run(rule, "two", "Bash", new() { ["command"] = "git -C docs add -- a/STATUS.md" }).Decision);
    }

    [Fact]
    public void Asks_before_a_shared_library_write_and_an_application_start()
    {
        var rule = Claims();

        Assert.Equal(Decision.Ask, Run(rule, "one", "Edit", new() { ["file_path"] = _root.Host("repos", "lib", "a.cs") }).Decision);
        Assert.Equal(Decision.Ask, Run(rule, "one", "PowerShell", new() { ["command"] = @"Start-Process .\bin\App.exe" }).Decision);
    }

    [Fact]
    public void Outside_any_project_the_project_rules_say_nothing()
    {
        using var elsewhere = new HostFixture();
        var context = Context("one", "Edit", new() { ["file_path"] = elsewhere.Host("a.cs") }, "PreToolUse", cwd: elsewhere.HostRoot);

        Assert.Null(context.Project);
        Assert.Equal(Decision.None, Claims().Evaluate(context).Decision);
    }

    [Fact]
    public void A_call_another_rule_refuses_takes_no_claim()
    {
        // A commit without its card is refused by the commit rule: it must not hold the checkout
        // against the next session, whose commit is right.
        var claims = Claims();
        var both = new IRule[] { new CommitMessageRule(), claims };
        _root.Write("repos/app/.git/HEAD", "ref: refs/heads/main\n");

        var refused = new Dispatcher(both, new NullAuditSink()).Evaluate(Context("one", "Bash", new() { ["command"] = "git -C repos/app commit -m \"fix: no card\"" }, "PreToolUse", _root.HostRoot));
        var next = new Dispatcher(both, new NullAuditSink()).Evaluate(Context("two", "Bash", new() { ["command"] = "git -C repos/app commit -m \"fix: #4605 tidy\"" }, "PreToolUse", _root.HostRoot));

        Assert.Equal(Decision.Deny, refused.Decision);
        Assert.Equal(Decision.None, next.Decision);
        // and an allowed one does take it: the next session is asked
        Assert.Equal(Decision.Ask, Run(claims, "three", "Bash", new() { ["command"] = "git -C repos/app commit -m \"fix: #4605 more\"" }).Decision);
    }

    private ClaimsRule Claims()
    {
        var store = new FileClaimStore(Path.Combine(_data.Path, "claims"));
        return new ClaimsRule(_ => store);
    }

    [Fact]
    public void App_tools_defaults_to_refuse_and_reads_by_target()
    {
        Assert.Equal(AppToolsMode.Refuse, ProjectConfig.Parse("{}").AppTools);
        Assert.Equal(AppToolsMode.Refuse, ProjectConfig.Parse("""{ "app_tools": null }""").AppTools);
        Assert.Equal(AppToolsMode.Refuse, ProjectConfig.Parse("""{ "app_tools": "refuse" }""").AppTools);
        Assert.Equal(AppToolsMode.ByTarget, ProjectConfig.Parse("""{ "app_tools": "by-target" }""").AppTools);
    }

    [Theory]
    [InlineData("BY-TARGET", AppToolsMode.ByTarget)]
    [InlineData("By-Target", AppToolsMode.ByTarget)]
    [InlineData("Refuse", AppToolsMode.Refuse)]
    public void App_tools_matches_ignoring_case(string value, AppToolsMode mode) =>
        Assert.Equal(mode, ProjectConfig.Parse("{ \"app_tools\": \"" + value + "\" }").AppTools);

    [Theory]
    [InlineData("\"yes\"")]
    [InlineData("\"by target\"")]
    [InlineData("true")]
    [InlineData("1")]
    [InlineData("{}")]
    public void A_bad_app_tools_value_is_a_load_error(string value)
    {
        var e = Assert.Throws<FormatException>(() => ProjectConfig.Parse("{ \"app_tools\": " + value + " }"));
        Assert.Contains("app_tools", e.Message);
    }

    [Fact]
    public void Mcp_server_values_are_a_pack_read_only_or_an_app_profile()
    {
        var c = ProjectConfig.Parse("""
            { "mcp_servers": { "a": "azure-devops", "b": "read-only", "c": "app:publish", "d": "APP:Ui", "e": "GitHub" } }
            """);
        Assert.Equal(5, c.McpServers.Count);
        Assert.Equal("read-only", c.McpServers["b"]);
        Assert.Equal("app:publish", c.McpServers["c"]);
        foreach (var profile in AppProfile.All)
        {
            Assert.Equal("app:" + profile, ProjectConfig.Parse("{ \"mcp_servers\": { \"x\": \"app:" + profile + "\" } }").McpServers["x"]);
        }
    }

    [Theory]
    [InlineData("\"azure-devop\"")]
    [InlineData("\"app:nope\"")]
    [InlineData("\"app:\"")]
    [InlineData("\"\"")]
    [InlineData("null")]
    [InlineData("5")]
    [InlineData("true")]
    [InlineData("[]")]
    public void A_bad_mcp_server_value_is_a_load_error_naming_the_key_and_value(string value)
    {
        var e = Assert.Throws<FormatException>(() => ProjectConfig.Parse("{ \"mcp_servers\": { \"x-server\": " + value + " } }"));
        Assert.Contains("x-server", e.Message);
        Assert.Contains("mcp_servers", e.Message);
        if (value.StartsWith('"') && value.Length > 2)
        {
            Assert.Contains(value.Trim('"'), e.Message);
        }
    }

    [Fact]
    public void A_server_mapped_read_only_or_to_an_app_profile_matches_no_pack()
    {
        var servers = ProjectConfig.Parse("""{ "mcp_servers": { "docs": "read-only", "opaque": "app:publish" } }""").McpServers;
        var policy = RemoteWritePolicy.With(RemoteWritePolicy.KnownPacks.Values.ToArray());
        Assert.Null(policy.McpJudge("mcp__docs__write_thing", _ => "", servers));
        Assert.Null(policy.McpJudge("mcp__opaque__write_thing", _ => "", servers));
    }

    [Fact]
    public void A_bad_mcp_server_value_fails_the_project_lookup()
    {
        // The hook route turns this into HTTP 500 when enforcing (the shim exits 2): every call refused.
        _root.Write("bad/.agentic/project.json", """{ "project": { "id": "b" }, "mcp_servers": { "example": "writer" } }""");
        var e = Assert.Throws<FormatException>(() => new ProjectLocator(_paths).Find(_root.Host("bad")));
        Assert.Contains("example", e.Message);
    }

    [Theory]
    [InlineData("mcp__example__do_thing", "\"example\"", "mcp_servers")]
    [InlineData("mcp__plugin_github_github__get_me", "plugin_github_github", "enable the pack github")]
    [InlineData("FutureTool", "\"FutureTool\"", "built-in tool table")]
    [InlineData("mcp__example", "mcp__example", "mcp__<server>__<tool>")]
    [InlineData("mcp__scheduled-tasks__list_scheduled_tasks", "list_scheduled_tasks", "lists scheduled tasks")]
    public void Core_tools_refusals_name_what_was_seen_and_the_fix(string tool, string seen, string fix)
    {
        var verdict = Run(new ToolsRule(RemoteWritePolicy.Core), "s", tool, []);
        Assert.Equal(Decision.Deny, verdict.Decision);
        Assert.Contains(seen, verdict.Reason, StringComparison.Ordinal);
        Assert.Contains(fix, verdict.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Agent", "isolation", "remote", "isolation \"remote\"", "sessions-out")]
    [InlineData("mcp__terminal__open_terminal_tab", "cwd", "D:\\elsewhere", "\"D:\\elsewhere\"", "Drop cwd")]
    [InlineData("mcp__ccd_session__start_session", "workspace", "w", "the key workspace", "sessions-out")]
    public void Core_tools_refusals_of_an_input_name_what_was_seen(string tool, string key, string value, string seen, string fix)
    {
        var verdict = Run(new ToolsRule(RemoteWritePolicy.Core), "s", tool, new() { [key] = value });
        Assert.Equal(Decision.Deny, verdict.Decision);
        Assert.Contains(seen, verdict.Reason, StringComparison.Ordinal);
        Assert.Contains(fix, verdict.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/home/someone/example", "/home/someone/example/", Decision.None)]
    [InlineData("/home/someone/example", "/home/someone/Example", Decision.Deny)]
    [InlineData("C:\\Users\\someone\\example", "c:/users/someone/EXAMPLE/", Decision.None)]
    [InlineData("/Users/someone/src/example", "/Users/someone/src\\example", Decision.Deny)]
    [InlineData("/Users/someone/src/example/", "/Users/someone/src/example", Decision.None)]
    [InlineData("/Users/someone/src/example", "/Users/someone/src/example//", Decision.Deny)]
    [InlineData("D:\\", "D:", Decision.Deny)]
    [InlineData("D:\\", "d:/", Decision.None)]
    [InlineData("D:\\example", "D:example", Decision.Deny)]
    [InlineData("D:\\example", "\\example", Decision.Deny)]
    public void The_terminal_cwd_follows_the_host_path_rules(string hookCwd, string cwd, Decision expect)
    {
        var context = Context("s", "mcp__terminal__open_terminal_tab", new() { ["cwd"] = cwd }, "PreToolUse", hookCwd);
        var verdict = new Dispatcher([new ToolsRule(RemoteWritePolicy.Core)], new NullAuditSink()).Evaluate(context).Verdicts.Single();
        Assert.Equal(expect, verdict.Decision);
    }

    [Theory]
    [InlineData("""{ "cwd": "/home/someone/example", "cwd": "/home/someone/other" }""", Decision.Deny)]
    [InlineData("""{ "cwd": "/home/someone/other", "cwd": "/home/someone/example" }""", Decision.Deny)]
    [InlineData("""{ "cwd": "/home/someone/example", "CWD": "/home/someone/example" }""", Decision.None)]
    public void The_terminal_cwd_reads_every_key_that_matches(string input, Decision expect)
    {
        var json = "{\"session_id\":\"s\",\"tool_name\":\"mcp__terminal__open_terminal_tab\",\"cwd\":\"/home/someone/example\",\"tool_input\":" + input + "}";
        var context = new HookContext(HookPayload.Parse(json, "PreToolUse"), _paths, new FixedSecretSource(new Dictionary<string, string>()), new RuleOptions(), null);
        var verdict = new Dispatcher([new ToolsRule(RemoteWritePolicy.Core)], new NullAuditSink()).Evaluate(context).Verdicts.Single();
        Assert.Equal(expect, verdict.Decision);
    }

    [Fact]
    public void Core_tools_caps_a_long_name_in_a_reason()
    {
        var name = "Future" + new string('x', 5000);
        var verdict = Run(new ToolsRule(RemoteWritePolicy.Core), "s", name, []);
        Assert.Equal(Decision.Deny, verdict.Decision);
        Assert.DoesNotContain(name, verdict.Reason, StringComparison.Ordinal);
        Assert.Contains(AppTargets.Shown(name), verdict.Reason, StringComparison.Ordinal);
    }

    // Through the dispatcher, as the service runs rules: a rule's effects (claims) apply only there.
    private RuleVerdict Run(IRule rule, string session, string tool, Dictionary<string, string> input, string hookEvent = "PreToolUse") =>
        new Dispatcher([rule], new NullAuditSink()).Evaluate(Context(session, tool, input, hookEvent, _root.HostRoot)).Verdicts.Single();

    private HookContext Context(string session, string tool, Dictionary<string, string> input, string hookEvent, string cwd)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["session_id"] = session,
            ["tool_name"] = tool,
            ["cwd"] = cwd,
            ["tool_input"] = input,
        }, RwJson.Default.DictionaryStringObject);
        var payload = HookPayload.Parse(json, hookEvent);
        return new HookContext(payload, _paths, new FixedSecretSource(new Dictionary<string, string>()), new RuleOptions(),
            new ProjectLocator(_paths).Find(cwd));
    }
}
