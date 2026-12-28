using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Terroir.Cli;
using Terroir.Core.Platform;

namespace Terroir.Tests;

/// <summary>
/// The CLI reaches the service the way the hook does (design 2a): the socket when TERROIR_SOCKET is
/// set or the service's config file exists, and then never TCP; TCP on TERROIR_PORT otherwise. On a
/// service install the reading and tightening commands go through the service, and the loosening
/// ones write the control state directly, which needs elevation (design 3).
/// </summary>
public sealed class ServiceClientTests : IAsyncLifetime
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

        ServiceTestKit.MakeWritable(_dir.Path);
        _dir.Dispose();
        try
        {
            Directory.Delete(_socketDir, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    private string SocketPath()
    {
        Directory.CreateDirectory(_socketDir);
        var path = Path.Combine(_socketDir, "terroir.sock");
        Assert.True(Service.SocketPathFits(path, Service.SocketPathLimit), $"test socket path is {path.Length} characters");
        return path;
    }

    private async Task<WebApplication> Start(ServiceListen listen, ServiceInstall install, string dataRoot, NonceDoor? door = null)
    {
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [DataRoot.OverrideVariable] = dataRoot });
        var app = Service.Build(host, listen, install, null, null, door);
        _apps.Add(app);
        await app.StartAsync();
        return app;
    }

    private string ConfigFile() => _dir.Write("config/service.json", "{}");

    // The install's nonce folder is beside service.json: the door the service opens and the folder
    // terroir door writes in are the same one.
    private string NonceFolder() => Directory.CreateDirectory(Path.Combine(_dir.Path, "config", "nonce")).FullName;

    private NonceDoor Door() => new(NonceFolder(), new FakeNonceFacts(), TimeProvider.System);

    private static string Port(int port) => port.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static (int Code, string Output, string Error) Cli(IHostEnvironment host, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        DoorClient.ElevationOverride.Value ??= false;
        ControlOwner.Override.Value ??= (_, _) => { };
        ServiceTestKit.DoorAt(host);
        var code = Program.Run(args, output, error, host);
        return (code, output.ToString(), error.ToString());
    }

    [Fact]
    public async Task Client_prefers_the_socket()
    {
        var socket = SocketPath();
        var port = ServiceTestKit.FreePort();
        await Start(new ServiceListen(socket, null), ServiceInstall.Service, Path.Combine(_dir.Path, "a"));
        await Start(new ServiceListen(null, $"http://127.0.0.1:{Port(port)}"), ServiceInstall.Container, Path.Combine(_dir.Path, "b"));
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { ["TERROIR_SOCKET"] = socket, ["TERROIR_PORT"] = Port(port) });

        using var client = ServiceClient.Connect(host);
        var health = await client.GetAsync("/health");

        Assert.Equal(socket, client.SocketPath);
        Assert.Contains("\"install\":\"service\"", health);
    }

    [Fact]
    public async Task Client_falls_back_to_tcp_without_a_socket()
    {
        var port = ServiceTestKit.FreePort();
        await Start(new ServiceListen(null, $"http://127.0.0.1:{Port(port)}"), ServiceInstall.Container, Path.Combine(_dir.Path, "b"));
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { ["TERROIR_PORT"] = Port(port) });

        using var client = ServiceClient.Connect(host);
        var health = await client.GetAsync("/health");

        Assert.Null(client.SocketPath);
        Assert.Contains("\"install\":\"container\"", health);
    }

    [Fact]
    public async Task On_a_service_install_a_missing_socket_fails_and_tcp_sees_nothing()
    {
        // The service removed its socket on stop; a program squats the port.
        using var squatter = new FakeHttpService("""{"status":"ok","product":"terroir"}""");
        var host = new FakeHost(HostOs.Linux, "/home/someone", new()
        {
            [Program.ServiceConfigVariable] = ConfigFile(),
            ["TERROIR_SOCKET"] = Path.Combine(_socketDir, "gone.sock"),
            ["TERROIR_PORT"] = Port(squatter.Port),
        });

        using var client = ServiceClient.Connect(host);
        var e = await Assert.ThrowsAsync<ServiceUnavailableException>(() => client.GetAsync("/health"));

        Assert.Contains("socket", e.Message);
        Assert.Contains("never TCP", e.Message);
        Assert.Equal(0, squatter.Requests);
    }

    [Fact]
    public void On_a_service_install_the_client_takes_the_layout_socket()
    {
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [Program.ServiceConfigVariable] = ConfigFile() });

        using var client = ServiceClient.Connect(host);

        Assert.True(client.ServiceInstall);
        Assert.Equal("/run/terroir/terroir.sock", client.SocketPath);
    }

    [Fact]
    public void In_the_container_the_client_takes_the_port_the_service_listens_on()
    {
        // Compose publishes TERROIR_PORT on the host; inside, the service listens on TERROIR_LISTEN.
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { ["TERROIR_LISTEN"] = "http://0.0.0.0:27613", ["TERROIR_PORT"] = "30001" });

        using var client = ServiceClient.Connect(host);

        Assert.Equal(27613, client.Port);
    }

    [Fact]
    public void A_windows_host_without_program_data_is_no_service_install()
    {
        var host = new FakeHost(HostOs.Windows, @"C:\Users\someone", new() { ["TERROIR_PORT"] = "30001" });

        using var client = ServiceClient.Connect(host);

        Assert.False(client.ServiceInstall);
        Assert.Null(client.SocketPath);
        Assert.Equal(30001, client.Port);
    }

    [Fact]
    public async Task Kill_goes_through_the_service_on_a_service_install()
    {
        var socket = SocketPath();
        var serviceData = Path.Combine(_dir.Path, "service-data");
        var userData = Path.Combine(_dir.Path, "user-data");
        await Start(new ServiceListen(socket, null), ServiceInstall.Service, serviceData);
        var host = new FakeHost(HostOs.Linux, "/home/someone", new()
        {
            [Program.ServiceConfigVariable] = ConfigFile(),
            ["TERROIR_SOCKET"] = socket,
            [DataRoot.OverrideVariable] = userData,
        });

        var (code, output, error) = Cli(host, "kill", "--reason", "stop now");

        Assert.True(code == Program.Ok, $"exit {code}: {error}");
        Assert.Contains("kill switch: ON for every session", output);
        Assert.False(File.Exists(Path.Combine(userData, "control.json")), "the CLI wrote the control state itself");
        using var client = ServiceClient.Connect(host);
        Assert.Contains("\"killed\":true", await client.GetAsync("/control?project=example"));

        // Unelevated, the full state is not read: the tier-1 view, and a line saying what needs elevation.
        var unelevated = Cli(host, "control");
        Assert.Equal(Program.Ok, unelevated.Code);
        Assert.Contains("kill switch: ON for every session", unelevated.Output);
        Assert.DoesNotContain("(by user", unelevated.Output);
        Assert.Contains("run elevated", unelevated.Output);
    }

    [Fact]
    public async Task Revoke_goes_through_the_service_and_needs_a_project()
    {
        var socket = SocketPath();
        var serviceData = Path.Combine(_dir.Path, "service-data");
        await Start(new ServiceListen(socket, null), ServiceInstall.Service, serviceData);
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [Program.ServiceConfigVariable] = ConfigFile(), ["TERROIR_SOCKET"] = socket });

        var (code, output, error) = Cli(host, "revoke", "github", "--project", "example");

        Assert.True(code == Program.Ok, $"exit {code}: {error}");
        Assert.Contains("revoked: github for example", output);
        using var client = ServiceClient.Connect(host);
        var bad = await Assert.ThrowsAsync<ServiceUnavailableException>(() => client.PostAsync("/control/revoke", """{"integration":"github"}"""));
        Assert.Contains("400", bad.Message);
    }

    [Fact]
    public async Task A_kill_or_revoke_of_an_unknown_Project_prints_the_services_refusal_and_exits_1()
    {
        var socket = SocketPath();
        var serviceData = Path.Combine(_dir.Path, "service-data");
        _dir.Write("proj/.agentic/project.json", "{ \"project\": { \"id\": \"example\" } }");
        var app = Service.Build(new FakeHost(HostOs.Linux, "/home/someone", new() { [DataRoot.OverrideVariable] = serviceData }),
            new ServiceListen(socket, null), ServiceInstall.Service, [Path.Combine(_dir.Path, "proj")], null, null);
        _apps.Add(app);
        await app.StartAsync();
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [Program.ServiceConfigVariable] = ConfigFile(), ["TERROIR_SOCKET"] = socket });

        var killed = Cli(host, "kill", "--project", "exmaple");
        var revoked = Cli(host, "revoke", "github", "--project", "exmaple");
        var fine = Cli(host, "revoke", "GitHub", "--project", "Example");

        Assert.Equal(Program.Found, killed.Code);
        Assert.Contains("no registered Project has this id. terroir kill with no --project always works", killed.Error);
        Assert.Equal(Program.Found, revoked.Code);
        Assert.Contains("no registered Project has this id.", revoked.Error);
        Assert.True(fine.Code == Program.Ok, fine.Error);
        Assert.False(File.Exists(Path.Combine(serviceData, "control.json")) && File.ReadAllText(Path.Combine(serviceData, "control.json")).Contains("exmaple", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_service_has_no_loosening_endpoint()
    {
        var socket = SocketPath();
        await Start(new ServiceListen(socket, null), ServiceInstall.Service, Path.Combine(_dir.Path, "d"));
        using var client = ServiceClient.Connect(new FakeHost(HostOs.Linux, "/home/someone", new() { ["TERROIR_SOCKET"] = socket }));

        await client.PostAsync("/control/kill", "{}");
        foreach (var path in new[] { "/control/resume", "/control/restore", "/control" })
        {
            var e = await Assert.ThrowsAsync<ServiceUnavailableException>(() => client.PostAsync(path, "{}"));
            Assert.Matches("40[45]", e.Message);
        }

        Assert.Contains("\"killed\":true", await client.GetAsync("/control?project=example"));
    }

    [Fact]
    // The lines themselves are read through the door (NonceRouteTests); a plain client gets nothing.
    public async Task Audit_endpoint_refuses_a_caller_without_a_nonce()
    {
        var socket = SocketPath();
        var data = Path.Combine(_dir.Path, "d");
        Directory.CreateDirectory(Path.Combine(data, "audit"));
        File.WriteAllText(Path.Combine(data, "audit", "audit-2026-11-28.jsonl"),
            """{"at":"2026-11-28T11:00:00+00:00","session":"late","tool":"Edit"}""" + "\n");
        await Start(new ServiceListen(socket, null), ServiceInstall.Service, data, Door());
        using var client = ServiceClient.Connect(new FakeHost(HostOs.Linux, "/home/someone", new() { ["TERROIR_SOCKET"] = socket }));

        var e = await Assert.ThrowsAsync<ServiceUnavailableException>(() => client.GetAsync("/audit?since=2026-11-28T10:00:00Z"));

        Assert.Contains("403", e.Message);
        Assert.DoesNotContain("\"late\"", e.Message);
    }

    [Fact]
    public void Resume_without_rights_says_to_run_elevated()
    {
        var data = Path.Combine(_dir.Path, "service-data");
        new Terroir.Core.Control.ControlStore(data).Change("kill", null, null, "user", "test");
        ServiceTestKit.MakeReadOnly(data);
        var host = new FakeHost(HostOs.Linux, "/home/someone", new()
        {
            [Program.ServiceConfigVariable] = ConfigFile(),
            [DataRoot.OverrideVariable] = data,
        });

        var (code, _, error) = Cli(host, "resume");

        Assert.Equal(Program.Found, code);
        Assert.Contains("run this command elevated (it loosens the guard)", error);
    }

    [Fact]
    public void Resume_off_a_service_install_writes_directly_as_before()
    {
        var data = Path.Combine(_dir.Path, "user-data");
        new Terroir.Core.Control.ControlStore(data).Change("kill", null, null, "user", "test");
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [DataRoot.OverrideVariable] = data });

        var (code, output, _) = Cli(host, "resume");

        Assert.Equal(Program.Ok, code);
        Assert.Contains("kill switch: off for every session", output);
    }

    [Fact]
    public void A_corrupt_state_is_reported_by_resume_and_rewritten_by_kill()
    {
        var data = Path.Combine(_dir.Path, "user-data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "control.json"), "{ not json");
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [DataRoot.OverrideVariable] = data });

        var (code, _, error) = Cli(host, "resume");

        Assert.Equal(Program.Found, code);
        Assert.Contains("corrupt", error);

        var (killCode, output, killError) = Cli(host, "kill", "--reason", "stop");

        Assert.True(killCode == Program.Ok, killError);
        Assert.Contains("kill switch: ON for every session", output);
    }

    [Fact]
    public async Task Compare_reads_the_audit_through_the_service()
    {
        var socket = SocketPath();
        var data = Path.Combine(_dir.Path, "service-data");
        Directory.CreateDirectory(Path.Combine(data, "audit"));
        var at = DateTimeOffset.UtcNow.AddHours(-1).ToString("o", System.Globalization.CultureInfo.InvariantCulture);
        File.WriteAllText(Path.Combine(data, "audit", $"audit-{DateTimeOffset.UtcNow:yyyy-MM-dd}.jsonl"),
            $$"""{"at":"{{at}}","session":"s1","event":"PreToolUse","tool":"Read","cwd":"/w","inputSha256":"x","decision":"allow","rules":[]}""" + "\n");
        await Start(new ServiceListen(socket, null), ServiceInstall.Service, data, Door());
        var transcripts = Directory.CreateDirectory(Path.Combine(_dir.Path, "transcripts")).FullName;
        var host = new FakeHost(OperatingSystem.IsWindows() ? HostOs.Windows : HostOs.Linux, "/home/someone", new()
        {
            [Program.ServiceConfigVariable] = ConfigFile(),
            ["TERROIR_SOCKET"] = socket,
            [DataRoot.OverrideVariable] = Path.Combine(_dir.Path, "user-data"),
        });
        DoorClient.ElevationOverride.Value = true;

        var (code, output, error) = Cli(host, "compare", "--transcripts", transcripts);

        Assert.True(code == Program.Ok, $"exit {code}: {error}");
        Assert.Contains("1 audit events without a transcript call", output);
        Assert.Empty(Directory.GetFiles(NonceFolder()));
    }

    [Fact]
    public async Task Compare_unelevated_on_a_service_install_says_to_use_the_door_and_stops()
    {
        var socket = SocketPath();
        await Start(new ServiceListen(socket, null), ServiceInstall.Service, Path.Combine(_dir.Path, "service-data"), Door());
        var transcripts = Directory.CreateDirectory(Path.Combine(_dir.Path, "transcripts")).FullName;
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [Program.ServiceConfigVariable] = ConfigFile(), ["TERROIR_SOCKET"] = socket });
        DoorClient.ElevationOverride.Value = false;

        var (code, output, error) = Cli(host, "compare", "--transcripts", transcripts);

        Assert.Equal(Program.Found, code);
        Assert.Contains("terroir door", error);
        Assert.Contains("elevated", error);
        Assert.Empty(output);
        Assert.Empty(Directory.GetFiles(NonceFolder()));
    }

    [Fact]
    public void Compare_without_a_service_install_reads_the_audit_directly()
    {
        var data = Path.Combine(_dir.Path, "user-data");
        Directory.CreateDirectory(Path.Combine(data, "audit"));
        var at = DateTimeOffset.UtcNow.AddHours(-1).ToString("o", System.Globalization.CultureInfo.InvariantCulture);
        File.WriteAllText(Path.Combine(data, "audit", $"audit-{DateTimeOffset.UtcNow:yyyy-MM-dd}.jsonl"),
            $$"""{"at":"{{at}}","session":"s1","event":"PreToolUse","tool":"Read","cwd":"/w","inputSha256":"x","decision":"allow","rules":[]}""" + "\n");
        var transcripts = Directory.CreateDirectory(Path.Combine(_dir.Path, "transcripts")).FullName;
        var host = new FakeHost(OperatingSystem.IsWindows() ? HostOs.Windows : HostOs.Linux, "/home/someone", new() { [DataRoot.OverrideVariable] = data });
        DoorClient.ElevationOverride.Value = false;

        var (code, output, error) = Cli(host, "compare", "--transcripts", transcripts);

        Assert.True(code == Program.Ok, $"exit {code}: {error}");
        Assert.Contains("1 audit events without a transcript call", output);
    }

    [Fact]
    public async Task Status_elevated_reads_the_full_state_through_the_door()
    {
        var socket = SocketPath();
        await Start(new ServiceListen(socket, null), ServiceInstall.Service, Path.Combine(_dir.Path, "service-data"), Door());
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [Program.ServiceConfigVariable] = ConfigFile(), ["TERROIR_SOCKET"] = socket });
        Assert.Equal(Program.Ok, Cli(host, "kill", "--project", "example", "--by", "someone", "--reason", "test").Code);
        DoorClient.ElevationOverride.Value = true;

        var (code, output, error) = Cli(host, "status");

        Assert.True(code == Program.Ok, $"exit {code}: {error}");
        Assert.Contains("kill switch: ON for example (by someone", output);
        Assert.DoesNotContain("run elevated", output);
        Assert.Empty(Directory.GetFiles(NonceFolder()));
    }

    [Fact]
    public async Task Status_unelevated_asks_for_one_project_or_shows_the_tier_one_view()
    {
        var socket = SocketPath();
        await Start(new ServiceListen(socket, null), ServiceInstall.Service, Path.Combine(_dir.Path, "service-data"), Door());
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [Program.ServiceConfigVariable] = ConfigFile(), ["TERROIR_SOCKET"] = socket });
        Assert.Equal(Program.Ok, Cli(host, "kill", "--project", "example").Code);
        Assert.Equal(Program.Ok, Cli(host, "revoke", "github", "--project", "other").Code);
        DoorClient.ElevationOverride.Value = false;

        var all = Cli(host, "status");
        var one = Cli(host, "status", "--project", "example");

        Assert.Equal(Program.Ok, all.Code);
        Assert.Contains("kill switch: ON for some Projects", all.Output);
        Assert.Contains("1 revoked", all.Output);
        Assert.Contains("run elevated", all.Output);
        Assert.DoesNotContain("example", all.Output);
        Assert.Equal(Program.Ok, one.Code);
        Assert.Contains("kill switch: ON for example", one.Output);
    }

    private static (int Code, string Output, string Error) CliIn(IHostEnvironment host, string input, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        DoorClient.ElevationOverride.Value ??= false;
        ServiceTestKit.DoorAt(host);
        var code = Program.Run(args, new StringReader(input), output, error, host);
        return (code, output.ToString(), error.ToString());
    }

    [Fact]
    public async Task Door_secret_set_list_remove_go_through_the_door_on_a_service_install()
    {
        const string fake = "fake-secret-value-0123456789";
        var socket = SocketPath();
        var data = Path.Combine(_dir.Path, "service-data");
        await Start(new ServiceListen(socket, null), ServiceInstall.Service, data, Door());
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [Program.ServiceConfigVariable] = ConfigFile(), ["TERROIR_SOCKET"] = socket });
        DoorClient.ElevationOverride.Value = true;

        var set = CliIn(host, fake + "\r\n", "secret", "set", "FAKE_A_PAT");
        var list = Cli(host, "secret", "list");
        var door = Cli(host, "door", "secret.list");

        Assert.True(set.Code == Program.Ok, $"exit {set.Code}: {set.Error}");
        Assert.Equal(Program.Ok, list.Code);
        Assert.Contains("FAKE_A_PAT", list.Output);
        Assert.Equal(Program.Ok, door.Code);
        Assert.Contains("FAKE_A_PAT", door.Output);
        Assert.Equal(["FAKE_A_PAT"], new Terroir.Core.Hooks.SecretStore(data).Find("x " + fake + " y"));
        Assert.DoesNotContain(fake, set.Output + set.Error + list.Output + door.Output);
        Assert.Empty(Directory.GetFiles(NonceFolder()));

        var removed = Cli(host, "secret", "remove", "FAKE_A_PAT");
        var again = Cli(host, "secret", "remove", "FAKE_A_PAT");

        Assert.Equal(Program.Ok, removed.Code);
        Assert.Equal(Program.Found, again.Code);
        Assert.Equal(0, new Terroir.Core.Hooks.SecretStore(data).Count);
    }

    [Fact]
    public void Door_secret_set_unelevated_on_a_service_install_says_to_run_elevated_and_reads_nothing()
    {
        DoorClient.ElevationOverride.Value = false;
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [Program.ServiceConfigVariable] = ConfigFile() });

        var (code, output, error) = CliIn(host, "fake-secret-value-0123456789\n", "secret", "set", "FAKE_A_PAT");

        Assert.Equal(Program.Found, code);
        Assert.Contains("run elevated", error);
        Assert.DoesNotContain("fake-secret-value", output + error);
        Assert.Empty(Directory.GetFiles(NonceFolder()));
    }

    [Fact]
    public void Door_secret_set_takes_no_value_on_the_command_line()
    {
        DoorClient.ElevationOverride.Value = true;
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [Program.ServiceConfigVariable] = ConfigFile() });

        var door = Cli(host, "door", "secret.set", "--name", "FAKE_A_PAT");
        var extra = Cli(host, "secret", "set", "FAKE_A_PAT", "fake-secret-value-0123456789");

        Assert.Equal(Program.Usage, door.Code);
        Assert.Contains("terroir secret set", door.Error);
        Assert.Equal(Program.Usage, extra.Code);
        Assert.DoesNotContain("fake-secret-value", extra.Error);
    }

    [Fact]
    public void Door_secret_remove_checks_the_name_before_any_nonce_and_never_echoes_it()
    {
        const string typed = "ghp_fakevalue0123456789abcdefghijklmnop";
        DoorClient.ElevationOverride.Value = true;
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [Program.ServiceConfigVariable] = ConfigFile() });

        var bad = Cli(host, "door", "secret.remove", "--name", typed);
        var extra = Cli(host, "door", "secret.list", typed);

        Assert.Equal(Program.Usage, bad.Code);
        Assert.Equal(Program.Usage, extra.Code);
        Assert.DoesNotContain(typed, bad.Output + bad.Error + extra.Output + extra.Error);
        Assert.Empty(Directory.GetFiles(NonceFolder()));
    }

    [Fact]
    public void Door_unelevated_says_to_run_elevated()
    {
        DoorClient.ElevationOverride.Value = false;
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [Program.ServiceConfigVariable] = ConfigFile() });

        var (code, output, error) = Cli(host, "door", "audit.read", "--since", "2026-12-01");

        Assert.Equal(Program.Found, code);
        Assert.Contains("run elevated", error);
        Assert.Empty(output);
    }

    [Fact]
    public async Task Door_elevated_prints_the_answer_and_leaves_no_nonce_file()
    {
        var socket = SocketPath();
        var data = Path.Combine(_dir.Path, "service-data");
        Directory.CreateDirectory(Path.Combine(data, "audit"));
        File.WriteAllText(Path.Combine(data, "audit", "audit-2026-12-02.jsonl"), """{"at":"2026-12-02T11:00:00+00:00","session":"late","tool":"Edit"}""" + "\n");
        await Start(new ServiceListen(socket, null), ServiceInstall.Service, data, Door());
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [Program.ServiceConfigVariable] = ConfigFile(), ["TERROIR_SOCKET"] = socket });
        DoorClient.ElevationOverride.Value = true;

        var (code, output, error) = Cli(host, "door", "audit.read", "--since", "2026-12-01T00:00:00Z");

        Assert.True(code == Program.Ok, $"exit {code}: {error}");
        Assert.Contains("\"late\"", output);
        Assert.Empty(Directory.GetFiles(NonceFolder()));
    }

    [Fact]
    public async Task Door_access_check_sends_the_path_as_its_argument()
    {
        var socket = SocketPath();
        var folder = Directory.CreateDirectory(Path.Combine(_dir.Path, "example")).FullName;
        await Start(new ServiceListen(socket, null), ServiceInstall.Service, Path.Combine(_dir.Path, "service-data"), Door());
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [Program.ServiceConfigVariable] = ConfigFile(), ["TERROIR_SOCKET"] = socket });
        DoorClient.ElevationOverride.Value = true;

        var (code, output, error) = Cli(host, "door", "access.check", "--path", folder);

        Assert.True(code == Program.Ok, $"exit {code}: {error}");
        Assert.Contains("\"kind\":\"path\"", output);
        Assert.Contains("\"readable\":true", output);
    }

    [Fact]
    public async Task Door_without_the_nonce_folder_says_to_run_the_upgrade_script_and_creates_nothing()
    {
        var socket = SocketPath();
        await Start(new ServiceListen(socket, null), ServiceInstall.Service, Path.Combine(_dir.Path, "service-data"));
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [Program.ServiceConfigVariable] = ConfigFile(), ["TERROIR_SOCKET"] = socket });
        DoorClient.ElevationOverride.Value = true;

        var (code, _, error) = Cli(host, "door", "control.read");

        Assert.Equal(Program.Found, code);
        Assert.Contains("upgrade", error);
        Assert.False(Directory.Exists(Path.Combine(_dir.Path, "config", "nonce")), "terroir door created the nonce folder");
    }

    // A session sets TERROIR_SOCKET and TERROIR_SERVICE_CONFIG in the user's environment; an elevated
    // terminal inherits them. The elevated client must neither write a nonce in the decoy's folder
    // nor connect to the decoy's socket, where the session would replay the nonce.
    [Fact]
    public void The_elevated_door_client_ignores_a_socket_and_config_set_in_the_environment()
    {
        var decoyNonces = NonceFolder();
        var decoySocket = SocketPath();
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(decoySocket));
        listener.Listen();
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [Program.ServiceConfigVariable] = ConfigFile(), ["TERROIR_SOCKET"] = decoySocket });
        DoorClient.ElevationOverride.Value = true;
        DoorClient.TargetOverride.Value = null;
        var output = new StringWriter();
        var error = new StringWriter();

        var code = Program.Run(["door", "control.read"], output, error, host);

        Assert.Equal(Program.Found, code);
        Assert.Empty(Directory.GetFiles(decoyNonces));
        Assert.False(listener.Poll(0, SelectMode.SelectRead), "the elevated client connected to the socket named by TERROIR_SOCKET");
        Assert.DoesNotContain(decoySocket, error.ToString());
        Assert.Empty(output.ToString());
    }

    [Fact]
    public void The_door_target_comes_from_the_layout_whatever_the_environment()
    {
        DoorClient.TargetOverride.Value = null;
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [Program.ServiceConfigVariable] = "/tmp/decoy/service.json", ["TERROIR_SOCKET"] = "/tmp/decoy/terroir.sock" });

        var target = DoorClient.Target(host);

        Assert.NotNull(target);
        Assert.Equal("/etc/terroir/service.json", target.ConfigFile);
        Assert.Equal("/run/terroir/terroir.sock", target.SocketPath);
        Assert.Equal("/etc/terroir/nonce", target.NonceDir);
    }

    [Fact]
    public void The_door_client_writes_no_nonce_when_the_socket_is_not_safe()
    {
        var nonces = NonceFolder();
        var socket = SocketPath();
        var host = new FakeHost(HostOs.Linux, "/home/someone");
        DoorClient.ElevationOverride.Value = true;
        DoorClient.TargetOverride.Value = new DoorTarget(ConfigFile(), socket, () => $"the socket {socket} is a link");
        var output = new StringWriter();
        var error = new StringWriter();

        var code = Program.Run(["door", "control.read"], output, error, host);

        Assert.Equal(Program.Found, code);
        Assert.Contains("is a link", error.ToString());
        Assert.Contains("no nonce was written", error.ToString());
        Assert.Empty(Directory.GetFiles(nonces));
    }

    [Fact]
    public async Task The_socket_check_reads_a_real_socket_and_its_folder()
    {
        var socket = SocketPath();
        await Start(new ServiceListen(socket, null), ServiceInstall.Service, Path.Combine(_dir.Path, "service-data"));

        Assert.Contains("does not exist", SystemNonceFileFacts.SocketProblem(Path.Combine(_socketDir, "gone.sock"), 0));
        var real = SystemNonceFileFacts.SocketProblem(socket, OperatingSystem.IsWindows() ? null : SystemDoctorProbes.AccountUid(Environment.UserName));
        if (OperatingSystem.IsWindows())
        {
            // A Windows AF_UNIX socket is a reparse point of its own: not taken for a link. The test
            // folder is the user's own, so the owner check is what refuses it.
            Assert.NotNull(real);
            Assert.DoesNotContain("is a link", real);
            Assert.Contains("not owned by administrators", real);
            return;
        }

        // POSIX: the socket and its folder are this user's, standing in for the service account.
        File.SetUnixFileMode(_socketDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
        Assert.Null(SystemNonceFileFacts.SocketProblem(socket, SystemDoctorProbes.AccountUid(Environment.UserName)));
        Assert.Contains("not owned by the service account", SystemNonceFileFacts.SocketProblem(socket, 4242424));
        Assert.Contains("the service account is unknown", SystemNonceFileFacts.SocketProblem(socket, null));
        var link = Path.Combine(_socketDir, "link.sock");
        File.CreateSymbolicLink(link, socket);
        Assert.Contains("is a link", SystemNonceFileFacts.SocketProblem(link, SystemDoctorProbes.AccountUid(Environment.UserName)));
        File.SetUnixFileMode(_socketDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute);
        Assert.Contains("can be written by its group or others", SystemNonceFileFacts.SocketProblem(socket, SystemDoctorProbes.AccountUid(Environment.UserName)));
    }

    [Fact]
    public void A_failed_door_call_deletes_the_nonce_file_it_wrote_and_says_so()
    {
        // The service is down: the file was written, the call never arrived.
        var nonces = NonceFolder();
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [Program.ServiceConfigVariable] = ConfigFile(), ["TERROIR_SOCKET"] = Path.Combine(_socketDir, "gone.sock") });
        DoorClient.ElevationOverride.Value = true;

        var (code, _, error) = Cli(host, "door", "control.read");

        Assert.Equal(Program.Found, code);
        Assert.Contains("nonce file was deleted", error);
        Assert.Empty(Directory.GetFiles(nonces));
    }

    [Fact]
    public void The_nonce_file_is_written_for_its_owner_alone_whatever_the_umask()
    {
        // The door refuses a nonce a group or other can read; sudo's umask would leave 0644.
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var folder = Directory.CreateDirectory(Path.Combine(_dir.Path, "nonce-mode")).FullName;
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var file = Path.Combine(folder, new string('a', 64) + ".json");

        DoorClient.WriteNew(file, "{}"u8.ToArray());

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        var facts = new SystemNonceFileFacts();
        Assert.False(facts.UserCanRead(file));
        Assert.False(facts.UserCanWrite(file));
    }

    // POSIX: the client hands the file to the service account on its open descriptor. Unelevated, the
    // test can hand it only to its own uid (which stands for the service's); root runs hand it to any.
    [PosixFact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void The_nonce_file_is_handed_to_the_service_account()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir.Path, "nonce-owner")).FullName;
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var file = Path.Combine(folder, new string('b', 64) + ".json");
        var self = SystemDoctorProbes.AccountUid(Environment.UserName)!.Value;

        DoorClient.WriteNew(file, "{}"u8.ToArray(), owner: self);

        Assert.Equal(self, SystemNonceFileFacts.OwnerId(file));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        Assert.Equal("{}", File.ReadAllText(file));
    }

    [PosixUnprivilegedFact]
    public void A_nonce_file_that_cannot_be_handed_over_is_not_left_and_no_call_is_sent()
    {
        var nonces = NonceFolder();
        var socket = SocketPath();
        var self = SystemDoctorProbes.AccountUid(Environment.UserName)!.Value;
        DoorClient.ElevationOverride.Value = true;
        DoorClient.TargetOverride.Value = new DoorTarget(ConfigFile(), socket, () => null, ServiceUid: () => self + 1);
        var error = new StringWriter();

        var code = Program.Run(["door", "control.read"], new StringWriter(), error, new FakeHost(HostOs.Linux, "/home/someone"));

        Assert.Equal(Program.Found, code);
        Assert.Contains("cannot write the nonce file", error.ToString());
        Assert.Contains("service account", error.ToString());
        Assert.Empty(Directory.GetFiles(nonces));
    }

    [Fact]
    public void The_door_client_writes_no_nonce_when_the_service_account_is_unknown()
    {
        var nonces = NonceFolder();
        var socket = SocketPath();
        DoorClient.ElevationOverride.Value = true;
        DoorClient.TargetOverride.Value = new DoorTarget(ConfigFile(), socket, () => null, ServiceUid: () => null);
        var error = new StringWriter();

        var code = Program.Run(["door", "control.read"], new StringWriter(), error, new FakeHost(HostOs.Linux, "/home/someone"));

        Assert.Equal(Program.Found, code);
        Assert.Contains("service account is unknown", error.ToString());
        Assert.Contains("no nonce was written", error.ToString());
        Assert.Empty(Directory.GetFiles(nonces));
    }

    [Fact]
    public void The_layout_target_hands_the_nonce_file_to_the_service_or_to_administrators()
    {
        DoorClient.TargetOverride.Value = null;
        var linux = DoorClient.Target(new FakeHost(HostOs.Linux, "/home/someone"))!;
        var windows = DoorClient.Target(new FakeHost(HostOs.Windows, @"C:\Users\someone", new() { ["ProgramFiles"] = @"C:\Program Files", ["ProgramData"] = @"C:\ProgramData" }))!;

        Assert.NotNull(linux.ServiceUid);
        Assert.False(linux.AdministratorsOwn);
        Assert.Null(windows.ServiceUid);
        Assert.True(windows.AdministratorsOwn);
    }

    // Windows, unelevated: the file cannot be given to Administrators, so it is never created.
    [WindowsUnelevatedFact]
    [Trait("Category", "WindowsUnelevated")]
    public void An_unelevated_client_cannot_create_an_administrators_nonce_file()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir.Path, "nonce-admins")).FullName;
        var file = Path.Combine(folder, new string('c', 64) + ".json");

        var thrown = Record.Exception(() => DoorClient.WriteNew(file, "{}"u8.ToArray(), administratorsOwn: true));

        Assert.True(thrown is IOException or UnauthorizedAccessException or InvalidOperationException, thrown?.ToString() ?? "no exception");
        Assert.False(File.Exists(file));
    }

    // Windows, elevated: owner Administrators and the protected access list the door accepts.
    [WindowsElevatedFact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void An_elevated_client_creates_the_nonce_file_for_administrators_and_the_service()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir.Path, "nonce-admins")).FullName;
        var file = Path.Combine(folder, new string('d', 64) + ".json");

        DoorClient.WriteNew(file, "{}"u8.ToArray(), administratorsOwn: true);

        var security = new FileInfo(file).GetAccessControl();
        Assert.Equal("S-1-5-32-544", security.GetOwner(typeof(System.Security.Principal.SecurityIdentifier))!.Value);
        Assert.True(security.AreAccessRulesProtected);
        var rules = security.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier))
            .Cast<System.Security.AccessControl.FileSystemAccessRule>()
            .Select(r => $"{r.IdentityReference.Value}:{r.AccessControlType}:{(int)r.FileSystemRights}")
            .Order(StringComparer.Ordinal)
            .ToArray();
        // An Allow entry always carries Synchronize: the FileSystemAccessRule constructor adds it.
        Assert.Equal(
            new[] { $"S-1-5-18:Allow:{(int)System.Security.AccessControl.FileSystemRights.FullControl}", $"S-1-5-32-544:Allow:{(int)System.Security.AccessControl.FileSystemRights.FullControl}", $"{SystemNonceFileFacts.ServiceAccount}:Allow:{(int)(System.Security.AccessControl.FileSystemRights.Modify | System.Security.AccessControl.FileSystemRights.Synchronize)}" }.Order(StringComparer.Ordinal),
            rules);
        Assert.Equal("{}", File.ReadAllText(file));

        // The door's own checks on the file (the folder here is the test's, not the install's).
        Assert.Null(SystemNonceFileFacts.FileProblem(file));
    }

    // A libc or an fchown the native binary cannot bind: an IOException, which the client catches.
    [Fact]
    public void A_chown_that_cannot_bind_is_an_io_error()
    {
        Assert.IsType<IOException>(Record.Exception(() => DoorClient.Chown(() => throw new DllNotFoundException("libc"), 998)));
        Assert.IsType<IOException>(Record.Exception(() => DoorClient.Chown(() => throw new EntryPointNotFoundException("fchown"), 998)));
        Assert.IsType<IOException>(Record.Exception(() => DoorClient.Chown(() => -1, 998)));
        DoorClient.Chown(() => 0, 998);
    }

    // The same through the client: the file it created is deleted and nothing is sent.
    [PosixFact]
    public void A_nonce_file_whose_chown_cannot_bind_is_deleted_and_no_call_is_sent()
    {
        var nonces = NonceFolder();
        DoorClient.ElevationOverride.Value = true;
        DoorClient.TargetOverride.Value = new DoorTarget(ConfigFile(), SocketPath(), () => null, ServiceUid: () => 998);
        DoorClient.FchownOverride.Value = (_, _) => throw new EntryPointNotFoundException("fchown");
        var error = new StringWriter();
        try
        {
            var code = Program.Run(["door", "control.read"], new StringWriter(), error, new FakeHost(HostOs.Linux, "/home/someone"));

            Assert.Equal(Program.Found, code);
            Assert.Contains("cannot write the nonce file", error.ToString());
            Assert.Contains("fchown is not available", error.ToString());
            Assert.Empty(Directory.GetFiles(nonces));
        }
        finally
        {
            DoorClient.FchownOverride.Value = null;
        }
    }

    // Two services: the install's own socket (the layout's, through the door client's seam) and a
    // listener TERROIR_SOCKET names, as a session could set it. The kill switch and the control view
    // talk to the install only, and say TERROIR_SOCKET was ignored.
    private async Task<(FakeHost Host, string Installed, string Decoy)> InstallAndDecoy(string? serviceConfig, Dictionary<string, string>? extra = null)
    {
        var installed = SocketPath();
        var decoyDir = Directory.CreateDirectory(Path.Combine(_socketDir, "d")).FullName;
        var decoy = Path.Combine(decoyDir, "terroir.sock");
        await Start(new ServiceListen(installed, null), ServiceInstall.Service, Path.Combine(_dir.Path, "installed-data"), Door());
        await Start(new ServiceListen(decoy, null), ServiceInstall.Manual, Path.Combine(_dir.Path, "decoy-data"));
        var vars = new Dictionary<string, string>(extra ?? []) { ["TERROIR_SOCKET"] = decoy };
        if (serviceConfig is not null)
        {
            vars[Program.ServiceConfigVariable] = serviceConfig;
        }

        return (new FakeHost(HostOs.Linux, "/home/someone", vars), installed, decoy);
    }

    // The layout's install, through the door client's seam: set in the test's own flow (an AsyncLocal
    // set inside an awaited helper does not come back to its caller).
    private void AtTheInstall(string installed)
    {
        DoorClient.ElevationOverride.Value = false;
        DoorClient.TargetOverride.Value = new DoorTarget(ConfigFile(), installed, () => null);
    }

    private static (int Code, string Output, string Error) Run(IHostEnvironment host, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = Program.Run(args, output, error, host);
        return (code, output.ToString(), error.ToString());
    }

    [Theory]
    [InlineData("kill")]
    [InlineData("revoke")]
    public async Task The_kill_switch_talks_to_the_installed_socket_whatever_TERROIR_SOCKET_says(string action)
    {
        var (host, installed, decoy) = await InstallAndDecoy(ConfigFile());
        AtTheInstall(installed);
        string[] args = action == "kill" ? ["kill", "--project", "example"] : ["revoke", "github", "--project", "example"];

        var (code, _, error) = Run(host, args);

        Assert.True(code == Program.Ok, $"exit {code}: {error}");
        Assert.Contains($"TERROIR_SOCKET ({decoy}) is ignored", error);
        using var real = ServiceClient.Installed(installed);
        using var other = ServiceClient.Installed(decoy);
        var expected = action == "kill" ? "\"killed\":true" : "\"github\"";
        Assert.Contains(expected, await real.GetAsync("/control?project=example"));
        Assert.DoesNotContain(expected, await other.GetAsync("/control?project=example"));

        // The control view reads the same install.
        var view = Run(host, "status", "--project", "example");
        Assert.Equal(Program.Ok, view.Code);
        Assert.Contains($"TERROIR_SOCKET ({decoy}) is ignored", view.Error);
        Assert.Contains(action == "kill" ? "kill switch: ON for example" : "revoked: github for example", view.Output);
    }

    // TERROIR_SERVICE_CONFIG naming a missing file cannot turn a kill on an install into an error.
    [Fact]
    public async Task A_kill_on_an_install_ignores_a_service_config_variable_naming_a_missing_file()
    {
        var (host, installed, _) = await InstallAndDecoy(Path.Combine(_dir.Path, "no-such", "service.json"));
        AtTheInstall(installed);

        var (code, _, error) = Run(host, "kill", "--project", "example");

        Assert.True(code == Program.Ok, $"exit {code}: {error}");
        using var real = ServiceClient.Installed(installed);
        Assert.Contains("\"killed\":true", await real.GetAsync("/control?project=example"));
    }

    // A variable from before the rename refuses every command but these two on an install: a session
    // could set one in the user's environment, and it must not stop a kill.
    [Theory]
    [InlineData("kill")]
    [InlineData("revoke")]
    public async Task A_leftover_apdlc_variable_only_warns_when_the_kill_switch_acts_on_an_install(string action)
    {
        var (host, installed, decoy) = await InstallAndDecoy(ConfigFile(), Leftovers());
        AtTheInstall(installed);
        string[] args = action == "kill" ? ["kill", "--project", "example"] : ["revoke", "github", "--project", "example"];

        var (code, _, error) = Run(host, args);

        Assert.True(code == Program.Ok, $"exit {code}: {error}");
        Assert.Contains("terroir: warning: ", error);
        Assert.Contains("APDLC_DATA (now TERROIR_DATA), APDLC_SOCKET (now TERROIR_SOCKET)", error);
        Assert.DoesNotContain("value-never-printed", error);
        using var real = ServiceClient.Installed(installed);
        using var other = ServiceClient.Installed(decoy);
        var expected = action == "kill" ? "\"killed\":true" : "\"github\"";
        Assert.Contains(expected, await real.GetAsync("/control?project=example"));
        Assert.DoesNotContain(expected, await other.GetAsync("/control?project=example"));
    }

    [Theory]
    [InlineData("resume", "--project", "example")]
    [InlineData("restore", "github", "--project", "example")]
    [InlineData("status", "--project", "example")]
    [InlineData("control", "--project", "example")]
    public async Task A_leftover_apdlc_variable_refuses_the_other_control_commands_on_an_install(params string[] args)
    {
        var (host, installed, _) = await InstallAndDecoy(ConfigFile(), Leftovers());
        AtTheInstall(installed);

        var (code, output, error) = Run(host, args);

        Assert.Equal(Program.Usage, code);
        Assert.Contains("APDLC_DATA (now TERROIR_DATA)", error);
        Assert.DoesNotContain("warning", error);
        Assert.Empty(output);
    }

    [Theory]
    [InlineData("kill", "--project", "example")]
    [InlineData("revoke", "github", "--project", "example")]
    public void A_leftover_apdlc_variable_refuses_the_kill_switch_without_an_install(params string[] args)
    {
        var data = Path.Combine(_dir.Path, "local-data");
        var variables = Leftovers();
        variables[DataRoot.OverrideVariable] = data;
        DoorClient.TargetOverride.Value = new DoorTarget(Path.Combine(_dir.Path, "no-install", "service.json"), Path.Combine(_dir.Path, "none.sock"), () => null);

        var (code, output, error) = Run(new FakeHost(HostOs.Linux, "/home/someone", variables), args);

        Assert.Equal(Program.Usage, code);
        Assert.Contains("APDLC_DATA (now TERROIR_DATA)", error);
        Assert.DoesNotContain("warning", error);
        Assert.Empty(output);
        Assert.False(Directory.Exists(data));
    }

    private static Dictionary<string, string> Leftovers() =>
        new() { ["APDLC_DATA"] = "value-never-printed", ["APDLC_SOCKET"] = "value-never-printed" };

    // Elevated, doctor's service lines come from the install too; unelevated it reports the hooks' path.
    [Fact]
    public async Task Elevated_doctor_probes_the_installed_socket_not_TERROIR_SOCKET()
    {
        var (host, installed, decoy) = await InstallAndDecoy(ConfigFile());
        AtTheInstall(installed);

        var elevated = new StringWriter();
        Terroir.Cli.Doctor.Run(elevated, host, new FakeDoctorProbes { Elevated = true });
        var unelevated = new StringWriter();
        Terroir.Cli.Doctor.Run(unelevated, host, new FakeDoctorProbes { Elevated = false });

        Assert.Contains($"TERROIR_SOCKET ({decoy}) is ignored", elevated.ToString());
        Assert.Contains($"socket {installed}", elevated.ToString());
        Assert.Contains("install service", elevated.ToString());
        Assert.Contains($"socket {decoy}", unelevated.ToString());
        Assert.DoesNotContain("is ignored", unelevated.ToString());
    }

    [Fact]
    public async Task A_refused_door_call_prints_the_doors_result_in_full()
    {
        var socket = SocketPath();
        var door = new NonceDoor(NonceFolder(), new FakeNonceFacts { Owned = false }, TimeProvider.System);
        await Start(new ServiceListen(socket, null), ServiceInstall.Service, Path.Combine(_dir.Path, "service-data"), door);
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [Program.ServiceConfigVariable] = ConfigFile(), ["TERROIR_SOCKET"] = socket });
        DoorClient.ElevationOverride.Value = true;

        var (code, _, error) = Cli(host, "door", "control.read");

        Assert.Equal(Program.Found, code);
        Assert.Contains("HTTP 403", error);
        Assert.Contains("(nonce door: untrusted)", error);
        Assert.Empty(Directory.GetFiles(NonceFolder()));
    }

    [Fact]
    public async Task An_elevated_status_whose_door_does_not_open_falls_back_to_the_tier_one_view()
    {
        var socket = SocketPath();
        await Start(new ServiceListen(socket, null), ServiceInstall.Service, Path.Combine(_dir.Path, "service-data"));
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [Program.ServiceConfigVariable] = ConfigFile(), ["TERROIR_SOCKET"] = socket });
        DoorClient.ElevationOverride.Value = true;

        var (code, output, error) = Cli(host, "status");

        Assert.Equal(Program.Ok, code);
        Assert.Contains("kill switch: off", output);
        Assert.Contains("tier-1 view", output);
        Assert.Contains("upgrade", error);
    }

    [Fact]
    public async Task An_unknown_door_operation_writes_no_file()
    {
        var nonces = NonceFolder();
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [Program.ServiceConfigVariable] = ConfigFile() });
        var error = new StringWriter();

        var answer = await DoorClient.Call(host, "resume", new Dictionary<string, string>(), [], error, elevated: true);

        Assert.Null(answer);
        Assert.Contains("unknown operation", error.ToString());
        Assert.Empty(Directory.GetFiles(nonces));
    }

    [Fact]
    public void Door_takes_only_the_operations_the_service_serves()
    {
        DoorClient.ElevationOverride.Value = true;
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [Program.ServiceConfigVariable] = ConfigFile() });

        Assert.Equal(Program.Usage, Cli(host, "door", "resume").Code);
        Assert.Equal(Program.Usage, Cli(host, "door", "audit.read").Code);
        Assert.Equal(Program.Usage, Cli(host, "door", "control.read", "--path", "x").Code);
    }

    [Fact]
    public void Control_on_a_service_install_with_the_service_down_is_a_clear_error()
    {
        var host = new FakeHost(HostOs.Linux, "/home/someone", new()
        {
            [Program.ServiceConfigVariable] = ConfigFile(),
            ["TERROIR_SOCKET"] = Path.Combine(_socketDir, "gone.sock"),
        });

        var (code, _, error) = Cli(host, "control");

        Assert.Equal(Program.Found, code);
        Assert.Contains("does not answer", error);
        Assert.Single(error.Trim().Split('\n'));
    }

    [Fact]
    public async Task Health_asks_the_service_where_the_hooks_reach_it()
    {
        var socket = SocketPath();
        await Start(new ServiceListen(socket, null), ServiceInstall.Service, Path.Combine(_dir.Path, "d"));
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [Program.ServiceConfigVariable] = ConfigFile(), ["TERROIR_SOCKET"] = socket });

        var (code, output, error) = Cli(host, "health");

        Assert.True(code == Program.Ok, $"exit {code}: {error}");
        Assert.Contains($"200 the socket {socket}", output);
        Assert.Equal(Program.Found, Cli(new FakeHost(HostOs.Linux, "/home/someone", new() { ["TERROIR_SOCKET"] = Path.Combine(_socketDir, "gone.sock") }), "health").Code);
    }

    // A Windows host whose ProgramData is a folder of the test: the layout's config, socket and
    // data root follow it. Built with the target OS's separator, so on Linux the "folders" are one
    // file name inside the test's folder, which is all File.Exists needs.
    private (FakeHost Host, string Config, string Socket, string Data) WindowsLayout(Dictionary<string, string>? extra = null, bool withConfig = true)
    {
        var programData = Path.Combine(_dir.Path, "pd");
        var config = programData + @"\terroir\config\service.json";
        if (withConfig)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(config)!);
            File.WriteAllText(config, "{}");
        }

        var vars = new Dictionary<string, string> { ["ProgramData"] = programData };
        foreach (var (k, v) in extra ?? [])
        {
            vars[k] = v;
        }

        return (new FakeHost(HostOs.Windows, @"C:\Users\someone", vars), config, programData + @"\terroir\run\terroir.sock", programData + @"\terroir\data");
    }

    [Fact]
    public void A_mistyped_override_is_an_error_even_when_the_layout_config_exists()
    {
        using var squatter = new FakeHttpService("""{"status":"ok","product":"terroir"}""");
        var (host, _, _, _) = WindowsLayout(new()
        {
            [Program.ServiceConfigVariable] = Path.Combine(_dir.Path, "typo.json"),
            ["TERROIR_PORT"] = Port(squatter.Port),
            [DataRoot.OverrideVariable] = Path.Combine(_dir.Path, "user-data"),
        });

        Assert.Throws<InvalidDataException>(() => ServiceClient.Connect(host));
        foreach (var command in new[] { "kill", "control", "health" })
        {
            var (code, _, error) = Cli(host, command);
            Assert.Equal(Program.Found, code);
            Assert.Contains($"{Program.ServiceConfigVariable} names", error);
        }

        Assert.False(Directory.Exists(Path.Combine(_dir.Path, "user-data")), "kill wrote the user's own data root");
        Assert.Equal(0, squatter.Requests);
    }

    [Fact]
    public void The_layout_config_marks_the_install_without_program_files()
    {
        // ProgramFiles unset, ProgramData set: the hook sees the install, so must the CLI.
        var (host, config, socket, _) = WindowsLayout();

        using var client = ServiceClient.Connect(host);

        Assert.True(client.ServiceInstall);
        Assert.Equal(socket, client.SocketPath);
        Assert.Equal(config, ServiceClient.InstallConfig(host));
    }

    [Fact]
    public void A_service_install_whose_socket_cannot_be_told_never_uses_tcp()
    {
        using var squatter = new FakeHttpService("""{"status":"ok","product":"terroir"}""");
        var host = new FakeHost(HostOs.Windows, @"C:\Users\someone", new()
        {
            [Program.ServiceConfigVariable] = ConfigFile(),
            ["TERROIR_PORT"] = Port(squatter.Port),
        });

        var e = Assert.Throws<ServiceUnavailableException>(() => ServiceClient.Connect(host));
        // No ProgramData, so no layout install either (the door seam would make one up).
        DoorClient.ElevationOverride.Value = false;
        DoorClient.TargetOverride.Value = null;
        var (code, _, error) = Run(host, "control");

        Assert.Contains("TERROIR_SOCKET", e.Message);
        Assert.Equal(Program.Found, code);
        Assert.Contains("never reached over TCP", error);
        Assert.Equal(0, squatter.Requests);
    }

    [Fact]
    public void A_leftover_terroir_data_is_named_and_ignored_on_a_service_install()
    {
        var leftover = Path.Combine(_dir.Path, "leftover");
        var (host, _, _, data) = WindowsLayout(new() { [DataRoot.OverrideVariable] = leftover });

        var (root, note) = ServiceClient.ServiceDataRoot(host);
        var (code, output, error) = Cli(host, "resume");

        Assert.Equal(data, root);
        Assert.Contains($"TERROIR_DATA ({leftover}) is ignored", note);
        Assert.True(code == Program.Ok, $"exit {code}: {error}");
        Assert.Contains("note: TERROIR_DATA", output);
        Assert.False(Directory.Exists(leftover), "resume wrote the leftover TERROIR_DATA");
    }

    [Theory]
    [InlineData("resume")]
    [InlineData("restore", "github", "--project", "example")]
    public void A_lift_on_a_windows_install_gives_its_files_to_administrators(params string[] command)
    {
        var (host, _, _, data) = WindowsLayout();
        new Terroir.Core.Control.ControlStore(data).Change("revoke", "example", "github", "user", "test");
        var owned = new List<string>();
        ControlOwner.Override.Value = (path, _) => owned.Add(path);

        var (code, _, error) = Cli(host, command);

        Assert.True(code == Program.Ok, $"exit {code}: {error}");
        Assert.Equal(3, owned.Count);
        Assert.All(owned, path => Assert.StartsWith(data, path));
    }

    [Fact]
    public void A_lift_whose_owner_cannot_be_set_fails_and_names_the_file()
    {
        var (host, _, _, data) = WindowsLayout();
        new Terroir.Core.Control.ControlStore(data).Change("kill", null, null, "user", "test");
        ControlOwner.Override.Value = (_, _) => throw new UnauthorizedAccessException("refused");

        var (code, output, error) = Cli(host, "resume");

        Assert.Equal(Program.Found, code);
        Assert.Contains("the owner of control.lock", error);
        Assert.DoesNotContain("done", output);
        Assert.NotNull(new Terroir.Core.Control.ControlStore(data).Read().KillAll);
    }

    // Only the layout's own data root: a hand-run service's files stay the user's, who is not elevated.
    [Fact]
    public void Only_the_data_root_of_an_install_gets_an_owner()
    {
        ControlOwner.Override.Value = (_, _) => { };
        var (windows, _, _, data) = WindowsLayout();

        Assert.NotNull(ControlOwner.For(windows, data));
        Assert.Null(ControlOwner.For(windows, Path.Combine(_dir.Path, "user-data")));
        Assert.Null(ControlOwner.For(new FakeHost(HostOs.Windows, @"C:\Users\someone"), data));
        foreach (var posix in new[] { new FakeHost(HostOs.Linux, "/home/someone"), new FakeHost(HostOs.MacOS, "/Users/someone") })
        {
            Assert.NotNull(ControlOwner.For(posix, InstallLayout.ServicePaths(posix)!.Value.DataRoot));
            Assert.Null(ControlOwner.For(posix, "/home/someone/data"));
        }
    }

    // The data root belongs to the service account, which could put a link where a file is expected:
    // root gives away only the file it has just created, on its descriptor, never what a path leads to.
    [Fact]
    public void On_linux_and_macos_a_file_that_was_there_is_never_given_away()
    {
        var asked = 0;

        ControlOwner.GiveToService(null, () => { asked++; return 998; });

        Assert.Equal(0, asked);
    }

    [Fact]
    public void Without_a_known_service_account_the_lift_stops_and_changes_nothing()
    {
        var data = Path.Combine(_dir.Path, "no-account");
        new Terroir.Core.Control.ControlStore(data).Change("kill", null, null, "user", "test");
        var before = File.ReadAllText(Path.Combine(data, "control.json"));

        var stopped = Assert.Throws<Terroir.Core.Control.ControlStateException>(() =>
            new Terroir.Core.Control.ControlStore(data, own: (_, handle) => ControlOwner.GiveToService(handle, () => null)).Change("resume", null, null, "user", ""));

        Assert.Contains("the service account is unknown", stopped.Message);
        Assert.Equal(before, File.ReadAllText(Path.Combine(data, "control.json")));
    }

    // Whatever root's umask is, the service must read control.json and write the lock and the log. The
    // test is not root: it can only hand a file to its own account, which stands for the service's.
    [PosixFact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void A_lift_hands_the_files_it_creates_to_the_service_account_readable_by_it()
    {
        var data = Path.Combine(_dir.Path, "handed");
        var self = SystemDoctorProbes.AccountUid(Environment.UserName)!.Value;
        var given = new List<uint>();
        DoorClient.FchownOverride.Value = (_, uid) => { given.Add(uid); return 0; };
        try
        {
            new Terroir.Core.Control.ControlStore(data, own: (_, handle) => ControlOwner.GiveToService(handle, () => self)).Change("resume", null, null, "user", "");
        }
        finally
        {
            DoorClient.FchownOverride.Value = null;
        }

        Assert.Equal([self, self, self], given);
        foreach (var name in new[] { "control.json", "control.lock", "control-log.jsonl" })
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(data, name)));
        }
    }

    // The access the data root hands down (the service's Modify) must survive the change of owner.
    // Runs unelevated: an account may give its own file to itself.
    [WindowsFact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void Setting_the_owner_leaves_the_inherited_access_as_it_was()
    {
        var file = _dir.Write("owned/control.json", "{}");
        string Access() => new FileInfo(file).GetAccessControl().GetSecurityDescriptorSddlForm(System.Security.AccessControl.AccessControlSections.Access);
        var before = Access();
        using var me = System.Security.Principal.WindowsIdentity.GetCurrent();

        ControlOwner.SetOwner(file, me.User!);

        Assert.Equal(before, Access());
        Assert.Contains(";ID;", before);
        Assert.Equal(me.User, new FileInfo(file).GetAccessControl().GetOwner(typeof(System.Security.Principal.SecurityIdentifier)));
    }

    // The lift holds each file it creates open while it sets the file's owner: Windows allows it.
    [WindowsFact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void A_lift_can_set_the_owner_of_a_file_it_holds_open()
    {
        var data = Path.Combine(_dir.Path, "lifted-for-me");
        using var me = System.Security.Principal.WindowsIdentity.GetCurrent();

        var state = new Terroir.Core.Control.ControlStore(data, own: (path, _) => ControlOwner.SetOwner(path, me.User!)).Change("resume", null, null, "user", "");

        Assert.Null(state.KillAll);
        Assert.True(File.Exists(Path.Combine(data, "control.json")));
    }

    // The data root of an install is closed to the user, its lock usually there. The caller turns this
    // exception, and no other, into "run this command elevated".
    [WindowsFact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void A_lift_without_rights_is_told_apart_when_the_lock_is_there()
    {
        var folder = new DirectoryInfo(Path.Combine(_dir.Path, "closed"));
        new Terroir.Core.Control.ControlStore(folder.FullName).Change("kill", null, null, "user", "test");
        var closed = new System.Security.AccessControl.DirectorySecurity();
        closed.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        folder.SetAccessControl(closed);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() =>
                new Terroir.Core.Control.ControlStore(folder.FullName, own: (_, _) => throw new UnauthorizedAccessException("refused")).Change("resume", null, null, "user", ""));
        }
        finally
        {
            // The owner may always change the access: the folder is given back so that it can be deleted.
            var open = new System.Security.AccessControl.DirectorySecurity();
            open.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
            folder.SetAccessControl(open);
        }

        Assert.NotNull(new Terroir.Core.Control.ControlStore(folder.FullName).Read().KillAll);
    }

    // The whole lift, elevated (CI): Administrators own all three files, whose access is still inherited.
    [WindowsElevatedFact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void An_elevated_lift_leaves_its_files_to_administrators()
    {
        var data = Path.Combine(_dir.Path, "lifted");

        new Terroir.Core.Control.ControlStore(data, own: ControlOwner.GiveToAdministrators).Change("resume", null, null, "user", "");

        foreach (var name in new[] { "control.json", "control.lock", "control-log.jsonl" })
        {
            var security = new FileInfo(Path.Combine(data, name)).GetAccessControl();
            Assert.Equal("S-1-5-32-544", security.GetOwner(typeof(System.Security.Principal.SecurityIdentifier))!.Value);
            Assert.False(security.AreAccessRulesProtected, $"{name} no longer inherits the access of its folder");
        }
    }

    // Unelevated, Windows refuses to give a file to Administrators: the lift says so and changes nothing.
    [WindowsUnelevatedFact]
    [Trait("Category", "WindowsUnelevated")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void An_unelevated_lift_cannot_give_its_files_away_and_changes_nothing()
    {
        var data = Path.Combine(_dir.Path, "not-lifted");
        new Terroir.Core.Control.ControlStore(data).Change("kill", null, null, "user", "test");
        var before = File.ReadAllText(Path.Combine(data, "control.json"));

        Assert.Throws<Terroir.Core.Control.ControlStateException>(() =>
            new Terroir.Core.Control.ControlStore(data, own: ControlOwner.GiveToAdministrators).Change("resume", null, null, "user", ""));

        Assert.Equal(before, File.ReadAllText(Path.Combine(data, "control.json")));
    }

    [Fact]
    public void A_mistyped_service_config_variable_is_an_error_naming_it()
    {
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [Program.ServiceConfigVariable] = Path.Combine(_dir.Path, "typo.json") });

        var e = Assert.Throws<InvalidDataException>(() => Program.ServiceStartup(host));

        Assert.Contains(Program.ServiceConfigVariable, e.Message);
    }

    [Fact]
    public void Serve_without_program_data_prints_one_line()
    {
        var error = new StringWriter();
        var host = new FakeHost(HostOs.Windows, @"C:\Users\someone", new() { [Program.ServiceConfigVariable] = ConfigFile() });

        var code = Program.Run(["serve", "--service"], new StringWriter(), error, host);

        Assert.Equal(Program.Found, code);
        Assert.Contains("ProgramFiles is not set", error.ToString());
        Assert.Single(error.ToString().Trim().Split('\n'));
    }

    [Fact]
    public void A_startup_error_under_the_service_manager_also_goes_to_the_event_log()
    {
        var logged = new List<string>();
        var error = new StringWriter();

        Program.ReportStartupError("terroir: bad service.json", error, underServiceManager: true, logged.Add);
        Program.ReportStartupError("terroir: by hand", error, underServiceManager: false, logged.Add);

        Assert.Equal(["terroir: bad service.json"], logged);
        Assert.Contains("by hand", error.ToString());
    }

    [Fact]
    public void A_failing_event_log_does_not_hide_the_error()
    {
        var error = new StringWriter();

        Program.ReportStartupError("terroir: bad service.json", error, underServiceManager: true, _ => throw new InvalidOperationException("no source"));

        Assert.Contains("bad service.json", error.ToString());
    }
}

