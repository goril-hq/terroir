using Terroir.Core;
using Terroir.Core.Control;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Privacy;
using Terroir.Core.Projects;

namespace Terroir.Cli;

/// <summary>
/// The <c>terroir</c> command line (I0 skeleton). Exit codes: 0 success, 1 a check found something,
/// 2 usage error or a leftover variable from before the rename (<see cref="LegacyNames"/>).
/// </summary>
public static class Program
{
    public const int Ok = 0;
    public const int Found = 1;
    public const int Usage = 2;

    public static int Main(string[] args)
    {
        RegexTimeout.Ensure();
        // terroir secret set reads its value as bytes: a redirected Console.In decodes with the console's
        // input code page and keeps a byte order mark, which would become part of the value.
        var input = args.Length > 0 && args[0] == "secret" ? StdinReader(Console.OpenStandardInput()) : Console.In;
        return Run(args, input, Console.Out, Console.Error, new SystemHostEnvironment());
    }

    /// <summary>
    /// Text from raw stdin bytes: a UTF-8 byte order mark is dropped, a UTF-16 one selects UTF-16,
    /// anything else is strict UTF-8 (an invalid byte throws <see cref="System.Text.DecoderFallbackException"/>).
    /// </summary>
    internal static TextReader StdinReader(Stream stdin) =>
        new StreamReader(stdin, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: true);

    public static int Run(string[] args, TextWriter output, TextWriter error, IHostEnvironment host) =>
        Run(args, TextReader.Null, output, error, host);

    public static int Run(string[] args, TextReader input, TextWriter output, TextWriter error, IHostEnvironment host)
    {
        // The kill switch and the control view on the layout's install talk to that install whatever
        // TERROIR_* says, so such a variable a session set cannot stop a kill.
        var verb = args.Length > 0 ? args[0] : "";
        var pinned = verb is "kill" or "revoke" or "control" or "status" && ServiceClient.InstalledHere(host);

        // Then, before any command, help and version included: a variable from before the rename is
        // refused, never ignored. Under the Windows service manager the Event Log gets it. Only kill and
        // revoke on that install go on, with a warning: a session could set such a variable too.
        if (LegacyNames.Refusal(host) is { } refusal)
        {
            if (!(pinned && verb is "kill" or "revoke"))
            {
                ReportStartupError($"{ProductInfo.Name}: {refusal}", error, UnderTheWindowsServiceManager(), WriteToEventLog);
                return Usage;
            }

            error.WriteLine($"{ProductInfo.Name}: warning: {refusal}; {verb} does not read them and goes on");
        }

        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            WriteHelp(output);
            return args.Length == 0 ? Usage : Ok;
        }

        // The commands that tell a service install from the others: a mistyped TERROIR_SERVICE_CONFIG
        // must stop them, never make them take the direct or TCP path while the hook uses the socket.
        // The pinned commands skip it.
        if (!pinned && args[0] is "doctor" or "health" or "backup" or "uninstall-hint" or "kill" or "resume" or "revoke" or "restore" or "control" or "status" or "compare" or "door" or "secret")
        {
            try
            {
                ServiceClient.InstallConfig(host);
            }
            catch (InvalidDataException e)
            {
                error.WriteLine($"{ProductInfo.Name}: {e.Message}");
                return Found;
            }
        }

