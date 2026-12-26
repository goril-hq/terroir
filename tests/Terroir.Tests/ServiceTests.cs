using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Terroir.Cli;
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

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
