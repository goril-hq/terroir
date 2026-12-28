using Microsoft.AspNetCore.Builder;
using Terroir.Cli;
using Terroir.Core.Platform;

namespace Terroir.Tests;

/// <summary>
/// <c>terroir doctor</c> checks the install (design 6 and 2a): which install answers and over what,
/// that it really is terroir, one install only, browser requests refused on TCP, the port outside
/// Windows' excluded ranges, the socket's permissions, the service's read access, the install's
/// folders out of the user's reach, and UAC or sudo settings that make elevation no gesture. What
/// needs real OS state comes through <see cref="IDoctorProbes"/>, faked here with sample text.
/// </summary>
public sealed class DoctorTests : IAsyncLifetime
{
    private const string NetshSample = """

        Protocol tcp Port Exclusion Ranges

        Start Port    End Port
        ----------    --------
              5357        5357
             27600       27700
             50000       50059     *

        * - Administered port exclusions.

        """;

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

    private string SocketPath()
    {
        Directory.CreateDirectory(_socketDir);
        var path = Path.Combine(_socketDir, "terroir.sock");
        Assert.True(Service.SocketPathFits(path, Service.SocketPathLimit), $"test socket path is {path.Length} characters");
        return path;
    }

    private async Task Start(ServiceListen listen, ServiceInstall install, IReadOnlyList<string>? projects = null, string? transcripts = null, NonceDoor? door = null, Dictionary<string, string>? modes = null)
    {
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [DataRoot.OverrideVariable] = Path.Combine(_dir.Path, "data-" + install) });
        var app = Service.Build(host, listen, install, projects, transcripts, door, modes);
        _apps.Add(app);
        await app.StartAsync();
    }

    // The install's nonce folder is beside service.json (Host() puts it in <temp>/config).
    private NonceDoor Door() => new(Directory.CreateDirectory(Path.Combine(_dir.Path, "config", "nonce")).FullName, new FakeNonceFacts(), TimeProvider.System);

    private static string Port(int port) => port.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private FakeHost Host(HostOs os = HostOs.Linux, Dictionary<string, string>? extra = null, bool serviceInstall = false)
    {
        var vars = new Dictionary<string, string>
        {
            [DataRoot.OverrideVariable] = Path.Combine(_dir.Path, "user-data"),
            ["TERROIR_PORT"] = Port(ServiceTestKit.FreePort()),
        };
        if (serviceInstall)
        {
            vars[Program.ServiceConfigVariable] = _dir.Write("config/service.json", "{}");
        }

        foreach (var (k, v) in extra ?? [])
        {
            vars[k] = v;
        }

        return new FakeHost(os, os == HostOs.Windows ? @"C:\Users\someone" : "/home/someone", vars);
    }

    private static (int Code, string Output) Doctor(IHostEnvironment host, FakeDoctorProbes? probes = null)
    {
        ServiceTestKit.DoorAt(host);
        var output = new StringWriter();
        var code = Terroir.Cli.Doctor.Run(output, host, probes ?? new FakeDoctorProbes());
        return (code, output.ToString());
    }

    [Fact]
    public async Task Doctor_reports_the_install_and_transport_of_the_service()
    {
        var socket = SocketPath();
        await Start(new ServiceListen(socket, null), ServiceInstall.Service);

        var (code, output) = Doctor(Host(extra: new() { ["TERROIR_SOCKET"] = socket }, serviceInstall: true));

        Assert.True(code == Program.Ok, output);
        Assert.Contains($"hooks      socket {socket}", output);
        Assert.Contains($"terroir {Terroir.Core.ProductInfo.Version} answers (install service, transport socket", output);
    }

    [Fact]
    public async Task Doctor_counts_the_enforced_Projects_and_names_none_of_them()
    {
        var socket = SocketPath();
        await Start(new ServiceListen(socket, null), ServiceInstall.Service, ["/work/one", "/work/two"], modes: new() { ["/work/one"] = "enforce" });

        var (_, output) = Doctor(Host(extra: new() { ["TERROIR_SOCKET"] = socket }, serviceInstall: true));

        Assert.Contains("enforced   1 registered Project(s), global mode shadow", output);
        Assert.DoesNotContain("/work/one", output);
    }

    [Fact]
    public void Doctor_says_when_an_older_service_does_not_count_the_enforced_Projects()
    {
        using var older = new FakeHttpService("{\"product\":\"terroir\",\"version\":\"0.4.0\",\"mode\":\"shadow\",\"secrets\":0}");

        var (_, output) = Doctor(Host(extra: new() { ["TERROIR_PORT"] = Port(older.Port) }));

        Assert.Contains("enforced   not reported: the service is older than this client", output);
    }

    [Fact]
    public void Doctor_names_a_program_that_is_not_terroir()
    {
        using var other = new FakeHttpService("hello");

        var (code, output) = Doctor(Host(extra: new() { ["TERROIR_PORT"] = Port(other.Port) }));

        Assert.Equal(Program.Found, code);
        Assert.Contains("not terroir", output);
        Assert.Contains("hello", output);
    }

    [Fact]
    public void Doctor_names_a_program_that_does_not_speak_http()
    {
        using var other = new FakeHttpService("SSH-2.0-something\r\n", raw: true);

        var (code, output) = Doctor(Host(extra: new() { ["TERROIR_PORT"] = Port(other.Port) }));

        Assert.Equal(Program.Found, code);
        Assert.Contains("not terroir", output);
    }

    [Fact]
    public async Task Doctor_refuses_two_installs()
    {
        var socket = SocketPath();
        var port = ServiceTestKit.FreePort();
        await Start(new ServiceListen(socket, null), ServiceInstall.Service);
        await Start(new ServiceListen(null, $"http://127.0.0.1:{Port(port)}"), ServiceInstall.Container);

        var (code, output) = Doctor(Host(extra: new() { ["TERROIR_SOCKET"] = socket, ["TERROIR_PORT"] = Port(port) }, serviceInstall: true));

        Assert.Equal(Program.Found, code);
        Assert.Contains("two installs answer", output);
    }

    [Fact]
    public void Doctor_parses_excluded_port_ranges()
    {
        Assert.Equal((27600, 27700), Terroir.Cli.Doctor.ExcludedRange(NetshSample, 27613));
        Assert.Equal((50000, 50059), Terroir.Cli.Doctor.ExcludedRange(NetshSample, 50059));
        Assert.Null(Terroir.Cli.Doctor.ExcludedRange(NetshSample, 27701));
        Assert.Null(Terroir.Cli.Doctor.ExcludedRange("", 27613));
    }

    [Fact]
    public async Task Doctor_flags_a_tcp_port_inside_an_excluded_range_on_windows()
    {
        var port = ServiceTestKit.FreePort();
        await Start(new ServiceListen(null, $"http://127.0.0.1:{Port(port)}"), ServiceInstall.Container);
        var netsh = $"Start Port    End Port\n----------    --------\n     {port - 1}       {port + 1}\n";

        var (code, output) = Doctor(Host(HostOs.Windows, new() { ["TERROIR_PORT"] = Port(port), ["ProgramData"] = _dir.Path, ["ProgramFiles"] = _dir.Path }), new FakeDoctorProbes { Netsh = netsh });

        Assert.Equal(Program.Found, code);
        Assert.Contains($"inside Windows' excluded range {port - 1}-{port + 1}", output);
    }

    [Fact]
    public async Task Doctor_checks_that_tcp_refuses_a_browser_request()
    {
        var port = ServiceTestKit.FreePort();
        await Start(new ServiceListen(null, $"http://127.0.0.1:{Port(port)}"), ServiceInstall.Container);

        var (code, output) = Doctor(Host(extra: new() { ["TERROIR_PORT"] = Port(port) }));

        Assert.True(code == Program.Ok, output);
        Assert.Contains("origin     ok", output);
    }

    [Fact]
    public void Doctor_flags_a_tcp_endpoint_that_answers_a_browser()
    {
        // A terroir-like answer to every request, Origin header or not.
        using var open = new FakeHttpService("""{"status":"ok","product":"terroir","version":"0.0.9","install":"container","transport":"tcp"}""");

        var (code, output) = Doctor(Host(extra: new() { ["TERROIR_PORT"] = Port(open.Port) }));

        Assert.Equal(Program.Found, code);
        Assert.Contains("answers a request with an Origin header", output);
    }

    [Fact]
    public void Doctor_with_nothing_answering_says_the_hooks_will_fail_closed()
    {
        var (code, output) = Doctor(Host());

        Assert.Equal(Program.Found, code);
        Assert.Contains("no answer", output);
    }

    [Fact]
    public void Doctor_flags_a_socket_open_to_everyone()
    {
        Assert.Contains("every account", Terroir.Cli.Doctor.SocketProblem(new SocketAccess((UnixFileMode)0b110_110_110, [])));
        Assert.Null(Terroir.Cli.Doctor.SocketProblem(new SocketAccess((UnixFileMode)0b110_110_000, [])));
        Assert.Contains("Everyone", Terroir.Cli.Doctor.SocketProblem(new SocketAccess(null, ["Everyone"])));
        Assert.Null(Terroir.Cli.Doctor.SocketProblem(new SocketAccess(null, [])));
    }

    [Fact]
    public async Task Doctor_reports_socket_permissions_on_a_service_install()
    {
        var socket = SocketPath();
        await Start(new ServiceListen(socket, null), ServiceInstall.Service);

        var (code, output) = Doctor(Host(extra: new() { ["TERROIR_SOCKET"] = socket }, serviceInstall: true),
            new FakeDoctorProbes { Socket = new SocketAccess(null, ["BUILTIN\\Users"]) });

        Assert.Equal(Program.Found, code);
        Assert.Contains("BUILTIN\\Users", output);
    }

    [Fact]
    public async Task Doctor_names_a_project_the_service_cannot_read()
    {
        var socket = SocketPath();
        var missing = Path.Combine(_dir.Path, "no-such-project");
        var readable = Directory.CreateDirectory(Path.Combine(_dir.Path, "example")).FullName;
        File.WriteAllText(Path.Combine(readable, "README"), "x");
        await Start(new ServiceListen(socket, null), ServiceInstall.Service, [missing, readable], transcripts: readable, door: Door());

        // Elevated: the paths come through the door (access.check).
        var (code, output) = Doctor(Host(extra: new() { ["TERROIR_SOCKET"] = socket }, serviceInstall: true), new FakeDoctorProbes { Elevated = true });

        Assert.Equal(Program.Found, code);
        Assert.Contains($"save the script printed by terroir service script grant \"{missing}\" and run it elevated", output);
        Assert.Contains($"access     ok project {readable}", output);
        Assert.Contains($"access     ok transcripts {readable}", output);
    }

    [Fact]
    public void A_Project_without_an_id_is_an_error()
    {
        var noId = _dir.Write("example/.agentic/project.json", "{ \"project\": { } }");
        var named = _dir.Write("other/.agentic/project.json", "{ \"project\": { \"id\": \"other\" } }");
        var broken = _dir.Write("broken/.agentic/project.json", "{ not json");
        var config = _dir.Write("config/service.json", $"{{ \"projects\": [{Json(Path.GetDirectoryName(Path.GetDirectoryName(noId))!)}, {Json(Path.GetDirectoryName(Path.GetDirectoryName(named))!)}, {Json(Path.GetDirectoryName(Path.GetDirectoryName(broken))!)}] }}");
        var host = Host(extra: new() { [Program.ServiceConfigVariable] = config, ["TERROIR_SOCKET"] = Path.Combine(_socketDir, "none.sock") });

        var (code, output) = Doctor(host);

        Assert.Equal(Program.Found, code);
        Assert.Contains("ERROR a registered Project has no project.id: kill and revoke cannot name it (registered Project 1 of 3,", output);
        Assert.Contains("ERROR a registered Project's project.json cannot be read: kill and revoke cannot name it (registered Project 3 of 3,", output);
        Assert.DoesNotContain(_dir.Path + Path.DirectorySeparatorChar + "example", output);
        Assert.Equal(2, output.Split('\n').Count(l => l.StartsWith("projects", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_registered_root_without_its_own_project_json_takes_no_id_from_above()
    {
        // A root registered below a Project: the id above it is not that root's, so kill and revoke
        // cannot name it (the Project resolver refuses its changing calls the same way).
        var parent = _dir.Write("parent/.agentic/project.json", "{ \"project\": { \"id\": \"example\" } }");
        var nested = Directory.CreateDirectory(Path.Combine(_dir.Path, "parent", "nested")).FullName;
        var paths = new Terroir.Core.Hooks.DefaultPathResolver(PathMap.Parse(null), OperatingSystem.IsWindows() ? HostOs.Windows : HostOs.Linux);
        var locator = new Terroir.Core.Projects.ProjectLocator(paths);
        var parentRoot = Path.GetDirectoryName(Path.GetDirectoryName(parent))!;

        Assert.Equal(["ERROR a registered Project has no project.id: kill and revoke cannot name it (registered Project 1 of 1, in the order of projects in service.json; an elevated doctor names it)"], Terroir.Cli.Doctor.ProjectFindings([nested], paths));
        Assert.Empty(Terroir.Cli.Doctor.ProjectFindings([parentRoot], paths));
    }

    private const string ClientA = "{ \"client\": { \"id\": \"example\" }, \"restricted_actions\": [] }\n";
    private const string ClientB = "{ \"client\": { \"id\": \"example\" }, \"restricted_actions\": [\"push\"] }\n";

    [Fact]
    public void Client_copies_must_match()
    {
        var differ = Terroir.Cli.Doctor.ConfigurationFindings([new("one", ClientA, null), new("two", ClientB, null), new("three", ClientA, null)]);
        var same = Terroir.Cli.Doctor.ConfigurationFindings([new("one", ClientA, null), new("two", ClientA, null)]);
        var otherClient = Terroir.Cli.Doctor.ConfigurationFindings([new("one", ClientA, null), new("two", ClientB.Replace("example", "other"), null)]);

        Assert.Equal(["ERROR the client.json copies of one client differ (3 Projects)"], differ);
        Assert.Empty(same);
        Assert.Empty(otherClient);
        // Bytes, not meaning: a copy that only differs by its line ending differs.
        Assert.Single(Terroir.Cli.Doctor.ConfigurationFindings([new("one", ClientA, null), new("two", ClientA.Replace("\n", "\r\n"), null)]));
    }

    [Fact]
    public void Unknown_restricted_name_is_an_error()
    {
        var findings = Terroir.Cli.Doctor.ConfigurationFindings([new("one", null, "{ \"restricted_actions\": [\"push\", \"pushes\"] }")]);

        Assert.Equal(["ERROR restricted_actions: unknown name \"pushes\" (registered Project 1 of 1, in the order of projects in service.json; an elevated doctor names it)"], findings);
        Assert.StartsWith("ERROR restricted_actions: client.json cannot be read",
            Assert.Single(Terroir.Cli.Doctor.ConfigurationFindings([new("one", "{ not json", null)])));
    }

    [Fact]
    public void Not_recognisable_names_are_a_warning()
    {
        // One line per Project, whatever the number of names.
        var findings = Terroir.Cli.Doctor.ConfigurationFindings([
            new("one", "{ \"restricted_actions\": [\"runtime_start\"] }", "{ \"restricted_actions\": [\"security_policy_change\", \"payment_or_pricing_rule_change\", \"message\"] }"),
            new("two", null, "{ \"restricted_actions\": [\"push\", \"destructive_data_migration\"] }"),
        ]);

        var line = Assert.Single(findings);
        Assert.StartsWith("WARN restricted_actions: ", line);
        Assert.Contains("payment_or_pricing_rule_change, message, runtime_start", line);
        Assert.DoesNotContain("security_policy_change", line);
    }

    [Fact]
    public void Doctor_reads_the_restricted_actions_of_each_registered_Project()
    {
        _dir.Write("one/.agentic/project.json", "{ \"project\": { \"id\": \"one\" } }");
        _dir.Write("one/.agentic/autonomy-policy.json", "{ \"restricted_actions\": [\"pushes\", \"message\"] }");
        _dir.Write("one/.agentic/client.json", ClientA);
        _dir.Write("two/.agentic/project.json", "{ \"project\": { \"id\": \"two\" } }");
        _dir.Write("two/.agentic/client.json", ClientB);
        var config = _dir.Write("config/service.json", $"{{ \"projects\": [{Json(Path.Combine(_dir.Path, "one"))}, {Json(Path.Combine(_dir.Path, "two"))}] }}");
        var host = Host(extra: new() { [Program.ServiceConfigVariable] = config, ["TERROIR_SOCKET"] = Path.Combine(_socketDir, "none.sock") });

        var (code, output) = Doctor(host);

        Assert.Equal(Program.Found, code);
        Assert.Contains("projects   ERROR restricted_actions: unknown name \"pushes\"", output);
        Assert.Contains("projects   ERROR the client.json copies of one client differ (2 Projects)", output);
        Assert.Contains("projects   WARN restricted_actions: ", output);
        Assert.DoesNotContain(Path.Combine(_dir.Path, "one"), output);
    }

    // The upgrade guide sends the user to the file to fix: each line says which Project it is about, by
    // its place in the list, and by its path only when elevated (a session may run doctor).
    [Fact]
    public void Each_finding_says_which_Project_it_is_about()
    {
        _dir.Write("one/.agentic/project.json", "{ \"project\": { \"id\": \"one\" } }");
        _dir.Write("two/.agentic/project.json", "{ \"project\": { \"id\": \"two\" } }");
        _dir.Write("two/.agentic/autonomy-policy.json", "{ \"restricted_actions\": [\"pushes\", \"message\"] }");
        _dir.Write("two/.agentic/client.json", "{ not json");
        var two = Path.Combine(_dir.Path, "two");
        var config = _dir.Write("config/service.json", $"{{ \"projects\": [{Json(Path.Combine(_dir.Path, "one"))}, {Json(two)}] }}");
        var host = Host(extra: new() { [Program.ServiceConfigVariable] = config, ["TERROIR_SOCKET"] = Path.Combine(_socketDir, "none.sock") });
        static List<string> Lines(string output) => output.Split('\n').Where(l => l.StartsWith("projects", StringComparison.Ordinal)).Select(l => l.TrimEnd('\r')).ToList();

        var (_, output) = Doctor(host);
        var (_, elevated) = Doctor(host, new FakeDoctorProbes { Elevated = true });

        Assert.Equal(3, Lines(output).Count);
        Assert.All(Lines(output), l => Assert.EndsWith(" (registered Project 2 of 2, in the order of projects in service.json; an elevated doctor names it)", l));
        Assert.DoesNotContain(two, output);
        Assert.Equal(3, Lines(elevated).Count);
        Assert.All(Lines(elevated), l => Assert.EndsWith($" ({two})", l));
    }

    private static string Json(string path) => System.Text.Json.JsonSerializer.Serialize(path);

    [Fact]
    public void An_unanswered_socket_in_a_folder_that_cannot_be_connected_to_is_named()
    {
        var socket = Path.Combine(_socketDir, "none.sock");
        var probes = new FakeDoctorProbes { SocketConnects = _ => false };

        var (code, output) = Doctor(Host(extra: new() { ["TERROIR_SOCKET"] = socket }), probes);

        Assert.Equal(Program.Found, code);
        Assert.Contains($"ERROR a socket in {_socketDir} binds, but no client can connect to it", output);
        Assert.Contains("put the socket outside AppData", output);
        Assert.Equal([_socketDir], probes.SocketFoldersTried);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void An_unanswered_socket_in_a_working_or_untested_folder_names_only_the_service(bool? connects)
    {
        var socket = Path.Combine(_socketDir, "none.sock");

        var (code, output) = Doctor(Host(extra: new() { ["TERROIR_SOCKET"] = socket }), new FakeDoctorProbes { SocketConnects = _ => connects });

        Assert.Equal(Program.Found, code);
        Assert.Contains("no answer on", output);
        Assert.DoesNotContain("no client can connect", output);
    }

    [Fact]
    public void The_socket_folder_probe_connects_in_a_working_folder_and_leaves_nothing()
    {
        Directory.CreateDirectory(_socketDir);

        var connects = new SystemDoctorProbes().SocketFolderConnects(_socketDir);

        Assert.True(connects);
        Assert.Empty(Directory.GetFiles(_socketDir, ".probe-*"));
    }

    [Fact]
    public void The_socket_folder_probe_cannot_try_a_missing_folder()
    {
        Assert.Null(new SystemDoctorProbes().SocketFolderConnects(Path.Combine(_socketDir, "missing")));
    }

    [Fact]
    public void On_macos_an_unreadable_project_under_documents_needs_full_disk_access()
    {
        var findings = Terroir.Cli.Doctor.AccessFindings(HostOs.MacOS, "/Users/someone", "/usr/local/libexec/terroir/terroir",
            [new AccessEntry("project", "/Users/someone/Documents/example", false), new AccessEntry("project", "/Users/someone/src/example", false)]);

        Assert.Contains(findings, f => f.Contains("Full Disk Access", StringComparison.Ordinal) && f.Contains("Documents/example", StringComparison.Ordinal));
        Assert.Contains(findings, f => f.Contains("grant \"/Users/someone/src/example\"", StringComparison.Ordinal) && !f.Contains("Full Disk Access", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Unelevated_doctor_does_not_fail_on_what_only_the_door_can_tell()
    {
        var socket = SocketPath();
        var missing = Path.Combine(_dir.Path, "no-such-project");
        await Start(new ServiceListen(socket, null), ServiceInstall.Service, [missing], door: Door());

        var (code, output) = Doctor(Host(extra: new() { ["TERROIR_SOCKET"] = socket }, serviceInstall: true), new FakeDoctorProbes { Elevated = false });

        Assert.True(code == Program.Ok, output);
        Assert.Contains("access     not checked (run elevated)", output);
        Assert.DoesNotContain(missing, output);
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir.Path, "config", "nonce")));
    }

    [Fact]
    public async Task Elevated_doctor_says_when_the_door_does_not_open()
    {
        // No nonce folder (the install did not create it): an error naming the upgrade script, not silence.
        var socket = SocketPath();
        await Start(new ServiceListen(socket, null), ServiceInstall.Service);

        var (code, output) = Doctor(Host(extra: new() { ["TERROIR_SOCKET"] = socket }, serviceInstall: true), new FakeDoctorProbes { Elevated = true });

        Assert.Equal(Program.Found, code);
        Assert.Contains("access     ERROR", output);
        Assert.Contains("upgrade", output);
    }

    [Fact]
    public async Task Elevated_doctor_checks_the_nonce_folder_and_names_the_upgrade_script()
    {
        var socket = SocketPath();
        await Start(new ServiceListen(socket, null), ServiceInstall.Service, door: Door());
        var asked = new List<string>();

        var (okCode, ok) = Doctor(Host(extra: new() { ["TERROIR_SOCKET"] = socket }, serviceInstall: true),
            new FakeDoctorProbes { Elevated = true, NonceProblem = (folder, account) => { asked.Add(folder + "|" + account); return null; } });
        var (badCode, bad) = Doctor(Host(extra: new() { ["TERROIR_SOCKET"] = socket }, serviceInstall: true),
            new FakeDoctorProbes { Elevated = true, NonceProblem = (_, _) => "a user can list it" });
        Assert.EndsWith("nonce|terroir", Assert.Single(asked.Distinct()));
        Assert.Contains("nonce      ok", ok);
        Assert.Equal(Program.Found, badCode);
        Assert.Contains("nonce      ERROR", bad);
        Assert.Contains("a user can list it", bad);
        Assert.Contains("upgrade", bad[bad.IndexOf("nonce      ERROR", StringComparison.Ordinal)..]);
        Assert.True(okCode == Program.Ok, ok);
    }

    [Fact]
    public async Task Unelevated_doctor_does_not_check_the_nonce_folder()
    {
        var socket = SocketPath();
        await Start(new ServiceListen(socket, null), ServiceInstall.Service);

        var (_, output) = Doctor(Host(extra: new() { ["TERROIR_SOCKET"] = socket }, serviceInstall: true),
            new FakeDoctorProbes { Elevated = false, NonceProblem = (_, _) => throw new InvalidOperationException("must not be asked") });

        Assert.Contains("nonce      not checked (run elevated)", output);
    }

    [Fact]
    public async Task Doctor_flags_install_folders_the_user_can_write()
    {
        var socket = SocketPath();
        await Start(new ServiceListen(socket, null), ServiceInstall.Service);
        var probes = new FakeDoctorProbes { CanWrite = folder => folder == "/etc/terroir" };

        var (code, output) = Doctor(Host(extra: new() { ["TERROIR_SOCKET"] = socket }, serviceInstall: true), probes);

        Assert.Equal(Program.Found, code);
        Assert.Contains("your account can write /etc/terroir", output);
    }

    [Fact]
    public async Task An_elevated_doctor_leaves_the_rights_check_to_an_unelevated_run()
    {
        // A hosted runner, or an administrator's full token, can write every install folder.
        var socket = SocketPath();
        await Start(new ServiceListen(socket, null), ServiceInstall.Service, door: Door());
        var probes = new FakeDoctorProbes { CanWrite = _ => true, Elevated = true };

        var (code, output) = Doctor(Host(extra: new() { ["TERROIR_SOCKET"] = socket }, serviceInstall: true), probes);

        Assert.True(code == Program.Ok, output);
        Assert.Contains("run it unelevated", output);
        Assert.DoesNotContain("your account can write", output);
    }

    [Fact]
    public void Doctor_stops_on_a_mistyped_service_config_variable()
    {
        var error = new StringWriter();

        var code = Program.Run(["doctor"], new StringWriter(), error, Host(extra: new() { [Program.ServiceConfigVariable] = Path.Combine(_dir.Path, "typo.json") }));

        Assert.Equal(Program.Found, code);
        Assert.Contains($"{Program.ServiceConfigVariable} names", error.ToString());
    }

    [Fact]
    public void Doctor_warns_when_uac_never_notifies()
    {
        var (_, output) = Doctor(Host(HostOs.Windows, new() { ["ProgramData"] = _dir.Path, ["ProgramFiles"] = _dir.Path }),
            new FakeDoctorProbes { Uac = new UacSetting(1, 0) });

        Assert.Contains("WARN UAC never notifies", output);
    }

    [Fact]
    public void Doctor_warns_on_a_nopasswd_sudo_rule()
    {
        const string sudo = "User someone may run the following commands on example:\n    (ALL) NOPASSWD: ALL\n";

        var (_, output) = Doctor(Host(), new FakeDoctorProbes { Sudo = sudo });

        Assert.Contains("WARN a NOPASSWD sudo rule", output);
    }

    [Fact]
    public void Doctor_says_macos_is_untested()
    {
        var (_, output) = Doctor(Host(HostOs.MacOS));

        Assert.Contains("macOS is untested", output);
    }

    [Fact]
    public void Secret_lines()
    {
        var none = Terroir.Cli.Doctor.SecretFindings(0);
        var unreadable = Terroir.Cli.Doctor.SecretFindings(-1);

        Assert.StartsWith("WARN the leak detector watches nothing", Assert.Single(none));
        Assert.Contains("terroir secret set", none[0]);
        Assert.StartsWith("ERROR ", Assert.Single(unreadable));
        Assert.Contains("remove secrets.json", unreadable[0]);
        Assert.Empty(Terroir.Cli.Doctor.SecretFindings(1));
        Assert.Empty(Terroir.Cli.Doctor.SecretFindings(12));
    }

    [Fact]
    public async Task Doctor_reports_the_secret_count_the_service_holds()
    {
        var socket = SocketPath();
        await Start(new ServiceListen(socket, null), ServiceInstall.Service);

        var (code, output) = Doctor(Host(extra: new() { ["TERROIR_SOCKET"] = socket }, serviceInstall: true));

        Assert.True(code == Program.Ok, output);
        Assert.Contains("WARN the leak detector watches nothing", output);
    }

    [Fact]
    public void Uninstall_hint_names_the_service_steps_on_a_service_install()
    {
        var output = new StringWriter();

        Program.Run(["uninstall-hint"], output, new StringWriter(), Host(serviceInstall: true));

        Assert.Contains("terroir service script uninstall", output.ToString());
        Assert.DoesNotContain("docker compose down", output.ToString());
    }

    [Fact]
    public void Uninstall_hint_names_the_container_steps_otherwise()
    {
        var output = new StringWriter();

        Program.Run(["uninstall-hint"], output, new StringWriter(), Host());

        Assert.Contains("docker compose down", output.ToString());
        Assert.Contains("docker image rm terroir/terroir:", output.ToString());
        Assert.DoesNotContain("apdlc", output.ToString());
        Assert.DoesNotContain("agentic-pdlc", output.ToString());
    }

    // The hint names the marketplace the repository really declares, or its removal step fails.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Uninstall_hint_removes_the_marketplace_by_its_declared_name(bool serviceInstall)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "terroir.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        using var marketplace = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(dir.FullName, ".claude-plugin", "marketplace.json")));
        var name = marketplace.RootElement.GetProperty("name").GetString();
        var output = new StringWriter();

        Program.Run(["uninstall-hint"], output, new StringWriter(), Host(serviceInstall: serviceInstall));

        var removal = System.Text.RegularExpressions.Regex.Match(output.ToString(), @"claude plugin marketplace remove (\S+)");
        Assert.True(removal.Success, "the hint names no marketplace removal");
        Assert.Equal(name, removal.Groups[1].Value);
        // Without a scope, Claude Code looks in the user's only and fails for a Project's install.
        Assert.Contains("claude plugin uninstall terroir-core --scope project in each Project,", output.ToString());
    }

    // The old plugin's hook finds no service once terroir replaced it, and blocks every call.
    [Theory]
    [InlineData(".claude/settings.json", "user")]
    [InlineData("project/.claude/settings.json", "project")]
    [InlineData("project/.claude/settings.local.json", "local")]
    public void The_plugin_of_the_old_name_is_an_error_naming_both_commands(string file, string scope)
    {
        const string content = """{ "enabledPlugins": { "apdlc-core@apdlc": true, "other@somewhere": true } }""";
        var settings = _dir.Write(file, content);

        var (code, output) = Doctor(PluginHost());

        Assert.Equal(Program.Found, code);
        var line = Assert.Single(output.Split('\n'), l => l.StartsWith("plugin", StringComparison.Ordinal));
        Assert.StartsWith("plugin     ERROR ", line);
        Assert.Contains($"claude plugin uninstall apdlc-core --scope {scope}", line);
        Assert.Contains($"claude plugin install terroir-core@terroir --scope {scope}", line);
        Assert.Contains(Path.GetFileName(settings), line);
        // A session may run doctor: only an elevated one names a Project.
        var root = Path.Combine(_dir.Path, "project");
        Assert.DoesNotContain(root, output);
        var (_, elevated) = Doctor(PluginHost(), new FakeDoctorProbes { Elevated = true });
        var named = Assert.Single(elevated.Split('\n'), l => l.StartsWith("plugin", StringComparison.Ordinal));
        Assert.Equal(scope != "user", named.Contains(root, StringComparison.Ordinal));

        Assert.Equal(content, File.ReadAllText(settings));
    }

    [Fact]
    public void The_plugin_of_the_old_name_is_found_in_the_folder_CLAUDE_CONFIG_DIR_names()
    {
        _dir.Write("elsewhere/settings.json", """{ "enabledPlugins": { "apdlc-core@apdlc": true } }""");

        var (_, output) = Doctor(PluginHost(new() { ["CLAUDE_CONFIG_DIR"] = Path.Combine(_dir.Path, "elsewhere") }));

        Assert.Contains("claude plugin uninstall apdlc-core --scope user", output);
    }

    [Theory]
    [InlineData("""{ "enabledPlugins": { "apdlc-core@apdlc": false, "terroir-core@terroir": true } }""")]
    [InlineData("""{ "enabledPlugins": { "apdlc-core-tools@somewhere": true } }""")]
    [InlineData("""{ "enabledPlugins": [] }""")]
    [InlineData("""{ "note": "apdlc-core@apdlc" }""")]
    [InlineData("[]")]
    public void No_plugin_line_without_the_old_plugin_enabled(string settings)
    {
        _dir.Write(".claude/settings.json", settings);

        Assert.DoesNotContain("\nplugin ", Doctor(PluginHost()).Output);
    }

    [Fact]
    public void Settings_that_cannot_be_read_are_said_and_are_no_error()
    {
        _dir.Write(".claude/settings.json", "{ not json");

        var (_, output) = Doctor(PluginHost());

        Assert.Contains("plugin     not checked: ", output);
        Assert.DoesNotContain("plugin     ERROR", output);
    }

    // Valid JSON on both sides of the limit: only the length tells them apart.
    [Theory]
    [InlineData(".claude/settings.json")]
    [InlineData("project/.claude/settings.local.json")]
    public void Settings_over_the_limit_are_said_to_be_unread(string file)
    {
        const string line = "// a comment, which settings may hold\n";
        var path = _dir.Write(file, "{}\n" + string.Concat(Enumerable.Repeat(line, 1000)));
        Assert.DoesNotContain("\nplugin ", Doctor(PluginHost()).Output);

        File.AppendAllText(path, string.Concat(Enumerable.Repeat(line, PlainFile.MaxBytes / line.Length)));

        Assert.Contains("\nplugin     not checked: ", Doctor(PluginHost()).Output);
    }

    // A program run in a Project can put a pipe, or a link to a device that never ends, in their place.
    [PosixTheory]
    [InlineData(".claude/settings.json", "pipe")]
    [InlineData(".claude/settings.json", "device")]
    [InlineData("project/.claude/settings.json", "pipe")]
    [InlineData("project/.claude/settings.local.json", "device")]
    public async Task Settings_that_never_end_are_not_waited_for(string file, string kind)
    {
        var path = _dir.Write(file, "{}");
        File.Delete(path);
        if (kind == "device")
        {
            File.CreateSymbolicLink(path, "/dev/zero");
        }
        else
        {
            using var make = System.Diagnostics.Process.Start("mkfifo", [path]);
            await make.WaitForExitAsync();
            Assert.Equal(0, make.ExitCode);
        }

        var host = PluginHost();
        var (_, output) = await Task.Run(() => Doctor(host)).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Contains("\nplugin     not checked: ", output);
        Assert.DoesNotContain("plugin     ERROR", output);
    }

    [PosixFact]
    public void Settings_behind_a_link_still_read()
    {
        var real = _dir.Write("shared/settings.json", """{ "enabledPlugins": { "apdlc-core@apdlc": true } }""");
        Directory.CreateDirectory(Path.Combine(_dir.Path, ".claude"));
        File.CreateSymbolicLink(Path.Combine(_dir.Path, ".claude", "settings.json"), real);

        Assert.Contains("claude plugin uninstall apdlc-core --scope user", Doctor(PluginHost()).Output);
    }

    // The user's folder is the temporary one; the one registered Project is <temp>/project.
    private FakeHost PluginHost(Dictionary<string, string>? extra = null)
    {
        var vars = new Dictionary<string, string>
        {
            [Program.ServiceConfigVariable] = _dir.Write("config/service.json", $"{{ \"projects\": [{Json(Path.Combine(_dir.Path, "project"))}] }}"),
            ["TERROIR_SOCKET"] = Path.Combine(_socketDir, "none.sock"),
        };
        foreach (var (k, v) in extra ?? [])
        {
            vars[k] = v;
        }

        return new FakeHost(OperatingSystem.IsWindows() ? HostOs.Windows : HostOs.Linux, _dir.Path, vars);
    }

    [Theory]
    [InlineData(HostOs.Windows)]
    [InlineData(HostOs.Linux)]
    [InlineData(HostOs.MacOS)]
    public void A_service_of_the_old_name_is_an_error_naming_the_migrate_script(HostOs os)
    {
        var (code, output) = Doctor(Host(os), new FakeDoctorProbes { LegacyService = true });

        Assert.Equal(1, code);
        Assert.Contains("the service apdlc (the name before terroir) is still registered", output);
        Assert.Contains("terroir service script migrate", output);
        Assert.DoesNotContain("terroir service script migrate", Doctor(Host(os), new FakeDoctorProbes()).Output);
    }

    [Theory]
    [InlineData(HostOs.Windows, @"SYSTEM\CurrentControlSet\Services\apdlc")]
    [InlineData(HostOs.Linux, "/etc/systemd/system/apdlc.service")]
    [InlineData(HostOs.MacOS, "/Library/LaunchDaemons/apdlc.plist")]
    public void The_old_service_is_looked_up_where_its_install_registered_it(HostOs os, string expected) =>
        Assert.Equal(expected, LegacyNames.Registration(os));
}

/// <summary>Sample OS state for <c>doctor</c>; by default, nothing to report.</summary>
internal sealed class FakeDoctorProbes : IDoctorProbes
{
    public string? Netsh { get; init; }

    public UacSetting? Uac { get; init; }

    public string? Sudo { get; init; }

    public SocketAccess? Socket { get; init; }

    public Func<string, bool?> CanWrite { get; init; } = _ => null;

    public bool Elevated { get; init; }

    public Func<string, string, string?> NonceProblem { get; init; } = (_, _) => null;

    public bool LegacyService { get; init; }

    public bool LegacyServiceRegistered() => LegacyService;

    public bool IsElevated() => Elevated;

    public TimeSpan PatternTimeLimit() => RegexTimeout.Value;

    public string? ExcludedPortRanges() => Netsh;

    public UacSetting? UacSettings() => Uac;

    public string? SudoRules() => Sudo;

    public SocketAccess? SocketAccess(string path) => Socket;

    public bool? UserCanWrite(string folder) => CanWrite(folder);

    public string? NonceFolderProblem(string folder, string account) => NonceProblem(folder, account);

    public Func<string, bool?> SocketConnects { get; init; } = _ => null;

    public List<string> SocketFoldersTried { get; } = [];

    public bool? SocketFolderConnects(string folder)
    {
        SocketFoldersTried.Add(folder);
        return SocketConnects(folder);
    }
}
