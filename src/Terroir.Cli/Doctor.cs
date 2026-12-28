using System.Diagnostics;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using Terroir.Core;
using Terroir.Core.Hooks;
using Terroir.Core.Platform;
using Terroir.Core.Projects;
using Terroir.Core.Rules;

namespace Terroir.Cli;

/// <summary>
/// What <c>doctor</c> reads from the machine beyond files and the service: OS settings and tools
/// a test cannot set. Each returns null when it does not apply to this machine or cannot be read;
/// none changes anything or needs elevation.
/// </summary>
internal interface IDoctorProbes
{
    /// <summary>The text of <c>netsh int ipv4 show excludedportrange protocol=tcp</c> (Windows).</summary>
    string? ExcludedPortRanges();

    /// <summary>UAC's EnableLUA and ConsentPromptBehaviorAdmin (Windows).</summary>
    UacSetting? UacSettings();

    /// <summary>The text of <c>sudo -n -l</c> (Linux, macOS); null when sudo wants a password even to list.</summary>
    string? SudoRules();

    /// <summary>Who may connect to the socket file: its mode (Unix) or the broad groups with write access (Windows).</summary>
    SocketAccess? SocketAccess(string path);

    /// <summary>Whether the user's account can create a file in <paramref name="folder"/>; null when the folder does not exist.</summary>
    bool? UserCanWrite(string folder);

    /// <summary>What is wrong with the nonce folder (the door's own rules, read from the OS), or null when it is right.</summary>
    string? NonceFolderProblem(string folder, string account);

    /// <summary>Whether a service of the name before the rename (<see cref="LegacyNames.Service"/>) is still registered.</summary>
    bool LegacyServiceRegistered();

    /// <summary>Whether doctor runs elevated (Windows: an administrator's full token; Unix: euid 0).</summary>
    bool IsElevated();

    /// <summary>The match timeout a new pattern gets in this process.</summary>
    TimeSpan PatternTimeLimit();

    /// <summary>
    /// Whether a client can connect to a Unix socket made in <paramref name="folder"/>: a test socket
    /// is bound, listened on, connected to and deleted. False when it binds but the connect fails;
    /// null when it cannot be tried (no folder, no right to create a file there, a path too long).
    /// </summary>
    bool? SocketFolderConnects(string folder);
}

internal sealed record UacSetting(int? EnableLua, int? ConsentPromptBehaviorAdmin);

/// <summary>A socket file's access: a Unix mode, or on Windows the broad groups (Everyone, Users...) allowed to write it.</summary>
internal sealed record SocketAccess(UnixFileMode? Mode, IReadOnlyList<string> OpenTo);

/// <summary>
/// One registered Project as doctor reads it: its root and the text of the <c>.agentic/</c> files
/// that hold a <c>restricted_actions</c> list (null when absent or not readable as the user).
/// </summary>
internal sealed record RegisteredProject(string Root, string? ClientJson, string? AutonomyJson);

/// <summary>
/// <c>terroir doctor</c> (design 6 and 2a): which install answers and over what, that it is terroir, one
/// install only, browser requests refused on TCP, the port outside Windows' excluded ranges, and on
/// a service install the socket's permissions, the service's read access, the install's folders out
/// of the user's reach. UAC "never notify" or a NOPASSWD sudo rule are warnings: elevation is then
/// no gesture, and elevation is what guards the loosening commands. Exit 1 when an error is found.
/// </summary>
internal static class Doctor
{
    private const string BrowserOrigin = "http://example.com";
    private static readonly Regex RangeLine = new(@"^\s*(?<start>\d{1,5})\s+(?<end>\d{1,5})(\s+\*)?\s*$", RegexOptions.CultureInvariant);

