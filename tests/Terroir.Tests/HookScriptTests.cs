using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Terroir.Cli;
using Terroir.Core.Platform;

namespace Terroir.Tests;

/// <summary>
/// The plugin's hook script, <c>send.sh &lt;event&gt;</c>, run by bash as Claude Code runs it (Git
/// Bash on Windows): it posts the payload over the socket when <c>TERROIR_SOCKET</c> is set or the
/// service's config file exists (a service install), else over loopback TCP, never falls back from
/// a socket to TCP, and exits
/// 2 on any failure (design, section 2a).
/// </summary>
public sealed class HookScriptTests : IAsyncLifetime
{
    private const string Payload = """{"session_id":"t","hook_event_name":"PreToolUse","tool_name":"Read","cwd":"/home/someone","tool_input":{}}""";
    private readonly TempDir _data = new();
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

        _data.Dispose();
        try
        {
            Directory.Delete(_socketDir, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "terroir.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("terroir.slnx not found above the test output");
    }

    private string SocketPath()
    {
        Directory.CreateDirectory(_socketDir);
        var path = Path.Combine(_socketDir, "terroir.sock");
        Assert.True(Service.SocketPathFits(path, Service.SocketPathLimit), $"test socket path is {path.Length} characters");
        return path;
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private async Task<WebApplication> Start(ServiceListen listen)
    {
        var host = new FakeHost(HostOs.Linux, "/home/someone", new() { [DataRoot.OverrideVariable] = _data.Path });
        var app = Service.Build(host, listen, ServiceInstall.Manual);
        _apps.Add(app);
        await app.StartAsync();
        return app;
    }

    private static async Task<string> AnswerOverSocket(string path)
    {
        using var client = new HttpClient(new SocketsHttpHandler
        {
            ConnectCallback = async (_, token) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), token);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        })
        { BaseAddress = new Uri("http://terroir") };
        using var response = await client.PostAsync("/hook/PreToolUse", new StringContent(Payload));
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }

    private sealed record Run(int ExitCode, string Stdout, string Stderr);

