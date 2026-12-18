using System.Net;
using System.Net.Sockets;
using Apdlc.Cli;
using Apdlc.Core.Platform;
using Microsoft.AspNetCore.Builder;

namespace Apdlc.Tests;

/// <summary>
/// How the service listens: a Unix domain socket, loopback TCP on port 27613 by default, and every
/// TCP request a browser could send (an Origin header, a foreign Host) refused.
/// </summary>
public sealed class ServiceTransportTests : IAsyncLifetime
{
    private readonly TempDir _data = new();
    private readonly string _socketDir;
    private readonly List<WebApplication> _apps = [];

    public ServiceTransportTests()
    {
        // Not under %TEMP%: a socket there binds but cannot be connected to on some Windows
        // machines (spike, 2026-11-29). The project's obj folder (beside bin, git-ignored) is shorter
        // than the test output folder, which keeps the path within the cap.
        _socketDir = Path.Combine(ProjectObj(), "sock", Guid.NewGuid().ToString("N")[..8]);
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

    private string SocketPath()
    {
        var path = Path.Combine(_socketDir, "apdlc.sock");
        Assert.True(Service.SocketPathFits(path, Service.SocketPathLimit), $"test socket path is {path.Length} characters");
        return path;
    }

    private FakeHost Host(Dictionary<string, string>? extra = null)
    {
        var vars = new Dictionary<string, string> { [DataRoot.OverrideVariable] = _data.Path };
        foreach (var (k, v) in extra ?? [])
        {
            vars[k] = v;
        }

        return new FakeHost(HostOs.Linux, "/home/someone", vars);
    }

    private async Task<WebApplication> Start(ServiceListen listen, ServiceInstall install = ServiceInstall.Manual, FakeHost? host = null)
    {
        var app = Service.Build(host ?? Host(), listen, install);
        _apps.Add(app);
        await app.StartAsync();
        return app;
    }

    private static HttpClient SocketClient(string path) =>
        new(new SocketsHttpHandler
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
        { BaseAddress = new Uri("http://apdlc") };

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<HttpStatusCode> Send(int port, HttpMethod method, string path, string? hostHeader = null, string? origin = null)
    {
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(method, $"http://127.0.0.1:{port}{path}");
        if (hostHeader is not null)
        {
            request.Headers.Host = hostHeader;
        }

        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        if (method == HttpMethod.Post)
        {
            request.Content = new StringContent("{\"session_id\":\"t\",\"tool_name\":\"Read\",\"cwd\":\"/home/someone\",\"tool_input\":{}}");
        }

        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    [Fact]
    public void Default_listen_is_port_27613() => Assert.Equal("http://127.0.0.1:27613", Service.DefaultListen);

    [Fact]
    public async Task Answers_health_over_a_unix_socket()
    {
        var path = SocketPath();
        await Start(new ServiceListen(path, null));

        using var client = SocketClient(path);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.Add("Origin", "https://example.org"); // a socket is out of a browser's reach
        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"product\":\"apdlc\"", body);
        Assert.Contains("\"transport\":\"socket\"", body);
        Assert.Contains("\"install\":\"manual\"", body);
    }

    [Fact]
    public async Task Health_names_both_transports_and_the_install()
    {
        var port = FreePort();
        await Start(new ServiceListen(SocketPath(), $"http://127.0.0.1:{port}"), ServiceInstall.Container);

        using var client = new HttpClient();
        var body = await client.GetStringAsync($"http://127.0.0.1:{port}/health");

        Assert.Contains("\"transport\":\"socket+tcp\"", body);
        Assert.Contains("\"install\":\"container\"", body);
    }

    [Fact]
    public async Task A_stale_socket_file_is_replaced()
    {
        var path = SocketPath();
        Directory.CreateDirectory(_socketDir);
        await File.WriteAllTextAsync(path, "left over by a crashed run");

        await Start(new ServiceListen(path, null));

        using var client = SocketClient(path);
        Assert.Contains("\"status\":\"ok\"", await client.GetStringAsync("/health"));
    }

    [Fact]
    public async Task A_live_socket_is_not_taken_over()
    {
        var path = SocketPath();
        await Start(new ServiceListen(path, null));

        var e = Assert.Throws<IOException>(() => Service.PrepareSocket(path));
        Assert.Contains("another apdlc", e.Message);
        Assert.Contains(path, e.Message);
    }

    [Theory]
    [InlineData(SocketError.ConnectionRefused, true)] // no listener on the socket file, or a plain file
    [InlineData(SocketError.AccessDenied, false)] // the service's socket, the caller not allowed
    [InlineData(SocketError.WouldBlock, false)] // EAGAIN: a full accept queue
    [InlineData(SocketError.TryAgain, false)]
    [InlineData(SocketError.TimedOut, false)]
    [InlineData(SocketError.InvalidArgument, false)]
    [InlineData(SocketError.ConnectionReset, false)]
    [InlineData(SocketError.AddressNotAvailable, false)]
    public void Only_a_refused_connection_proves_a_socket_file_stale(SocketError error, bool stale)
    {
        var probe = Service.Classify(new SocketException((int)error));

        Assert.Equal(stale ? SocketProbeOutcome.Stale : SocketProbeOutcome.Unknown, probe.Outcome);
    }

    [Fact]
    public void A_timeout_or_another_failure_cannot_tell()
    {
        Assert.Equal(SocketProbeOutcome.Unknown, Service.Classify(new OperationCanceledException()).Outcome);
        Assert.Equal(SocketProbeOutcome.Unknown, Service.Classify(new IOException("broken")).Outcome);
    }

    [Fact]
    public void A_socket_file_whose_state_cannot_be_told_is_left_alone()
    {
        var path = SocketPath();
        Directory.CreateDirectory(_socketDir);
        File.WriteAllText(path, "maybe the service's socket");

        var e = Assert.Throws<IOException>(() =>
            Service.PrepareSocket(path, _ => new SocketProbe(SocketProbeOutcome.Unknown, "connect failed: AccessDenied")));

        Assert.True(File.Exists(path));
        Assert.Contains("cannot tell", e.Message);
        Assert.Contains(path, e.Message);
        Assert.Contains("AccessDenied", e.Message);
    }

    [Fact]
    public void A_stale_file_that_cannot_be_removed_is_a_clear_error()
    {
        // A read-only file refuses deletion on Windows only; elsewhere the folder's mode decides.
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var path = SocketPath();
        Directory.CreateDirectory(_socketDir);
        File.WriteAllText(path, "stale");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            var e = Assert.Throws<IOException>(() =>
                Service.PrepareSocket(path, _ => new SocketProbe(SocketProbeOutcome.Stale, "connection refused")));
            Assert.Contains("cannot remove the stale socket file", e.Message);
            Assert.Contains(path, e.Message);
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    [Fact]
    public void A_socket_path_over_the_limit_is_refused()
    {
        var path = Path.Combine(_socketDir, new string('a', 120), "apdlc.sock");

        var e = Assert.Throws<IOException>(() => Service.Build(Host(), new ServiceListen(path, null), ServiceInstall.Manual));
        Assert.Contains(Service.SocketPathLimit.ToString(System.Globalization.CultureInfo.InvariantCulture), e.Message);
        Assert.Contains("bytes", e.Message);
    }

    // sun_path holds the path in bytes (UTF-8) and its terminating NUL: 104 on macOS, 108 elsewhere.
    [Theory]
    [InlineData(HostOs.MacOS, 104)]
    [InlineData(HostOs.Linux, 108)]
    [InlineData(HostOs.Windows, 108)]
    public void The_socket_path_limit_is_per_os(HostOs os, int limit)
    {
        Assert.Equal(limit, Service.SocketPathLimitOn(os));
    }

    [Fact]
    public void The_socket_path_limit_counts_utf8_bytes_and_the_terminating_nul()
    {
        Assert.True(Service.SocketPathFits(new string('a', 107), 108));
        Assert.False(Service.SocketPathFits(new string('a', 108), 108)); // 108 bytes and the NUL
        Assert.True(Service.SocketPathFits(new string((char)0xE9, 53), 108)); // e acute, two bytes each: 106 bytes
        Assert.False(Service.SocketPathFits(new string((char)0xE9, 54), 108)); // 54 characters, 108 bytes
    }

    [Fact]
    public void A_socket_path_of_few_characters_but_too_many_bytes_is_refused()
    {
        // Each of these characters is three bytes in UTF-8: well under the limit in characters, over it in bytes.
        var room = Service.SocketPathLimit - 1 - Path.Combine(_socketDir, "", "apdlc.sock").Length - 1;
        Assert.True(room >= 1, $"the test socket folder leaves no room ({_socketDir.Length} characters)");
        var path = Path.Combine(_socketDir, new string((char)0x20AC, room), "apdlc.sock");
        Assert.True(path.Length < Service.SocketPathLimit, $"the path must fit in characters ({path.Length})");

        var e = Assert.Throws<IOException>(() => Service.PrepareSocket(path, _ => new SocketProbe(SocketProbeOutcome.Stale, "unused")));
        Assert.Contains("bytes", e.Message);
    }

    // The service listens on loopback only (design, section 2a); only the container, whose port
    // compose publishes on the host's loopback, binds every interface.
    [Theory]
    [InlineData("http://0.0.0.0:{0}")]
    [InlineData("http://*:{0}")]
    [InlineData("http://+:{0}")]
    [InlineData("http://[::]:{0}")]
    [InlineData("http://192.0.2.1:{0}")]
    public void A_hand_run_service_refuses_a_non_loopback_address(string address)
    {
        var url = string.Format(System.Globalization.CultureInfo.InvariantCulture, address, FreePort());

        var e = Assert.Throws<ArgumentException>(() => Service.Build(Host(), new ServiceListen(null, url), ServiceInstall.Manual));
        Assert.Contains("APDLC_LISTEN", e.Message);
        Assert.DoesNotContain('\n', e.Message);
        Assert.DoesNotContain("(Parameter", e.Message);
        Assert.Throws<ArgumentException>(() => Service.Build(Host(), new ServiceListen(null, url), ServiceInstall.Service));
    }

    [Fact]
    public async Task The_container_may_bind_every_interface()
    {
        // Built, not started: binding every interface of the test machine is not the point.
        var app = Service.Build(Host(), new ServiceListen(null, $"http://0.0.0.0:{FreePort()}"), ServiceInstall.Container);
        await app.DisposeAsync();
    }

    [Theory]
    [InlineData("http://127.0.0.1:{0}")]
    [InlineData("http://[::1]:{0}")]
    [InlineData("http://localhost:{0}")]
    public async Task A_hand_run_service_binds_a_loopback_address(string address)
    {
        var port = FreePort();
        var url = string.Format(System.Globalization.CultureInfo.InvariantCulture, address, port);
        await Start(new ServiceListen(null, url));

        using var client = new HttpClient();
        using var response = await client.GetAsync(url.Replace("localhost", "127.0.0.1", StringComparison.Ordinal) + "/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Tcp_refuses_a_request_with_an_origin_header()
    {
        var port = FreePort();
        await Start(new ServiceListen(null, $"http://127.0.0.1:{port}"));

        Assert.Equal(HttpStatusCode.Forbidden, await Send(port, HttpMethod.Get, "/health", origin: "https://example.org"));
        Assert.Equal(HttpStatusCode.Forbidden, await Send(port, HttpMethod.Post, "/hook/PreToolUse", origin: "https://example.org"));
        Assert.Equal(HttpStatusCode.OK, await Send(port, HttpMethod.Post, "/hook/PreToolUse"));
    }

    [Fact]
    public async Task Tcp_refuses_a_foreign_host_header()
    {
        var port = FreePort();
        await Start(new ServiceListen(null, $"http://127.0.0.1:{port}"));

        Assert.Equal(HttpStatusCode.Forbidden, await Send(port, HttpMethod.Get, "/health", $"attacker.example:{port}"));
        Assert.Equal(HttpStatusCode.Forbidden, await Send(port, HttpMethod.Get, "/health", "localhost"));
        Assert.Equal(HttpStatusCode.Forbidden, await Send(port, HttpMethod.Get, "/health", $"localhost:{port + 1}"));
        Assert.Equal(HttpStatusCode.OK, await Send(port, HttpMethod.Get, "/health", $"localhost:{port}"));
        Assert.Equal(HttpStatusCode.OK, await Send(port, HttpMethod.Get, "/health", $"LOCALHOST:{port}"));
        Assert.Equal(HttpStatusCode.OK, await Send(port, HttpMethod.Get, "/health", $"127.0.0.1:{port}"));
        Assert.Equal(HttpStatusCode.OK, await Send(port, HttpMethod.Get, "/health", $"[::1]:{port}"));
    }

    [Fact]
    public async Task Tcp_accepts_the_published_port_named_by_apdlc_port()
    {
        // The container binds one port inside and compose publishes APDLC_PORT on the host's loopback.
        var port = FreePort();
        var published = port == 65535 ? port - 1 : port + 1;
        var host = Host(new() { ["APDLC_PORT"] = published.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        await Start(new ServiceListen(null, $"http://127.0.0.1:{port}"), ServiceInstall.Container, host);

        Assert.Equal(HttpStatusCode.OK, await Send(port, HttpMethod.Get, "/health", $"127.0.0.1:{published}"));
        Assert.Equal(HttpStatusCode.OK, await Send(port, HttpMethod.Get, "/health", $"localhost:{published}"));
        Assert.Equal(HttpStatusCode.OK, await Send(port, HttpMethod.Get, "/health", $"127.0.0.1:{port}"));
        Assert.Equal(HttpStatusCode.Forbidden, await Send(port, HttpMethod.Get, "/health", $"attacker.example:{published}"));
    }

    [Fact]
    public async Task A_taken_port_fails_with_a_message_naming_apdlc_port()
    {
        using var squatter = new TcpListener(IPAddress.Loopback, 0);
        squatter.Start();
        var port = ((IPEndPoint)squatter.LocalEndpoint).Port;

        var app = Service.Build(Host(), new ServiceListen(null, $"http://127.0.0.1:{port}"), ServiceInstall.Manual);
        _apps.Add(app);

        var e = await Assert.ThrowsAsync<IOException>(() => app.StartAsync());
        Assert.Contains(port.ToString(System.Globalization.CultureInfo.InvariantCulture), e.Message);
        Assert.Contains("APDLC_PORT", e.Message);
        _apps.Remove(app);
        await app.DisposeAsync();
    }
}
