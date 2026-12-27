using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Terroir.Cli;
using Terroir.Core.Platform;

namespace Terroir.Tests;

/// <summary>
/// <c>terroir serve --service</c>: the installed service takes its socket, data root and settings from
/// the per-OS layout and service.json (a set variable winning), and a hand-run <c>terroir serve</c>
/// binds TERROIR_PORT when TERROIR_LISTEN is not set. The service manager itself cannot be driven from
/// a test; its wiring is checked by building the service the way <c>--service</c> does.
/// </summary>
public sealed class ServeServiceTests : IAsyncLifetime
{
    private readonly TempDir _dir = new();
    private readonly string _socketDir = ServiceTestKit.NewSocketDir();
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
        try
        {
            Directory.Delete(_socketDir, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    private FakeHost LinuxWithConfig(string json, Dictionary<string, string>? extra = null)
    {
        var vars = new Dictionary<string, string> { [Program.ServiceConfigVariable] = _dir.Write("service.json", json) };
        foreach (var (k, v) in extra ?? [])
        {
            vars[k] = v;
        }

        return new FakeHost(HostOs.Linux, "/home/someone", vars);
    }

    [Fact]
    public void Service_startup_uses_the_layout_and_the_file()
    {
        var (listen, dataRoot, settings) = Program.ServiceStartup(LinuxWithConfig("""{ "port": 30001, "mode": "enforce" }"""));

        Assert.Equal("/run/terroir/terroir.sock", listen.SocketPath);
        Assert.Null(listen.TcpUrl);
        Assert.Equal("/var/lib/terroir", dataRoot);
        Assert.Equal("enforce", settings.Mode);
        Assert.Equal(30001, settings.Port);
    }

    [Fact]
    public void Socket_in_the_file_wins_over_the_layout()
    {
        var (listen, _, _) = Program.ServiceStartup(LinuxWithConfig("""{ "socket": "/srv/terroir/terroir.sock" }"""));

        Assert.Equal("/srv/terroir/terroir.sock", listen.SocketPath);
    }

    [Fact]
    public void Variables_win_over_the_file()
    {
        var host = LinuxWithConfig(
            """{ "mode": "shadow", "packs": ["github"], "socket": "/srv/terroir/terroir.sock" }""",
            new() { ["TERROIR_MODE"] = "enforce", ["TERROIR_SOCKET"] = "/tmp/a.sock", [DataRoot.OverrideVariable] = "/srv/data" });

        var (listen, dataRoot, settings) = Program.ServiceStartup(host);

        Assert.Equal("/tmp/a.sock", listen.SocketPath);
        Assert.Equal("/srv/data", dataRoot);
        Assert.Equal("enforce", settings.Mode);
        Assert.Equal(["github"], settings.Packs);
    }

    [Fact]
    public void A_missing_layout_service_file_means_the_defaults()
    {
        // Windows' layout follows ProgramData, which a test can point at an empty folder.
        var host = new FakeHost(HostOs.Windows, @"C:\Users\someone", new() { ["ProgramFiles"] = _dir.Path, ["ProgramData"] = _dir.Path });

        var (listen, _, settings) = Program.ServiceStartup(host);

        Assert.EndsWith(@"terroir\run\terroir.sock", listen.SocketPath);
        Assert.Equal("shadow", settings.Mode);
    }

    [Fact]
    public void The_windows_service_uses_the_program_data_layout_and_no_tcp()
    {
        var host = new FakeHost(HostOs.Windows, @"C:\Users\someone", new()
        {
            ["ProgramFiles"] = @"C:\Program Files",
            ["ProgramData"] = @"C:\ProgramData",
            [Program.ServiceConfigVariable] = _dir.Write("empty.json", "{}"),
        });

        var (listen, dataRoot, _) = Program.ServiceStartup(host);

        Assert.Equal(@"C:\ProgramData\terroir\run\terroir.sock", listen.SocketPath);
        Assert.Null(listen.TcpUrl);
        Assert.Equal(@"C:\ProgramData\terroir\data", dataRoot);
    }

    [Fact]
    public void A_bad_service_file_stops_startup_with_the_field_named()
    {
        var e = Assert.Throws<InvalidDataException>(() => Program.ServiceStartup(LinuxWithConfig("""{ "mode": "loud" }""")));

        Assert.Contains("mode", e.Message);
    }

    [Fact]
    public void Serve_service_with_a_bad_file_prints_one_line()
    {
        var output = new StringWriter();
        var error = new StringWriter();

        var code = Program.Run(["serve", "--service"], output, error, LinuxWithConfig("""{ "mode": "loud" }"""));

        Assert.Equal(Program.Found, code);
        Assert.Contains("mode must be", error.ToString());
        Assert.Single(error.ToString().Trim().Split('\n'));
    }

    [NotInContainerFact]
    public void A_hand_run_serve_refuses_every_interface_outside_the_container()
    {
        var error = new StringWriter();
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { ["TERROIR_LISTEN"] = "http://0.0.0.0:27613", [DataRoot.OverrideVariable] = "/nowhere" });

        var code = Program.Run(["serve"], new StringWriter(), error, host);

        Assert.Equal(Program.Found, code);
        Assert.Contains("TERROIR_LISTEN", error.ToString());
        Assert.Single(error.ToString().Trim().Split('\n'));
    }

    [Fact]
    public void Serve_refuses_an_unknown_option()
    {
        var output = new StringWriter();
        var error = new StringWriter();

        var code = Program.Run(["serve", "--daemon"], output, error, LinuxWithConfig("{}"));

        Assert.Equal(Program.Usage, code);
        Assert.Contains("--daemon", error.ToString());
    }

    [Fact]
    public void Serve_service_appears_in_help()
    {
        var output = new StringWriter();

        Program.Run(["help"], output, new StringWriter(), new FakeHost(HostOs.Linux, "/home/someone"));

        Assert.Contains("serve --service", output.ToString());
    }

    [Fact]
    public void The_settings_reach_the_service_as_its_variables()
    {
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { ["TERROIR_PATH_MAP"] = "kept" });
        var settings = ServiceSettings.Default with { Mode = "enforce", Packs = ["github", "tfvc"] };

        var service = Program.ServiceEnvironment(host, settings, "/var/lib/terroir");

        Assert.Equal(HostOs.Linux, service.Os);
        Assert.Equal("enforce", service.GetVariable(Service.ModeVariable));
        Assert.Equal("github,tfvc", service.GetVariable(Service.PacksVariable));
        Assert.Equal("/var/lib/terroir", service.GetVariable(DataRoot.OverrideVariable));
        Assert.Equal("kept", service.GetVariable("TERROIR_PATH_MAP"));
    }

