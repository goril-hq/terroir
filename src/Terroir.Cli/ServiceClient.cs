using System.Globalization;
using System.Net.Sockets;
using System.Text;
using Terroir.Core;
using Terroir.Core.Platform;

namespace Terroir.Cli;

/// <summary>
/// How the CLI reaches the service, by the hook's rule (design 2a): the socket when TERROIR_SOCKET is
/// set or this is a service install (the service's config file exists), TERROIR_SOCKET else the
/// layout's socket, and then never TCP, so a program squatting the port cannot answer for a stopped
/// service; loopback TCP on TERROIR_PORT (default 27613) when neither applies, or inside the
/// container on the port of TERROIR_LISTEN, where the service itself listens.
/// </summary>
public sealed class ServiceClient : IDisposable
{
    public const string SocketVariable = "TERROIR_SOCKET";

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);
    private readonly HttpClient _http;

    private ServiceClient(string? socketPath, int port, bool serviceInstall)
    {
        SocketPath = socketPath;
        Port = port;
        ServiceInstall = serviceInstall;
        var handler = new SocketsHttpHandler { ConnectTimeout = ConnectTimeout, UseProxy = false };
        if (socketPath is not null)
        {
            handler.ConnectCallback = async (_, token) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), token);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            };
        }

        _http = new HttpClient(handler)
        {
            BaseAddress = new Uri(socketPath is null ? $"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}" : "http://terroir"),
            Timeout = RequestTimeout,
        };
    }

    /// <summary>The socket the client uses, or null for TCP.</summary>
    public string? SocketPath { get; }

    /// <summary>The TCP port (TERROIR_PORT, else 27613); used only when <see cref="SocketPath"/> is null.</summary>
    public int Port { get; }

    /// <summary>True when the service's config file exists: the reading and tightening commands go through the service.</summary>
    public bool ServiceInstall { get; }

    /// <summary>Where the client sends its requests, for messages.</summary>
    public string Where => SocketPath is null ? $"127.0.0.1:{Port.ToString(CultureInfo.InvariantCulture)}" : $"the socket {SocketPath}";

    /// <summary>
    /// The client by the hook's rule. Throws <see cref="InvalidDataException"/> when
    /// TERROIR_SERVICE_CONFIG names a missing file, and <see cref="ServiceUnavailableException"/> on a
    /// service install whose socket cannot be told (no TERROIR_SOCKET, no ProgramData): never TCP then.
    /// </summary>
    public static ServiceClient Connect(IHostEnvironment host)
    {
        var config = InstallConfig(host);
        var serviceInstall = config is not null;
        var port = PortOf(host);
        if (Value(host, SocketVariable) is { } socket)
        {
            return new ServiceClient(socket, port, serviceInstall);
        }

        if (!serviceInstall)
        {
            return new ServiceClient(null, port, false);
        }

        return InstallLayout.ServicePaths(host) is { } paths
            ? new ServiceClient(paths.SocketPath, port, true)
            : throw new ServiceUnavailableException(
                $"a service install was found ({config}), but its socket cannot be told: ProgramData is not set; set TERROIR_SOCKET (a service install is never reached over TCP)", answered: false)
            { Reason = "no socket path" };
    }

    /// <summary>
    /// The client of the kill switch (kill, revoke), of the control view, and of an elevated doctor:
    /// on a service install found by its layout, that install's own socket, the one the elevated door
    /// client uses (<see cref="DoorClient.Target"/>), never TERROIR_SOCKET or TERROIR_SERVICE_CONFIG. A
    /// session can set those in the user's environment; honouring them would let it take a kill (or
    /// answer "kill switch: off") on a listener of its own. Null when the layout has no install here
    /// (a container, a hand-run serve, tests): the caller then goes by <see cref="Connect"/>, and
    /// there is no service a diverted call would miss. <paramref name="ignored"/> names a set
    /// TERROIR_SOCKET that differs from the installed socket, for a note.
    /// </summary>
    internal static ServiceClient? ForInstalled(IHostEnvironment host, out string? ignored)
    {
        ignored = null;
        if (!InstalledHere(host) || DoorClient.Target(host) is not { } target)
        {
            return null;
        }

        if (Value(host, SocketVariable) is { } set && !string.Equals(set, target.SocketPath, host.Os == HostOs.Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            ignored = $"{SocketVariable} ({set}) is ignored: this command talks to the installed service on its own socket, {target.SocketPath}";
        }

        return Installed(target.SocketPath);
    }

    /// <summary>True when the layout's own config file exists: a service install the environment cannot hide or move.</summary>
    internal static bool InstalledHere(IHostEnvironment host) =>
        DoorClient.Target(host) is { } target && File.Exists(target.ConfigFile);

    /// <summary>A client on loopback TCP only, whatever the install (doctor's second-install check).</summary>
    internal static ServiceClient Tcp(int port) => new(null, port, false);

    /// <summary>A client on the service install's own socket, never TCP (the elevated door client).</summary>
    internal static ServiceClient Installed(string socketPath) => new(socketPath, ServiceSettings.DefaultPort, true);

    /// <summary>A client on one socket only (doctor's second-install check).</summary>
    internal static ServiceClient Socket(string path) => new(path, ServiceSettings.DefaultPort, false);

    /// <summary>
    /// The service's config file: TERROIR_SERVICE_CONFIG when set (tests, CI, and the guide's
    /// check of an apdlc service's Projects before its migration; an installed service never sets it),
    /// else the layout's. Null when the layout cannot be told (Windows
    /// without ProgramData).
    /// </summary>
    public static string? ConfigFile(IHostEnvironment host) =>
        Value(host, Program.ServiceConfigVariable) ?? InstallLayout.ServicePaths(host)?.ConfigFile;

    /// <summary>The error for a TERROIR_SERVICE_CONFIG that names a missing file, shared by the CLI and <c>serve --service</c>.</summary>
    public static string MissingConfigMessage(string path) =>
        $"{Program.ServiceConfigVariable} names {path}, which does not exist";

    /// <summary>
    /// The config file that marks a service install (design 2a, rule 1): the override's when it
    /// exists, else the layout's when it exists (derived from ProgramData alone on Windows, as the
    /// hook does), else null. A set override naming a missing file is an error, never "no install".
    /// </summary>
    public static string? InstallConfig(IHostEnvironment host)
    {
        if (Value(host, Program.ServiceConfigVariable) is { } overridden)
        {
            return File.Exists(overridden) ? overridden : throw new InvalidDataException(MissingConfigMessage(overridden));
        }

        return InstallLayout.ServicePaths(host)?.ConfigFile is { } file && File.Exists(file) ? file : null;
    }

    /// <summary>A service install is known by its config file; throws like <see cref="InstallConfig"/>.</summary>
    public static bool IsServiceInstall(IHostEnvironment host) => InstallConfig(host) is not null;

    /// <summary>
    /// The service's data root: the layout's. The caller's TERROIR_DATA belongs to the user's
    /// environment, not the service's, so it is ignored and named in <c>Note</c> when it differs.
    /// Only with TERROIR_SERVICE_CONFIG (tests and CI start the service with the same variables) does TERROIR_DATA stand for the service's data root.
    /// </summary>
    public static (string Root, string? Note) ServiceDataRoot(IHostEnvironment host)
    {
        var data = Value(host, DataRoot.OverrideVariable);
        if (data is not null && Value(host, Program.ServiceConfigVariable) is not null)
        {
            return (data, null);
        }

        var root = InstallLayout.ServicePaths(host)?.DataRoot
            ?? throw new InvalidOperationException("ProgramData is not set; the service's data root cannot be told");
        var differs = data is not null && !string.Equals(data.TrimEnd('\\', '/'), root, host.Os == HostOs.Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        return (root, differs ? $"TERROIR_DATA ({data}) is ignored: on a service install the data root is the service's, {root}" : null);
    }

    internal static InstallLayout? Layout(IHostEnvironment host)
    {
        try
        {
            return InstallLayout.For(host);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    public async Task<string> GetAsync(string path)
    {
        var answer = await SendAsync(HttpMethod.Get, path);
        return Checked(path, answer);
    }

    public async Task<string> PostAsync(string path, string json)
    {
        var answer = await SendAsync(HttpMethod.Post, path, json);
        return Checked(path, answer);
    }

    /// <summary>
    /// One request; the status comes back whatever it is. A transport failure throws
    /// <see cref="ServiceUnavailableException"/> with <see cref="ServiceUnavailableException.Answered"/>
    /// telling "nothing listens" from "something answered that is not HTTP".
    /// </summary>
    internal async Task<ServiceAnswer> SendAsync(HttpMethod method, string path, string? json = null, string? origin = null, string? nonce = null, byte[]? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }
        else if (body is not null)
        {
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        }

        if (origin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }

        if (nonce is not null)
        {
            request.Headers.TryAddWithoutValidation(NonceDoor.Header, nonce);
        }

        try
        {
            using var response = await _http.SendAsync(request);
            return new ServiceAnswer((int)response.StatusCode, await response.Content.ReadAsStringAsync());
        }
        catch (HttpRequestException e)
        {
            var answered = e.HttpRequestError is not (HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError or HttpRequestError.Unknown);
            var reason = answered ? "it answered something that is not HTTP" : Reason(e);
            throw new ServiceUnavailableException(Unreachable(reason), answered, e) { Reason = reason };
        }
        catch (TaskCanceledException e)
        {
            // The connect timeout (1 s) and the request timeout (5 s) both end here.
            const string reason = "timed out";
            throw new ServiceUnavailableException(Unreachable(reason), answered: false, e) { Reason = reason };
        }
    }

    private string Checked(string path, ServiceAnswer answer) =>
        answer.Status is >= 200 and < 300
            ? answer.Body
            : throw new ServiceUnavailableException(
                $"the terroir service on {Where} answered HTTP {answer.Status.ToString(CultureInfo.InvariantCulture)} to {path}: {Short(answer.Body)}", answered: true);

    private string Unreachable(string reason) =>
        $"the terroir service does not answer on {Where} ({reason})" +
        (SocketPath is not null && ServiceInstall ? "; a service install uses its socket only, never TCP: start the service, or run terroir doctor" : "");

    private static string Reason(Exception e)
    {
        for (var inner = e.InnerException; inner is not null; inner = inner.InnerException)
        {
            if (inner is SocketException s)
            {
                return s.SocketErrorCode.ToString();
            }
        }

        return e.Message;
    }

    /// <summary>
    /// The first line of a body, cut short at <paramref name="max"/> characters: enough to name what
    /// answered, never a whole page. The door client passes more: the service's refusal ends with the
    /// door's result, which a cut at 80 lost.
    /// </summary>
    internal static string Short(string body, int max = 80)
    {
        var line = body.Split('\n', 2)[0].Trim();
        var printable = new string(line.Where(c => !char.IsControl(c)).ToArray());
        return printable.Length <= max ? printable : printable[..max] + "...";
    }

    // TERROIR_LISTEN is set only where the service itself runs (the container sets it): there the
    // service listens on its port, while TERROIR_PORT is the host side compose publishes.
    private static int PortOf(IHostEnvironment host)
    {
        if (Value(host, Service.ListenVariable) is { } listen
            && System.Text.RegularExpressions.Regex.Match(listen, @":(?<port>\d{1,5})/?$") is { Success: true } m
            && int.TryParse(m.Groups["port"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var inside) && inside is >= 1 and <= 65535)
        {
            return inside;
        }

        if (Value(host, Service.PortVariable) is not { } port)
        {
            return ServiceSettings.DefaultPort;
        }

        return int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is >= 1 and <= 65535
            ? number
            : throw new ArgumentException($"TERROIR_PORT must be a port number between 1 and 65535, not '{port}'");
    }

    private static string? Value(IHostEnvironment host, string name) =>
        host.GetVariable(name) is { } v && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

    public void Dispose() => _http.Dispose();
}

/// <summary>An HTTP status and body from the service.</summary>
internal sealed record ServiceAnswer(int Status, string Body);

/// <summary>The service could not be reached, or answered with an error status. The message names where and why.</summary>
public sealed class ServiceUnavailableException(string message, bool answered, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>True when something answered (an error status, or not HTTP at all); false when nothing listens.</summary>
    public bool Answered { get; } = answered;

    /// <summary>Why, in a few words (connection refused, timed out...), without the where.</summary>
    public string Reason { get; init; } = message;
}