/// <summary>Helpers shared by the tests that run a service: sockets, ports, file rights.</summary>
internal static class ServiceTestKit
{
    /// <summary>
    /// Points the door client at a test install: the elevated client reads only the layout, never
    /// TERROIR_SERVICE_CONFIG or TERROIR_SOCKET, so a test hands it the install those variables name
    /// through its seam (with a socket check that passes). No install named, no seam: the layout.
    /// </summary>
    public static void DoorAt(IHostEnvironment host)
    {
        if (host.GetVariable(Program.ServiceConfigVariable) is { Length: > 0 } config)
        {
            var socket = host.GetVariable("TERROIR_SOCKET") is { Length: > 0 } set ? set : Path.Combine(Path.GetDirectoryName(config)!, "none.sock");
            DoorClient.TargetOverride.Value = new DoorTarget(config, socket, () => null);
        }
        else
        {
            DoorClient.TargetOverride.Value = null;
        }
    }

    /// <summary>Overrides <see cref="SocketRoot"/>: a short folder the tests may create sockets in.</summary>
    public const string SocketRootVariable = "TERROIR_TEST_SOCKET_ROOT";

    // Room a test needs below the root: a per-class folder and the longest name a test puts in it
    // (HookScriptTests: p1234\terroir\run\terroir.sock).
    private const int SocketRoom = 40;