    public static int Run(TextWriter output, IHostEnvironment host, IDoctorProbes probes)
    {
        var errors = 0;
        void Line(string label, string text) => output.WriteLine($"{label,-10} {text}");
        void Error(string label, string text)
        {
            errors++;
            Line(label, "ERROR " + text);
        }

        void Warn(string label, string text) => Line(label, "WARN " + text);

        output.WriteLine($"{ProductInfo.Name} {ProductInfo.Version}");
        Line("os", host.Os.ToString());
        Line("runtime", $".NET {Environment.Version}");
        Line("container", Program.InContainerNow() ? "yes" : "no");

        var limit = probes.PatternTimeLimit();
        if (limit == RegexTimeout.Value)
        {
            Line("pattern", $"ok: time limit {limit.TotalMilliseconds:0} ms");
        }
        else
        {
            Error("pattern", $"time limit is {(limit == Regex.InfiniteMatchTimeout ? "none" : limit.TotalMilliseconds.ToString("0") + " ms")}, expected {RegexTimeout.Value.TotalMilliseconds:0} ms: a slow pattern would hang the service");
        }

        var serviceInstall = ServiceClient.IsServiceInstall(host);
        var layout = ServiceClient.Layout(host);
        Line("install", serviceInstall
            ? $"service (config {ServiceClient.ConfigFile(host)})"
            : "no service install (no service config): the hooks use TCP, to the container or a hand-run serve");

        // Hooks of the old plugin still go to it, and two guards would each hold half of the audit.
        if (probes.LegacyServiceRegistered())
        {
            Error("migrate", $"the service {LegacyNames.Service} (the name before {ProductInfo.Name}) is still registered: save the script printed by {ProductInfo.Name} service script migrate and run it elevated; it moves the service and its data to {ProductInfo.Name}");
        }

        try
        {
            if (serviceInstall)
            {
                var (root, note) = ServiceClient.ServiceDataRoot(host);
                Line("data root", $"{root} (the service's, read through it)");
                if (note is not null)
                {
                    Line("note", note);
                }
            }
            else
            {
                var dataRoot = DataRoot.Resolve(host);
                Line("data root", $"{dataRoot} ({(Directory.Exists(dataRoot) ? "exists" : "not created yet")})");
            }
        }
        catch (InvalidOperationException e)
        {
            Error("data root", e.Message);
        }

        IReadOnlyList<string> projects = [];
        if (serviceInstall)
        {
            try
            {
                projects = ServiceSettings.Load(ServiceClient.ConfigFile(host) ?? "").Projects;
                foreach (var finding in ProjectFindings(projects, new DefaultPathResolver(PathMap.FromEnvironment(host), host.Os), probes.IsElevated()))
                {
                    if (finding.StartsWith("ERROR ", StringComparison.Ordinal))
                    {
                        Error("projects", finding["ERROR ".Length..]);
                    }
                    else
                    {
                        Line("projects", finding);
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or InvalidOperationException)
            {
                Line("projects", "not checked: the service's config file cannot be read here");
            }
        }

        foreach (var finding in LegacyPluginFindings(host, projects, probes.IsElevated()))
        {
            if (finding.StartsWith("ERROR ", StringComparison.Ordinal))
            {
                Error("plugin", finding["ERROR ".Length..]);
            }
            else
            {
                Line("plugin", finding);
            }
        }

        ServiceClient client;
        try
        {
            // Elevated, the answers are trusted (the door's lines follow them): the installed
            // service's own socket, never one TERROIR_SOCKET names (a session can set it).
            string? ignored = null;
            client = (probes.IsElevated() ? ServiceClient.ForInstalled(host, out ignored) : null) ?? ServiceClient.Connect(host);
            if (ignored is not null)
            {
                Line("note", ignored);
            }
        }
        catch (Exception e) when (e is ArgumentException or InvalidDataException or ServiceUnavailableException)
        {
            Error("hooks", e.Message);
            return Program.Found;
        }

        using (client)
        {
            Line("hooks", client.SocketPath is null ? $"tcp 127.0.0.1:{Port(client.Port)}" : $"socket {client.SocketPath}");
            var main = Probe(client);
            switch (main)
            {
                case Answer.Terroir a:
                    Line("service", $"terroir {a.Version} answers (install {a.Install}, transport {a.Transport}, mode {a.Mode})");
                    if (a.Secrets is not { } secretCount)
                    {
                        Line("secrets", "not reported: the service is older than this client");
                    }
                    else if (SecretFindings(secretCount) is { Count: > 0 } secretFindings)
                    {
                        foreach (var finding in secretFindings)
                        {
                            if (finding.StartsWith("ERROR ", StringComparison.Ordinal))
                            {
                                Error("secrets", finding["ERROR ".Length..]);
                            }
                            else
                            {
                                Line("secrets", finding);
                            }
                        }
                    }
                    else
                    {
                        Line("secrets", $"ok: the secret store holds {Port(secretCount)}");
                    }

                    Line("enforced", a.EnforcedProjects is { } enforced
                        ? $"{Port(enforced)} registered Project(s), global mode {a.Mode}"
                        : "not reported: the service is older than this client");
                    break;
                case Answer.Other o:
                    Error("service", $"not terroir: {o.What} answers on {client.Where}; the hooks would send it every call");
                    break;
                case Answer.Nothing n:
                    Error("service", $"no answer on {client.Where} ({n.Reason}): the hooks fail closed, every call blocked, until the service runs");
                    // On some Windows machines a socket under the profile's AppData binds but nobody can
                    // connect to it (decision log 2026-12-19): the service then looks up while every hook
                    // fails. Tried only here, when the socket does not answer.
                    if (client.SocketPath is { } unanswered && Path.GetDirectoryName(unanswered) is { Length: > 0 } folder
                        && probes.SocketFolderConnects(folder) is false)
                    {
                        Error("socket", $"a socket in {folder} binds, but no client can connect to it (on Windows, folders under the profile's AppData do this on some machines): put the socket outside AppData (service.json socket, or TERROIR_SOCKET)");
                    }

                    break;
            }

            // The other transport: a second install answering there is refused (design 6).
            ServiceClient? other = client.SocketPath is not null ? ServiceClient.Tcp(client.Port)
                : InstallLayout.ServicePaths(host) is { } paths && File.Exists(paths.SocketPath) ? ServiceClient.Socket(paths.SocketPath)
                : null;
            Answer? second = null;
            if (other is not null)
            {
                using (other)
                {
                    second = Probe(other);
                    if (main is Answer.Terroir first && second is Answer.Terroir again)
                    {
                        Error("installs", $"two installs answer: {first.Install} on {client.Where} and {again.Install} on {other.Where}; stop one (docker compose down, or uninstall the service)");
                    }
                    else if (client.SocketPath is not null && second is Answer.Other)
                    {
                        Line("port", $"{Port(client.Port)} is taken by another program (not terroir); the hooks use the socket, so only the control tower would need another TERROIR_PORT");
                    }
                }
            }

            // Every TCP endpoint refuses a browser request (design 2a).
            var tcpPort = client.SocketPath is null && main is Answer.Terroir ? client.Port
                : client.SocketPath is not null && second is Answer.Terroir ? client.Port
                : (int?)null;
            if (tcpPort is { } p)
            {
                using var tcp = ServiceClient.Tcp(p);
                try
                {
                    var answer = tcp.SendAsync(HttpMethod.Get, "/health", origin: BrowserOrigin).GetAwaiter().GetResult();
                    if (answer.Status == 403)
                    {
                        Line("origin", "ok: TCP refuses a request with an Origin header (403)");
                    }
                    else
                    {
                        Error("origin", $"TCP on {Port(p)} answers a request with an Origin header (HTTP {Port(answer.Status)}): a web page could drive it");
                    }
                }
                catch (ServiceUnavailableException e)
                {
                    Error("origin", $"cannot check the browser refusal on {Port(p)}: {e.Message}");
                }
            }

            if (host.Os == HostOs.Windows && probes.ExcludedPortRanges() is { } netsh)
            {
                if (ExcludedRange(netsh, client.Port) is var (start, end))
                {
                    var text = $"port {Port(client.Port)} is inside Windows' excluded range {Port(start)}-{Port(end)} (reserved by Hyper-V or WSL); set TERROIR_PORT to a port outside it";
                    if (client.SocketPath is null)
                    {
                        Error("port", text);
                    }
                    else
                    {
                        Warn("port", text + " (only the control tower uses TCP on a service install)");
                    }
                }
                else
                {
                    Line("port", $"ok: {Port(client.Port)} is outside Windows' excluded ranges");
                }
            }

            if (serviceInstall && layout is not null)
            {
                Line("account", $"{layout.Account}, binary {layout.BinaryPath}");
                if (client.SocketPath is { } socket && probes.SocketAccess(socket) is { } access)
                {
                    if (SocketProblem(access) is { } problem)
                    {
                        Error("socket", problem);
                    }
                    else
                    {
                        Line("socket", "ok: only the service, administrators and the clients may connect");
                    }
                }

                // The door's folder: only an elevated process can write it, and nobody else may list or
                // read it (a session that saw a nonce's name could use it first). Read from the OS by
                // the door's own rules.
                if (!probes.IsElevated())
                {
                    Line("nonce", "not checked (run elevated)");
                }
                else if (probes.NonceFolderProblem(layout.NonceDir, layout.Account) is { } nonceProblem)
                {
                    Error("nonce", $"{nonceProblem}: run the upgrade script (terroir service script upgrade) elevated, which sets it right");
                }
                else
                {
                    Line("nonce", $"ok: only administrators and the service can list or write {layout.NonceDir}");
                }

                if (main is Answer.Terroir)
                {
                    // The paths are the door's (access.check): unelevated, doctor says what it could not check.
                    if (!probes.IsElevated())
                    {
                        Line("access", "not checked (run elevated): the service's read access to each Project and the transcripts folder is read through the nonce door");
                    }
                    else
                    {
                        var failure = new StringWriter();
                        var answer = DoorClient.Call(host, "access.check", new Dictionary<string, string>(), [], failure, elevated: true).GetAwaiter().GetResult();
                        if (answer is null)
                        {
                            Error("access", $"the door did not answer, so what the service can read is unknown: {failure.ToString().Trim()}");
                        }
                        else
                        {
                            try
                            {
                                var entries = ParseAccess(answer);
                                foreach (var entry in entries.Where(e => e.Readable))
                                {
                                    Line("access", $"ok {entry.Kind} {entry.Path}");
                                }

                                foreach (var finding in AccessFindings(host.Os, host.HomeDirectory, layout.BinaryPath, entries))
                                {
                                    Error("access", finding);
                                }
                            }
                            catch (Exception e) when (e is JsonException or InvalidOperationException)
                            {
                                Error("access", $"the service did not say what it can read: {e.Message}");
                            }
                        }
                    }
                }

                string? serviceData = null;
                try
                {
                    serviceData = ServiceClient.ServiceDataRoot(host).Root;
                }
                catch (InvalidOperationException)
                {
                }

                // An elevated doctor (an administrator's full token, root) can write them all: that
                // says nothing about the user's own account.
                var folders = new[] { Parent(host.Os, layout.BinaryPath), Parent(host.Os, layout.ConfigFile), serviceData }.OfType<string>().Distinct();
                if (probes.IsElevated())
                {
                    Line("rights", "not checked: doctor runs elevated; run it unelevated to check that your account cannot write the install's folders");
                    folders = [];
                }

                foreach (var folder in folders)
                {
                    switch (probes.UserCanWrite(folder))
                    {
                        case true:
                            Error("rights", $"your account can write {folder}: a session could change the guard; rerun the install script to set the permissions");
                            break;
                        case false:
                            Line("rights", $"ok: your account cannot write {folder}");
                            break;
                    }
                }
            }
        }

        if (host.Os == HostOs.Windows && probes.UacSettings() is { } uac)
        {
            if (uac.EnableLua == 0)
            {
                Warn("uac", "UAC is off: an elevated command needs no gesture, so a session could loosen the guard (resume, restore)");
            }
            else if (uac.ConsentPromptBehaviorAdmin == 0)
            {
                Warn("uac", "UAC never notifies: an elevated command needs no gesture, so a session could loosen the guard (resume, restore)");
            }
            else
            {
                Line("uac", "ok: elevation asks first");
            }
        }

        if (host.Os != HostOs.Windows && probes.SudoRules() is { } sudo && sudo.Contains("NOPASSWD", StringComparison.Ordinal))
        {
            Warn("sudo", "a NOPASSWD sudo rule: an elevated command needs no password, so a session could loosen the guard (resume, restore)");
        }

        if (host.Os == HostOs.MacOS)
        {
            Line("note", "macOS is untested (no Mac or runner available yet)");
        }

        return errors == 0 ? Program.Ok : Program.Found;
    }

    /// <summary>
    /// What is wrong with the registered Projects, read as the user: a Project that <c>kill</c> and
    /// <c>revoke</c> cannot name (no <c>project.id</c>, or a <c>project.json</c> that cannot be read),
    /// then <see cref="ConfigurationFindings"/> on each root's <c>.agentic/</c> files. Each line starts
    /// with its level and ends with the Project it is about (<see cref="Which"/>): its path only when
    /// doctor runs elevated, since a session may run it.
    /// </summary>
    internal static IReadOnlyList<string> ProjectFindings(IEnumerable<string> roots, IPathResolver paths, bool elevated = false)
    {
        var list = roots.ToList();
        var findings = Service.ReadProjectIds(list, new ProjectLocator(paths))
            .Select((p, i) => (p.Id, p.Unreadable, Which: Which(list, i, elevated)))
            .Where(p => p.Id is null)
            .Select(p => (p.Unreadable
                ? "ERROR a registered Project's project.json cannot be read: kill and revoke cannot name it"
                : "ERROR a registered Project has no project.id: kill and revoke cannot name it") + p.Which)
            .ToList();

        string? Text(string root, string relative)
        {
            try
            {
                return paths.Resolve(HostPath.Join(root, relative), null) is { } local && File.Exists(local) ? PlainFile.ReadText(local) : null;
            }
            catch (IOException)
            {
                // There and no text (a pipe, too big, held): no JSON, which the findings report.
                return "";
            }
            catch (UnauthorizedAccessException)
            {
                // Reported by the access lines: the service, not the user, must read it.
                return null;
            }
        }

        findings.AddRange(ConfigurationFindings(list
            .Select(r => new RegisteredProject(r, Text(r, RestrictedActions.ClientRelativePath), Text(r, AutonomyPolicy.RelativePath)))
            .ToList(), elevated));
        return findings;
    }

    // Which Project a finding is about: its path for an elevated doctor, else its position in the
    // "projects" list of service.json, which the user can look up and a session learns nothing from.
    private static string Which(IReadOnlyList<string> roots, int index, bool elevated) => elevated
        ? $" ({roots[index]})"
        : string.Create(CultureInfo.InvariantCulture, $" (registered Project {index + 1} of {roots.Count}, in the order of projects in service.json; an elevated doctor names it)");

    /// <summary>
    /// The settings files that still enable the plugin of the old name (<see cref="LegacyNames.Plugin"/>),
    /// where Claude Code records an enabled plugin: the user's settings (in the folder
    /// <c>CLAUDE_CONFIG_DIR</c> names, else <c>~/.claude</c>), then the shared and the local settings of
    /// each registered Project. Its hook finds no service and blocks every call, so each is an error with
    /// the commands that replace it. Read only. As in <see cref="ProjectFindings"/>, a Project's path is
    /// left out unless doctor runs elevated.
    /// </summary>
    internal static IReadOnlyList<string> LegacyPluginFindings(IHostEnvironment host, IReadOnlyList<string> roots, bool elevated)
    {
        var findings = new List<string>();

        void Unreadable(string where) =>
            findings.Add($"not checked: {where} cannot be read, so whether the plugin {LegacyNames.Plugin} (the name before {ProductInfo.Name}) is still enabled there is unknown");

        void Enabled(string where, string scope, string from) =>
            findings.Add($"ERROR the plugin {LegacyNames.Plugin} (the name before {ProductInfo.Name}) is still enabled in {where}: its hook finds no service and blocks every call. {from}run: claude plugin uninstall {LegacyNames.Plugin} --scope {scope}, then claude plugin install {ProductInfo.Name}-core@{ProductInfo.Name} --scope {scope} (after claude plugin marketplace add <clone of the repository>, once)");

        var folder = host.GetVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } chosen ? chosen : Path.Combine(host.HomeDirectory, ".claude");
        switch (EnablesLegacyPlugin(Path.Combine(folder, "settings.json")))
        {
            case true:
                Enabled("your settings.json", "user", "");
                break;
            case null:
                Unreadable("your settings.json");
                break;
        }

        foreach (var (file, scope) in new[] { ("settings.json", "project"), ("settings.local.json", "local") })
        {
            var states = roots.Select(root => (Root: root, State: EnablesLegacyPlugin(Path.Combine(root, ".claude", file)))).ToList();
            string Where(bool? state)
            {
                var found = states.Where(s => s.State == state).Select(s => s.Root).ToList();
                return $"the .claude/{file} of {found.Count.ToString(CultureInfo.InvariantCulture)} registered Project(s)"
                    + (elevated ? $" ({string.Join(", ", found)})" : " (an elevated doctor names them)");
            }

            if (states.Any(s => s.State is true))
            {
                Enabled(Where(true), scope, "From each Project root, ");
            }

            if (states.Any(s => s.State is null))
            {
                Unreadable(Where(null));
            }
        }

        return findings;
    }

    // Whether a Claude Code settings file enables the old plugin, from any marketplace: false when there
    // is no file, null when it cannot be read (a pipe or an endless device too: a session can put one in
    // a Project, and doctor may run elevated). "enabledPlugins" maps <plugin>@<marketplace> to true.
    private static bool? EnablesLegacyPlugin(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            using var doc = JsonDocument.Parse(PlainFile.ReadText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("enabledPlugins", out var plugins)
                && plugins.ValueKind == JsonValueKind.Object
                && plugins.EnumerateObject().Any(p => p.Name.Split('@')[0] == LegacyNames.Plugin && p.Value.ValueKind is not (JsonValueKind.False or JsonValueKind.Null));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The registered Projects' configuration, from the files' text (null: no file): the copies of
    /// one client's <c>client.json</c> differ (compared by SHA-256 of the bytes, per <c>client.id</c>);
    /// a <c>restricted_actions</c> name the guard does not know, or a list that cannot be read (an
    /// ERROR: core.project-access refuses every change in that Project); names no call shows yet (one
    /// WARN per Project).
    /// </summary>
    internal static IReadOnlyList<string> ConfigurationFindings(IReadOnlyList<RegisteredProject> projects, bool elevated = false)
    {
        var findings = new List<string>();
        foreach (var group in projects
            .Where(p => p.ClientJson is not null && ClientId(p.ClientJson) is { Length: > 0 })
            .GroupBy(p => ClientId(p.ClientJson!)!, StringComparer.Ordinal))
        {
            var copies = group.Select(p => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(p.ClientJson!)))).Distinct().Count();
            if (copies > 1)
            {
                findings.Add($"ERROR the client.json copies of one client differ ({group.Count()} Projects)");
            }
        }

        var roots = projects.Select(p => p.Root).ToList();
        foreach (var (index, project) in projects.Index())
        {
            var which = Which(roots, index, elevated);
            var set = RestrictedActions.Parse(project.AutonomyJson, project.ClientJson);
            findings.AddRange(set.Unreadable.Select(f => $"ERROR restricted_actions: {f} cannot be read (not a plain file, over 16 MB, not JSON, or restricted_actions is not a list of names): the guard refuses every change in that Project{which}"));
            findings.AddRange(set.Unknown.Select(n => $"ERROR restricted_actions: unknown name \"{n}\"{which}"));
            if (set.NotEnforced.Count > 0)
            {
                findings.Add($"WARN restricted_actions: no call shows these actions yet, so the guard does not hold them: {string.Join(", ", set.NotEnforced)}{which}");
            }
        }

        return findings;
    }

    private static string? ClientId(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("client", out var c) &&
                c.ValueKind == JsonValueKind.Object && c.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// What doctor says of the secret store's count, as /health reports it (D4: one machine-wide
    /// store, no per-Project names): a WARN when it is empty, an ERROR when the service cannot read
    /// it (-1), nothing otherwise. Each line starts with its level.
    /// </summary>
    internal static IReadOnlyList<string> SecretFindings(int count) => count switch
    {
        0 => ["WARN the leak detector watches nothing: register each secret with terroir secret set <NAME>, the value on stdin (elevated on a service install)"],
        < 0 => ["ERROR the service cannot read its secret store (secrets.json in its data root): remove secrets.json from the service's data root first (the store refuses to overwrite a file it cannot read), then register the secrets again with terroir secret set, elevated"],
        _ => [],
    };

    /// <summary>The excluded range of netsh's text that holds <paramref name="port"/>, or null.</summary>
    internal static (int Start, int End)? ExcludedRange(string netsh, int port)
    {
        foreach (var line in netsh.Split('\n'))
        {
            var match = RangeLine.Match(line.TrimEnd('\r'));
            if (match.Success
                && int.TryParse(match.Groups["start"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var start)
                && int.TryParse(match.Groups["end"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var end)
                && port >= start && port <= end)
            {
                return (start, end);
            }
        }

        return null;
    }

    /// <summary>What is wrong with the socket's access, or null: others than the service and its clients may connect.</summary>
    internal static string? SocketProblem(SocketAccess access)
    {
        if (access.Mode is { } mode && (mode & (UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) != 0)
        {
            return $"the socket is open to every account (mode {Convert.ToString((int)mode, 8).PadLeft(4, '0')}); expected 0660, the service and its clients group";
        }

        return access.OpenTo.Count > 0
            ? $"the socket is open to {string.Join(", ", access.OpenTo)}; only the service, administrators and the users named at install may connect (rerun the install script)"
            : null;
    }

    /// <summary>
    /// The folders the service cannot read, each with its remedy. On macOS a Project under
    /// ~/Documents, ~/Desktop or ~/Downloads needs Full Disk Access for the service's binary,
    /// which a file permission cannot give.
    /// </summary>
    internal static IReadOnlyList<string> AccessFindings(HostOs os, string home, string binary, IReadOnlyList<AccessEntry> entries)
    {
        var findings = new List<string>();
        foreach (var entry in entries.Where(e => !e.Readable))
        {
            var protectedFolder = os == HostOs.MacOS
                && new[] { "Documents", "Desktop", "Downloads" }.Any(f => entry.Path.StartsWith($"{home.TrimEnd('/')}/{f}/", StringComparison.Ordinal) || entry.Path == $"{home.TrimEnd('/')}/{f}");
            findings.Add(protectedFolder
                ? $"the service cannot read {entry.Kind} {entry.Path}: macOS protects ~/Documents, ~/Desktop and ~/Downloads; give {binary} Full Disk Access (System Settings, Privacy & Security), or move the folder"
                : entry.Kind == "project"
                    ? $"the service cannot read project {entry.Path}: {ProjectAccessRule.GrantHint(entry.Path)}"
                    : $"the service cannot read the {entry.Kind} in {entry.Path}: rerun the install script with --transcripts <folder>");
        }

        return findings;
    }

    private static List<AccessEntry> ParseAccess(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var entries = new List<AccessEntry>();
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            entries.Add(new AccessEntry(
                e.TryGetProperty("kind", out var k) ? k.GetString() ?? "" : "",
                e.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "",
                e.TryGetProperty("readable", out var r) && r.ValueKind == JsonValueKind.True));
        }

        return entries;
    }

    private abstract record Answer
    {
        /// <summary>A terroir service; <c>Secrets</c> and <c>EnforcedProjects</c> are null when it does not report the count (an older version).</summary>
        public sealed record Terroir(string Version, string Install, string Transport, string Mode, int? Secrets, int? EnforcedProjects) : Answer;

        public sealed record Other(string What) : Answer;

        public sealed record Nothing(string Reason) : Answer;
    }

    /// <summary>Asks <c>/health</c> and tells terroir from another program from nothing at all.</summary>
    private static Answer Probe(ServiceClient client)
    {
        ServiceAnswer answer;
        try
        {
            answer = client.SendAsync(HttpMethod.Get, "/health").GetAwaiter().GetResult();
        }
        catch (ServiceUnavailableException e)
        {
            return e.Answered ? new Answer.Other("a program that does not speak HTTP") : new Answer.Nothing(e.Reason);
        }

        try
        {
            using var doc = JsonDocument.Parse(answer.Body);
            var r = doc.RootElement;
            string S(string name) => r.ValueKind == JsonValueKind.Object && r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            if (answer.Status == 200 && S("product") == ProductInfo.Name)
            {
                int? Count(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var count) ? count : null;
                return new Answer.Terroir(S("version"), S("install"), S("transport"), S("mode"), Count("secrets"), Count("enforcedProjects"));
            }

            if (S("product") is { Length: > 0 } product)
            {
                return new Answer.Other($"{ServiceClient.Short(product)} (HTTP {Port(answer.Status)})");
            }
        }
        catch (JsonException)
        {
        }

        return new Answer.Other($"a program answering HTTP {Port(answer.Status)} \"{ServiceClient.Short(answer.Body)}\"");
    }

    // The parent folder in the target OS's terms, so a layout of any OS reads the same on any machine.
    private static string Parent(HostOs os, string path)
    {
        var cut = path.LastIndexOf(os == HostOs.Windows ? '\\' : '/');
        return cut > 0 ? path[..cut] : path;
    }

    private static string Port(int value) => value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>The real machine's state, read only: netsh, the registry, sudo, file modes and ACLs.</summary>
internal sealed class SystemDoctorProbes : IDoctorProbes
{
    public static SystemDoctorProbes Instance { get; } = new();

    public string? ExcludedPortRanges() =>
        OperatingSystem.IsWindows()
            ? Run(Path.Combine(Environment.SystemDirectory, "netsh.exe"), ["int", "ipv4", "show", "excludedportrange", "protocol=tcp"])
            : null;

    public UacSetting? UacSettings()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System");
            return key is null ? null : new UacSetting(key.GetValue("EnableLUA") as int?, key.GetValue("ConsentPromptBehaviorAdmin") as int?);
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public string? SudoRules()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            return null;
        }

        // -n: never prompt; when listing needs a password, sudo fails and nothing is known.
        var sudo = new[] { "/usr/bin/sudo", "/bin/sudo" }.FirstOrDefault(File.Exists);
        return sudo is null ? null : Run(sudo, ["-n", "-l"]);
    }

    public SocketAccess? SocketAccess(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            if (!OperatingSystem.IsWindows())
            {
                return new SocketAccess(File.GetUnixFileMode(path), []);
            }

            // Connecting to a Unix socket on Windows needs write access to its file.
            string[] broad = [
                new SecurityIdentifier(WellKnownSidType.WorldSid, null).Value,
                new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null).Value,
                new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null).Value,
                new SecurityIdentifier(WellKnownSidType.InteractiveSid, null).Value,
            ];
            const FileSystemRights write = FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.Write | FileSystemRights.Modify | FileSystemRights.FullControl;
            var open = new List<string>();
            foreach (FileSystemAccessRule rule in new FileInfo(path).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType == AccessControlType.Allow && (rule.FileSystemRights & write) != 0
                    && rule.IdentityReference is SecurityIdentifier sid && broad.Contains(sid.Value))
                {
                    open.Add(Name(sid));
                }
            }

            return new SocketAccess(null, open.Distinct().ToArray());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    public bool? SocketFolderConnects(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return null;
        }

        // A short random name; 104 bytes is the smallest sun_path limit (macOS).
        var path = Path.Combine(folder, $".probe-{Guid.NewGuid().ToString("N")[..8]}.sock");
        if (System.Text.Encoding.UTF8.GetByteCount(path) > 104)
        {
            return null;
        }

        var endpoint = new System.Net.Sockets.UnixDomainSocketEndPoint(path);
        try
        {
            using var listener = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
            try
            {
                listener.Bind(endpoint);
                listener.Listen(1);
            }
            catch (System.Net.Sockets.SocketException)
            {
                return null;
            }

            using var client = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
            try
            {
                client.Connect(endpoint);
                return true;
            }
            catch (System.Net.Sockets.SocketException)
            {
                return false;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The check's own file; a folder that keeps it is the problem reported.
            }
        }
    }

