using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Serialization;
using Terroir.Core;
using Terroir.Core.Control;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Projects;
using Terroir.Core.Rules;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Terroir.Cli;

/// <summary>
/// The long-running service (ADR 0011): hook endpoints, health, and in I0 a path-map probe for the
/// spike. Listens on a Unix domain socket, on loopback TCP, or both (design 2a). TCP comes from
/// TERROIR_LISTEN, default http://127.0.0.1:27613 (the container sets 0.0.0.0, and compose publishes
/// it on the host's 127.0.0.1 only, on TERROIR_PORT). Every TCP request a browser could send is
/// refused: one with an Origin header, or with a Host other than 127.0.0.1, localhost or [::1] on
/// the port it came in on (or on TERROIR_PORT, the port compose publishes).
/// </summary>
public static class Service
{
    public const string ListenVariable = "TERROIR_LISTEN";
    public static readonly string DefaultListen = $"http://127.0.0.1:{ServiceSettings.DefaultPort}";

    /// <summary>The port compose publishes on the host's loopback; also accepted in the Host header.</summary>
    public const string PortVariable = "TERROIR_PORT";

    /// <summary>
    /// The size of a Unix socket address's path (sun_path) on this OS, in bytes, its terminating NUL
    /// included: 104 on macOS, 108 on Linux and Windows. A longer path is refused by the OS.
    /// </summary>
    public static int SocketPathLimit { get; } = SocketPathLimitOn(
        OperatingSystem.IsMacOS() ? HostOs.MacOS : OperatingSystem.IsWindows() ? HostOs.Windows : HostOs.Linux);

    /// <summary>sun_path's size on <paramref name="os"/>, in bytes, the terminating NUL included.</summary>
    public static int SocketPathLimitOn(HostOs os) => os == HostOs.MacOS ? 104 : 108;

    /// <summary>Whether <paramref name="path"/>, in UTF-8 and with its terminating NUL, fits in <paramref name="limit"/> bytes.</summary>
    public static bool SocketPathFits(string path, int limit) => Encoding.UTF8.GetByteCount(path) + 1 <= limit;

    /// <summary>Added to the refusal of a Project target: the global stop names no Project, so it always works.</summary>
    internal const string GlobalStopHint = "terroir kill with no --project always works: the global stop is never refused.";

    /// <summary>
    /// The id each registered Project root names, per call (the locator caches a parsed file by its
    /// stamp). A root whose configuration cannot be read has no id (<c>Unreadable</c>): doctor reports it.
    /// </summary>
    internal static IReadOnlyList<(string Root, string? Id, bool Unreadable)> ReadProjectIds(IEnumerable<string> roots, ProjectLocator locator)
    {
        var found = new List<(string, string?, bool)>();
        foreach (var root in roots)
        {
            try
            {
                // The root's own configuration only: a root without its own project.json does not
                // take the id of a Project above it.
                found.Add((root, locator.FindOwn(root)?.Config.Id is { Length: > 0 } id ? id : null, false));
            }
            catch (Exception)
            {
                found.Add((root, null, true));
            }
        }

        return found;
    }

    /// <summary>shadow (default in I1): record verdicts, answer nothing; enforce: answer them.</summary>
    public const string ModeVariable = "TERROIR_MODE";

    /// <summary>Comma-separated rule packs (azure-devops, tfvc, github, gitlab) until Project configuration loads.</summary>
    public const string PacksVariable = "TERROIR_PACKS";

    /// <summary>
    /// The TCP address of a hand-run or container service: TERROIR_LISTEN when set (the container sets
    /// it), else 127.0.0.1 on TERROIR_PORT, else <see cref="DefaultListen"/>. The taken-port message
    /// names TERROIR_PORT, so a hand-run service must honour it.
    /// </summary>
    public static string ManualListen(IHostEnvironment host)
    {
        if (host.GetVariable(ListenVariable) is { } listen && !string.IsNullOrWhiteSpace(listen))
        {
            return listen;
        }

        if (host.GetVariable(PortVariable)?.Trim() is not { Length: > 0 } port)
        {
            return DefaultListen;
        }

        return int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is >= 1 and <= 65535
            ? $"http://127.0.0.1:{number.ToString(CultureInfo.InvariantCulture)}"
            : throw new ArgumentException($"TERROIR_PORT must be a port number between 1 and 65535, not '{port}'");
    }

    /// <summary>The largest hook request body the service reads: 8 MiB (the 1 MB commands of the performance tests fit).</summary>
    public const int MaxHookBody = 8 * 1024 * 1024;

    /// <summary>TCP only, on <paramref name="listen"/>, else <see cref="ManualListen"/>.</summary>
    public static WebApplication Build(IHostEnvironment host, string? listen = null) =>
        Build(host, new ServiceListen(null, listen ?? ManualListen(host)), ServiceInstall.Manual);