    [Fact]
    public async Task The_service_build_answers_on_its_socket_with_the_file_mode()
    {
        var socket = Path.Combine(_socketDir, "terroir.sock");
        Assert.True(Service.SocketPathFits(socket, Service.SocketPathLimit), $"test socket path is {socket.Length} characters");
        var settings = ServiceSettings.Default with { Mode = "enforce", Packs = ["github"] };
        var host = Program.ServiceEnvironment(new FakeHost(HostOs.Linux, "/home/someone"), settings, Path.Combine(_dir.Path, "data"));

        var app = Service.Build(host, new ServiceListen(socket, null), ServiceInstall.Service);
        _apps.Add(app);
        await app.StartAsync();

        using var client = new HttpClient(new SocketsHttpHandler
        {
            ConnectCallback = async (_, token) =>
            {
                var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                await s.ConnectAsync(new UnixDomainSocketEndPoint(socket), token);
                return new NetworkStream(s, ownsSocket: true);
            },
        })
        { BaseAddress = new Uri("http://terroir") };
        var body = await client.GetStringAsync("/health");

        Assert.Contains("\"install\":\"service\"", body);
        Assert.Contains("\"transport\":\"socket\"", body);
        Assert.Contains("\"mode\":\"enforce\"", body);
        Assert.Contains("\"github\"", body);
    }

    // service.json through the start of the service to an answer: TERROIR_MODE replaces the global mode only.
    [Theory]
    [InlineData("enforce", "shadow", "{}")]
    [InlineData("shadow", "enforce", "core.em-dash")]
    public async Task A_mode_of_its_own_in_the_file_wins_over_TERROIR_MODE(string variable, string own, string expected)
    {
        var socket = Path.Combine(_socketDir, "terroir.sock");
        var root = Path.Combine(_dir.Path, "example");
        _dir.Write("example/.agentic/project.json", "{}");
        var file = Path.Combine(_dir.Path, "modes", "service.json");
        (ServiceSettings.Default with { Socket = socket }).WithProject(root).WithProjectMode(root, own).Save(file);
        var app = Program.WebApplicationFor(asService: true, new FakeHost(HostOs.Linux, _dir.Path, new()
        {
            [Program.ServiceConfigVariable] = file,
            [DataRoot.OverrideVariable] = Path.Combine(_dir.Path, "modes", "data"),
            [Service.ModeVariable] = variable,
        }));
        _apps.Add(app);
        await app.StartAsync();

        using var client = ServiceClient.Socket(socket);
        var payload = System.Text.Json.JsonSerializer.Serialize(new
        {
            session_id = "t",
            tool_name = "Edit",
            cwd = root,
            tool_input = new { file_path = Path.Combine(root, "x.md"), old_string = "a", new_string = "a " + (char)0x2014 },
        });
        var answer = await client.PostAsync("/hook/PreToolUse", payload);

        Assert.Contains($"\"mode\":\"{variable}\"", await client.GetAsync("/health"));
        Assert.Contains(expected, answer);
    }

