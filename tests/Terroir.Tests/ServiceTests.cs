using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Terroir.Cli;
using Terroir.Core.Control;
using Terroir.Core.Platform;

namespace Terroir.Tests;

/// <summary>The service answers health, hooks and path-map requests over real HTTP on loopback.</summary>
public sealed class ServiceTests : IAsyncLifetime
{
    private static readonly string EmDash = ((char)0x2014).ToString();
    private readonly TempDir _data = new();
    private WebApplication? _shadow;
    private WebApplication? _enforce;
    private HttpClient? _shadowClient;
    private HttpClient? _enforceClient;

    public async Task InitializeAsync()
    {
        (_shadow, _shadowClient) = await Start(mode: null);
        (_enforce, _enforceClient) = await Start(mode: "enforce");
    }

    public async Task DisposeAsync()
    {
        foreach (var (app, client) in new[] { (_shadow, _shadowClient), (_enforce, _enforceClient) })
        {
            client?.Dispose();
            if (app is not null)
            {
                await app.StopAsync();
                await app.DisposeAsync();
            }
        }

        _data.Dispose();
    }

    private async Task<(WebApplication, HttpClient)> Start(string? mode)
    {
        var port = FreePort();
        var vars = new Dictionary<string, string>
        {
            [PathMap.Variable] = $@"D:\work={Path.GetTempPath().TrimEnd('/', '\\')}",
            [DataRoot.OverrideVariable] = Path.Combine(_data.Path, mode ?? "shadow"),
        };
        if (mode is not null)
        {
            vars[Service.ModeVariable] = mode;
            vars[Service.PacksVariable] = "azure-devops";
        }

        var app = Service.Build(new FakeHost(HostOs.Linux, "/home/someone", vars), $"http://127.0.0.1:{port}");
        await app.StartAsync();
        return (app, new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") });
    }

    private static string EmDashEdit() =>
        "{\"session_id\":\"t\",\"tool_name\":\"Edit\",\"cwd\":\"D:\\\\work\",\"tool_input\":{\"file_path\":\"D:\\\\work\\\\a.md\",\"old_string\":\"a\",\"new_string\":\"a " + EmDash + " secret-free text\"}}";

    [Fact]
    public async Task Health_reports_version_map_and_mode()
    {
        Assert.Contains("\"mode\":\"shadow\"", await _shadowClient!.GetStringAsync("/health"));
        Assert.Contains("\"mode\":\"enforce\"", await _enforceClient!.GetStringAsync("/health"));
    }

    [Fact]
    public async Task Shadow_mode_answers_nothing_but_audits_the_verdict()
    {
        var response = await _shadowClient!.PostAsync("/hook/PreToolUse", Json(EmDashEdit()));

        Assert.Equal("{}", await response.Content.ReadAsStringAsync());
        var audit = Directory.GetFiles(Path.Combine(_data.Path, "shadow", "audit"), "audit-*.jsonl").Single();
        var line = File.ReadAllLines(audit).Last();
        Assert.Contains("\"mode\":\"shadow\"", line);
        Assert.Contains("\"decision\":\"deny\"", line);
        Assert.Contains("core.em-dash:deny", line);
        Assert.DoesNotContain("secret-free text", line); // the input is hashed, never copied
    }

    [Fact]
    public async Task Enforce_mode_returns_the_deny()
    {
        var text = await (await _enforceClient!.PostAsync("/hook/PreToolUse", Json(EmDashEdit()))).Content.ReadAsStringAsync();

        Assert.Contains("\"permissionDecision\":\"deny\"", text);
        Assert.Contains("core.em-dash", text);
    }

    [Fact]
    public async Task Remote_writes_rule_runs_with_its_packs()
    {
        Assert.Contains("\"packs\":[\"azure-devops\"]", await _enforceClient!.GetStringAsync("/health"));
        var push = "{\"session_id\":\"t\",\"tool_name\":\"Bash\",\"cwd\":\"D:\\\\work\",\"tool_input\":{\"command\":\"git push origin main\"}}";
        var patch = "{\"session_id\":\"t\",\"tool_name\":\"PowerShell\",\"cwd\":\"D:\\\\work\",\"tool_input\":{\"command\":\"Invoke-RestMethod -Method Patch -Uri https://x.visualstudio.com/p/_apis/wit/workitems/1\"}}";

        Assert.Contains("core.remote-writes", await (await _enforceClient!.PostAsync("/hook/PreToolUse", Json(push))).Content.ReadAsStringAsync());
        Assert.Contains("PATCH, PUT or DELETE", await (await _enforceClient!.PostAsync("/hook/PreToolUse", Json(patch))).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_secret_registered_in_the_data_root_is_caught_through_the_hook_route()
    {
        // The service's own store: the data root this enforcing instance was started on.
        const string value = "example-secret-0001-qwzvbnmkdjfh";
        new Terroir.Core.Hooks.SecretStore(Path.Combine(_data.Path, "enforce")).Set("EXAMPLE_TOKEN", value);
        var payload = "{\"session_id\":\"t\",\"tool_name\":\"Bash\",\"cwd\":\"D:\\\\work\",\"tool_input\":{\"command\":\"cat notes.txt\"}," +
            "\"tool_response\":{\"stdout\":\"token=" + value + "\",\"stderr\":\"\"}}";

        var answer = await (await _enforceClient!.PostAsync("/hook/PostToolUse", Json(payload))).Content.ReadAsStringAsync();

        Assert.StartsWith("{\"decision\":\"block\",\"reason\":\"[core.secret-leak] SECRET LEAK: the value of EXAMPLE_TOKEN appeared", answer, StringComparison.Ordinal);
        Assert.DoesNotContain(value, answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_harmless_call_gets_no_decision_even_when_enforcing()
    {
        var payload = "{\"session_id\":\"t\",\"tool_name\":\"Bash\",\"cwd\":\"D:\\\\work\",\"tool_input\":{\"command\":\"ls\"}}";

        Assert.Equal("{}", await (await _enforceClient!.PostAsync("/hook/PreToolUse", Json(payload))).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_malformed_payload_is_an_error_so_the_shim_fails_closed()
    {
        var response = await _enforceClient!.PostAsync("/hook/PreToolUse", Json("{not json \"tok-value\""));
        var reason = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.StartsWith("unreadable hook payload", reason);
        Assert.DoesNotContain("tok-value", reason); // the reason, never the payload
    }

    [Fact]
    public async Task Path_map_reports_mapped_paths_and_refuses_unmapped_or_escaping_ones()
    {
        var mapped = await _shadowClient!.GetStringAsync("/path-map?host=" + Uri.EscapeDataString(@"D:\work"));
        Assert.Contains("\"kind\":\"directory\"", mapped);

        foreach (var host in new[] { @"E:\x", @"D:\work\..\..\etc\passwd", @"D:\work\sub\..\x", @"D:/work/./x" })
        {
            using var response = await _shadowClient!.GetAsync("/path-map?host=" + Uri.EscapeDataString(host));

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.DoesNotContain("passwd", await response.Content.ReadAsStringAsync());
        }
    }

    // ---- one Project in enforce, the rest in shadow (CTRL-06) -------------------------------------

    private sealed record Modes(WebApplication App, HttpClient Client, string Data) : IAsyncDisposable
    {
        public string LastAuditMode()
        {
            var line = File.ReadAllLines(Directory.GetFiles(Path.Combine(Data, "audit"), "audit-*.jsonl").Single()).Last();
            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.GetProperty("mode").GetString()!;
        }

        /// <summary>The answer to an edit that writes an em dash, and the mode its audit line gives.</summary>
        public async Task<(string Answer, string Mode)> Edit(string cwd, string file)
        {
            using var response = await Post(cwd, file);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadAsStringAsync(), LastAuditMode());
        }

        public Task<HttpResponseMessage> Post(string cwd, string file) =>
            Send("Edit", cwd, new() { ["file_path"] = file, ["old_string"] = "a", ["new_string"] = "a " + EmDash });

        public async Task<string> Bash(string cwd, string command)
        {
            using var response = await Send("Bash", cwd, new() { ["command"] = command });
            return await response.Content.ReadAsStringAsync();
        }

        private Task<HttpResponseMessage> Send(string tool, string cwd, Dictionary<string, string> input) =>
            Client.PostAsync("/hook/PreToolUse", Json(JsonSerializer.Serialize(new { session_id = "t", tool_name = tool, cwd, tool_input = input })));

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.StopAsync();
            await App.DisposeAsync();
        }
    }

    private async Task<Modes> StartModes(string global, string[] roots, Dictionary<string, string> modes)
    {
        var data = Path.Combine(_data.Path, "data-" + Guid.NewGuid().ToString("N"));
        var port = FreePort();
        var host = new FakeHost(OperatingSystem.IsWindows() ? HostOs.Windows : HostOs.Linux, "/home/someone", new()
        {
            [DataRoot.OverrideVariable] = data,
            [Service.ModeVariable] = global,
        });
        var app = Service.Build(host, new ServiceListen(null, $"http://127.0.0.1:{port}"), ServiceInstall.Manual, roots, projectModes: modes);
        await app.StartAsync();
        return new Modes(app, new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") }, data);
    }

    // A Project root with its own configuration; returns its path.
    private string Project(string name, string config = "{ \"project\": { \"id\": \"example\" } }")
    {
        _data.Write($"{name}/.agentic/project.json", config);
        return Path.Combine([_data.Path, .. name.Split('/')]);
    }

    private static void AssertDenied((string Answer, string Mode) call)
    {
        Assert.Contains("\"permissionDecision\":\"deny\"", call.Answer);
        Assert.Equal("enforce", call.Mode);
    }

    private static void AssertRecordedOnly((string Answer, string Mode) call) => Assert.Equal(("{}", "shadow"), call);

    [Fact]
    public async Task An_enforced_Project_is_enforced_while_the_rest_is_shadow()
    {
        var (a, b) = (Project("a"), Project("b"));
        var outside = Path.Combine(_data.Path, "outside");
        await using var service = await StartModes("shadow", [a, b], new() { [a] = "enforce" });

        AssertDenied(await service.Edit(a, Path.Combine(a, "x.md")));
        AssertRecordedOnly(await service.Edit(b, Path.Combine(b, "x.md")));
        AssertRecordedOnly(await service.Edit(outside, Path.Combine(outside, "x.md")));
    }

    [Fact]
    public async Task A_shadow_Project_under_global_enforce_answers_nothing()
    {
        var (a, b) = (Project("a"), Project("b"));
        var outside = Path.Combine(_data.Path, "outside");
        await using var service = await StartModes("enforce", [a, b], new() { [a] = "shadow" });

        AssertRecordedOnly(await service.Edit(a, Path.Combine(a, "x.md")));
        AssertDenied(await service.Edit(b, Path.Combine(b, "x.md")));
        AssertDenied(await service.Edit(outside, Path.Combine(outside, "x.md")));

        // The kill switch acts in shadow too.
        new ControlStore(service.Data).Change("kill", null, null, "someone", "test");
        var (answer, mode) = await service.Edit(a, Path.Combine(a, "x.md"));
        Assert.Contains("core.kill-switch", answer);
        Assert.Equal("shadow", mode);
    }

    [Fact]
    public async Task A_worktree_of_an_enforced_Project_is_enforced()
    {
        var a = Project("a");
        var wt = Path.Combine(_data.Path, "wt");
        _data.Write("a/repos/example/.git/HEAD", "ref: refs/heads/main\n");
        _data.Write("a/repos/example/.git/worktrees/wt/commondir", "../..\n");
        _data.Write("wt/.git", "gitdir: " + Path.Combine(a, "repos", "example", ".git", "worktrees", "wt") + "\n");
        await using var service = await StartModes("shadow", [a], new() { [a] = "enforce" });

        AssertDenied(await service.Edit(wt, Path.Combine(wt, "x.md")));
        AssertDenied(await service.Edit(Path.Combine(_data.Path, "outside"), Path.Combine(wt, "x.md")));
    }

    // The resolver finds two Projects and names none: the call still touches the enforced one.
    [Fact]
    public async Task An_edit_from_a_shadow_Project_into_an_enforced_one_is_enforced()
    {
        var (a, b) = (Project("a"), Project("b"));
        await using var service = await StartModes("shadow", [a, b], new() { [a] = "enforce" });

        AssertDenied(await service.Edit(b, Path.Combine(a, "x.md")));
        Assert.Contains("core.project-scope", await service.Bash(b, $"git -C '{a}' add x"));
        Assert.Equal("enforce", service.LastAuditMode());
    }

    // A project.json that cannot be parsed makes the resolver throw, on the working directory first.
    [Fact]
    public async Task A_broken_configuration_fails_closed_only_when_the_call_touches_an_enforced_Project()
    {
        var (a, b, broken) = (Project("a"), Project("b", "{ broken"), Project("c", "{ broken"));
        await using var service = await StartModes("shadow", [a, b, broken], new() { [a] = "enforce", [broken] = "enforce" });

        AssertRecordedOnly(await service.Edit(b, Path.Combine(b, "x.md")));
        using var into = await service.Post(b, Path.Combine(a, "x.md"));
        Assert.Equal(HttpStatusCode.InternalServerError, into.StatusCode);
        using var own = await service.Post(broken, Path.Combine(broken, "x.md"));
        Assert.Equal(HttpStatusCode.InternalServerError, own.StatusCode);
    }

    [Fact]
    public async Task The_most_specific_root_decides_when_roots_nest()
    {
        var (outer, inner, plain) = (Project("outer"), Project("outer/inner"), Project("outer/plain"));
        await using var service = await StartModes("shadow", [outer, inner, plain], new() { [outer] = "enforce", [inner] = "shadow" });

        AssertDenied(await service.Edit(outer, Path.Combine(outer, "x.md")));
        AssertRecordedOnly(await service.Edit(inner, Path.Combine(inner, "x.md")));
        AssertRecordedOnly(await service.Edit(plain, Path.Combine(plain, "x.md"))); // no mode of its own: the global one
        AssertDenied(await service.Edit(outer, Path.Combine(inner, "x.md"))); // two roots: the strictest
    }

    [Fact]
    public async Task The_most_specific_root_decides_whatever_the_registration_order()
    {
        var (outer, inner) = (Project("outer"), Project("outer/inner"));
        await using var service = await StartModes("shadow", [inner, outer], new() { [inner] = "enforce", [outer] = "shadow" });

        AssertDenied(await service.Edit(inner, Path.Combine(inner, "x.md")));
        AssertRecordedOnly(await service.Edit(outer, Path.Combine(outer, "x.md")));
    }

    [Fact]
    public async Task A_root_registered_under_two_spellings_has_the_strictest_mode()
    {
        var a = Project("a");
        await using var service = await StartModes("shadow", [a, a + Path.DirectorySeparatorChar], new() { [a] = "enforce" });

        AssertDenied(await service.Edit(a, Path.Combine(a, "x.md")));
    }

    // A folder link: a junction on Windows (no privilege needed), a symbolic link elsewhere.
    private string Link(string name, string target)
    {
        var link = Path.Combine(_data.Path, name);
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return link;
        }

        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target]) { RedirectStandardOutput = true, CreateNoWindow = true })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
        return link;
    }

    [Fact]
    public async Task An_enforced_Project_reached_through_a_link_is_enforced()
    {
        var (a, b) = (Project("a"), Project("b"));
        var link = Link("link", a);
        var plain = Link("plain", b);
        await using var service = await StartModes("shadow", [a, b], new() { [a] = "enforce" });

        AssertDenied(await service.Edit(link, Path.Combine(link, "x.md")));
        AssertDenied(await service.Edit(b, Path.Combine(link, "sub", "x.md"))); // not there yet
        AssertRecordedOnly(await service.Edit(plain, Path.Combine(plain, "x.md")));
    }

    // Outside every root by its text, the call has the global mode: where the link leads only tightens.
    [Fact]
    public async Task A_link_into_a_Project_in_shadow_does_not_loosen_global_enforce()
    {
        var (a, b) = (Project("a"), Project("b"));
        var link = Link("link", b);
        await using var service = await StartModes("enforce", [a, b], new() { [b] = "shadow" });

        AssertDenied(await service.Edit(link, Path.Combine(link, "x.md")));
        AssertRecordedOnly(await service.Edit(b, Path.Combine(b, "x.md")));
    }

    [Fact]
    public async Task A_root_registered_through_a_link_is_enforced_at_its_real_place()
    {
        var (a, b) = (Project("a"), Project("b"));
        var link = Link("link", a);
        await using var service = await StartModes("shadow", [link, b], new() { [link] = "enforce" });

        AssertDenied(await service.Edit(a, Path.Combine(a, "x.md")));
        AssertDenied(await service.Edit(b, Path.Combine(link, "x.md")));
        AssertRecordedOnly(await service.Edit(b, Path.Combine(b, "x.md")));
    }

    // The link leads below the worktree's top, so the .git file is seen from its real place only.
    [Fact]
    public async Task A_link_into_a_worktree_of_an_enforced_Project_is_enforced()
    {
        var a = Project("a");
        _data.Write("a/repos/example/.git/HEAD", "ref: refs/heads/main\n");
        _data.Write("a/repos/example/.git/worktrees/wt/commondir", "../..\n");
        _data.Write("wt/.git", "gitdir: " + Path.Combine(a, "repos", "example", ".git", "worktrees", "wt") + "\n");
        _data.Write("wt/src/a.cs", "");
        var link = Link("link", Path.Combine(_data.Path, "wt", "src"));
        await using var service = await StartModes("shadow", [a], new() { [a] = "enforce" });

        AssertDenied(await service.Edit(link, Path.Combine(link, "x.md")));
    }

    // Windows drops a trailing dot: the same folder.
    [WindowsFact]
    public async Task An_enforced_root_written_with_a_trailing_dot_is_enforced()
    {
        var (a, b) = (Project("a"), Project("b"));
        await using var service = await StartModes("shadow", [a, b], new() { [a] = "enforce" });

        AssertDenied(await service.Edit(b, a + @".\x.md"));
    }

    // docs/known-gaps.md, section 12: such a path is never opened.
    [WindowsFact]
    public async Task A_device_or_share_spelling_of_an_enforced_root_is_not_looked_up()
    {
        var (a, b) = (Project("a"), Project("b"));
        await using var service = await StartModes("shadow", [a, b], new() { [a] = "enforce" });

        AssertRecordedOnly(await service.Edit(b, @"\\?\" + a + @"\x.md"));
        AssertRecordedOnly(await service.Edit(b, "//?/" + a.Replace('\\', '/') + "/x.md"));
        AssertRecordedOnly(await service.Edit(b, @"\\localhost\" + a.Replace(':', '$') + @"\x.md"));
    }

    // docs/known-gaps.md: such a directory names no root, so the working directory decides.
    [Fact]
    public async Task A_directory_built_at_run_time_leaves_the_mode_to_the_working_directory()
    {
        var (a, b) = (Project("a"), Project("b"));
        await using var service = await StartModes("shadow", [a, b], new() { [a] = "enforce" });

        Assert.Equal("{}", await service.Bash(b, "git -C \"$D\" add x"));
        Assert.Contains("core.project-scope", await service.Bash(a, "git -C \"$D\" add x"));
    }

    [Theory]
    [InlineData("shadow", 1)]
    [InlineData("enforce", 2)]
    public async Task Health_counts_enforced_Projects(string global, int count)
    {
        var (a, b, c) = (Project("a"), Project("b"), Project("c"));
        await using var service = await StartModes(global, [a, b, c], new() { [a] = "enforce", [b] = "shadow" });

        var health = await service.Client.GetStringAsync("/health");

        Assert.Contains($"\"enforcedProjects\":{count}", health);
        Assert.Contains($"\"mode\":\"{global}\"", health);
        Assert.DoesNotContain(Path.GetFileName(_data.Path), health);
    }

    [Theory]
    [InlineData("--shadow-project /work/example")]
    [InlineData("--default-project /work/example")]
    [InlineData("--mode shadow")]
    public async Task A_session_that_switches_a_mode_is_asked(string flags)
    {
        var a = Project("a");
        await using var service = await StartModes("shadow", [a], new() { [a] = "enforce" });

        var answer = await service.Bash(a, "terroir service config --file /tmp/x.json " + flags);

        Assert.Contains("\"permissionDecision\":\"ask\"", answer);
        Assert.Contains("core.self-protection", answer);
    }

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