    private static readonly Lazy<string> Root = new(() => ChooseSocketRoot(
        Environment.GetEnvironmentVariable(SocketRootVariable),
        Path.Combine(ProjectObj(), "sock"),
        OperatingSystem.IsWindows(),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Path.GetTempPath()));

    /// <summary>
    /// The folder test sockets live under. Not under the user profile's AppData on Windows: there
    /// a socket binds, but every connect fails with "An invalid argument was supplied", whatever the
    /// path's length (spikes, 2026-11-29 and 2026-12-19), and such a socket file cannot be deleted
    /// by the user afterwards. %TEMP% is under AppData, so a checkout or worktree there needs
    /// another folder; its deep obj folder would also exceed the socket path limit.
    /// </summary>
    public static string SocketRoot() => Root.Value;

    /// <summary>A fresh folder under <see cref="SocketRoot"/> for one test class instance (not created).</summary>
    public static string NewSocketDir() => Path.Combine(SocketRoot(), Guid.NewGuid().ToString("N")[..8]);

    /// <summary>
    /// The project's obj folder when it suits (short enough, and on Windows outside the profile's
    /// AppData), else a short folder: the profile's root on Windows, the temp folder elsewhere.
    /// </summary>
    internal static string ChooseSocketRoot(string? configured, string objSock, bool windows, string userProfile, string tempPath)
    {
        if (!string.IsNullOrEmpty(configured))
        {
            return Path.GetFullPath(configured);
        }

        if (SocketRootSuits(objSock, windows, userProfile, tempPath))
        {
            return objSock;
        }

        return windows
            ? Path.Combine(userProfile, ".terroir-test-sock")
            : Path.Combine(tempPath, "terroir-test-sock");
    }