    /// <summary>
    /// Runs <c>bash send.sh &lt;event&gt;</c> with the payload on stdin. The transport variables of
    /// the test runner are cleared, and on Windows ProgramData points at an empty folder, so the
    /// machine's own socket can never answer for the test.
    /// </summary>
    private Run Send(string hookEvent, Dictionary<string, string> env, string payload = Payload, bool withoutProgramData = false)
    {
        var script = Path.Combine(RepoRoot(), "plugins", "terroir-core", "hooks", "send.sh").Replace('\\', '/');
        var start = new ProcessStartInfo(BashFactAttribute.Bash!)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(script);
        start.ArgumentList.Add(hookEvent);
        ChildEnvironment.RemoveLegacyNames(start);
        start.Environment.Remove("TERROIR_SOCKET");
        start.Environment.Remove("TERROIR_PORT");
        start.Environment.Remove("PROGRAMDATA");
        if (withoutProgramData)
        {
            start.Environment.Remove("ProgramData");
        }
        else
        {
            start.Environment["ProgramData"] = Path.Combine(_data.Path, "no-programdata");
        }

        foreach (var (k, v) in env)
        {
            start.Environment[k] = v;
        }

        using var process = Process.Start(start)!;
        try
        {
            process.StandardInput.Write(payload);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The hook may refuse before it reads its input (an unknown event exits 2 at once), so
            // the pipe can be closed under the write; its exit code below is what the test judges.
        }
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromSeconds(30)))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("send.sh did not exit within 30 seconds");
        }

        return new Run(process.ExitCode, stdout.Result, stderr.Result);
    }

    private static string Port(int port) => port.ToString(System.Globalization.CultureInfo.InvariantCulture);

    [BashFact]
    public async Task Posts_over_the_socket_when_terroir_socket_is_set()
    {
        var path = SocketPath();
        await Start(new ServiceListen(path, null));

        var run = Send("PreToolUse", new() { ["TERROIR_SOCKET"] = path, ["TERROIR_PORT"] = Port(FreePort()) });

        Assert.True(run.ExitCode == 0, $"exit {run.ExitCode}: {run.Stderr}");
        Assert.Equal(await AnswerOverSocket(path), run.Stdout);
    }

    [BashFact]
    public async Task Posts_over_tcp_when_no_socket_exists()
    {
        var port = FreePort();
        await Start(new ServiceListen(null, $"http://127.0.0.1:{Port(port)}"));

        var run = Send("PreToolUse", new() { ["TERROIR_PORT"] = Port(port) });

        Assert.True(run.ExitCode == 0, $"exit {run.ExitCode}: {run.Stderr}");
        Assert.StartsWith("{", run.Stdout);
    }

    // A service install is known by its service.json (design 2a, rule 3): then the socket only, so
    // a program squatting the port can never answer for a stopped service that removed its socket.
    private static void WriteServiceConfig(string programData)
    {
        var config = Path.Combine(programData, "terroir", "config", "service.json");
        Directory.CreateDirectory(Path.GetDirectoryName(config)!);
        File.WriteAllText(config, "{}");
    }

    [WindowsBashFact]
    public void A_service_install_without_its_socket_exits_2_and_never_tries_tcp()
    {
        var programData = Path.Combine(_data.Path, "pd");
        WriteServiceConfig(programData);
        using var tcp = new CountingTcpService();

        var run = Send("PreToolUse", new() { ["ProgramData"] = programData, ["TERROIR_PORT"] = Port(tcp.Port) });

        Assert.Equal(2, run.ExitCode);
        Assert.Equal(0, tcp.Connections);
    }

    [WindowsBashFact]
    public void Without_programdata_on_windows_the_hook_exits_2_and_never_tries_tcp()
    {
        // The CLI cannot tell the service layout without ProgramData and refuses; the hook does too,
        // rather than take TCP, where a squatter could answer for a service install.
        using var tcp = new CountingTcpService();

        var run = Send("PreToolUse", new() { ["TERROIR_PORT"] = Port(tcp.Port) }, withoutProgramData: true);

        Assert.Equal(2, run.ExitCode);
        Assert.Contains("ProgramData", run.Stderr);
        Assert.Equal(0, tcp.Connections);
    }

    [WindowsBashFact]
    public void A_socket_file_without_a_service_config_leaves_tcp()
    {
        // Only the config marks a service install; a stray socket file alone does not.
        var programData = Path.Combine(_data.Path, "pd");
        var sock = Path.Combine(programData, "terroir", "run", "terroir.sock");
        Directory.CreateDirectory(Path.GetDirectoryName(sock)!);
        File.WriteAllText(sock, "not served");
        using var tcp = new CountingTcpService();

        var run = Send("PreToolUse", new() { ["ProgramData"] = programData, ["TERROIR_PORT"] = Port(tcp.Port) });

        Assert.True(run.ExitCode == 0, $"exit {run.ExitCode}: {run.Stderr}");
        Assert.Equal(1, tcp.Connections);
    }

    [WindowsBashFact]
    public async Task Posts_over_the_default_socket_on_a_service_install()
    {
        // The layout adds terroir\run\terroir.sock; a short folder keeps the whole within the cap.
        var programData = Path.Combine(ServiceTestKit.SocketRoot(), "p" + Guid.NewGuid().ToString("N")[..4]);
        var path = Path.Combine(programData, "terroir", "run", "terroir.sock");
        Assert.True(Service.SocketPathFits(path, Service.SocketPathLimit), $"test socket path is {path.Length} characters");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        WriteServiceConfig(programData);
        try
        {
            var app = await Start(new ServiceListen(path, null));
            using var tcp = new CountingTcpService();

            var run = Send("PreToolUse", new() { ["ProgramData"] = programData, ["TERROIR_PORT"] = Port(tcp.Port) });

            Assert.True(run.ExitCode == 0, $"exit {run.ExitCode}: {run.Stderr}");
            Assert.Equal(await AnswerOverSocket(path), run.Stdout);
            Assert.Equal(0, tcp.Connections);

            await app.StopAsync();
            await app.DisposeAsync();
            _apps.Remove(app);
        }
        finally
        {
            Directory.Delete(programData, recursive: true);
        }
    }

    [BashFact]
    public void A_dead_socket_exits_2_and_never_tries_tcp()
    {
        var path = SocketPath();
        File.WriteAllText(path, "a socket file nobody serves");
        using var tcp = new CountingTcpService();

        var run = Send("PreToolUse", new() { ["TERROIR_SOCKET"] = path, ["TERROIR_PORT"] = Port(tcp.Port) });

        Assert.Equal(2, run.ExitCode);
        Assert.Equal(0, tcp.Connections);
    }

    [BashFact]
    public async Task An_http_error_from_the_service_exits_2()
    {
        // The service answers HTTP 400 to a payload it cannot read.
        var path = SocketPath();
        await Start(new ServiceListen(path, null));

        var run = Send("PreToolUse", new() { ["TERROIR_SOCKET"] = path }, payload: "not json");

        Assert.Equal(2, run.ExitCode);
    }

    [BashFact]
    public void Service_down_exits_2()
    {
        var run = Send("PreToolUse", new() { ["TERROIR_PORT"] = Port(FreePort()) });

        Assert.Equal(2, run.ExitCode);
    }

    [BashFact]
    public void An_empty_event_exits_2()
    {
        using var tcp = new CountingTcpService();

        var run = Send("", new() { ["TERROIR_PORT"] = Port(tcp.Port) });

        Assert.Equal(2, run.ExitCode);
        Assert.Equal(0, tcp.Connections);
    }

    [BashFact]
    public void An_unknown_event_exits_2_without_a_request()
    {
        using var tcp = new CountingTcpService();

        foreach (var hookEvent in new[] { "Bogus", "../health", "PreToolUse?x=1" })
        {
            var run = Send(hookEvent, new() { ["TERROIR_PORT"] = Port(tcp.Port) });
            Assert.True(run.ExitCode == 2, $"{hookEvent}: exit {run.ExitCode}");
        }

        Assert.Equal(0, tcp.Connections);
    }

    // The rename to terroir: a variable left from before it is refused, never silently ignored. The
    // working transport beside it proves that the refusal, not a missing service, stops the call.
    [BashFact]
    public void A_leftover_apdlc_variable_exits_2_and_is_named_without_its_value()
    {
        using var tcp = new CountingTcpService();

        var run = Send("PreToolUse", new() { ["APDLC_SOCKET"] = "value-never-printed", ["TERROIR_PORT"] = Port(tcp.Port) });

        Assert.Equal(2, run.ExitCode);
        Assert.Contains("APDLC_SOCKET (now TERROIR_SOCKET)", run.Stderr);
        Assert.DoesNotContain("value-never-printed", run.Stderr + run.Stdout);
        Assert.Equal(0, tcp.Connections);
    }

    [BashFact]
    public void Every_leftover_variable_is_named_in_any_case_even_empty_or_beside_its_new_name()
    {
        using var tcp = new CountingTcpService();

        var run = Send("PreToolUse", new() { ["apdlc_mode"] = "shadow", ["Apdlc_Data"] = "", ["APDLC_PORT"] = "1", ["TERROIR_PORT"] = Port(tcp.Port) });

        Assert.Equal(2, run.ExitCode);
        Assert.Contains("APDLC_PORT (now TERROIR_PORT)", run.Stderr);
        Assert.Contains("Apdlc_Data (now TERROIR_DATA)", run.Stderr);
        Assert.Contains("apdlc_mode (now TERROIR_MODE)", run.Stderr);
        Assert.Equal(0, tcp.Connections);
    }

    [BashFact]
    public void A_value_or_another_name_that_only_mentions_the_old_prefix_is_not_refused()
    {
        using var tcp = new CountingTcpService();

        var run = Send("PreToolUse", new()
        {
            ["SOME_NOTES"] = "first line\nAPDLC_PORT=1\napdlc_mode=shadow",
            ["MY_APDLC_PORT"] = "1",
            ["APDLCX"] = "1",
            ["TERROIR_PORT"] = Port(tcp.Port),
        });

        Assert.True(run.ExitCode == 0, $"exit {run.ExitCode}: {run.Stderr}");
        Assert.Equal(1, tcp.Connections);
    }

    // The hook runs on every tool call and a process is slow to start on Windows, so awk runs only
    // when the shell's own variables mention the old prefix. BASH_ENV puts a counting awk in front.
    [BashFact]
    public void Awk_runs_only_when_the_old_prefix_appears()
    {
        using var tcp = new CountingTcpService();
        var marker = Path.Combine(_data.Path, "awk-ran");
        var intercept = _data.Write("bash-env.sh", $"awk() {{ : > '{marker.Replace('\\', '/')}'; command awk \"$@\"; }}\n");
        (string Name, string Value, bool AwkRuns, int Exit)[] cases =
        [
            ("TERROIR_MODE", "shadow", false, 0),
            ("SOME_NOTES", "mentions Apdlc_port", true, 0),
            ("apdlc_mode", "shadow", true, 2),
            ("Apdlc_Mode", "", true, 2),
        ];
        foreach (var (name, value, awkRuns, exit) in cases)
        {
            File.Delete(marker);

            var run = Send("PreToolUse", new() { [name] = value, ["BASH_ENV"] = intercept.Replace('\\', '/'), ["TERROIR_PORT"] = Port(tcp.Port) });

            Assert.True(run.ExitCode == exit, $"{name}: exit {run.ExitCode}: {run.Stderr}");
            Assert.True(awkRuns == File.Exists(marker), $"{name}: awk ran: {!awkRuns}");
        }
    }

    [BashFact]
    public void The_counting_service_sees_a_tcp_post()
    {
        // The control for the zero counts above: the same listener does see the script's request.
        using var tcp = new CountingTcpService();

        var run = Send("PreToolUse", new() { ["TERROIR_PORT"] = Port(tcp.Port) });

        Assert.True(run.ExitCode == 0, $"exit {run.ExitCode}: {run.Stderr}");
        Assert.Equal(1, tcp.Connections);
    }

    [Fact]
    public void The_script_has_lf_line_endings_and_no_em_dash()
    {
        var bytes = File.ReadAllBytes(Path.Combine(RepoRoot(), "plugins", "terroir-core", "hooks", "send.sh"));
        Assert.DoesNotContain((byte)'\r', bytes);
        Assert.DoesNotContain((char)0x2014, Encoding.UTF8.GetString(bytes)); // the em dash
    }

    /// <summary>
    /// A loopback listener that answers any request with HTTP 200 and counts the connections made
    /// to it, accepted or still waiting in the backlog.
    /// </summary>
    private sealed class CountingTcpService : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        private int _accepted;

        public CountingTcpService()
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _loop = Task.Run(Accept);
        }

        public int Port { get; }

        public int Connections
        {
            get
            {
                // Let the accept loop drain a connection the kernel already took.
                for (var i = 0; i < 20 && _listener.Pending(); i++)
                {
                    Thread.Sleep(50);
                }

                return Volatile.Read(ref _accepted) + (_listener.Pending() ? 1 : 0);
            }
        }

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

                Interlocked.Increment(ref _accepted);
                using (client)
                {
                    var stream = client.GetStream();
                    var buffer = new byte[8192];
                    var head = new StringBuilder();
                    try
                    {
                        while (!head.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                        {
                            var read = await stream.ReadAsync(buffer, _stop.Token);
                            if (read == 0)
                            {
                                break;
                            }

                            head.Append(Encoding.ASCII.GetString(buffer, 0, read));
                        }

                        // A short pause lets curl send the body before the answer closes the connection.
                        await Task.Delay(100, _stop.Token);
                        var answer = "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}"u8.ToArray();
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
}

/// <summary>
/// A fact that needs bash: Git Bash on Windows (never WSL's bash in System32), bash on PATH
/// elsewhere. Skipped, with the reason shown, only on a machine without it.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class BashFactAttribute : FactAttribute
{
    public static readonly string? Bash = Find();

    public BashFactAttribute()
    {
        if (Bash is null)
        {
            Skip = OperatingSystem.IsWindows()
                ? "bash not found: install Git for Windows (Git Bash runs the plugin's hooks)"
                : "bash not found on PATH";
        }
        else if (InstalledServiceMarker() is { } marker)
        {
            Skip = $"a service install is present on this machine ({marker} exists, at a fixed path a test cannot redirect): the hook would use its socket, not the test's";
        }
    }

    /// <summary>
    /// On Linux and macOS the service's config and socket sit at fixed paths; when either exists the
    /// script takes the machine's own install. Windows' paths follow ProgramData, which the tests
    /// redirect, so nothing is skipped there.
    /// </summary>
    internal static string? InstalledServiceMarker()
    {
        string[] markers = OperatingSystem.IsLinux() ? ["/etc/terroir/service.json", "/run/terroir/terroir.sock"]
            : OperatingSystem.IsMacOS() ? ["/Library/Application Support/terroir/config/service.json", "/var/run/terroir/terroir.sock"]
            : [];
        return markers.FirstOrDefault(File.Exists);
    }

    private static string? Find()
    {
        var path = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        if (OperatingSystem.IsWindows())
        {
            var candidates = new List<string>();
            foreach (var root in new[] { Environment.GetEnvironmentVariable("ProgramFiles"), Environment.GetEnvironmentVariable("ProgramW6432") })
            {
                if (!string.IsNullOrEmpty(root))
                {
                    candidates.Add(Path.Combine(root, "Git", "bin", "bash.exe"));
                }
            }

            // git.exe sits in Git\cmd (or Git\bin); bash.exe in Git\bin.
            foreach (var dir in path)
            {
                if (File.Exists(Path.Combine(dir, "git.exe")) && Directory.GetParent(dir) is { } gitRoot)
                {
                    candidates.Add(Path.Combine(gitRoot.FullName, "bin", "bash.exe"));
                }
            }

            return candidates.FirstOrDefault(File.Exists);
        }

        return path.Select(dir => Path.Combine(dir, "bash")).Concat(["/bin/bash"]).FirstOrDefault(File.Exists);
    }
}

/// <summary>
/// A bash fact that needs Windows: there the service layout follows ProgramData, which a test can
/// point at a folder of its own. On Linux and macOS the service config path is fixed.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class WindowsBashFactAttribute : FactAttribute
{
    public WindowsBashFactAttribute()
    {
        Skip = !OperatingSystem.IsWindows()
            ? "the service config path can be redirected only on Windows (ProgramData); on Linux and macOS it is fixed"
            : new BashFactAttribute().Skip;
    }
}
