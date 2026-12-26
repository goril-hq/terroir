using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Terroir.Cli;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Rules;

namespace Terroir.Tests;

/// <summary>
/// A hook call inside a registered Project the service cannot read: refused when it can change
/// something (with the script that grants access), passed when it only reads; a folder outside every
/// registered Project is judged by the core rules alone. An absent folder stands for an unreadable one.
/// </summary>
public sealed class ProjectAccessTests : IAsyncLifetime
{
    private readonly TempDir _dir = new();
    private readonly List<WebApplication> _apps = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var app in _apps)
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }

        _dir.Dispose();
    }

    private string Project => Path.Combine(_dir.Path, "proj");

    private string Sub => Path.Combine(Project, "sub");

    private async Task<string> Post(string mode, string payload, bool registered = true)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var host = new FakeHost(HostOs.Linux, "/home/someone", new()
        {
            [DataRoot.OverrideVariable] = Path.Combine(_dir.Path, "data" + mode),
            [Service.ModeVariable] = mode,
        });
        var app = Service.Build(host, new ServiceListen(null, $"http://127.0.0.1:{port}"), ServiceInstall.Manual, registered ? [Project] : []);
        _apps.Add(app);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        var response = await client.PostAsync("/hook/PreToolUse", new StringContent(payload, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private async Task<string> GetAccess(string? path)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [DataRoot.OverrideVariable] = Path.Combine(_dir.Path, "data-access") });
        var app = Service.Build(host, new ServiceListen(null, $"http://127.0.0.1:{port}"), ServiceInstall.Manual, [Project]);
        _apps.Add(app);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        var uri = path is null ? "/access" : "/access?path=" + Uri.EscapeDataString(path);
        using var response = await client.GetAsync(uri);
        var text = await response.Content.ReadAsStringAsync();
        return response.IsSuccessStatusCode ? text : throw new HttpRequestException(text, null, response.StatusCode);
    }

    // The grant scripts ask this before walking a Project's tree: when the service already reads the
    // root through the folder's own permissions, no entry is added (a large tree takes minutes).
    [Fact]
    public async Task Access_answers_for_a_given_folder_whether_the_service_can_list_it()
    {
        Directory.CreateDirectory(Project);
        File.WriteAllText(Path.Combine(Project, "a.txt"), "x");

        using var readable = JsonDocument.Parse(await GetAccess(Project));
        var entry = Assert.Single(readable.RootElement.EnumerateArray().ToList());
        Assert.Equal("project", entry.GetProperty("kind").GetString());
        Assert.Equal(0, entry.GetProperty("position").GetInt32());
        Assert.True(entry.GetProperty("canList").GetBoolean());
        Assert.False(entry.TryGetProperty("path", out _), "a local answer names no path");

        using var missing = JsonDocument.Parse(await GetAccess(Path.Combine(Project, "absent")));
        Assert.False(Assert.Single(missing.RootElement.EnumerateArray().ToList()).GetProperty("canList").GetBoolean());

        // A folder outside every registered root is not answered to a local caller (tier 1).
        var refused = await Assert.ThrowsAsync<HttpRequestException>(() => GetAccess(Path.Combine(_dir.Path, "absent")));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains("terroir door access.check", refused.Message);

        // Without a path, the registered Projects by position, no path.
        Assert.Equal("[{\"kind\":\"project\",\"position\":0,\"canList\":true}]", await GetAccess(null));
    }

    private static string Payload(string tool, string cwd, string input) =>
        JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["session_id"] = "t",
            ["tool_name"] = tool,
            ["cwd"] = cwd,
            ["tool_input"] = JsonDocument.Parse(input).RootElement,
        });

    private static string Touch => "{\"command\":\"touch a.txt\"}";

    [Fact]
    public async Task A_readable_registered_root_without_its_configuration_denies_a_change_and_passes_a_read()
    {
        Directory.CreateDirectory(Sub);
        File.WriteAllText(Path.Combine(Project, "a.txt"), "x");

        var change = await Post("enforce", Payload("Bash", Sub, Touch));
        var read = await Post("enforce", Payload("Bash", Sub, "{\"command\":\"git status\"}"));

        Assert.Contains("\"permissionDecision\":\"deny\"", change);
        Assert.Contains("whose configuration terroir cannot find (.agentic/project.json)", change);
        Assert.DoesNotContain("terroir cannot read this Project", change);
        Assert.Equal("{}", read);
    }

    [Fact]
    public async Task A_temp_worktree_of_a_registered_Project_is_judged_by_its_rules()
    {
        // The Project forbids rewriting its sheets; the same file through a worktree in another folder is refused too.
        _dir.Write("proj/.agentic/project.json", "{ \"project\": { \"id\": \"example\" }, \"rules\": { \"write_once\": [\"^repos/example/sheets/\"] } }");
        _dir.Write("proj/repos/example/.git/worktrees/wt/commondir", "../..\n");
        _dir.Write("wt/.git", "gitdir: " + Path.Combine(Project, "repos", "example", ".git", "worktrees", "wt") + "\n");
        var sheet = _dir.Write("wt/sheets/a.md", "applied\n");

        var body = await Post("enforce", Payload("Write", Path.Combine(_dir.Path, "wt"), JsonSerializer.Serialize(new { file_path = sheet, content = "x" })));

        Assert.Contains("\"permissionDecision\":\"deny\"", body);
        Assert.Contains("already exists", body);
    }

    [Fact]
    public async Task An_unreadable_registered_project_denies_a_bash_call_with_the_grant_hint()
    {
        var body = await Post("enforce", Payload("Bash", Sub, Touch));

        Assert.Contains("\"permissionDecision\":\"deny\"", body);
        Assert.Contains("terroir cannot read this Project, so no Project rule can judge this call", body);
    }

    [Fact]
    public async Task The_grant_hint_names_no_root_and_its_command_prints_the_grant_script()
    {
        var body = await Post("enforce", Payload("Bash", Sub, Touch));
        var reason = JsonDocument.Parse(body).RootElement.GetProperty("hookSpecificOutput").GetProperty("permissionDecisionReason").GetString()!;

        // A hook answer reaches the session and its transcript: the hint names the command with a
        // placeholder, never the registered root (terroir doctor names it to the user).
        Assert.DoesNotContain(Project, reason);
        Assert.Contains("terroir service script grant \"<the Project's root>\" and run it elevated", reason);
        Assert.Contains("terroir doctor names the Project", reason);
        var output = new StringWriter();
        var error = new StringWriter();
        var os = OperatingSystem.IsWindows() ? HostOs.Windows : HostOs.Linux;

        var code = Program.Run(["service", "script", "grant", Project], output, error, new FakeHost(os, "/home/someone"));

        Assert.True(code == Program.Ok, error.ToString());
        Assert.Contains(Project, output.ToString());
    }

    [Fact]
    public async Task An_unreadable_registered_project_denies_a_write_tool_call()
    {
        var body = await Post("enforce", Payload("Write", Sub, JsonSerializer.Serialize(new { file_path = Path.Combine(Sub, "a.txt"), content = "x" })));

        Assert.Contains("\"permissionDecision\":\"deny\"", body);
        Assert.Contains("service script grant", body);
    }

    [Fact]
    public async Task An_unreadable_registered_project_lets_a_read_pass()
    {
        var body = await Post("enforce", Payload("Read", Sub, JsonSerializer.Serialize(new { file_path = Path.Combine(Sub, "a.txt") })));

        Assert.DoesNotContain("deny", body);
    }

    [Fact]
    public async Task Shadow_mode_records_the_denial_and_answers_nothing()
    {
        var body = await Post("shadow", Payload("Bash", Sub, Touch));

        Assert.Equal("{}", body);
        var audit = Directory.GetFiles(Path.Combine(_dir.Path, "datashadow", "audit"), "audit-*.jsonl").Single();
        Assert.Contains("core.project-access:deny", File.ReadAllText(audit));
    }

    [Fact]
    public async Task A_registered_path_that_is_a_file_denies_with_the_grant_hint_not_an_error()
    {
        _dir.Write("proj", "not a folder");

        var body = await Post("enforce", Payload("Bash", Sub, Touch));

        Assert.Contains("\"permissionDecision\":\"deny\"", body);
        Assert.Contains("terroir cannot read this Project, so no Project rule can judge this call", body);
    }

    // The rule alone, on host paths as text: a resolver that maps every host path to one local
    // path, or to none (unreachable).
    private sealed class OnePath(string? local) : IPathResolver
    {
        public string? Resolve(string hostPath, string? baseHostDirectory) => local;
    }

    private static string? Unreadable(string root, string cwd, string? local = null) =>
        new ProjectAccessRule([root], new OnePath(local)).UnreadableRoot(cwd);

    [Fact]
    public void A_registered_path_that_is_a_file_is_unreadable()
    {
        var file = _dir.Write("a-file", "x");

        Assert.Equal(@"D:\w\example", Unreadable(@"D:\w\example", @"D:\w\example\src", file));
    }

    [Fact]
    public void A_registered_path_too_long_to_list_is_unreadable()
    {
        var tooLong = Path.Combine(_dir.Path, new string('a', 40000));

        Assert.Equal(@"D:\w\example", Unreadable(@"D:\w\example", @"D:\w\example\src", tooLong));
    }

    [Fact]
    public void A_readable_registered_path_is_not_reported()
    {
        Assert.Null(Unreadable(@"D:\w\example", @"D:\w\example\src", _dir.Path));
    }

    [Theory]
    [InlineData(@"d:\Work\Example", @"D:\work\example\src")]
    [InlineData(@"D:\work\example", @"d:\WORK\EXAMPLE")]
    [InlineData(@"D:\w\example\", @"D:\w\example\src")]
    [InlineData(@"D:\w\example\", @"D:\w\example")]
    [InlineData(@"D:\w\example", @"D:\w\example\a\..\b")]
    [InlineData("/d/w/example", @"D:\w\example\src")]
    [InlineData("/home/someone/example/", "/home/someone/example/src")]
    [InlineData("/home/someone/example", "/home/someone/example/a/../b")]
    public void A_cwd_inside_the_registered_root_is_judged(string root, string cwd)
    {
        Assert.Equal(root, Unreadable(root, cwd));
    }

    [Theory]
    [InlineData(@"D:\w\example", @"D:\w\example\src\..\..\other")]
    [InlineData(@"D:\w\example", @"D:\w\example\..\example-two")]
    [InlineData(@"D:\w\example\", @"D:\w\example-two\src")]
    [InlineData(@"D:\w\example", @"E:\w\example\src")]
    [InlineData("/home/someone/Example", "/home/someone/example/src")]
    [InlineData("/home/someone/example", "/home/someone/example/../other")]
    [InlineData("/home/someone/example", "/home/someone/examples")]
    public void A_cwd_outside_the_registered_root_is_not_judged(string root, string cwd)
    {
        Assert.Null(Unreadable(root, cwd));
    }

    [Fact]
    public async Task A_readable_registered_project_is_not_refused()
    {
        Directory.CreateDirectory(Sub);

        var body = await Post("enforce", Payload("Bash", Sub, Touch));

        Assert.DoesNotContain("service script grant", body);
    }

    [Fact]
    public async Task A_folder_outside_every_project_is_judged_by_core_rules_only()
    {
        var body = await Post("enforce", Payload("Bash", Path.Combine(_dir.Path, "elsewhere"), Touch));

        Assert.DoesNotContain("service script grant", body);
    }

    [Fact]
    public async Task A_sibling_with_the_same_prefix_is_not_inside_the_project()
    {
        var body = await Post("enforce", Payload("Bash", Project + "-two", Touch));

        Assert.DoesNotContain("service script grant", body);
    }

    [Fact]
    public async Task Without_registered_projects_nothing_changes()
    {
        var body = await Post("enforce", Payload("Bash", Sub, Touch), registered: false);

        Assert.DoesNotContain("service script grant", body);
    }

    [Fact]
    public void Service_config_adds_and_removes_a_project()
    {
        var file = Path.Combine(_dir.Path, "cfg", "service.json");
        var host = new FakeHost(HostOs.Linux, "/home/someone");

        Assert.Equal(0, Program.Run(["service", "config", "--file", file, "--add-project", "/w/p"], new StringWriter(), new StringWriter(), host));
        Assert.Equal(["/w/p"], ServiceSettings.Load(file).Projects);

        Assert.Equal(0, Program.Run(["service", "config", "--file", file, "--remove-project", "/w/p"], new StringWriter(), new StringWriter(), host));
        Assert.Empty(ServiceSettings.Load(file).Projects);
    }

    [Fact]
    public void Service_config_refuses_a_bad_invocation()
    {
        var host = new FakeHost(HostOs.Linux, "/home/someone");

        Assert.Equal(2, Program.Run(["service", "config", "--add-project", "/w/p"], new StringWriter(), new StringWriter(), host));
        Assert.Equal(2, Program.Run(["service"], new StringWriter(), new StringWriter(), host));
        Assert.Equal(2, Program.Run(["service", "nope"], new StringWriter(), new StringWriter(), host));
    }

    [Fact]
    public void Save_refuses_an_invalid_value_and_leaves_the_file_alone()
    {
        var file = _dir.Write("service.json", "{ \"port\": 30001 }");

        Assert.Throws<InvalidDataException>(() => (ServiceSettings.Default with { Mode = "loud" }).Save(file));

        Assert.Equal("{ \"port\": 30001 }", File.ReadAllText(file));
    }

    [Fact]
    public void Save_replaces_the_file_and_leaves_no_temp_file()
    {
        var file = _dir.Write("service.json", "{ \"port\": 30001 }");

        (ServiceSettings.Default with { Port = 30002 }).Save(file);

        Assert.Equal(30002, ServiceSettings.Load(file).Port);
        Assert.Equal([file], Directory.GetFiles(_dir.Path));
    }
}