    internal static bool SocketRootSuits(string root, bool windows, string userProfile, string tempPath)
    {
        if (!Service.SocketPathFits(root + new string('x', SocketRoom), Service.SocketPathLimit))
        {
            return false;
        }

        if (!windows)
        {
            return true;
        }

        // %TEMP% may be spelled with 8.3 short names, so it is compared as well as the profile's AppData.
        string[] refused = [Path.Combine(userProfile, "AppData"), tempPath];
        return !refused.Any(r => r.Length > 0 && Under(root, r));
    }

    private static bool Under(string path, string folder)
    {
        var prefix = folder.TrimEnd('\\', '/') + "\\";
        return (path.Replace('/', '\\') + "\\").StartsWith(prefix.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);
    }

    private static string ProjectObj()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir.Parent is not null; dir = dir.Parent)
        {
            if (dir.Name == "bin")
            {
                return Path.Combine(dir.Parent.FullName, "obj");
            }
        }

        return AppContext.BaseDirectory;
    }

    public static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>Takes write rights away: read-only files on Windows, a 0555 folder on Unix.</summary>
    public static void MakeReadOnly(string folder)
    {
        foreach (var file in Directory.GetFiles(folder))
        {
            File.SetAttributes(file, FileAttributes.ReadOnly);
        }

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
    }

    public static void MakeWritable(string root)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        foreach (var dir in Directory.GetDirectories(root, "*", SearchOption.AllDirectories).Prepend(root))
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            foreach (var file in Directory.GetFiles(dir))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
        }
    }
}