    /// <summary>
    /// The service on a socket, TCP, or both. A null <paramref name="listen"/> is TCP on
    /// <see cref="ManualListen"/>. A socket path is readied here (<see cref="PrepareSocket"/>).
    /// Under <see cref="ServiceInstall.Service"/> it also reports to the service manager when one
    /// started it (Windows Service Control Manager, systemd notify) and logs to the platform's log.
    /// Only that install has the nonce door (its layout's folder, unless <paramref name="door"/> is
    /// given) and so the tier-3 routes; elsewhere they are not mapped. <paramref name="projectModes"/>
    /// gives registered roots a mode of their own (<see cref="ProjectModes"/>), TERROIR_MODE the others'.
    /// </summary>
    public static WebApplication Build(IHostEnvironment host, ServiceListen? listen, ServiceInstall install, IReadOnlyList<string>? projects = null, string? transcripts = null, NonceDoor? door = null, IReadOnlyDictionary<string, string>? projectModes = null)
    {
        // First, so an unknown mode stops the service before it listens or readies a socket.
        var mode = ServiceMode.Parse(host.GetVariable(ModeVariable));

        // The door needs a folder only administrators can write: the service install's alone. In the
        // container and a hand-run serve, a user owns everything, so no nonce could prove elevation.
        if (door is not null && install != ServiceInstall.Service)
        {
            throw new ArgumentException("the nonce door exists only in the service install", nameof(door));
        }

        string? doorShut = null;
        door ??= install == ServiceInstall.Service ? NonceDoor.ForInstall(host, out doorShut) : null;
        listen ??= new ServiceListen(null, ManualListen(host));
        if (listen.SocketPath is null && listen.TcpUrl is null)
        {
            throw new ArgumentException("nothing to listen on: neither a socket path nor a TCP address", nameof(listen));
        }

        var tcp = listen.TcpUrl is null ? null : TcpEndpoint.Parse(listen.TcpUrl);

        // TCP on loopback only (design, section 2a). The container binds every interface of its
        // own network namespace, and compose publishes the port on the host's loopback.
        if (tcp is not null && install != ServiceInstall.Container && !tcp.IsLoopback)
        {
            throw new ArgumentException($"the service listens on loopback only, not on {listen.TcpUrl}: set {ListenVariable} to http://127.0.0.1:<port> (any interface is for the container alone)");
        }

        var socketPath = listen.SocketPath is null ? null : Path.GetFullPath(listen.SocketPath);
        if (socketPath is not null)
        {
            PrepareSocket(socketPath);
        }

        // A Windows service starts in System32: the content root is the binary's folder instead.
        var builder = install == ServiceInstall.Service
            ? WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory })
            : WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        if (install == ServiceInstall.Service)
        {
            UseTheServiceManager(builder);
        }

        builder.WebHost.ConfigureKestrel(o =>
        {
            if (socketPath is not null)
            {
                o.ListenUnixSocket(socketPath);
            }

            tcp?.Listen(o);
        });
        builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Insert(0, ServiceJson.Default));
        if (tcp is not null)
        {
            NameThePortOnBindFailure(builder.Services, tcp.Port);
        }

        var app = builder.Build();
        var doorLog = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("terroir.door");
        if (doorShut is not null)
        {
            doorLog.LogWarning("nonce door shut: {Reason}", doorShut);
        }

        // TCP connections only: a socket is out of a browser's reach.
        var publishedPort = int.TryParse(host.GetVariable(PortVariable)?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var published)
            ? published
            : (int?)null;
        app.Use((context, next) =>
        {
            if (context.Connection.LocalIpAddress is not null && !FromThisMachine(context.Request, context.Connection.LocalPort, publishedPort))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            }

            return next(context);
        });

        var installName = install.ToString().ToLowerInvariant();
        var transport = (listen.SocketPath, listen.TcpUrl) switch
        {
            (not null, not null) => "socket+tcp",
            (not null, null) => "socket",
            _ => "tcp",
        };
        var pathMap = PathMap.FromEnvironment(host);
        var paths = new DefaultPathResolver(pathMap, host.Os);
        var modes = new ProjectModes(mode, projects ?? [], projectModes, paths);
        var policy = RemoteWritePolicy.FromList(host.GetVariable(PacksVariable));
        var dataRoot = DataRoot.Resolve(host);
        // The machine-wide secret store (CTRL-01), in the data root: the leak rule reads it on every
        // call (cached by the file's stamp), the door below manages it, /health gives its count. The
        // same root on a service, hand-run or container install, so the store works on each.
        var secretStore = new SecretStore(dataRoot);
        var locator = new ProjectLocator(paths);
        var stores = new ConcurrentDictionary<string, IClaimStore>(StringComparer.OrdinalIgnoreCase);
        IClaimStore StoreFor(ProjectContext p) =>
            stores.GetOrAdd(p.Config.Id is { Length: > 0 } id ? id : Regex.Replace(p.HostRoot, @"[^\w.-]", "_"),
                key => new FileClaimStore(Path.Combine(dataRoot, "claims", Regex.Replace(key, @"[^\w.-]", "_"))));
        var control = new ControlStore(dataRoot);
        var access = new ProjectAccessRule(projects ?? [], paths);
        var resolver = new ProjectResolver(locator, projects ?? [], paths, access.UnreadableRoot);
        var rules = ServiceRules.Build(control.Read, access, policy, StoreFor);
        var dispatcher = new Dispatcher(rules, new JsonLinesAuditSink(Path.Combine(dataRoot, "audit")));
        var packs = policy.Packs.Select(p => p.Name).ToArray();

        app.MapGet("/health", () =>
        {
            var state = control.Read();
            // Tier 1 says that something is killed or revoked, never which Project (wall design, section 1).
            var kill = state.KillAll is not null ? "all" : state.KillProjects.Count > 0 ? "some" : "off";
            return new HealthResponse("ok", ProductInfo.Name, ProductInfo.Version, installName, transport, pathMap.Count, mode.ToString().ToLowerInvariant(), packs, kill,
                state.Revoked.Sum(p => p.Value.Count), SecretCount(secretStore), modes.Enforced);
        }).WithMetadata(new RouteTier(Tier.Local));

        // The policy enforcement point (ADR 0005). A payload it cannot read is an HTTP error, so the
        // curl shim fails closed (ADR 0011). Shadow mode records the verdict and answers "{}".
        app.MapPost("/hook/{hookEvent}", async (string hookEvent, HttpRequest request) =>
        {
            // A body past the limit is refused before it is read whole (audit CTRL-08): HTTP 413, so
            // the curl shim fails closed.
            if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            {
                limit.MaxRequestBodySize = MaxHookBody;
            }

            string json;
            try
            {
                using var reader = new StreamReader(request.Body, Encoding.UTF8);
                json = await reader.ReadToEndAsync();
            }
            catch (Microsoft.AspNetCore.Http.BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                return Results.Text($"the hook payload is larger than {MaxHookBody} bytes", "text/plain", statusCode: 413);
            }

            HookPayload payload;
            try
            {
                payload = HookPayload.Parse(json, hookEvent);
            }
            catch (JsonException e)
            {
                // The reason only, never the payload (it may hold a secret).
                return Results.Text($"unreadable hook payload ({json.Length} chars): {e.Message}", "text/plain", statusCode: 400);
            }

            // The Project of the call, from every target it names (its working directory, a linked
            // worktree's main checkout, git -C, the file of an edit). A broken project.json fails
            // closed when enforcing (HTTP 500, the shim exits 2); in shadow mode nothing may block,
            // so the call is judged without its Project. A registered Project the service cannot
            // read is not looked up (that would be a 500): core.project-access judges the call.
            // The mode is the call's own, from the same targets, which are known even when this fails.
            // The kill switch acts in shadow too: it is given every Project the call may belong to.
            var targets = new List<CallTarget>();
            var resolution = resolver.Look(payload, targets);
            if (resolution.Failure is { } failure && modes.Of(targets) != DispatchMode.Shadow)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
            }

            var context = new HookContext(payload, paths, secretStore, new RuleOptions(), resolution.Project, resolution.Problem, resolution.Scope);
            return Results.Text(dispatcher.Answer(context, modes.Of(targets)), "application/json");
        }).WithMetadata(new RouteTier(Tier.Local));

        // Reading (design 3): the control state and the audit, which the user's account cannot read
        // on a service install. Tightening: open to any local caller, since a session that stops
        // itself does no harm. Loosening (resume, restore) has no endpoint: it needs elevation.
        // A local caller asks for one Project by id and gets that Project's view; the full state
        // (every Project id) is read through the door (control.read). The route stays tier 1: without
        // a door, or when the door does not open, the answer is the refusal.
        var controlRoute = app.MapGet("/control", async (string? project, HttpRequest request) =>
            {
                if (project is { Length: > 0 })
                {
                    return Results.Text(ControlStore.ToJson(control.Read(), project), "application/json");
                }

                var opened = door is null ? NonceResult.Missing : await OpenDoor(door, request, "control.read", doorLog);
                return opened == NonceResult.Ok
                    ? Results.Text(ControlStore.ToJson(control.Read()), "application/json")
                    : Refused(opened, "the full control state is read elevated: run terroir status elevated (or terroir door control.read); ask for one Project with ?project=<id>");
            })
            .WithMetadata(new RouteTier(Tier.Local));
        if (door is not null)
        {
            controlRoute.WithMetadata(new DoorOperation("control.read"));
        }

        // Tier 3: mapped only where the door exists, and answered only when it opens.
        if (door is not null)
        {
            MapAudit(app, door, dataRoot, doorLog);
            MapSecrets(app, door, secretStore, doorLog);
        }

        app.MapPost("/control/{action}", async (string action, HttpRequest request) =>
        {
            if (action is not ("kill" or "revoke"))
            {
                return Results.Text("only kill and revoke can be asked of the service; resume and restore are run elevated", "text/plain", statusCode: 404);
            }

            if (await ControlRequest.Read(request) is not { } change)
            {
                return Results.Text($"a JSON object with string fields project, integration, reason, by is required (each at most {ControlRequest.MaxField} characters)", "text/plain", statusCode: 400);
            }

            if (action == "revoke" && (change.Integration is null || change.Project is null))
            {
                return Results.Text("revoke needs integration and project", "text/plain", statusCode: 400);
            }

            if (action == "kill" && change.Integration is not null)
            {
                return Results.Text("kill takes no integration", "text/plain", statusCode: 400);
            }

            // Only a target that stops something is stored (CTRL-04). The registry is read per request
            // (the locator caches a parsed file by its stamp); a hand-run service has none and cannot check.
            var integration = change.Integration;
            if (integration is not null)
            {
                if (ControlTargets.IntegrationProblem(integration, out var canonical) is { } integrationProblem)
                {
                    return Results.Text(integrationProblem, "text/plain", statusCode: 400);
                }

                integration = canonical;
            }

            // A kill of everything names no Project: it reads no Project's file, which could keep it waiting.
            var ids = projects is null || change.Project is null ? null : ReadProjectIds(projects, locator).Select(p => p.Id).OfType<string>().ToArray();
            if (ControlTargets.ProjectProblem(change.Project, ids) is { } projectProblem)
            {
                return Results.Text($"{projectProblem} {GlobalStopHint}", "text/plain", statusCode: 400);
            }

            var state = control.Change(action, change.Project, integration, change.By ?? "user", change.Reason ?? "");
            // Only the changed Project's view: a caller learns nothing about the others. Everything
            // killed answers "all", which names no Project.
            return Results.Text(change.Project is null ? "{\"kill\":\"all\"}" : ControlStore.ToJson(state, change.Project), "application/json");
        }).WithMetadata(new RouteTier(Tier.Local));

        // What doctor checks (design 6): the service's own read access to each registered Project
        // and to the transcripts folder the install granted. A local caller gets the kind, the
        // position and whether the service can list it, never the path (the paths come through the
        // door, access.check). With ?path=, the same check for one folder under a registered root or
        // the transcripts folder, local and canonical; any other path is refused (the grant scripts
        // ask the door). It answers only whether the service can list the folder, never what is in it.
        // A request carrying a nonce takes the door's branch (access.check, its arguments the query):
        // the door must open, and then the answer holds the paths, for any fully qualified path.
        var roots = projects ?? [];
        var accessRoute = app.MapGet("/access", async (string? path, HttpRequest request) =>
        {
            if (door is not null && request.Headers.ContainsKey(NonceDoor.Header))
            {
                var opened = await OpenDoor(door, request, "access.check", doorLog);
                if (opened != NonceResult.Ok)
                {
                    return Refused(opened, "access.check did not open: run terroir door access.check elevated");
                }

                if (path is not { Length: > 0 })
                {
                    return Results.Json(
                        roots.Select(p => new AccessEntry("project", p, CanList(p)))
                            .Concat(transcripts is null ? [] : [new AccessEntry("transcripts", transcripts, CanList(transcripts))])
                            .ToArray(),
                        ServiceJson.Default.AccessEntryArray);
                }

                return Path.IsPathFullyQualified(path)
                    ? Results.Json(new[] { new AccessEntry("path", path, CanList(path)) }, ServiceJson.Default.AccessEntryArray)
                    : Results.Text("access.check takes a fully qualified path", "text/plain", statusCode: 400);
            }

            if (path is not { Length: > 0 })
            {
                return Results.Json(
                    roots.Select((p, i) => new LocalAccessEntry("project", i, CanListWithoutLinks(p)))
                        .Concat(transcripts is null ? [] : [new LocalAccessEntry("transcripts", 0, CanListWithoutLinks(transcripts))])
                        .ToArray(),
                    ServiceJson.Default.LocalAccessEntryArray);
            }

            // The normalised path is the one listed (never the raw input), and only when no component
            // of it, from the volume root down, is a link: a link could point at a network share the
            // service would then authenticate to. Residual: a link swapped in between this check and
            // the listing (check-to-use race); the answer is a bool, and the listing reads no content.
            return KnownRoot(path, roots, transcripts) is { } known && !HasLinkInPath(Path.GetFullPath(path))
                ? Results.Json(new[] { new LocalAccessEntry(known.Kind, known.Position, CanList(Path.GetFullPath(path))) }, ServiceJson.Default.LocalAccessEntryArray)
                : Results.Text("a path is answered here only when it is a local, canonical folder under a registered Project or the transcripts folder; ask any other with terroir door access.check, run elevated", "text/plain", statusCode: 403);
        }).WithMetadata(new RouteTier(Tier.Local));
        if (door is not null)
        {
            accessRoute.WithMetadata(new DoorOperation("access.check"));
        }

        app.MapGet("/path-map", (string host) =>
        {
            // No map, nothing to answer (the native service has none): not a probe of the file system.
            if (pathMap.Count == 0)
            {
                return Results.Text("no path map is configured", "text/plain", statusCode: 404);
            }

            // Only a path under a mapped prefix with no . or .. segment is probed: ToContainer does
            // not normalise, so D:\work\..\..\x would otherwise reach outside the mount.
            var container = host.Split('/', '\\').Any(s => s is "." or "..") ? null : pathMap.ToContainer(host);
            if (container is null)
            {
                return Results.Text("a path is answered here only when it is under a mapped prefix, with no . or .. segment", "text/plain", statusCode: 403);
            }

            var kind = File.Exists(container) ? "file"
                : Directory.Exists(container) ? "directory"
                : "missing";
            return Results.Json(new PathMapResponse(host, container, kind), ServiceJson.Default.PathMapResponse);
        }).WithMetadata(new RouteTier(Tier.Local));

        return app;
    }

    // GET /audit?since=: every field of the audit, so tier 3 only (audit.read, its argument since).
    private static void MapAudit(WebApplication app, NonceDoor door, string dataRoot, ILogger doorLog) =>
        app.MapGet("/audit", async (HttpRequest request) =>
        {
            var opened = await OpenDoor(door, request, "audit.read", doorLog);
            if (opened != NonceResult.Ok)
            {
                return Refused(opened, "the audit is read elevated: run terroir compare elevated (or terroir door audit.read)");
            }

            if (!DateTimeOffset.TryParse(request.Query["since"].ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var since))
            {
                return Results.Text("since=<date> is required, for example since=2026-11-29 or since=2026-11-29T10:00:00Z", "text/plain", statusCode: 400);
            }

            var lines = new StringBuilder();
            foreach (var line in Terroir.Core.Shadow.ShadowComparison.AuditLines(Path.Combine(dataRoot, "audit"), since))
            {
                lines.Append(line).Append('\n');
            }

            return Results.Text(lines.ToString(), "application/x-ndjson");
        }).WithMetadata(new RouteTier(Tier.Elevated), new DoorOperation("audit.read"));

    /// <summary>The count /health reports: the store's, or -1 when its file cannot be read (doctor says so).</summary>
    private static int SecretCount(SecretStore store)
    {
        try
        {
            return store.Count;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return -1;
        }
    }

    // The secret store (CTRL-01, D4), tier 3: the name is a query argument, so the nonce binds it;
    // the value travels only in the body ({"value":"..."}), whose hash the nonce binds too. No answer,
    // log line or error message holds a value. secret.list answers names only.
    private static void MapSecrets(WebApplication app, NonceDoor door, SecretStore store, ILogger doorLog)
    {
        app.MapPost("/secrets", async (HttpRequest request) =>
        {
            var (opened, body) = await OpenDoorWithBody(door, request, "secret.set", doorLog);
            try
            {
                if (opened != NonceResult.Ok)
                {
                    return Refused(opened, "a secret is registered elevated: run terroir secret set <NAME> elevated, the value on stdin");
                }

                var name = request.Query["name"].ToString();
                if (SecretStore.NameProblem(name) is { } nameProblem)
                {
                    return Results.Text(nameProblem, "text/plain", statusCode: 400);
                }

                if (SecretValue(body) is not { } value)
                {
                    return Results.Text("the body must be a JSON object with one string field, value", "text/plain", statusCode: 400);
                }

                return SecretWrite(() =>
                {
                    store.Set(name, value);
                    return Results.Json(new SecretNames(store.Names().ToArray()), ServiceJson.Default.SecretNames);
                });
            }
            finally
            {
                Array.Clear(body);
            }
        }).WithMetadata(new RouteTier(Tier.Elevated), new DoorOperation("secret.set"));

        app.MapDelete("/secrets", async (HttpRequest request) =>
        {
            var opened = await OpenDoor(door, request, "secret.remove", doorLog);
            if (opened != NonceResult.Ok)
            {
                return Refused(opened, "a secret is removed elevated: run terroir secret remove <NAME> elevated");
            }

            var name = request.Query["name"].ToString();
            if (SecretStore.NameProblem(name) is { } nameProblem)
            {
                return Results.Text(nameProblem, "text/plain", statusCode: 400);
            }

            return SecretWrite(() => store.Remove(name)
                ? Results.Json(new SecretNames(store.Names().ToArray()), ServiceJson.Default.SecretNames)
                : Results.Text("that secret is not registered (terroir secret list names those that are)", "text/plain", statusCode: 404));
        }).WithMetadata(new RouteTier(Tier.Elevated), new DoorOperation("secret.remove"));

        app.MapGet("/secrets", async (HttpRequest request) =>
        {
            var opened = await OpenDoor(door, request, "secret.list", doorLog);
            if (opened != NonceResult.Ok)
            {
                return Refused(opened, "the secret names are read elevated: run terroir secret list elevated");
            }

            return SecretWrite(() => Results.Json(new SecretNames(store.Names().ToArray()), ServiceJson.Default.SecretNames));
        }).WithMetadata(new RouteTier(Tier.Elevated), new DoorOperation("secret.list"));
    }

    // A refusal of the store's own (a bad value, a locked or unreadable file), its message whole: none holds a value.
    private static IResult SecretWrite(Func<IResult> act)
    {
        try
        {
            return act();
        }
        catch (ArgumentException e)
        {
            return Results.Text(e.Message, "text/plain", statusCode: 400);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or TimeoutException or InvalidDataException)
        {
            return Results.Text($"the secret store cannot be written or read: {e.Message}", "text/plain", statusCode: 503);
        }
    }

    // {"value":"..."} and nothing else; null otherwise. The value is never quoted back.
    private static string? SecretValue(byte[] body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string? value = null;
            foreach (var p in root.EnumerateObject())
            {
                if (p.Name != "value" || value is not null || p.Value.ValueKind != JsonValueKind.String)
                {
                    return null;
                }

                value = p.Value.GetString();
            }

            return value;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private const int MaxDoorBody = 64 * 1024;

    /// <summary>
    /// Opens the door for <paramref name="operation"/> with the request's nonce header, its query as
    /// the arguments (a key given twice cannot match) and its raw body. No header is Missing.
    /// A call that carried a nonce and did not open is logged with the check that refused it (the
    /// journal, the Windows event log), never with the nonce or the file's content.
    /// </summary>
    private static async Task<NonceResult> OpenDoor(NonceDoor door, HttpRequest request, string operation, ILogger log)
    {
        var (result, body) = await OpenDoorWithBody(door, request, operation, log);
        Array.Clear(body);
        return result;
    }

    /// <summary>The same, with the body the door hashed (empty when it was not read whole): a route that reads its body takes it from here.</summary>
    private static async Task<(NonceResult Result, byte[] Body)> OpenDoorWithBody(NonceDoor door, HttpRequest request, string operation, ILogger log)
    {
        var header = request.Headers[NonceDoor.Header];
        if (header.Count > 1)
        {
            return (Logged(NonceResult.Untrusted, TwoHeaders), []);
        }

        var args = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, values) in request.Query)
        {
            if (values.Count != 1 || values[0] is not { } value)
            {
                return (Logged(NonceResult.WrongArguments, ArgsTwice), []);
            }

            args[key] = value;
        }

        using var body = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await request.Body.ReadAsync(buffer)) > 0)
        {
            if (body.Length + read > MaxDoorBody)
            {
                Array.Clear(buffer);
                return (Logged(NonceResult.WrongBody, BodyTooLarge), []);
            }

            body.Write(buffer, 0, read);
        }

        Array.Clear(buffer);
        var bytes = body.ToArray();
        var result = door.Open(header.Count == 1 ? header[0] : null, operation, args, bytes, out var check);
        return (Logged(result, check), bytes);

        NonceResult Logged(NonceResult outcome, string? why)
        {
            if (outcome != NonceResult.Ok && header.Count > 0)
            {
                log.Log(DoorLogLevel(why), "nonce door: {Operation} refused, {Result}: check {Check}", operation, outcome.ToString().ToLowerInvariant(), why ?? "unknown");
            }

            return outcome;
        }
    }

    // The request's own checks, made before the door is asked: any local caller reaches them.
    private const string TwoHeaders = "more than one nonce header";
    private const string ArgsTwice = "args given twice";
    private const string BodyTooLarge = "body too large";

    /// <summary>
    /// How loud a refused nonce is logged. A refusal any local caller can cause with a header alone
    /// (the request's own checks, and the door's before it claims a file) is Debug, below the
    /// service's minimum level, so a session cannot flood the log with it. A refusal of a file the
    /// door claimed (owner, access, read, delete, parse, expiry, operation, arguments, body) is
    /// Warning: only an elevated process could have written that file.
    /// </summary>
    internal static LogLevel DoorLogLevel(string? check) =>
        check is TwoHeaders or ArgsTwice or BodyTooLarge || (check is not null && NonceDoor.BeforeClaim.Contains(check))
            ? LogLevel.Debug
            : LogLevel.Warning;

    private static IResult Refused(NonceResult result, string message) =>
        Results.Text($"{message} (nonce door: {result.ToString().ToLowerInvariant()})", "text/plain", statusCode: 403);

    /// <summary>
    /// Whether <paramref name="path"/> is provably a local, canonical path under a registered root or
    /// the transcripts folder. Fail closed: anything else is false (a UNC, device or network path, a
    /// relative path, a <c>.</c> or <c>..</c> segment, an alternate data stream, a reserved device name).
    /// </summary>
    public static bool InsideKnownRoots(string path, IReadOnlyList<string> roots, string? transcripts) =>
        KnownRoot(path, roots, transcripts) is not null;

    private static (string Kind, int Position)? KnownRoot(string path, IReadOnlyList<string> roots, string? transcripts)
    {
        if (!IsLocalCanonical(path))
        {
            return null;
        }

        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return null;
        }

        for (var i = 0; i < roots.Count; i++)
        {
            if (Contains(roots[i], full))
            {
                return ("project", i);
            }
        }

        return transcripts is not null && Contains(transcripts, full) ? ("transcripts", 0) : null;
    }

    private static bool Contains(string root, string full)
    {
        try
        {
            var r = Path.GetFullPath(root);
            // A drive or filesystem root as a "registered root" would admit everything: not provable.
            return Path.GetPathRoot(r) != r && HostPath.Relative(full, r) is not null;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return false;
        }
    }

    private static readonly string[] ReservedDeviceNames =
    [
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    ];

    private static bool IsLocalCanonical(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Any(c => c < ' '))
        {
            return false;
        }

        static bool Separator(char c) => c is '/' or '\\';

        // \\server\share, \\?\C:\x, \\.\pipe\x and their slash spellings.
        if (path.Length >= 2 && Separator(path[0]) && Separator(path[1]))
        {
            return false;
        }

        if (!Path.IsPathFullyQualified(path))
        {
            return false;
        }

        var segments = path.Split('/', '\\');
        if (segments.Any(s => s is "." or ".."))
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            // A colon only as the drive's (C:\), else an alternate data stream; no wildcards.
            if (path.IndexOf(':', 2) >= 0 || path.IndexOfAny(['*', '?', '"', '<', '>', '|']) >= 0)
            {
                return false;
            }

            foreach (var segment in segments.Skip(1))
            {
                // Windows trims trailing dots and spaces, so the name differs from what was asked.
                if (segment.EndsWith('.') || segment.EndsWith(' ')
                    || ReservedDeviceNames.Contains(segment.Split('.')[0], StringComparer.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Whether any existing component of <paramref name="full"/>, the volume root's ancestors and the
    /// target included, is a reparse point or symlink. Reading attributes does not follow a link.
    /// Fail closed: a component that cannot be read counts as a link; a component that does not exist
    /// ends the walk (nothing below it exists to follow). OneDrive placeholders are refused too.
    /// </summary>
    internal static bool HasLinkInPath(string full)
    {
        try
        {
            var root = Path.GetPathRoot(full) ?? "";
            var current = root;
            foreach (var part in full[root.Length..].Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception)
        {
            return true;
        }
    }

    private static bool CanListWithoutLinks(string folder)
    {
        try
        {
            return !HasLinkInPath(Path.GetFullPath(folder)) && CanList(folder);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return false;
        }
    }

    private static bool CanList(string folder)
    {
        try
        {
            using var entries = Directory.EnumerateFileSystemEntries(folder).GetEnumerator();
            entries.MoveNext();
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or ArgumentException)
        {
            return false;
        }
    }

    // Each call is a no-op unless that service manager started the process, so a hand-run
    // `serve --service` behaves as a console program. Logs: the Event Log under the Service Control
    // Manager, stdout otherwise (the journal under systemd, in its format). Per-request logs stay
    // off: start, stop and failures only, never a hook payload.
    private static void UseTheServiceManager(WebApplicationBuilder builder)
    {
        Microsoft.Extensions.Hosting.WindowsServiceLifetimeHostBuilderExtensions.AddWindowsService(builder.Services, o => o.ServiceName = ProductInfo.Name);
        Microsoft.Extensions.Hosting.SystemdHostBuilderExtensions.AddSystemd(builder.Services);
        if (OperatingSystem.IsWindows() && Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService())
        {
            builder.Logging.AddEventLog(new Microsoft.Extensions.Logging.EventLog.EventLogSettings { SourceName = ProductInfo.Name });
        }
        else
        {
            builder.Logging.AddConsole();
        }

        builder.Logging.SetMinimumLevel(LogLevel.Information);
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
    }

    /// <summary>
    /// Readies a socket path before Kestrel binds it: refuses a path over the OS limit, creates the
    /// folder, deletes a stale socket file (one nobody answers on), and refuses to take over a live one.
    /// Only a refused connection, or a file that is not a socket, proves it stale; any other outcome
    /// (access denied, a full accept queue, a timeout) cannot tell a live service from a dead one, so
    /// the file is left alone.
    /// </summary>
    public static void PrepareSocket(string path) => PrepareSocket(path, Probe);

    internal static void PrepareSocket(string path, Func<string, SocketProbe> probe)
    {
        var full = Path.GetFullPath(path);
        if (!SocketPathFits(full, SocketPathLimit))
        {
            throw new IOException($"the socket path is {Encoding.UTF8.GetByteCount(full) + 1} bytes in UTF-8 with its terminating NUL, over the {SocketPathLimit}-byte limit of a Unix socket path on this OS: {full}");
        }

        if (Path.GetDirectoryName(full) is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
        }

        if (!File.Exists(full))
        {
            return;
        }

        var result = probe(full);
        if (result.Outcome == SocketProbeOutcome.Answers)
        {
            throw new IOException($"another terroir answers on {path}");
        }

        if (result.Outcome == SocketProbeOutcome.Unknown)
        {
            throw new IOException($"cannot tell whether another terroir answers on {path} ({result.Reason}); stop it, or remove the file if nothing serves it");
        }

        try
        {
            File.Delete(full);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            throw new IOException($"cannot remove the stale socket file {path}: {e.Message}", e);
        }
    }

    private static SocketProbe Probe(string path)
    {
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            socket.ConnectAsync(new UnixDomainSocketEndPoint(path), timeout.Token).AsTask().GetAwaiter().GetResult();
            return new SocketProbe(SocketProbeOutcome.Answers, "connected");
        }
        catch (Exception e)
        {
            return Classify(e);
        }
    }

    /// <summary>
    /// What a failed connect says about the file. ConnectionRefused is what a socket file with no
    /// listener gives, and also what a plain file gives on Windows and Linux. macOS says NotSocket
    /// (ENOTSOCK) for a plain file, which no service can answer on either. Everything else is Unknown:
    /// EACCES (the service's socket, the caller not allowed), EAGAIN (a full accept queue), a timeout
    /// (a busy service), an invalid argument.
    /// </summary>
    internal static SocketProbe Classify(Exception e) => e switch
    {
        SocketException { SocketErrorCode: SocketError.ConnectionRefused } => new SocketProbe(SocketProbeOutcome.Stale, "connection refused"),
        SocketException { SocketErrorCode: SocketError.NotSocket } => new SocketProbe(SocketProbeOutcome.Stale, "not a socket"),
        SocketException s => new SocketProbe(SocketProbeOutcome.Unknown, $"connect failed: {s.SocketErrorCode}"),
        OperationCanceledException => new SocketProbe(SocketProbeOutcome.Unknown, "no answer within 2 seconds"),
        _ => new SocketProbe(SocketProbeOutcome.Unknown, $"connect failed: {e.GetType().Name}: {e.Message}"),
    };

    // A browser sends Origin on cross-site requests, and a DNS-rebound page sends its own name as
    // Host. Neither comes from a hook or the CLI. A Host without a port means port 80.
    private static bool FromThisMachine(HttpRequest request, int localPort, int? publishedPort)
    {
        if (request.Headers.ContainsKey("Origin") || !request.Host.HasValue)
        {
            return false;
        }

        var name = request.Host.Host;
        var port = request.Host.Port ?? 80;
        var loopbackName = name.Equals("localhost", StringComparison.OrdinalIgnoreCase) || name is "127.0.0.1" or "[::1]";
        return loopbackName && (port == localPort || port == publishedPort);
    }

    // Kestrel's bind failure names the address only; the user needs to know which setting moves it.
    private static void NameThePortOnBindFailure(IServiceCollection services, int port)
    {
        const string inner = "terroir.inner-server";
        var descriptor = services.Last(d => d.ServiceType == typeof(IServer) && !d.IsKeyedService);
        services.Remove(descriptor);
        services.Add(descriptor switch
        {
            { ImplementationType: { } type } => new ServiceDescriptor(typeof(IServer), inner, type, descriptor.Lifetime),
            { ImplementationInstance: { } instance } => new ServiceDescriptor(typeof(IServer), inner, instance),
            { ImplementationFactory: { } factory } => new ServiceDescriptor(typeof(IServer), inner, (p, _) => factory(p), descriptor.Lifetime),
            _ => throw new InvalidOperationException("the web server's registration is not one terroir can wrap"),
        });
        services.AddSingleton<IServer>(provider => new PortNamingServer(provider.GetRequiredKeyedService<IServer>(inner), port));
    }

    private sealed class PortNamingServer(IServer inner, int port) : IServer
    {
        public IFeatureCollection Features => inner.Features;

        public async Task StartAsync<TContext>(IHttpApplication<TContext> application, CancellationToken cancellationToken)
            where TContext : notnull
        {
            try
            {
                await inner.StartAsync(application, cancellationToken);
            }
            catch (Exception e) when (IsAddressInUse(e))
            {
                throw new IOException($"port {port.ToString(CultureInfo.InvariantCulture)} is taken by another program; set TERROIR_PORT (or TERROIR_LISTEN) to another port. {e.Message}", e);
            }
        }

        public Task StopAsync(CancellationToken cancellationToken) => inner.StopAsync(cancellationToken);

        public void Dispose() => inner.Dispose();

        private static bool IsAddressInUse(Exception? e)
        {
            for (; e is not null; e = e.InnerException)
            {
                if (e is AddressInUseException or SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse })
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>An http://host:port address: an IP literal, localhost, or * / + for every interface.</summary>
    private sealed record TcpEndpoint(string Host, int Port)
    {
        public static TcpEndpoint Parse(string url)
        {
            var match = Regex.Match(url.Trim(), @"^http://(?<host>\[[0-9A-Fa-f:.]+\]|[^:/\[\]]+):(?<port>\d{1,5})/?$");
            if (!match.Success
                || !int.TryParse(match.Groups["port"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var port)
                || port > 65535)
            {
                throw new ArgumentException($"a TCP address must read http://<host>:<port>, not '{url}'", nameof(url));
            }

            var host = match.Groups["host"].Value;
            if (host is not ("localhost" or "*" or "+") && !IPAddress.TryParse(host.Trim('[', ']'), out _))
            {
                throw new ArgumentException($"a TCP address must be an IP address, localhost, * or +, not '{host}'", nameof(url));
            }

            return new TcpEndpoint(host, port);
        }

        /// <summary>localhost or a loopback IP literal (127.0.0.0/8, ::1); never *, + or an unspecified address.</summary>
        public bool IsLoopback =>
            Host == "localhost" || (IPAddress.TryParse(Host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address));

        public void Listen(KestrelServerOptions options)
        {
            if (Host == "localhost")
            {
                options.ListenLocalhost(Port);
            }
            else if (Host is "*" or "+")
            {
                options.ListenAnyIP(Port);
            }
            else
            {
                options.Listen(IPAddress.Parse(Host.Trim('[', ']')), Port);
            }
        }
    }
}

/// <summary>Where the service listens: a Unix socket path, a TCP address (http://host:port), or both.</summary>
public sealed record ServiceListen(string? SocketPath, string? TcpUrl);

/// <summary>What a connect to an existing socket file found.</summary>
internal enum SocketProbeOutcome
{
    Answers,
    Stale,
    Unknown,
}

internal sealed record SocketProbe(SocketProbeOutcome Outcome, string Reason);

/// <summary>How the service was started: by hand, in the container, or by the OS service manager.</summary>
public enum ServiceInstall
{
    Manual,
    Container,
    Service,
}

/// <summary>Tier 1: what any local caller may know. <c>Secrets</c> is the secret store's count only (-1: its file cannot be read), never a name; <c>EnforcedProjects</c> counts the registered Projects in enforce, never a root.</summary>
public sealed record HealthResponse(string Status, string Product, string Version, string Install, string Transport, int PathMapRules, string Mode, string[] Packs, string Kill, int Revoked, int Secrets, int EnforcedProjects);

/// <summary>What the secret routes answer: the registered names, never a value.</summary>
public sealed record SecretNames(string[] Names);

public sealed record PathMapResponse(string Host, string? Container, string Kind);

/// <summary>Whether the service can read a folder it needs: a registered Project, or the transcripts.</summary>
public sealed record AccessEntry(string Kind, string Path, bool Readable);

/// <summary>
/// What a local caller learns of a folder the service needs: its kind, its position among the
/// registered roots and whether the service can list it. No path (those come through the door).
/// </summary>
public sealed record LocalAccessEntry(string Kind, int Position, bool CanList);

/// <summary>The body of <c>POST /control/kill</c> and <c>/control/revoke</c>: optional string fields.</summary>
internal sealed record ControlRequest(string? Project, string? Integration, string? Reason, string? By)
{
    public const int MaxField = 500;
    private const int MaxBody = 16 * 1024;

    /// <summary>The request, or null when the body is not a JSON object of short strings (an empty body is an empty object).</summary>
    public static async Task<ControlRequest?> Read(HttpRequest request)
    {
        var buffer = new char[MaxBody + 1];
        using var reader = new StreamReader(request.Body, Encoding.UTF8);
        var length = await reader.ReadBlockAsync(buffer, 0, buffer.Length);
        if (length > MaxBody)
        {
            return null;
        }

        var json = new string(buffer, 0, length);
        if (string.IsNullOrWhiteSpace(json))
        {
            return new ControlRequest(null, null, null, null);
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.Name is not ("project" or "integration" or "reason" or "by"))
                {
                    return null;
                }

                if (p.Value.ValueKind == JsonValueKind.Null)
                {
                    continue;
                }

                if (p.Value.ValueKind != JsonValueKind.String || p.Value.GetString() is not { } value || value.Length > MaxField)
                {
                    return null;
                }

                if (value.Length > 0)
                {
                    fields[p.Name] = value;
                }
            }

            return new ControlRequest(fields.GetValueOrDefault("project"), fields.GetValueOrDefault("integration"), fields.GetValueOrDefault("reason"), fields.GetValueOrDefault("by"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The JSON the CLI sends.</summary>
    public string ToJson()
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            Write(w, "project", Project);
            Write(w, "integration", Integration);
            Write(w, "reason", Reason);
            Write(w, "by", By);
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void Write(Utf8JsonWriter w, string name, string? value)
    {
        if (value is not null)
        {
            w.WriteString(name, value);
        }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(HealthResponse))]
[JsonSerializable(typeof(PathMapResponse))]
[JsonSerializable(typeof(SecretNames))]
[JsonSerializable(typeof(AccessEntry[]))]
[JsonSerializable(typeof(LocalAccessEntry[]))]
internal sealed partial class ServiceJson : JsonSerializerContext;