        return args[0] switch
        {
            "version" => Version(output),
            "doctor" => Terroir.Cli.Doctor.Run(output, host, SystemDoctorProbes.Instance),
            "check-names" => CheckNames(args[1..], input, output, error),
            "serve" => Serve(args[1..], error, host),
            "service" => ServiceCommand(args[1..], output, error, host),
            "health" => Health(args[1..], output, error, host),
            "backup" => BackupCommand(args[1..], output, error, host),
            "uninstall-hint" => UninstallHint(output, host),
            "vectors" => Vectors(args[1..], output, error, host),
            "kill" or "resume" or "revoke" or "restore" => ControlCommand(args[0], args[1..], output, error, host),
            "control" or "status" => ControlView(args[1..], output, error, host),
            "door" => DoorCommand(args[1..], output, error, host),
            "secret" => SecretCommand(args[1..], input, output, error, host),
            "compare" => Compare(args[1..], output, error, host),
            _ => UnknownCommand(args[0], error),
        };
    }

    // kill [--project <id>] [--reason <text>] [--by <name>]: the switch, for every session or one Project.
    // resume [--project <id>]: lifts it (without --project: everything). The user's act (SEC-11).
    // revoke|restore <integration> --project <id>: a pack name or mcp:<server>, per Project.
    private static int ControlCommand(string action, string[] args, TextWriter output, TextWriter error, IHostEnvironment host)
    {
        string? project = null, integration = null, reason = null, by = null;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--project" when i + 1 < args.Length:
                    project = args[++i];
                    break;
                case "--reason" when i + 1 < args.Length:
                    reason = args[++i];
                    break;
                case "--by" when i + 1 < args.Length:
                    by = args[++i];
                    break;
                default:
                    if (integration is null && !args[i].StartsWith("--", StringComparison.Ordinal))
                    {
                        integration = args[i];
                        break;
                    }

                    return UsageError(error, $"unexpected argument {args[i]}");
            }
        }

        var perIntegration = action is "revoke" or "restore";
        if (perIntegration && (integration is null || project is null))
        {
            return UsageError(error, $"{action} needs <integration> and --project <id>");
        }

        if (!perIntegration && integration is not null)
        {
            return UsageError(error, $"{action} takes no integration");
        }

        // A target that stops nothing is refused before anything is written (CTRL-04); a pack is stored
        // under its canonical name.
        if (perIntegration)
        {
            if (ControlTargets.IntegrationProblem(integration!, out var canonical) is { } integrationProblem)
            {
                error.WriteLine($"{ProductInfo.Name}: {action}: {integrationProblem}");
                return Found;
            }

            integration = canonical;
        }

        var done = $"{action} {(integration is null ? "" : integration + " ")}{(project is null ? "(all)" : "for " + project)}: done";
        // The layout's install first: there the environment cannot turn the kill switch into a local
        // write (or an error) by naming another config file.
        if (!ServiceClient.InstalledHere(host) && !ServiceClient.IsServiceInstall(host))
        {
            // No service, so no list of registered Projects: the id cannot be checked.
            if (project is not null)
            {
                output.WriteLine(NoRegistryNote);
            }

            try
            {
                new Terroir.Core.Control.ControlStore(DataRoot.Resolve(host)).Change(action, project, integration, by ?? "user", reason ?? "", out var lockNote);
                if (lockNote is not null)
                {
                    output.WriteLine($"note: {lockNote}");
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
            {
                error.WriteLine($"{ProductInfo.Name}: {action} failed: {e.Message}");
                return Found;
            }

            output.WriteLine(done);
            return WriteControl(output, new Terroir.Core.Control.ControlStore(DataRoot.Resolve(host)).Read());
        }

        // A service install (design 3): tightening through the service, open to any local caller;
        // loosening writes the control state itself, which only an elevated command may.
        if (action is "kill" or "revoke")
        {
            var body = new ControlRequest(project, integration, reason, by ?? "user").ToJson();
            // The service's own 400 is the refusal (an unknown Project id): its text, whole, then exit 1.
            if (Ask(host, error, c => PostControl(c, action, body), installed: true) is not { } json)
            {
                return Found;
            }

            // Only the changed Project's view comes back (tier 1): a caller learns nothing about the others.
            output.WriteLine(done);
            return WriteProjectView(output, error, json, project);
        }

        Terroir.Core.Control.ControlState state;
        try
        {
            var (root, note) = ServiceClient.ServiceDataRoot(host);
            if (note is not null)
            {
                output.WriteLine($"note: {note}");
            }

            var store = new Terroir.Core.Control.ControlStore(root, own: ControlOwner.For(host, root));
            // A Project id the control state already holds stays liftable, whatever the registry says
            // (a switch set before ids were checked must not become permanent).
            // Read only to check a Project's id: a lift of everything needs no Project's file.
            var ids = project is null ? null : RegisteredProjectIds(host);
            if (ids is not null && project is not null)
            {
                var held = store.Read();
                if (held.KillProjects.Keys.Concat(held.Revoked.Keys).Contains(project, StringComparer.OrdinalIgnoreCase))
                {
                    ids = [.. ids, project];
                }
            }

            if (ids is null && project is not null)
            {
                output.WriteLine(NoRegistryNote);
            }

            if (ControlTargets.ProjectProblem(project, ids) is { } projectProblem)
            {
                error.WriteLine($"{ProductInfo.Name}: {action}: {projectProblem}");
                return Found;
            }

            state = store.Change(action, project, integration, by ?? "user", reason ?? "");
        }
        catch (UnauthorizedAccessException)
        {
            error.WriteLine($"{ProductInfo.Name}: {action}: run this command elevated (it loosens the guard)");
            return Found;
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.Text.Json.JsonException)
        {
            error.WriteLine($"{ProductInfo.Name}: {action} failed: {e.Message}");
            return Found;
        }

        output.WriteLine(done);
        return WriteControl(output, state);
    }

    private const string NoRegistryNote = "note: no Project registry here, the Project id was not checked";

    // POST /control/<action>; a 400 is the service's refusal of the target, its text kept whole.
    private static async Task<string> PostControl(ServiceClient client, string action, string body)
    {
        var answer = await client.SendAsync(HttpMethod.Post, $"/control/{action}", body);
        return answer.Status switch
        {
            >= 200 and < 300 => answer.Body,
            400 => throw new ServiceUnavailableException($"{action}: {answer.Body.Trim()}", answered: true),
            _ => throw new ServiceUnavailableException($"the terroir service answered HTTP {answer.Status.ToString(System.Globalization.CultureInfo.InvariantCulture)} to /control/{action}: {ServiceClient.Short(answer.Body)}", answered: true),
        };
    }

    /// <summary>
    /// The ids of the Projects registered in the service's config file, read from their
    /// <c>project.json</c>; null when the registry cannot be read here.
    /// </summary>
    private static string[]? RegisteredProjectIds(IHostEnvironment host)
    {
        try
        {
            if (ServiceClient.ConfigFile(host) is not { } file)
            {
                return null;
            }

            var settings = ServiceSettings.Load(file);
            var locator = new ProjectLocator(new Terroir.Core.Hooks.DefaultPathResolver(PathMap.FromEnvironment(host), host.Os));
            return Service.ReadProjectIds(settings.Projects, locator).Select(p => p.Id).OfType<string>().ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// One request to the service; on failure one line naming where and why, and null. With
    /// <paramref name="installed"/> (the kill switch and the control view), the layout's install's own
    /// socket when there is one (<see cref="ServiceClient.ForInstalled"/>), whatever TERROIR_SOCKET says.
    /// </summary>
    private static string? Ask(IHostEnvironment host, TextWriter error, Func<ServiceClient, Task<string>> request, bool installed = false)
    {
        try
        {
            string? ignored = null;
            using var client = (installed ? ServiceClient.ForInstalled(host, out ignored) : null) ?? ServiceClient.Connect(host);
            if (ignored is not null)
            {
                error.WriteLine($"{ProductInfo.Name}: note: {ignored}");
            }

            return request(client).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is ServiceUnavailableException or ArgumentException or InvalidDataException)
        {
            error.WriteLine($"{ProductInfo.Name}: {e.Message}");
            return null;
        }
    }

    // control|status [--project <id>]: the kill switch and revoked integrations. Without a service
    // install, the local state. On a service install, elevated: the full state through the door
    // (control.read). Unelevated: one Project's view (--project), or what /health says (kill all,
    // some or off, a count of revocations), with a line saying the full view needs elevation.
    private static int ControlView(string[] args, TextWriter output, TextWriter error, IHostEnvironment host)
    {
        string? project = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--project" && i + 1 < args.Length)
            {
                project = args[++i];
            }
            else
            {
                return UsageError(error, $"unexpected argument {args[i]}");
            }
        }

        if (!ServiceClient.InstalledHere(host) && !ServiceClient.IsServiceInstall(host))
        {
            return WriteControl(output, new Terroir.Core.Control.ControlStore(DataRoot.Resolve(host)).Read());
        }

        var doorFailed = false;
        if (DoorClient.IsElevated() && project is null)
        {
            // The door's reason is on stderr; the tier-1 view below still answers.
            if (DoorClient.Call(host, "control.read", new Dictionary<string, string>(), [], error).GetAwaiter().GetResult() is { } full)
            {
                return WriteControl(output, Terroir.Core.Control.ControlStore.FromJson(full));
            }

            doorFailed = true;
        }

        if (project is not null)
        {
            return Ask(host, error, c => c.GetAsync($"/control?project={Uri.EscapeDataString(project)}"), installed: true) is { } view
                ? WriteProjectView(output, error, view, project)
                : Found;
        }

        if (Ask(host, error, c => c.GetAsync("/health"), installed: true) is not { } health)
        {
            return Found;
        }

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(health);
            var kill = doc.RootElement.TryGetProperty("kill", out var k) ? k.GetString() : null;
            var revoked = doc.RootElement.TryGetProperty("revoked", out var r) && r.TryGetInt32(out var n) ? n : 0;
            output.WriteLine(kill switch
            {
                "all" => "kill switch: ON for every session",
                "some" => "kill switch: ON for some Projects",
                _ => "kill switch: off",
            });
            output.WriteLine($"integrations: {revoked.ToString(System.Globalization.CultureInfo.InvariantCulture)} revoked");
        }
        catch (System.Text.Json.JsonException)
        {
            error.WriteLine($"{ProductInfo.Name}: the service answered /health with something that is not JSON");
            return Found;
        }

        output.WriteLine(doorFailed
            ? "which Projects, who and why: the door did not open (see above), so this is the tier-1 view"
            : "which Projects, who and why: run elevated for the full view (terroir control, or terroir door control.read), or ask for one Project with --project <id>");
        return Ok;
    }

    // One Project's view (what GET /control?project= and a kill or revoke answer): {"killed":bool,"revoked":[...]},
    // or {"kill":"all"} when everything was killed.
    private static int WriteProjectView(TextWriter output, TextWriter error, string json, string? project)
    {
        try
        {
            return WriteProjectViewCore(output, json, project);
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException)
        {
            error.WriteLine($"{ProductInfo.Name}: the service answered with something that is not a Project view");
            return Found;
        }
    }

    private static int WriteProjectViewCore(TextWriter output, string json, string? project)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("kill", out var all) && all.GetString() == "all")
        {
            output.WriteLine("kill switch: ON for every session");
            return Ok;
        }

        var name = project ?? "this Project";
        output.WriteLine(root.TryGetProperty("killed", out var killed) && killed.ValueKind == System.Text.Json.JsonValueKind.True
            ? $"kill switch: ON for {name}"
            : $"kill switch: off for {name}");
        if (root.TryGetProperty("revoked", out var revoked) && revoked.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            foreach (var integration in revoked.EnumerateArray())
            {
                output.WriteLine($"revoked: {integration.GetString()} for {name}");
            }
        }

        return Ok;
    }

    // door <operation> [--since <date>] [--path <path>]: one call through the nonce door, run elevated.
    // audit.read needs --since, access.check takes an optional --path, control.read takes nothing.
    private static int DoorCommand(string[] args, TextWriter output, TextWriter error, IHostEnvironment host)
    {
        if (!DoorClient.IsElevated())
        {
            error.WriteLine($"{ProductInfo.Name}: door: run elevated (an administrator terminal, or sudo): only an elevated process can write the nonce the service asks for");
            return Found;
        }

        if (args.Length == 0 || !NonceDoor.Operations.Contains(args[0], StringComparer.Ordinal))
        {
            return UsageError(error, $"door needs an operation: {string.Join(", ", NonceDoor.Operations)}");
        }

        var operation = args[0];
        // The value of a secret never goes on a command line: secret.set has its own verb, which reads stdin.
        if (operation == "secret.set")
        {
            return UsageError(error, "secret.set takes its value from stdin: run terroir secret set <NAME> elevated");
        }

        var allowed = operation switch
        {
            "audit.read" => "--since",
            "access.check" => "--path",
            "secret.remove" => "--name",
            _ => null,
        };
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 1; i < args.Length; i++)
        {
            if (allowed is null || args[i] != allowed || i + 1 >= args.Length || !values.TryAdd(allowed[2..], args[++i]))
            {
                // A secret operation never echoes an argument: it may be a value typed in the wrong place.
                return UsageError(error, operation.StartsWith("secret.", StringComparison.Ordinal)
                    ? $"unexpected argument for {operation}"
                    : $"unexpected argument {args[i]} for {operation}");
            }
        }

        // Checked before the name goes into the nonce file and the URL.
        if (values.TryGetValue("name", out var secretName) && SecretStore.NameProblem(secretName) is { } nameProblem)
        {
            return UsageError(error, $"{operation}: {nameProblem}");
        }

        if (operation == "audit.read" && !values.ContainsKey("since"))
        {
            return UsageError(error, "audit.read needs --since <date>");
        }

        if (operation == "secret.remove" && !values.ContainsKey("name"))
        {
            return UsageError(error, "secret.remove needs --name <NAME>");
        }

        return DoorClient.Call(host, operation, values, [], error).GetAwaiter().GetResult() is { } answer
            ? WriteAnswer(output, answer)
            : Found;
    }

    // secret set <NAME> (the value from stdin) | remove <NAME> | list: the secret store the leak
    // detector reads (CTRL-01, D4). On a service install through the nonce door, run elevated;
    // elsewhere on the store in the data root. The value is never on the command line, never printed.
    private static int SecretCommand(string[] args, TextReader input, TextWriter output, TextWriter error, IHostEnvironment host)
    {
        var action = args.Length > 0 ? args[0] : null;
        var expected = action is "set" or "remove" ? 2 : action == "list" ? 1 : -1;
        if (expected < 0 || args.Length != expected)
        {
            // Never echo the arguments: a value typed on the command line by mistake stays out of the output.
            return UsageError(error, "secret takes: set <NAME> (the value on stdin), remove <NAME>, or list");
        }

        var name = expected == 2 ? args[1] : null;
        if (name is not null && SecretStore.NameProblem(name) is { } nameProblem)
        {
            return UsageError(error, $"secret {action}: {nameProblem}");
        }

        var service = ServiceClient.InstalledHere(host) || ServiceClient.IsServiceInstall(host);
        if (service && !DoorClient.IsElevated())
        {
            // Before stdin is read: an unelevated call never takes the value at all.
            error.WriteLine($"{ProductInfo.Name}: secret {action}: run elevated (an administrator terminal, or sudo): the secret store is the service's, changed and read only through its nonce door");
            return Found;
        }

        string? value = null;
        if (action == "set")
        {
            try
            {
                // A byte order mark a reader left in place is not part of the value.
                value = SecretStore.Clean(input.ReadToEnd().TrimStart('\uFEFF'));
            }
            catch (System.Text.DecoderFallbackException)
            {
                error.WriteLine($"{ProductInfo.Name}: secret set: the value on stdin is not UTF-8 text (or UTF-16 with a byte order mark)");
                return Found;
            }

            if (SecretStore.ValueProblem(value) is { } valueProblem)
            {
                error.WriteLine($"{ProductInfo.Name}: secret set: {valueProblem}; pipe it on stdin (for example from your password manager), never as an argument");
                return Found;
            }
        }

        return service ? SecretThroughDoor(action!, name, value, output, error, host) : SecretHere(action!, name, value, output, error, host);
    }

    private static int SecretThroughDoor(string action, string? name, string? value, TextWriter output, TextWriter error, IHostEnvironment host)
    {
        var args = new Dictionary<string, string>(StringComparer.Ordinal);
        if (name is not null)
        {
            args["name"] = name;
        }

        byte[] body = [];
        if (value is not null)
        {
            using var stream = new MemoryStream();
            using (var w = new System.Text.Json.Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                w.WriteString("value", value);
                w.WriteEndObject();
            }

            body = stream.ToArray();
        }

        try
        {
            if (DoorClient.Call(host, "secret." + action, args, body, error).GetAwaiter().GetResult() is not { } answer)
            {
                return Found;
            }

            return WriteSecretDone(output, action, name, ParseNames(answer));
        }
        catch (System.Text.Json.JsonException)
        {
            error.WriteLine($"{ProductInfo.Name}: secret {action}: the service answered with something that is not a list of names");
            return Found;
        }
        finally
        {
            Array.Clear(body);
        }
    }

    private static int SecretHere(string action, string? name, string? value, TextWriter output, TextWriter error, IHostEnvironment host)
    {
        try
        {
            var store = new SecretStore(DataRoot.Resolve(host));
            switch (action)
            {
                case "set":
                    store.Set(name!, value!);
                    break;
                case "remove" when !store.Remove(name!):
                    error.WriteLine($"{ProductInfo.Name}: secret remove: that secret is not registered (terroir secret list names those that are)");
                    return Found;
            }

            return WriteSecretDone(output, action, name, store.Names());
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException or InvalidDataException)
        {
            error.WriteLine($"{ProductInfo.Name}: secret {action}: {e.Message}");
            return Found;
        }
    }

    private static int WriteSecretDone(TextWriter output, string action, string? name, IReadOnlyList<string> names)
    {
        switch (action)
        {
            case "set":
                output.WriteLine($"secret {name}: set ({names.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)} watched)");
                break;
            case "remove":
                output.WriteLine($"secret {name}: removed ({names.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)} watched)");
                break;
            default:
                if (names.Count == 0)
                {
                    output.WriteLine("no secret is registered: the leak detector watches nothing (terroir secret set <NAME>, the value on stdin)");
                }

                foreach (var n in names)
                {
                    output.WriteLine(n);
                }

                break;
        }

        return Ok;
    }

    // {"names":[...]}, what the secret routes answer.
    private static List<string> ParseNames(string json)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("names", out var names) || names.ValueKind != System.Text.Json.JsonValueKind.Array)
        {
            throw new System.Text.Json.JsonException("no names");
        }

        return [.. names.EnumerateArray().Select(n => n.GetString() ?? "")];
    }

    private static int WriteAnswer(TextWriter output, string answer)
    {
        output.Write(answer);
        if (!answer.EndsWith('\n'))
        {
            output.WriteLine();
        }

        return Ok;
    }

    private static int WriteControl(TextWriter output, Terroir.Core.Control.ControlState state)
    {
        output.WriteLine(state.KillAll is { } all ? $"kill switch: ON for every session (by {all.SetBy}, {all.SetAt:o}: {all.Reason})" : "kill switch: off for every session");
        foreach (var (p, e) in state.KillProjects)
        {
            output.WriteLine($"kill switch: ON for {p} (by {e.SetBy}, {e.SetAt:o}: {e.Reason})");
        }

        foreach (var (p, list) in state.Revoked)
        {
            foreach (var (i, e) in list)
            {
                output.WriteLine($"revoked: {i} for {p} (by {e.SetBy}, {e.SetAt:o}: {e.Reason})");
            }
        }

        return Ok;
    }

    // compare --transcripts <host dir> [--project <host root>] [--since <date>] [--show]: shadow verdicts
    // (the audit) against what the old hooks really did (the transcripts). Disagreements are listed by
    // time, tool and file name or input hash; --show adds the first words of a command (local only).
    private static int Compare(string[] args, TextWriter output, TextWriter error, IHostEnvironment host)
    {
        // On a service install the audit is the service's and only an elevated caller reads it. Said
        // first, before any other check, so an unelevated run stops with the way forward.
        var serviceInstall = ServiceClient.IsServiceInstall(host);
        if (serviceInstall && !DoorClient.IsElevated())
        {
            error.WriteLine($"{ProductInfo.Name}: compare reads the audit through the nonce door on a service install: run it elevated (the same call by hand: terroir door audit.read --since <date>); elevated, it reads the transcripts of the elevated account unless --transcripts names them");
            return Found;
        }

        string? transcripts = null, project = null;
        var since = DateTimeOffset.UtcNow.AddDays(-7);
        var show = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--transcripts" when i + 1 < args.Length:
                    transcripts = args[++i];
                    break;
                case "--project" when i + 1 < args.Length:
                    project = args[++i];
                    break;
                case "--since" when i + 1 < args.Length:
                    if (!DateTimeOffset.TryParse(args[++i], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out since))
                    {
                        return UsageError(error, $"not a date: {args[i]}");
                    }

                    break;
                case "--show":
                    show = true;
                    break;
                default:
                    return UsageError(error, $"unexpected argument {args[i]}");
            }
        }

        if (transcripts is null)
        {
            return UsageError(error, "compare needs --transcripts <dir> (Claude Code's projects folder, or one project's folder in it)");
        }

        var paths = new Terroir.Core.Hooks.DefaultPathResolver(PathMap.FromEnvironment(host), host.Os);
        var local = paths.Resolve(transcripts, null);
        if (local is null || !Directory.Exists(local))
        {
            return UsageError(error, $"not found: {transcripts}");
        }

        List<Terroir.Core.Shadow.AuditRecord> audit;
        if (serviceInstall)
        {
            // The audit is the service's, read through the door; the transcripts are the user's own and read here.
            var arg = new Dictionary<string, string> { ["since"] = since.ToString("o", System.Globalization.CultureInfo.InvariantCulture) };
            if (DoorClient.Call(host, "audit.read", arg, [], error).GetAwaiter().GetResult() is not { } lines)
            {
                return Found;
            }

            audit = Terroir.Core.Shadow.ShadowComparison.ParseAudit(lines.Split('\n'), since);
        }
        else
        {
            audit = Terroir.Core.Shadow.ShadowComparison.ReadAudit(Path.Combine(DataRoot.Resolve(host), "audit"), since);
        }

        var calls = Terroir.Core.Shadow.ShadowComparison.ReadTranscripts(local, since);
        var report = Terroir.Core.Shadow.ShadowComparison.Compare(audit, calls, project is null ? null : HostPath.Normalise(project, null));

        output.WriteLine($"since {since:yyyy-MM-dd HH:mm}Z: {report.Compared.Count} calls compared, {report.UnmatchedAudit.Count} audit events without a transcript call");
        foreach (var group in report.Compared.GroupBy(c => c.Agreement).OrderBy(g => g.Key))
        {
            output.WriteLine($"  {group.Key,-13} {group.Count()}");
        }

        var same = report.Compared.Count(c => c.SameInput);
        output.WriteLine($"  join check: {same} of {report.Compared.Count} with the same input hash on both sides" +
            (same == report.Compared.Count ? "" : " (differing: " + string.Join(", ",
                report.Compared.Where(c => !c.SameInput).GroupBy(c => c.Audit.Tool).Select(g => $"{g.Key} {g.Count()}")) + ")"));
        foreach (var c in report.Compared.Where(c => c.Agreement is Terroir.Core.Shadow.Agreement.NewOnly or Terroir.Core.Shadow.Agreement.OldOnly or Terroir.Core.Shadow.Agreement.NewAsks))
        {
            var old = c.Call.Outcome == "blocked" ? $"old: blocked by {c.Call.BlockedBy}" : "old: ran";
            var rules = c.Audit.Rules.Count > 0 ? string.Join(",", c.Audit.Rules) : "none";
            output.WriteLine($"{c.Agreement} {c.Audit.At:MM-dd HH:mm:ss} {c.Audit.Session[..Math.Min(8, c.Audit.Session.Length)]} {c.Audit.Tool} [{Terroir.Core.Shadow.ShadowComparison.Label(c.Call, show)}] {old}; new: {c.Audit.Decision} {rules}");
        }

        return report.Compared.Any(c => c.Agreement is Terroir.Core.Shadow.Agreement.NewOnly or Terroir.Core.Shadow.Agreement.OldOnly) ? Found : Ok;
    }

    // vectors --project <host root> <dir or file>...: replays a Project's own vectors against its
    // .agentic/project.json. Paths are host paths, read through the path map in the container.
    // Prints the failures and a summary, never the vectors' text beyond their id and name.
    private static int Vectors(string[] args, TextWriter output, TextWriter error, IHostEnvironment host)
    {
        string? project = null;
        var inputs = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--project" && i + 1 < args.Length)
            {
                project = args[++i];
            }
            else
            {
                inputs.Add(args[i]);
            }
        }

        if (project is null || inputs.Count == 0)
        {
            return UsageError(error, "vectors needs --project <root> and at least one vector file or folder");
        }

        var paths = new Terroir.Core.Hooks.DefaultPathResolver(PathMap.FromEnvironment(host), host.Os);
        var root = HostPath.Normalise(project, null)!;
        var context = new ProjectLocator(paths).Find(root);
        if (context is null || !string.Equals(context.HostRoot, root, StringComparison.OrdinalIgnoreCase))
        {
            return UsageError(error, $"no {ProjectConfig.RelativePath} under {project}");
        }

        var files = new List<(string Name, string Local)>();
        foreach (var input in inputs)
        {
            var local = paths.Resolve(input, root);
            if (local is not null && Directory.Exists(local))
            {
                files.AddRange(Directory.GetFiles(local, "*.json").Order(StringComparer.Ordinal).Select(f => (Path.GetFileName(f), f)));
            }
            else if (local is not null && File.Exists(local))
            {
                files.Add((Path.GetFileName(local), local));
            }
            else
            {
                return UsageError(error, $"not found: {input}");
            }
        }

        int total = 0, failed = 0, unread = 0;
        foreach (var (name, local) in files)
        {
            string text;
            try
            {
                text = PlainFile.ReadText(local);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                unread++;
                output.WriteLine($"{name}: not run, it cannot be read (no plain file, over 16 MB, no right to read it, or held by another program)");
                continue;
            }

            var outcomes = ProjectVectors.Run(name, text, context, paths);
            if (outcomes is null)
            {
                output.WriteLine($"{name}: host rule, stays on the host (ADR 0011), not run here");
                continue;
            }

            var bad = outcomes.Where(o => !o.Ok).ToList();
            total += outcomes.Count;
            failed += bad.Count;
            foreach (var o in bad)
            {
                output.WriteLine($"{name} {o.Id} got [{o.Got}] expect [{o.Expect}] {o.Name}");
            }

            output.WriteLine($"{name}: {outcomes.Count - bad.Count} of {outcomes.Count} match");
        }

        output.WriteLine($"total: {total - failed} of {total} match" + (unread == 0 ? "" : $", {unread} file(s) not run"));
        return failed == 0 && unread == 0 ? Ok : Found;
    }

    /// <summary>Overrides the service.json path. For tests and CI only; an installed service never sets it.</summary>
    internal const string ServiceConfigVariable = "TERROIR_SERVICE_CONFIG";

    /// <summary>
    /// What <c>serve --service</c> runs on: the OS layout's service.json, with set variables winning;
    /// the socket from the settings, else the layout's; no TCP (the spike settled that every OS,
    /// Windows included, uses the socket); the layout's data root unless TERROIR_DATA is set.
    /// </summary>
    internal static (ServiceListen Listen, string DataRoot, ServiceSettings Settings) ServiceStartup(IHostEnvironment host)
    {
        var layout = InstallLayout.For(host);
        string configFile;
        if (host.GetVariable(ServiceConfigVariable) is { } overridden && !string.IsNullOrWhiteSpace(overridden))
        {
            // A mistyped override must not start the service on silent defaults.
            configFile = overridden;
            if (!File.Exists(configFile))
            {
                throw new InvalidDataException(ServiceClient.MissingConfigMessage(configFile));
            }
        }
        else
        {
            configFile = layout.ConfigFile;
        }

        var settings = ServiceSettings.Load(configFile).WithEnvironment(host);
        var dataRoot = host.GetVariable(DataRoot.OverrideVariable) is { } data && !string.IsNullOrWhiteSpace(data)
            ? data
            : layout.DataRoot;
        return (new ServiceListen(settings.Socket ?? layout.SocketPath, null), dataRoot, settings);
    }

    /// <summary>
    /// The host as the service sees it: the resolved mode, packs and data root stand in for
    /// TERROIR_MODE, TERROIR_PACKS and TERROIR_DATA, which <see cref="Service.Build(IHostEnvironment, ServiceListen?, ServiceInstall)"/>
    /// reads. Every other variable passes through.
    /// </summary>
    internal static IHostEnvironment ServiceEnvironment(IHostEnvironment host, ServiceSettings settings, string dataRoot) =>
        new OverlayHost(host, new Dictionary<string, string>
        {
            [Service.ModeVariable] = settings.Mode,
            [Service.PacksVariable] = string.Join(',', settings.Packs),
            [DataRoot.OverrideVariable] = dataRoot,
        });

    // service <subcommand>: the installed service's own tasks. `config` edits service.json (used by
    // the generated grant and revoke scripts); `script` prints those scripts.
    private static int ServiceCommand(string[] args, TextWriter output, TextWriter error, IHostEnvironment host) =>
        args.Length == 0
            ? UsageError(error, "service needs a subcommand (config, script)")
            : args[0] switch
            {
                "config" => ServiceConfig(args[1..], output, error, host),
                "script" => ServiceScript(args[1..], output, error, host),
                _ => UsageError(error, $"unknown service subcommand '{args[0]}'"),
            };

    // service script <action> [<Project root>] [--os windows|linux|macos]: prints the script for this
    // OS, or the one named; grant and revoke take a Project root as the default of -Path / --path.
    // named. Printing changes nothing; the user saves the script, reads it and runs it elevated.
    private static int ServiceScript(string[] args, TextWriter output, TextWriter error, IHostEnvironment host)
    {
        var actions = string.Join('|', ServiceScripts.Actions);
        if (args.Length == 0)
        {
            return UsageError(error, $"service script needs an action ({actions})");
        }

        if (!ServiceScripts.Actions.Contains(args[0]))
        {
            return UsageError(error, $"unknown script action '{args[0]}' ({actions})");
        }

        var os = host.Os;
        string? projectRoot = null;
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--os")
            {
                if (i + 1 >= args.Length || ServiceScripts.ParseOs(args[++i]) is not { } named)
                {
                    return UsageError(error, "--os needs windows, linux or macos");
                }

                os = named;
            }
            else if (projectRoot is null && !args[i].StartsWith("--", StringComparison.Ordinal) && ServiceScripts.ProjectActions.Contains(args[0]))
            {
                projectRoot = args[i];
            }
            else
            {
                return UsageError(error, $"unexpected argument {args[i]}");
            }
        }

        if (projectRoot is not null && ServiceScripts.ProjectRootError(args[0], os, projectRoot) is { } problem)
        {
            return UsageError(error, problem);
        }

        output.Write(ServiceScripts.For(args[0], os, projectRoot));
        return Ok;
    }

    // service config --file <service.json> (--add-project <path> | --remove-project <path> | --enforce-project <root>
    // | --shadow-project <root> | --default-project <root> | --mode <shadow|enforce>)...: applied in order.
    // service config --from <old service.json> [--default-socket <path>]... --file <service.json>: the
    // migrate script's, which reads the settings it prints, one a line.
    private static int ServiceConfig(string[] args, TextWriter output, TextWriter error, IHostEnvironment host)
    {
        string? file = null, from = null;
        var defaultSockets = new List<string>();
        var changes = new List<Func<ServiceSettings, ServiceSettings>>();
        var switches = false;
        for (var i = 0; i < args.Length; i++)
        {
            if (i + 1 >= args.Length)
            {
                return UsageError(error, $"missing value after {args[i]}");
            }

            switch (args[i])
            {
                case "--file":
                    file = args[++i];
                    break;
                case "--from":
                    from = args[++i];
                    break;
                case "--default-socket":
                    defaultSockets.Add(args[++i]);
                    break;
                case "--add-project":
                    var added = args[++i];
                    changes.Add(s => s.WithProject(added));
                    break;
                case "--remove-project":
                    var removed = args[++i];
                    changes.Add(s => s.WithoutProject(removed));
                    break;
                case "--enforce-project" or "--shadow-project" or "--default-project":
                    var own = args[i] switch { "--enforce-project" => "enforce", "--shadow-project" => "shadow", _ => null };
                    var root = args[++i];
                    changes.Add(s => s.WithProjectMode(root, own));
                    switches = true;
                    break;
                case "--mode":
                    var mode = args[++i];
                    if (mode is not ("shadow" or "enforce"))
                    {
                        return UsageError(error, $"--mode needs shadow or enforce, not '{mode}'");
                    }

                    changes.Add(s => s with { Mode = mode });
                    switches = true;
                    break;
                default:
                    return UsageError(error, $"unexpected argument {args[i]}");
            }
        }

        if (file is null || (from is null ? changes.Count == 0 || defaultSockets.Count > 0 : changes.Count > 0))
        {
            return UsageError(error, "service config needs --file <service.json> and a change (--add-project, --remove-project, --enforce-project, --shadow-project or --default-project <path>, --mode <shadow|enforce>), or --from <service.json> [--default-socket <path>]");
        }

        try
        {
            if (from is not null)
            {
                var (imported, dropped) = ServiceSettings.Import(from, defaultSockets);
                imported.Save(file);
                output.WriteLine($"port {imported.Port}");
                output.WriteLine($"mode {imported.Mode}");
                output.WriteLine($"packs {string.Join(',', imported.Packs)}");
                output.WriteLine(imported.Socket is { } kept ? $"socket {kept}" : dropped is not null ? $"dropped-socket {dropped}" : "default-socket");
                foreach (var project in imported.Projects)
                {
                    output.WriteLine($"project {project}");
                }

                return Ok;
            }

            var settings = ServiceSettings.Load(file);
            var hadModes = settings.ProjectModes is not null;
            foreach (var change in changes)
            {
                settings = change(settings);
            }

            settings.Save(file);
            output.WriteLine($"{file}: {settings.Projects.Length} registered Project(s)");
            if (switches || hadModes || settings.ProjectModes is not null)
            {
                output.WriteLine($"mode {settings.Mode}, {settings.ProjectModes?.Count ?? 0} Project(s) with a mode of their own");
            }

            if (switches)
            {
                output.WriteLine($"This takes effect at the next restart of the service: {RestartCommand(host.Os)}");
            }

            return Ok;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            error.WriteLine($"{ProductInfo.Name}: {e.Message}");
            return Found;
        }
    }

    private static string RestartCommand(HostOs os) => os switch
    {
        HostOs.Windows => "Restart-Service terroir (elevated)",
        HostOs.MacOS => "sudo launchctl kickstart -k system/terroir",
        _ => "sudo systemctl restart terroir",
    };

    // serve [--service]. A taken port, a live or too long socket path, a bad service.json: one line
    // naming the cause, not a stack trace.
    private static int Serve(string[] args, TextWriter error, IHostEnvironment host)
    {
        var asService = false;
        foreach (var arg in args)
        {
            if (arg != "--service")
            {
                return UsageError(error, $"unexpected argument {arg}");
            }

            asService = true;
        }

        try
        {
            WebApplicationFor(asService, host).Run();
            return Ok;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            ReportStartupError($"{ProductInfo.Name}: {e.Message}", error, asService && UnderTheWindowsServiceManager(), WriteToEventLog);
            return Found;
        }
    }

    /// <summary>
    /// A startup error goes to stderr; under the Windows Service Control Manager nobody reads that,
    /// so it also goes to the Event Log (source terroir, created by the install). A failing Event Log
    /// write never hides the error.
    /// </summary>
    internal static void ReportStartupError(string message, TextWriter error, bool underServiceManager, Action<string> eventLog)
    {
        error.WriteLine(message);
        if (!underServiceManager)
        {
            return;
        }

        try
        {
            eventLog(message);
        }
        catch (Exception e)
        {
            error.WriteLine($"{ProductInfo.Name}: the Event Log refused the error too: {e.Message}");
        }
    }

    private static bool UnderTheWindowsServiceManager() =>
        OperatingSystem.IsWindows() && Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService();

    private static void WriteToEventLog(string message)
    {
        if (OperatingSystem.IsWindows())
        {
            System.Diagnostics.EventLog.WriteEntry(ProductInfo.Name, message, System.Diagnostics.EventLogEntryType.Error);
        }
    }

    internal static Microsoft.AspNetCore.Builder.WebApplication WebApplicationFor(bool asService, IHostEnvironment host)
    {
        if (!asService)
        {
            return Service.Build(host, null, InContainer() ? ServiceInstall.Container : ServiceInstall.Manual);
        }

        var (listen, dataRoot, settings) = ServiceStartup(host);
        return Service.Build(ServiceEnvironment(host, settings, dataRoot), listen, ServiceInstall.Service, settings.Projects, GrantedTranscripts(host), projectModes: settings.ProjectModes);
    }

    // health [--url <url>]: exit 0 when the service answers, 1 otherwise. With --url, or TERROIR_LISTEN
    // set (the container's own health check), it asks that address; otherwise it asks the service
    // the way the hooks reach it (ServiceClient: the socket on a service install, else TCP).
    private static int Health(string[] args, TextWriter output, TextWriter error, IHostEnvironment host)
    {
        if (args.Length == 0 && string.IsNullOrWhiteSpace(host.GetVariable(Service.ListenVariable)))
        {
            try
            {
                using var client = ServiceClient.Connect(host);
                client.GetAsync("/health").GetAwaiter().GetResult();
                output.WriteLine($"200 {client.Where}");
                return Ok;
            }
            catch (Exception e) when (e is ServiceUnavailableException or ArgumentException or InvalidDataException)
            {
                error.WriteLine($"{ProductInfo.Name}: {e.Message}");
                return Found;
            }
        }

        if (args.Length != 0 && (args.Length != 2 || args[0] != "--url"))
        {
            return UsageError(error, "health takes no argument, or --url <url>");
        }

        string url;
        try
        {
            url = args.Length == 2
                ? args[1]
                : Service.ManualListen(host).Replace("0.0.0.0", "127.0.0.1").TrimEnd('/') + "/health";
        }
        catch (ArgumentException e)
        {
            error.WriteLine($"{ProductInfo.Name}: {e.Message}");
            return Found;
        }

        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            using var response = client.GetAsync(url).GetAwaiter().GetResult();
            output.WriteLine($"{(int)response.StatusCode} {url}");
            return response.IsSuccessStatusCode ? Ok : Found;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            error.WriteLine($"{ProductInfo.Name}: no answer from {url}: {e.Message}");
            return Found;
        }
    }

    // backup --to <dir>: archives the data root into <dir>.
    private static int BackupCommand(string[] args, TextWriter output, TextWriter error, IHostEnvironment host)
    {
        if (args.Length != 2 || args[0] != "--to")
        {
            return UsageError(error, "backup needs --to <dir>");
        }

        // On a service install the data root is the service's, out of the user's reach (design 3).
        var service = ServiceClient.IsServiceInstall(host);
        try
        {
            var (dataRoot, note) = service ? ServiceClient.ServiceDataRoot(host) : (DataRoot.Resolve(host), null);
            if (note is not null)
            {
                output.WriteLine($"note: {note}");
            }

            var archive = Backup.CreateArchive(dataRoot, args[1], DateTimeOffset.UtcNow);
            output.WriteLine($"backup written: {archive}");
            return Ok;
        }
        catch (UnauthorizedAccessException) when (service)
        {
            error.WriteLine($"{ProductInfo.Name}: backup: run this command elevated (the data root is the service's)");
            return Found;
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            error.WriteLine($"{ProductInfo.Name}: backup failed: {e.Message}" + (service ? " (on a service install, run it elevated)" : ""));
            return Found;
        }
    }

    // The steps of whichever install is present: the service's (its config file exists), else the
    // container's host-side steps, which a container cannot do itself (ADR 0008).
    private static int UninstallHint(TextWriter output, IHostEnvironment host)
    {
        if (ServiceClient.IsServiceInstall(host))
        {
            var windows = host.Os == HostOs.Windows;
            output.WriteLine("To remove the terroir service from this machine:");
            output.WriteLine("  1. Unregister the plugin in Claude Code: claude plugin uninstall terroir-core --scope project in each Project, then once claude plugin marketplace remove terroir");
            output.WriteLine(windows
                ? "  2. Save the uninstall script: terroir service script uninstall > terroir-uninstall.ps1"
                : "  2. Save the uninstall script: terroir service script uninstall > terroir-uninstall.sh");
            output.WriteLine(windows
                ? "  3. Read it, then run it in an elevated PowerShell: .\\terroir-uninstall.ps1 (add -RemoveData to delete the data root too)"
                : "  3. Read it, then run it: sudo sh terroir-uninstall.sh (add --remove-data to delete the data root too)");
            output.WriteLine("  4. Without the data option the data root stays, and the script says where; take a backup first if you remove it (elevated: terroir backup --to <dir>)");
            return Ok;
        }

        output.WriteLine("To remove terroir from this machine, on the host:");
        output.WriteLine("  1. Unregister the plugin in Claude Code: claude plugin uninstall terroir-core --scope project in each Project, then once claude plugin marketplace remove terroir");
        output.WriteLine("  2. Stop and remove the container: docker compose down (in the folder of the terroir repository)");
        output.WriteLine($"  3. Optionally remove the image: docker image rm terroir/terroir:{ProductInfo.Version}");
        output.WriteLine("  4. Your data stays in the data root on the host; delete it only if you no longer need it (take a backup first: terroir backup --to <dir>)");
        return Ok;
    }

    private static int Version(TextWriter output)
    {
        output.WriteLine($"{ProductInfo.Name} {ProductInfo.Version}");
        return Ok;
    }

    // check-names --repo <dir> --project <root>... [--files-from <file|->]: with --files-from, only the
    // listed root-relative paths are scanned (one per line, "-" for stdin), for example the output of
    // `git ls-files -co --exclude-standard`, so git-ignored local files are left out.
    private static int CheckNames(string[] args, TextReader input, TextWriter output, TextWriter error)
    {
        string? repo = null;
        string? filesFrom = null;
        var projects = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (i + 1 >= args.Length)
            {
                return UsageError(error, $"missing value after {args[i]}");
            }

            switch (args[i])
            {
                case "--repo":
                    repo = args[++i];
                    break;
                case "--project":
                    projects.Add(args[++i]);
                    break;
                case "--files-from":
                    filesFrom = args[++i];
                    break;
                default:
                    return UsageError(error, $"unknown option {args[i]}");
            }
        }

        if (repo is null || projects.Count == 0)
        {
            return UsageError(error, "check-names needs --repo <dir> and at least one --project <root>");
        }

        if (!Directory.Exists(repo))
        {
            return UsageError(error, $"repository not found: {repo}");
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in projects)
        {
            var config = Path.Combine(project, ProjectConfig.RelativePath);
            if (!File.Exists(config))
            {
                return UsageError(error, $"no {ProjectConfig.RelativePath} under {project}");
            }

            names.UnionWith(PrivateNames.ParseProjectJson(PlainFile.ReadText(config)));
        }

        List<string>? only = null;
        if (filesFrom is not null)
        {
            if (filesFrom != "-" && !File.Exists(filesFrom))
            {
                return UsageError(error, $"file list not found: {filesFrom}");
            }

            // The caller's own argument, waited for like the standard input: it may be a pipe (<(git ls-files)).
            var text = filesFrom == "-" ? input.ReadToEnd() : File.ReadAllText(filesFrom);
            only = text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
        }

        IReadOnlyList<PrivateNameFinding> findings;
        IReadOnlyList<string> unread;
        int scanned;
        try
        {
            findings = PrivateNameScanner.Scan(repo, names, only, out scanned, out unread);
        }
        catch (ArgumentException e)
        {
            return UsageError(error, e.Message);
        }

        // The names themselves are private: report where, never which.
        foreach (var finding in findings.DistinctBy(f => (f.RelativePath, f.Line)))
        {
            output.WriteLine($"{finding.RelativePath}:{finding.Line}: a private name");
        }

        // A file that was not read may hold a name: the check has failed, whatever the others hold.
        foreach (var file in unread)
        {
            output.WriteLine($"{file}: not checked, it cannot be read (no plain file, no right to read it, or held by another program)");
        }

        if (unread.Count > 0)
        {
            output.WriteLine($"{unread.Count} file(s) not checked");
            if (findings.Count == 0)
            {
                return Found;
            }
        }

        output.WriteLine(findings.Count == 0
            ? $"clean: {names.Count} private name(s) checked in {scanned} file(s)"
            : $"{findings.DistinctBy(f => (f.RelativePath, f.Line)).Count()} line(s) hold a private name");
        return findings.Count == 0 ? Ok : Found;
    }

    private static int UnknownCommand(string command, TextWriter error) =>
        UsageError(error, $"unknown command '{command}'");

    private static int UsageError(TextWriter error, string message)
    {
        error.WriteLine($"{ProductInfo.Name}: {message}");
        error.WriteLine($"Run '{ProductInfo.Name} help' for usage.");
        return Usage;
    }

    private static void WriteHelp(TextWriter output)
    {
        output.WriteLine($"{ProductInfo.Name} {ProductInfo.Version}");
        output.WriteLine("Usage:");
        output.WriteLine("  terroir version");
        output.WriteLine("  terroir doctor                 check the install: which answers, over what, its rights");
        output.WriteLine("  terroir check-names --repo <dir> --project <root>... [--files-from <file|->]");
        output.WriteLine("  terroir serve                  run the service (hooks, health) on TERROIR_LISTEN, else 127.0.0.1:TERROIR_PORT");
        output.WriteLine("  terroir serve --service        run as the installed OS service: its socket, data root and service.json");
        output.WriteLine("  terroir service config --file <service.json> --add-project <path> | --remove-project <path>");
        output.WriteLine("  terroir service config --file <service.json> --enforce-project <root> | --shadow-project <root> | --default-project <root> | --mode <shadow|enforce>");
        output.WriteLine("                                 the mode of one registered Project, or of the others; then restart the service");
        output.WriteLine("  terroir service config --from <old service.json> [--default-socket <path>] --file <service.json>   used by the migrate script");
        output.WriteLine($"  terroir service script <{string.Join('|', ServiceScripts.Actions)}> [<Project root>] [--os windows|linux|macos]");
        output.WriteLine("                                 print a script to run elevated: install the service, give it a Project, ...;");
        output.WriteLine("                                 migrate moves an installed apdlc service (the name before) and its data to terroir");
        output.WriteLine("  terroir health [--url <url>]   exit 0 when the service answers where the hooks reach it");
        output.WriteLine("  terroir backup --to <dir>      archive the data root (elevated on a service install)");
        output.WriteLine("  terroir uninstall-hint         the removal steps of the install present");
        output.WriteLine("  terroir vectors --project <root> <dir|file>...   replay a Project's own vectors");
        output.WriteLine("  terroir compare --transcripts <dir> [--project <root>] [--since <date>] [--show]");
        output.WriteLine("                                 shadow verdicts against what the old hooks did");
        output.WriteLine("  terroir kill [--project <id>] [--reason <text>]  the kill switch: only reads pass");
        output.WriteLine("  terroir resume [--project <id>]                  lift it (the user's act; elevated on a service install)");
        output.WriteLine("  terroir revoke|restore <integration> --project <id>   a pack or mcp:<server>");
        output.WriteLine("  terroir control|status [--project <id>]   show the kill switch and revoked integrations (elevated on a service install for the full view)");
        output.WriteLine("  terroir secret set <NAME> | remove <NAME> | list   the secrets the leak detector watches; set reads the value");
        output.WriteLine("                                 from stdin, keeps only hashes (elevated on a service install)");
        output.WriteLine("  terroir door <audit.read|access.check|control.read|secret.list|secret.remove> [--since <date>] [--path <path>] [--name <NAME>]");
        output.WriteLine("                                 one call through the service's nonce door (run elevated)");
    }

    private static bool InContainer() =>
        File.Exists("/.dockerenv") || Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true";

    /// <summary>The transcripts folder the install granted, recorded beside service.json; null when none.</summary>
    private static string? GrantedTranscripts(IHostEnvironment host)
    {
        if (ServiceClient.ConfigFile(host) is not { } config || Path.GetDirectoryName(config) is not { Length: > 0 } folder)
        {
            return null;
        }

        try
        {
            var record = Path.Combine(folder, "transcripts.path");
            return File.Exists(record) && File.ReadLines(record).FirstOrDefault()?.Trim() is { Length: > 0 } path ? path : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static bool InContainerNow() => InContainer();

    /// <summary>A host whose named variables are replaced; everything else is the inner host's.</summary>
    private sealed class OverlayHost(IHostEnvironment inner, IReadOnlyDictionary<string, string> values) : IHostEnvironment
    {
        public HostOs Os => inner.Os;

        public string HomeDirectory => inner.HomeDirectory;

        public string? GetVariable(string name) => values.TryGetValue(name, out var value) ? value : inner.GetVariable(name);

        public IEnumerable<string> VariableNames => inner.VariableNames.Union(values.Keys);
    }
}