/// <summary>
/// A loopback program that is not terroir: it answers every HTTP request with HTTP 200 and a fixed
/// body (or, raw, writes the body without HTTP), and counts the requests.
/// </summary>
internal sealed class FakeHttpService : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private readonly string _body;
    private readonly bool _raw;
    private int _requests;

    public FakeHttpService(string body, bool raw = false)
    {
        _body = body;
        _raw = raw;
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _loop = Task.Run(Accept);
    }

    public int Port { get; }

    public int Requests => Volatile.Read(ref _requests) + (_listener.Pending() ? 1 : 0);

    private async Task Accept()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            Interlocked.Increment(ref _requests);
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var buffer = new byte[8192];
                    var head = new StringBuilder();
                    while (!head.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                    {
                        var read = await stream.ReadAsync(buffer, _stop.Token);
                        if (read == 0)
                        {
                            break;
                        }

                        head.Append(Encoding.ASCII.GetString(buffer, 0, read));
                    }

                    var body = Encoding.UTF8.GetBytes(_body);
                    var answer = _raw
                        ? body
                        : [.. Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), .. body];
                    await stream.WriteAsync(answer, _stop.Token);
                }
                catch (Exception e) when (e is IOException or OperationCanceledException or SocketException)
                {
                }
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        try
        {
            _loop.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
        }

        _stop.Dispose();
    }
}