    [Theory]
    [InlineData(null, null, "http://127.0.0.1:27613")]
    [InlineData(null, "30123", "http://127.0.0.1:30123")]
    [InlineData("http://0.0.0.0:27613", "30123", "http://0.0.0.0:27613")] // the container: TERROIR_LISTEN wins
    public void A_hand_run_serve_binds_terroir_port_unless_terroir_listen_is_set(string? listen, string? port, string expected)
    {
        var vars = new Dictionary<string, string>();
        if (listen is not null)
        {
            vars[Service.ListenVariable] = listen;
        }

        if (port is not null)
        {
            vars[Service.PortVariable] = port;
        }

        Assert.Equal(expected, Service.ManualListen(new FakeHost(HostOs.Linux, "/home/someone", vars)));
    }

    [Fact]
    public void A_bad_terroir_port_is_a_clear_error()
    {
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [Service.PortVariable] = "seventy" });

        var e = Assert.Throws<ArgumentException>(() => Service.ManualListen(host));

        Assert.Contains("TERROIR_PORT", e.Message);
    }

    [Fact]
    public async Task A_hand_run_serve_answers_on_terroir_port()
    {
        int port;
        using (var probe = new TcpListener(System.Net.IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        }

        var host = new FakeHost(HostOs.Linux, "/home/someone", new()
        {
            [Service.PortVariable] = port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            [DataRoot.OverrideVariable] = Path.Combine(_dir.Path, "data"),
        });

        var app = Service.Build(host, null, ServiceInstall.Manual);
        _apps.Add(app);
        await app.StartAsync();

        using var client = new HttpClient();
        Assert.Contains("\"status\":\"ok\"", await client.GetStringAsync($"http://127.0.0.1:{port}/health"));
    }

    // CTRL-08: a hook body past 8 MiB is refused before it is read whole; the curl shim fails closed.
    [Fact]
    public async Task A_hook_body_past_the_limit_answers_413_and_one_of_exactly_the_limit_is_read()
    {
        int port;
        using (var probe = new TcpListener(System.Net.IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        }

        var host = new FakeHost(HostOs.Linux, "/home/someone", new()
        {
            [Service.PortVariable] = port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            [DataRoot.OverrideVariable] = Path.Combine(_dir.Path, "data"),
        });
        var app = Service.Build(host, null, ServiceInstall.Manual);
        _apps.Add(app);
        await app.StartAsync();

        using var client = new HttpClient();
        // Expect: 100-continue, as curl sends for a large body: the refusal then comes before the body
        // does. Without it HttpClient sees an aborted connection, not the 413 (the server closes with the
        // body unread); the shim's `curl -T -` (chunked) gets a clean 413 either way and fails closed.
        client.DefaultRequestHeaders.ExpectContinue = true;
        var url = $"http://127.0.0.1:{port}/hook/PreToolUse";
        var over = new ByteArrayContent(new byte[Service.MaxHookBody + 1]);
        Assert.Equal(System.Net.HttpStatusCode.RequestEntityTooLarge, (await client.PostAsync(url, over)).StatusCode);

        // Exactly at the limit: a valid payload padded to 8 MiB, sent with its Content-Length, is read.
        const string head = "{\"session_id\":\"t\",\"tool_name\":\"Bash\",\"cwd\":\"/home/someone\",\"tool_input\":{\"command\":\"echo ";
        const string tail = "\"}}";
        var atLimit = Encoding.UTF8.GetBytes(head + new string('x', Service.MaxHookBody - head.Length - tail.Length) + tail);
        Assert.Equal(Service.MaxHookBody, atLimit.Length);
        var content = new ByteArrayContent(atLimit);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        Assert.Equal(System.Net.HttpStatusCode.OK, (await client.PostAsync(url, content)).StatusCode);
    }
}
