using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Terroir.Cli;
using Terroir.Core.Control;
using Terroir.Core.Platform;

namespace Terroir.Tests;

/// <summary>No route ships untagged: each declares its access tier, and the route set is the designed one.</summary>
public sealed class RouteTierTests
{
    // Tier 3 exists only where the nonce door does (the service install): elsewhere its routes are absent.
    [Theory]
    [InlineData(ServiceInstall.Manual)]
    [InlineData(ServiceInstall.Container)]
    [InlineData(ServiceInstall.Service)]
    public async Task Every_route_declares_a_tier(ServiceInstall install)
    {
        using var data = new TempDir();
        var vars = new Dictionary<string, string> { [DataRoot.OverrideVariable] = data.Path };
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        // The service install's door gets a folder of the test's own; the service manager calls are
        // no-ops when no manager started the process.
        var door = install == ServiceInstall.Service ? new NonceDoor(Path.Combine(data.Path, "nonce"), new FakeNonceFacts(), TimeProvider.System) : null;
        var app = Service.Build(new FakeHost(HostOs.Linux, "/home/someone", vars), new ServiceListen(null, $"http://127.0.0.1:{port}"), install, null, null, door);
        try
        {
            await app.StartAsync();
            var routes = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();

            // Keyed by method and pattern: GET, POST and DELETE /secrets are three routes.
            static string Key(RouteEndpoint r) =>
                $"{string.Join(",", r.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"])} {r.RoutePattern.RawText}";
            var tiers = routes.ToDictionary(Key, r => r.Metadata.GetOrderedMetadata<RouteTier>().Single().Tier);
            var doorOperations = routes
                .Where(r => r.Metadata.GetOrderedMetadata<DoorOperation>().Count > 0)
                .ToDictionary(Key, r => r.Metadata.GetOrderedMetadata<DoorOperation>().Single().Operation);

            var expected = new Dictionary<string, Tier>
            {
                ["GET /health"] = Tier.Local,
                ["POST /hook/{hookEvent}"] = Tier.Local,
                ["GET /control"] = Tier.Local,
                ["POST /control/{action}"] = Tier.Local,
                ["GET /access"] = Tier.Local,
                ["GET /path-map"] = Tier.Local,
            };
            var expectedDoor = new Dictionary<string, string>();
            if (install == ServiceInstall.Service)
            {
                expected["GET /audit"] = Tier.Elevated;
                expected["POST /secrets"] = Tier.Elevated;
                expected["DELETE /secrets"] = Tier.Elevated;
                expected["GET /secrets"] = Tier.Elevated;
                expectedDoor["GET /audit"] = "audit.read";
                expectedDoor["GET /control"] = "control.read";
                expectedDoor["GET /access"] = "access.check";
                expectedDoor["POST /secrets"] = "secret.set";
                expectedDoor["DELETE /secrets"] = "secret.remove";
                expectedDoor["GET /secrets"] = "secret.list";
            }

            Assert.Equal(expected.OrderBy(p => p.Key), tiers.OrderBy(p => p.Key));
            Assert.Equal(expectedDoor.OrderBy(p => p.Key), doorOperations.OrderBy(p => p.Key));
            Assert.All(routes.Where(r => r.Metadata.GetOrderedMetadata<RouteTier>().Single().Tier == Tier.Elevated),
                r => Assert.Single(r.Metadata.GetOrderedMetadata<DoorOperation>()));
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    [Fact]
    public void Only_the_service_install_takes_a_door()
    {
        using var data = new TempDir();
        var door = new NonceDoor(data.Path, new FakeNonceFacts(), TimeProvider.System);
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [DataRoot.OverrideVariable] = data.Path });

        Assert.Throws<ArgumentException>(() => Service.Build(host, new ServiceListen(null, "http://127.0.0.1:0"), ServiceInstall.Manual, null, null, door));
        Assert.Throws<ArgumentException>(() => Service.Build(host, new ServiceListen(null, "http://127.0.0.1:0"), ServiceInstall.Container, null, null, door));
    }
}