    /// <summary>
    /// Opens a uniquely named file that the OS deletes on close: if it opens, the account can write
    /// the folder (the check's own file is gone when it returns). Nothing is created when it cannot.
    /// </summary>
    public bool? UserCanWrite(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return null;
        }

        try
        {
            using var probe = new FileStream(Path.Combine(folder, $".terroir-doctor-{Guid.NewGuid():N}"), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    // POSIX: the folder is the service account's own, so its uid is read by name (id -u). Windows needs none.
    public string? NonceFolderProblem(string folder, string account) =>
        SystemNonceFileFacts.FolderProblem(folder, AccountUid(account));

    /// <summary>The uid of a POSIX account by name (<c>id -u</c>); null on Windows or when it cannot be read.</summary>
    internal static uint? AccountUid(string account) =>
        !OperatingSystem.IsWindows() && Run("/usr/bin/id", ["-u", account]) is { } text
            && uint.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;

    public bool LegacyServiceRegistered()
    {
        if (!OperatingSystem.IsWindows())
        {
            return File.Exists(LegacyNames.Registration(OperatingSystem.IsMacOS() ? HostOs.MacOS : HostOs.Linux));
        }

        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(LegacyNames.Registration(HostOs.Windows));
            return key is not null;
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            // There, but closed to this account.
            return e is not IOException;
        }
    }

    public bool IsElevated() => Environment.IsPrivilegedProcess;

    public TimeSpan PatternTimeLimit() => new Regex("a").MatchTimeout;

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string Name(SecurityIdentifier sid)
    {
        try
        {
            return sid.Translate(typeof(NTAccount)).Value;
        }
        catch (IdentityNotMappedException)
        {
            return sid.Value;
        }
    }

    /// <summary>A program's output when it exits 0 within 5 seconds; null otherwise (missing, failed, too slow).</summary>
    private static string? Run(string file, string[] args)
    {
        if (!File.Exists(file))
        {
            return null;
        }

        var start = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        try
        {
            using var process = Process.Start(start);
            if (process is null)
            {
                return null;
            }

            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(TimeSpan.FromSeconds(5)))
            {
                process.Kill(entireProcessTree: true);
                return null;
            }

            return process.ExitCode == 0 ? output.GetAwaiter().GetResult() : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}