/// <summary>A fact for Linux and macOS only (POSIX owners and modes); skipped on Windows.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PosixFactAttribute : FactAttribute
{
    public PosixFactAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "POSIX only (owners and mode bits)";
        }
    }
}

/// <summary>A POSIX fact that needs an unprivileged run (root may chown to anyone); skipped otherwise.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PosixUnprivilegedFactAttribute : FactAttribute
{
    public PosixUnprivilegedFactAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "POSIX only (owners and mode bits)";
        }
        else if (Environment.IsPrivilegedProcess)
        {
            Skip = "needs an unprivileged run: root may give a file to any account";
        }
    }
}

/// <summary>A POSIX fact that needs root (to give a file to another uid); skipped otherwise. CI runs it in the Linux service-install job (Category=Root).</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PosixRootFactAttribute : FactAttribute
{
    public PosixRootFactAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "POSIX only (owners and mode bits)";
        }
        else if (!Environment.IsPrivilegedProcess)
        {
            Skip = "needs root: only root may give a file to another account";
        }
    }
}

/// <summary>A Windows fact that needs an unelevated run; skipped elsewhere and when elevated.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class WindowsUnelevatedFactAttribute : FactAttribute
{
    public WindowsUnelevatedFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Windows only (owners and access lists)";
        }
        else if (Environment.IsPrivilegedProcess)
        {
            Skip = "needs an unelevated run: an elevated one is not held by owners and access lists";
        }
    }
}

/// <summary>A Windows fact that needs an elevated run (to give a file to Administrators); skipped otherwise.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class WindowsElevatedFactAttribute : FactAttribute
{
    public WindowsElevatedFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Windows only (owners and access lists)";
        }
        else if (!Environment.IsPrivilegedProcess)
        {
            Skip = "needs an elevated run: only an administrator's token may give a file to Administrators";
        }
    }
}