/// <summary>What a tier-1 (any local caller) answer may hold: no Project id, no path, no client name.</summary>
public sealed class LocalAnswerTests : IAsyncLifetime
{
    private const string Id = "example-id-xyz";
    private const string Other = "other-id-abc";
    private readonly TempDir _dir = new();
    private WebApplication? _app;
    private HttpClient? _client;
    private string _root = "";
    private string _transcripts = "";

    public async Task InitializeAsync()
    {
        _root = Path.Combine(_dir.Path, "proj-root-xyz");
        _transcripts = Path.Combine(_dir.Path, "transcripts-xyz");
        Directory.CreateDirectory(Path.Combine(_root, "sub"));
        Directory.CreateDirectory(_transcripts);
        _dir.Write("proj-root-xyz/.agentic/project.json", "{ \"project\": { \"id\": \"fresh-id\" } }");
        var data = Path.Combine(_dir.Path, "data");
        var control = new ControlStore(data);
        control.Change("kill", Id, null, "someone", "test");
        control.Change("revoke", Id, "github", "someone", "test");
        control.Change("revoke", Other, "tfvc", "someone", "test");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var vars = new Dictionary<string, string> { [DataRoot.OverrideVariable] = data };

        _app = Service.Build(new FakeHost(HostOs.Linux, "/home/someone", vars), new ServiceListen(null, $"http://127.0.0.1:{port}"), ServiceInstall.Manual, [_root], _transcripts);
        await _app.StartAsync();
        _client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }

        _dir.Dispose();
    }

    private async Task<(HttpStatusCode Status, string Body)> Get(string uri)
    {
        using var response = await _client!.GetAsync(uri);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<(HttpStatusCode Status, string Body)> Post(string uri, string json)
    {
        using var response = await _client!.PostAsync(uri, new StringContent(json, Encoding.UTF8, "application/json"));
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private Task<(HttpStatusCode Status, string Body)> Access(string path) => Get("/access?path=" + Uri.EscapeDataString(path));

    [Fact]
    public async Task Health_says_some_never_which_Project_and_counts_revocations()
    {
        var (status, body) = await Get("/health");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("\"kill\":\"some\"", body);
        Assert.Contains("\"revoked\":2", body);
        Assert.DoesNotContain(Id, body);
        Assert.DoesNotContain(Other, body);
    }

    [Fact]
    public async Task Control_with_a_project_answers_that_Project_only()
    {
        var (status, body) = await Get("/control?project=" + Id);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("\"killed\":true", body);
        Assert.Contains("github", body);
        Assert.DoesNotContain("tfvc", body);
        Assert.DoesNotContain(Other, body);
        Assert.DoesNotContain(Id, body);
    }

    [Fact]
    public async Task Control_without_a_project_is_refused_with_the_elevated_route()
    {
        var (status, body) = await Get("/control");

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Contains("terroir status", body);
        Assert.DoesNotContain(Id, body);
    }

    [Fact]
    public async Task Revoke_answers_the_changed_Project_only()
    {
        var (status, body) = await Post("/control/revoke", "{\"project\":\"fresh-id\",\"integration\":\"mcp:x\"}");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("mcp:x", body);
        Assert.DoesNotContain("github", body);
        Assert.DoesNotContain("tfvc", body);
        Assert.DoesNotContain("fresh-id", body);
        Assert.DoesNotContain(Id, body);
        Assert.DoesNotContain(Other, body);
    }

    [Fact]
    public async Task Kill_with_no_project_answers_all_and_with_a_project_that_Project_only()
    {
        var (_, one) = await Post("/control/kill", "{\"project\":\"fresh-id\"}");
        Assert.Contains("\"killed\":true", one);
        Assert.DoesNotContain("fresh-id", one);
        Assert.DoesNotContain(Id, one);

        var (_, all) = await Post("/control/kill", "{}");
        Assert.Equal("{\"kill\":\"all\"}", all);
    }

    [Fact]
    public async Task A_revoke_of_a_mistyped_pack_is_refused_with_the_reason()
    {
        var (status, body) = await Post("/control/revoke", "{\"project\":\"fresh-id\",\"integration\":\"githb\"}");

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("githb is not a pack (azure-devops, tfvc, github, gitlab) or mcp:<server>.", body);
        Assert.DoesNotContain("fresh-id", body);
        Assert.DoesNotContain("githb", (await Get("/control?project=fresh-id")).Body);
    }

    [Fact]
    public async Task A_revoke_stores_the_canonical_pack_name()
    {
        var (status, body) = await Post("/control/revoke", "{\"project\":\"fresh-id\",\"integration\":\"GitHub\"}");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("github", body);
        Assert.DoesNotContain("GitHub", body);
    }

    [Theory]
    [InlineData("kill", "{\"project\":\"unknown-id\"}")]
    [InlineData("revoke", "{\"project\":\"unknown-id\",\"integration\":\"github\"}")]
    public async Task A_kill_or_revoke_of_an_unknown_Project_is_refused_and_names_no_other_Project(string action, string json)
    {
        var (status, body) = await Post("/control/" + action, json);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("no registered Project has this id.", body);
        Assert.Contains("terroir kill with no --project always works", body);
        Assert.DoesNotContain("fresh-id", body);
        Assert.DoesNotContain(Id, body);
        Assert.DoesNotContain(Other, body);
        Assert.DoesNotContain("proj-root-xyz", body);
        Assert.Contains("\"killed\":false", (await Get("/control?project=unknown-id")).Body);
    }

    [Fact]
    public async Task A_kill_with_no_Project_is_never_refused()
    {
        var (status, body) = await Post("/control/kill", "{}");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("{\"kill\":\"all\"}", body);
    }

    [Fact]
    public async Task Access_holds_no_registered_path()
    {
        var (status, body) = await Get("/access");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.DoesNotContain(_root, body);
        Assert.DoesNotContain(_transcripts, body);
        Assert.DoesNotContain("proj-root-xyz", body);
        Assert.Contains("\"kind\":\"project\"", body);
        Assert.Contains("\"position\":0", body);
        Assert.Contains("\"canList\":true", body);
        Assert.Contains("\"kind\":\"transcripts\"", body);
    }

    [Theory]
    [InlineData(@"\\server\share")]
    [InlineData(@"\\?\C:\x")]
    [InlineData(@"\\.\pipe\x")]
    [InlineData("//server/share")]
    [InlineData(@"C:\root\..\other")]
    [InlineData("relative/path")]
    public async Task Access_path_refuses_what_is_not_provably_local_and_canonical(string path)
    {
        var (status, body) = await Access(path);

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Contains("terroir door access.check", body);
    }

    [Fact]
    public async Task Access_path_refuses_a_dotdot_that_normalises_back_inside_a_root_and_a_path_outside()
    {
        foreach (var path in new[] { Path.Combine(_root, "sub", "..", "sub"), _dir.Path, _root + "-sibling" })
        {
            var (status, body) = await Access(path);

            Assert.Equal(HttpStatusCode.Forbidden, status);
            Assert.Contains("terroir door access.check", body);
        }
    }

    [Fact]
    public async Task Access_path_refuses_an_alternate_data_stream_on_windows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var (status, _) = await Access(_root + ":stream");

        Assert.Equal(HttpStatusCode.Forbidden, status);
    }

    [Fact]
    public async Task Access_path_answers_for_a_folder_under_a_root_without_naming_it()
    {
        var (status, body) = await Access(Path.Combine(_root, "sub"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("\"canList\":true", body);
        Assert.DoesNotContain("proj-root-xyz", body);
        Assert.Equal(HttpStatusCode.OK, (await Access(_root)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Access(_transcripts)).Status);
    }

    // A link inside a root could point at a network share; the lexical checks pass, the walk refuses.
    [Fact]
    public async Task Access_path_refuses_a_link_inside_a_root()
    {
        var target = Path.Combine(_dir.Path, "link-target");
        Directory.CreateDirectory(target);
        var link = Path.Combine(_root, "linked");
        // A junction on Windows and a symlink on POSIX need no privilege: failing to make one is a failure.
        Assert.True(TryLink(link, target), "could not create the link");

        var (status, body) = await Access(link);
        var (belowStatus, _) = await Access(Path.Combine(link, "x"));

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Contains("terroir door access.check", body);
        Assert.Equal(HttpStatusCode.Forbidden, belowStatus);
        Assert.True(Service.HasLinkInPath(link));
        Assert.False(Service.HasLinkInPath(Path.Combine(_root, "sub")));
    }

    private static bool TryLink(string link, string target)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
                p.WaitForExit();
                return p.ExitCode == 0 && Directory.Exists(link);
            }

            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    [Fact]
    public async Task Path_map_with_no_map_configured_is_not_found()
    {
        var (status, _) = await Get("/path-map?host=" + Uri.EscapeDataString(@"D:\work"));

        Assert.Equal(HttpStatusCode.NotFound, status);
    }

    [Fact]
    public async Task No_local_answer_names_a_project_or_path()
    {
        var routes = _app!.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(r => r.Metadata.GetOrderedMetadata<RouteTier>().Single().Tier == Tier.Local
                && r.Metadata.GetMetadata<HttpMethodMetadata>() is { } m && m.HttpMethods.Contains("GET"))
            .Select(r => r.RoutePattern.RawText!)
            .OrderBy(r => r)
            .ToList();
        var samples = new Dictionary<string, string[]>
        {
            ["/health"] = ["/health"],
            ["/control"] = [$"/control?project={Id}", "/control"],
            ["/access"] = ["/access", "/access?path=" + Uri.EscapeDataString(_root), "/access?path=" + Uri.EscapeDataString(Path.Combine(_root, "sub")), "/access?path=" + Uri.EscapeDataString(_transcripts), "/access?path=" + Uri.EscapeDataString(_dir.Path)],
            ["/path-map"] = ["/path-map?host=" + Uri.EscapeDataString(@"D:\work")],
        };

        // A new local GET route must be added to the samples, so it is checked too.
        Assert.Equal(samples.Keys.OrderBy(k => k), routes);
        foreach (var uri in routes.SelectMany(r => samples[r]))
        {
            var (_, body) = await Get(uri);
            Assert.DoesNotContain(Id, body, StringComparison.Ordinal);
            Assert.DoesNotContain(Other, body, StringComparison.Ordinal);
            Assert.DoesNotContain(_root, body, StringComparison.Ordinal);
            Assert.DoesNotContain("proj-root-xyz", body, StringComparison.Ordinal);
            Assert.DoesNotContain(_transcripts, body, StringComparison.Ordinal);
            Assert.DoesNotContain(_dir.Path, body, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(@"C:\root\sub", true)]
    [InlineData(@"C:\root", true)]
    [InlineData(@"C:\rootx", false)]
    [InlineData(@"C:\root\..\other", false)]
    [InlineData(@"C:\root\sub\..\sub", false)]
    [InlineData(@"\\server\share\root", false)]
    [InlineData("//server/share/root", false)]
    [InlineData(@"\\?\C:\root", false)]
    [InlineData(@"C:\root:stream", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void InsideKnownRoots_is_fail_closed(string? path, bool expected)
    {
        if (!OperatingSystem.IsWindows())
        {
            // The inputs are Windows-shaped; this class of check is proven on the Windows run.
            Assert.False(Service.InsideKnownRoots(path!, [@"C:\root"], null));
            return;
        }

        Assert.Equal(expected, Service.InsideKnownRoots(path!, [@"C:\root"], null));
    }
}
