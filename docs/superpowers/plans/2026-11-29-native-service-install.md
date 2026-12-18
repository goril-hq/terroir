# Native service install Implementation Plan

**Status:** executed in #22

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `apdlc` installs as an OS service under its own account, reached over a Unix domain socket, with TCP on a configurable port for the container and the control tower, and user documentation for every command.

**Architecture:** One binary, three ways to run: `apdlc serve --service` under the OS service manager (Windows SCM, systemd, launchd), using a fixed per-OS layout (binary, `service.json`, data root, socket) that the user's account cannot write; the container as today, on TCP; `apdlc serve` by hand for development and replay. The plugin's hook becomes a script that picks the socket when present, else TCP, and fails closed. Install, upgrade, rollback, uninstall and grant are scripts the binary prints and the user runs elevated.

**Tech Stack:** C# on .NET 11, native AOT, ASP.NET Core slim builder (Kestrel `ListenUnixSocket`), xunit, PowerShell 5.1+ and POSIX shell for the generated scripts, Git Bash and `curl` for the hook.

**Spec:** `docs/superpowers/specs/2026-11-29-native-service-install-design.md` (approved 2026-11-29). Read it before any task.

## Global Constraints

- No em dash (U+2014) in any file or commit message; `grep -c $'\xe2\x80\x94' <file>` prints 0.
- Generic content only: synthetic user `someone`, owner `someone`, repo `example`; no machine path, host or person name. Generated scripts take every machine value as a parameter.
- English; absolute dates (`2026-11-29`); code identifiers in English.
- Commits only on the user's word, staged by named paths, Conventional Commits with a body saying why, no Claude signature. Each task's commit step means: prepare the commit and ask.
- Nothing leaves the PC (push, pull request, release) without the user's word in the same turn.
- **Do not `docker compose build`, `up`, `restart` or `down` the running `apdlc` service.** One-off `docker compose run --rm --no-deps` is fine.
- **The branch is not merged before the shadow comparison ends (about 2026-12-05)**: the plugin's hook and the port change together with the service install on the first PC, or that Project's hooks fail closed.
- `dotnet test --configuration Release` green, warnings as errors; native AOT publish stays warning-free (`dotnet publish src/Apdlc.Cli -c Release -r <rid>`). Run `dotnet build-server shutdown` after builds.
- Default TCP port **27613**; variables `APDLC_PORT`, `APDLC_SOCKET` (new), `APDLC_LISTEN`, `APDLC_MODE`, `APDLC_PACKS`, `APDLC_DATA` (existing). A set variable wins over `service.json`.
- Per-OS layout, copied from the design, section 1 and 2a:

  | | Windows | Linux | macOS |
  |---|---|---|---|
  | Account | `NT SERVICE\apdlc` | `apdlc` | `_apdlc` |
  | Binary | `%ProgramFiles%\apdlc\apdlc.exe` | `/opt/apdlc/apdlc` | `/usr/local/libexec/apdlc/apdlc` |
  | Config | `%ProgramData%\apdlc\config\service.json` | `/etc/apdlc/service.json` | `/Library/Application Support/apdlc/config/service.json` |
  | Data root | `%ProgramData%\apdlc\data` | `/var/lib/apdlc` | `/Library/Application Support/apdlc/data` |
  | Socket | `%ProgramData%\apdlc\run\apdlc.sock` | `/run/apdlc/apdlc.sock` | `/var/run/apdlc/apdlc.sock` |
  | Clients group | (file ACL) | `apdlc-clients` | `_apdlc-clients` |

- macOS: scripts are generated and unit-tested, never run; `doctor` and the docs say "untested".
- Rule changes follow the `rule-slice` skill: vectors first (fail before, pass after), mutations, counts in the roadmap's Progress section.

## Review Focus

1. **A socket file left behind by a crashed service**: the next start must remove a stale socket and listen, not fail with "address in use". Test in Task 3.
2. **A socket that exists but nobody answers** (service stopped, file left): the hook exits 2 and does not try TCP. Test in Task 6.
3. **The port is taken by another program at start**: the service fails to start with a message naming the port and `APDLC_PORT`, and `doctor` says which program answers. Test in Task 3 (start error) and Task 9 (doctor names a non-apdlc answer).
4. **A hook call from a registered Project the service cannot read, in enforce mode**: a deny naming `apdlc service script grant`, never an HTTP 500. Test in Task 5.
5. **A `service.json` with a comment, a trailing comma or an unknown field**: read like the Project layer (comments and trailing commas allowed); an unknown field or a bad value is an error naming the field, and the service does not start. Test in Task 2.

---

### Task 1: Verify the three unknowns (spike)

**Files:**
- Create: `docs/spikes/2026-11-30-native-service.md`
- Throwaway code in the scratchpad only, never committed.

**Interfaces:**
- Produces: a recorded yes or no for each check; Tasks 3, 6 and 8 read it.

- [ ] **Step 1: `curl --unix-socket` in Git Bash on Windows.** In the scratchpad, a 20-line .NET console app listening with Kestrel `ListenUnixSocket(<temp>\t.sock)` answering `GET /health`. Run in Git Bash: `curl -sS --unix-socket "$(cygpath -w <temp>/t.sock)" http://apdlc/health` and the same with the POSIX path. Record which form works and `curl --version`. Also test Windows' own `C:\Windows\System32\curl.exe`.
- [ ] **Step 2: Kestrel Unix socket under native AOT on Windows.** Publish the same app with `-r win-x64 -p:PublishAot=true`; run it; repeat Step 1. Record warnings, if any.
- [ ] **Step 3: Windows socket file ACL.** As administrator, remove the user's write access on the socket file (`icacls <sock> /inheritance:r /grant:r "Administrators:F" "SYSTEM:F"`); connect as the user; record whether the connection is refused.
- [ ] **Step 4: Claude Code settings `env` reaches plugin hooks.** First look it up (claude-code-guide agent: "do values in settings.json `env` reach the environment of hook commands, including plugin hooks?"). Then ask the user to confirm once by hand: a scratch folder with `.claude/settings.json` holding `"env": {"APDLC_PORT": "1"}` and a hook `echo "$APDLC_PORT" > port.txt`, one interactive session, one tool call. Never run `claude -p` (automated use is not confirmed, J01).
- [ ] **Step 5: Record and decide.** Write the spike file: each check, the command, the result, and the consequence: if Step 1 or 2 fails, the Windows service install uses TCP with the Origin and Host checks (Tasks 3, 6, 8 follow that branch); if Step 3 fails, Windows relies on the socket folder's ACL instead; if Step 4 fails, the hook reads `APDLC_SOCKET` and `APDLC_PORT` from `plugins/apdlc-core/hooks/transport.env` (a `KEY=value` file, written by the user) instead.
- [ ] **Step 6: Commit** `docs(spikes): native service transport checks`.

### Task 2: Install layout and `service.json`

**Files:**
- Create: `src/Apdlc.Core/Platform/InstallLayout.cs`, `src/Apdlc.Core/Platform/ServiceSettings.cs`
- Test: `tests/Apdlc.Tests/InstallLayoutTests.cs`, `tests/Apdlc.Tests/ServiceSettingsTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record InstallLayout(string Account, string BinaryPath, string ConfigFile, string DataRoot, string SocketPath, string? ClientsGroup)` with `public static InstallLayout For(IHostEnvironment host)`; Windows reads `ProgramFiles` and `ProgramData` from the host, throwing `InvalidOperationException` naming the variable when missing.
  - `public sealed record ServiceSettings(int Port, string Mode, string[] Packs, string? Socket, string[] Projects)` with `public const int DefaultPort = 27613;`, `public static ServiceSettings Default { get; }` (27613, `"shadow"`, `[]`, `null`, `[]`), `public static ServiceSettings Load(string path)` (missing file: `Default`), `public ServiceSettings WithEnvironment(IHostEnvironment host)` (`APDLC_PORT`, `APDLC_MODE`, `APDLC_PACKS`, `APDLC_SOCKET` win), `public ServiceSettings WithProject(string path)`, `public ServiceSettings WithoutProject(string path)`, `public void Save(string path)`.
  - JSON shape: `{ "port": 27613, "mode": "shadow", "packs": [], "socket": null, "projects": [] }`, camelCase, source-generated (`ServiceSettingsJson : JsonSerializerContext`), read with comments and trailing commas allowed, `UnmappedMemberHandling.Disallow`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Windows_layout_uses_program_files_and_program_data()
{
    var l = InstallLayout.For(new FakeHost(HostOs.Windows, @"C:\Users\someone",
        new() { ["ProgramFiles"] = @"C:\Program Files", ["ProgramData"] = @"C:\ProgramData" }));
    Assert.Equal(@"NT SERVICE\apdlc", l.Account);
    Assert.Equal(@"C:\Program Files\apdlc\apdlc.exe", l.BinaryPath);
    Assert.Equal(@"C:\ProgramData\apdlc\config\service.json", l.ConfigFile);
    Assert.Equal(@"C:\ProgramData\apdlc\data", l.DataRoot);
    Assert.Equal(@"C:\ProgramData\apdlc\run\apdlc.sock", l.SocketPath);
    Assert.Null(l.ClientsGroup);
}
// Linux_layout_is_opt_etc_var_lib_run: "apdlc", "/opt/apdlc/apdlc", "/etc/apdlc/service.json", "/var/lib/apdlc", "/run/apdlc/apdlc.sock", "apdlc-clients"
// MacOS_layout_uses_library: "_apdlc", "/usr/local/libexec/apdlc/apdlc", "/Library/Application Support/apdlc/config/service.json", "/Library/Application Support/apdlc/data", "/var/run/apdlc/apdlc.sock", "_apdlc-clients"
// Windows_layout_without_program_data_names_the_variable: Throws<InvalidOperationException>, message contains "ProgramData"

[Fact] public void Missing_file_gives_the_defaults()  // Load(<absent>) == Default; Default.Port == 27613; Mode "shadow"
[Fact] public void Comments_and_trailing_commas_are_read()  // "{ // c\n \"port\": 30001, }" -> Port 30001
[Fact] public void Unknown_field_is_an_error_naming_it()  // "{ \"prot\": 1 }" -> Throws<InvalidDataException>, message contains "prot"
[Theory, InlineData(0), InlineData(65536), InlineData(-1)]
public void Port_out_of_range_is_an_error(int port)  // message contains "port"
[Fact] public void Mode_other_than_shadow_or_enforce_is_an_error()
[Fact] public void Environment_wins_over_the_file()  // file port 30001, APDLC_PORT=30002 -> 30002; APDLC_SOCKET=/tmp/x.sock -> Socket
[Fact] public void Projects_are_added_once_and_removed()  // WithProject twice -> one entry (case-insensitive on Windows paths); WithoutProject -> empty
[Fact] public void Save_then_load_round_trips()
```

- [ ] **Step 2: Run, expect FAIL** (types missing): `dotnet test --configuration Release --filter "FullyQualifiedName~InstallLayoutTests|FullyQualifiedName~ServiceSettingsTests"`.
- [ ] **Step 3: Implement** both types. Paths join with the target OS's separator, as `DataRoot` does (reuse its `Join`, made `internal`). Validation errors are `InvalidDataException` naming the field.
- [ ] **Step 4: Run, expect PASS.**
- [ ] **Step 5: Commit** `feat(platform): install layout and service settings`.

### Task 3: Transport: socket, port 27613, browser refusal

**Files:**
- Modify: `src/Apdlc.Cli/Service.cs` (listening, middleware, `HealthResponse`)
- Modify: `Dockerfile` (`APDLC_LISTEN=http://0.0.0.0:27613`, `EXPOSE 27613`), `compose.yaml` (`"127.0.0.1:${APDLC_PORT:-27613}:27613"`, health check URL)
- Test: `tests/Apdlc.Tests/ServiceTransportTests.cs`, update `tests/Apdlc.Tests/ServiceTests.cs` only if it asserts the old default.

**Interfaces:**
- Consumes: `ServiceSettings` (Task 2).
- Produces:
  - `public sealed record ServiceListen(string? SocketPath, string? TcpUrl)`; `Service.Build(IHostEnvironment host, ServiceListen? listen = null, ServiceInstall install = ServiceInstall.Manual)`; `public enum ServiceInstall { Manual, Container, Service }`. With `listen == null`, today's behaviour: `APDLC_LISTEN` or `http://127.0.0.1:27613`. The existing overload `Build(IHostEnvironment host, string? listen)` stays (TCP only), so `ServiceTests` keep compiling.
  - `Service.DefaultListen = "http://127.0.0.1:27613"`.
  - `HealthResponse` gains `string Product` (`"apdlc"`), `string Install` (`"manual" | "container" | "service"`), `string Transport` (`"socket" | "tcp" | "socket+tcp"`).
  - `Service.PrepareSocket(string path)`: creates the folder, deletes a stale socket file (one nobody answers on), throws `IOException` "another apdlc answers on <path>" when one answers.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task Answers_health_over_a_unix_socket()
// Build with new ServiceListen(<temp>/apdlc.sock, null); HttpClient with SocketsHttpHandler.ConnectCallback
// to a UnixDomainSocketEndPoint; GET http://apdlc/health -> 200, body contains "\"product\":\"apdlc\"" and "\"transport\":\"socket\""
[Fact] public async Task A_stale_socket_file_is_replaced()  // create a plain file at the socket path (or a socket nobody serves); start -> health answers
[Fact] public async Task A_live_socket_is_not_taken_over()  // start A on path; PrepareSocket(path) -> IOException containing "another apdlc"
[Fact] public async Task Tcp_refuses_a_request_with_an_origin_header()  // Origin: https://example.org -> 403, on /health and /hook/PreToolUse
[Fact] public async Task Tcp_refuses_a_foreign_host_header()  // Host: attacker.example:<port> -> 403; Host: localhost:<port>, 127.0.0.1:<port>, [::1]:<port> -> 200
[Fact] public void Default_listen_is_port_27613() => Assert.Equal("http://127.0.0.1:27613", Service.DefaultListen);
[Fact] public async Task A_taken_port_fails_with_a_message_naming_apdlc_port()  // occupy the port with a TcpListener; StartAsync throws; message contains the port and "APDLC_PORT"
```

- [ ] **Step 2: Run, expect FAIL.**
- [ ] **Step 3: Implement.** Kestrel `ListenUnixSocket` for the socket, `UseUrls` or `Listen` for TCP; a middleware on TCP connections only (check `HttpContext.Connection.LocalEndPoint` is an `IPEndPoint`) returning 403 for an `Origin` header or a `Host` not in `127.0.0.1:<port>`, `localhost:<port>`, `[::1]:<port>`; the container's internal `0.0.0.0` bind accepts `Host` of `127.0.0.1:<APDLC_PORT>` and `localhost:<APDLC_PORT>` (compose passes `APDLC_PORT`). Wrap the bind failure into `IOException` with the port and `APDLC_PORT`. Update the comments that say 7600 in `Service.cs`, `Dockerfile`, `compose.yaml`, and `plugins/apdlc-core/.claude-plugin/plugin.json`'s description.
- [ ] **Step 4: Run all tests, expect PASS**; native AOT publish for the current RID, warning-free.
- [ ] **Step 5: Commit** `feat(service): unix socket transport, port 27613, browser requests refused`.

### Task 4: Running under the service manager

**Files:**
- Modify: `src/Apdlc.Cli/Program.cs` (`serve --service`), `src/Apdlc.Cli/Service.cs`, `src/Apdlc.Cli/Apdlc.Cli.csproj` (hosting packages if chosen)
- Test: `tests/Apdlc.Tests/ServeServiceTests.cs`

**Interfaces:**
- Consumes: `InstallLayout`, `ServiceSettings` (Task 2); `Service.Build(host, listen, install)` (Task 3).
- Produces: `internal static (ServiceListen Listen, string DataRoot, ServiceSettings Settings) Program.ServiceStartup(IHostEnvironment host)`: reads `InstallLayout.For(host).ConfigFile`, applies `WithEnvironment`, returns the socket (`Settings.Socket ?? layout.SocketPath`), no TCP unless the spike's Windows fallback applies (then `http://127.0.0.1:<Port>`), and `layout.DataRoot` unless `APDLC_DATA` is set. `apdlc serve --service` builds with `ServiceInstall.Service` and integrates with the service manager.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Service_startup_uses_the_layout_and_the_file()
// FakeHost Linux + temp config path via APDLC_SERVICE_CONFIG (test-only override, documented as such)
// file { "port": 30001, "mode": "enforce" } -> Listen.SocketPath == "/run/apdlc/apdlc.sock", Listen.TcpUrl == null, DataRoot == "/var/lib/apdlc", Settings.Mode == "enforce"
[Fact] public void Socket_in_the_file_wins_over_the_layout()
[Fact] public void A_bad_service_file_stops_startup_with_the_field_named()  // Throws<InvalidDataException> containing "mode"
[Fact] public void Serve_service_appears_in_help()  // Program.Run(["help"]) output contains "serve --service"
```

- [ ] **Step 2: Run, expect FAIL.**
- [ ] **Step 3: Implement.** Service-manager integration (Windows SCM, systemd notify, logs to Event Log or journal) with `Microsoft.Extensions.Hosting.WindowsServices` and `.Systemd` or direct calls (the builder's choice, under the AOT condition). `APDLC_SERVICE_CONFIG` overrides `ConfigFile` (tests and CI only).
- [ ] **Step 4: Run, expect PASS**; AOT publish warning-free on win-x64 and linux-x64.
- [ ] **Step 5: Commit** `feat(cli): serve under the OS service manager`.

### Task 5: Project registry, fail closed on an ungranted Project

**Files:**
- Modify: `src/Apdlc.Cli/Service.cs` (hook handler), `src/Apdlc.Cli/Program.cs` (`service config`)
- Test: `tests/Apdlc.Tests/ProjectAccessTests.cs`

**Interfaces:**
- Consumes: `ServiceSettings.Projects`, `WithProject`, `WithoutProject`, `Save` (Task 2).
- Produces:
  - `apdlc service config --file <service.json> --add-project <path> | --remove-project <path>` (used by the generated `grant` and `revoke` scripts, Task 8).
  - In the hook handler: when the call's working directory is inside a registered Project and the Project root cannot be read (`UnauthorizedAccessException` or `DirectoryNotFoundException`), answer a **deny** for tools that can change something (the dispatcher's existing notion; reads pass) with the reason `apdlc cannot read this Project; run: apdlc service script grant "<root>"`. Shadow mode records it and answers `{}`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task An_unreadable_registered_project_denies_a_bash_call_with_the_grant_hint()
// enforce mode, Projects = [<temp>/proj], directory absent (stands for unreadable); PreToolUse Bash "echo hi" with cwd <temp>/proj/sub
// -> 200, body contains "\"permissionDecision\":\"deny\"" and "service script grant"
[Fact] public async Task An_unreadable_registered_project_lets_a_read_pass()  // Read tool -> no deny
[Fact] public async Task A_folder_outside_every_project_is_judged_by_core_rules_only()
[Fact] public void Service_config_adds_and_removes_a_project()  // Run(["service","config","--file",f,"--add-project","/w/p"]) then load -> ["/w/p"]; --remove-project -> []
```

- [ ] **Step 2: Run, expect FAIL.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run, expect PASS.**
- [ ] **Step 5: Commit** `feat(service): registered Projects, fail closed when one cannot be read`.

### Task 6: The hook script

**Files:**
- Create: `plugins/apdlc-core/hooks/send.sh`
- Modify: `plugins/apdlc-core/hooks/hooks.json` (each event: `bash "${CLAUDE_PLUGIN_ROOT}/hooks/send.sh" <Event>`, `"shell": "bash"`, `"timeout": 10`)
- Modify: `tests/Apdlc.Tests/PluginTests.cs`; Create: `tests/Apdlc.Tests/HookScriptTests.cs`
- Modify: `tests/Apdlc.Tests/ShadowComparisonTests.cs` only if it parses the hook text (it holds an old transcript line; leave the sample as history).

**Interfaces:**
- Consumes: the service of Task 3; the spike's answers (Task 1).
- Produces: `send.sh <event>`, reading the payload on stdin; rule from the design, section 2a:
  1. socket = `$APDLC_SOCKET`, else the OS default if the file exists (Windows: `$PROGRAMDATA/apdlc/run/apdlc.sock` in the form the spike found; Linux `/run/apdlc/apdlc.sock`; macOS `/var/run/apdlc/apdlc.sock`);
  2. socket chosen: `curl -sSf --connect-timeout 1 --max-time 5 --unix-socket "$sock" -X POST -T - "http://apdlc/hook/$1" || exit 2`, never a TCP retry;
  3. else `curl -sSf --connect-timeout 1 --max-time 5 -X POST -T - "http://127.0.0.1:${APDLC_PORT:-27613}/hook/$1" || exit 2`;
  4. `set -u`; an unknown or empty event exits 2. If the spike found settings `env` does not reach hooks, source `transport.env` next to the script first.

- [ ] **Step 1: Write the failing tests** (run `bash` from the test; on Windows the runner's Git Bash; skipped with a clear message only when `bash` is absent)

```csharp
[Fact] public async Task Posts_over_the_socket_when_apdlc_socket_is_set()  // service on a temp socket; env APDLC_SOCKET; exit 0, stdout is the service's answer
[Fact] public async Task Posts_over_tcp_when_no_socket_exists()  // APDLC_PORT=<free port with a service>; exit 0
[Fact] public void A_dead_socket_exits_2_and_never_tries_tcp()  // APDLC_SOCKET=<file nobody serves>, plus a TCP service on APDLC_PORT recording requests -> exit 2, TCP service saw 0 requests
[Fact] public void Service_down_exits_2()  // no socket, APDLC_PORT=<closed port> -> exit 2
[Fact] public void An_empty_event_exits_2()
```

`PluginTests.Each_event_posts_to_the_service_and_fails_closed` asserts the new command `bash "${CLAUDE_PLUGIN_ROOT}/hooks/send.sh" {hookEvent}`, `shell == "bash"`, `timeout > 5`, no matcher.

- [ ] **Step 2: Run, expect FAIL.**
- [ ] **Step 3: Implement** `send.sh` (LF line endings; add `*.sh text eol=lf` to `.gitattributes` if not already covered).
- [ ] **Step 4: Run, expect PASS.**
- [ ] **Step 5: Commit** `feat(plugin): hook script picks the socket, else TCP, and fails closed`.

### Task 7: Self-protection and egress rule slice

Follow the `rule-slice` skill.

**Files:**
- Create: `tests/vectors/core/self-protection-service.json`, `tests/vectors/core/egress-local-socket.json` (new files; existing vector files are not edited by hand)
- Modify: `src/Apdlc.Core/Rules/SelfProtectionRule.cs`, `src/Apdlc.Core/Rules/ConfirmRules.cs` (egress, only if a vector fails)
- Modify: `docs/implementation-roadmap.md` (Progress: the slice and its counts)

**Interfaces:**
- Produces: `core.self-protection` verdicts (design sections 7 and "Answers to the builder check" 3):
  - **deny** a Write or Edit under any service data root of the layout (`%ProgramData%\apdlc\data`, `/var/lib/apdlc`, `/Library/Application Support/apdlc/data`), like today's data root;
  - **ask** a write to the binary, configuration or socket folders of the layout; service management on `apdlc` (`sc(.exe) (stop|delete|config|create)`, `New-Service`, `Stop-Service`, `Set-Service`, `Remove-Service`, `systemctl (stop|disable|mask|edit|kill|restart)`, `launchctl (unload|bootout|remove|kill)`); elevation launchers (`sudo`, `Start-Process ... -Verb RunAs`, `runas`, `gsudo`); `apdlc (resume|restore)`; `apdlc service script` piped into a shell; a write to `plugins/apdlc-core/hooks/` (send.sh, transport.env);
  - **allow**: reading any of it, `apdlc doctor`, `apdlc kill`, `curl --unix-socket <socket> http://apdlc/health`.
  - `core.egress` passes `curl --unix-socket` to a local socket (no host leaves the PC).

- [ ] **Step 1: Write the vectors** (about 30: each verdict above on Windows paths and POSIX paths, plus near misses that must pass: `systemctl status apdlc`, `sc query apdlc`, `sudo` inside a quoted string in an echo, a file named `run/apdlc.sock.md` in a Project). Ids `sps-001...` and `egl-001...`.
- [ ] **Step 2: Run, expect the new vectors to FAIL** (`dotnet test --configuration Release --filter FullyQualifiedName~GuardVectorTests`), and every existing vector still green.
- [ ] **Step 3: Extend the rule** (patterns as constants, like the existing ones).
- [ ] **Step 4: Run, expect PASS** (all vectors).
- [ ] **Step 5: Mutations**: dispatch the `mutation-tester` agent on `SelfProtectionRule.cs`; add a vector for each surviving mutation.
- [ ] **Step 6: Replay gate** (`docs/development.md`, `tools/replay/`): zero false blocks, under about one unsolicited question per session, p99 under 100 ms.
- [ ] **Step 7: Record** the slice and counts in the roadmap's Progress section.
- [ ] **Step 8: Commit** `feat(rules): protect the service install, ask on elevation and loosening`.

### Task 8: Generated scripts: install, grant, upgrade, rollback, uninstall

**Files:**
- Create: `src/Apdlc.Cli/ServiceScripts.cs`; templates as embedded resources `src/Apdlc.Cli/ServiceScripts/{windows.ps1,linux.sh,macos.sh}` (one file per OS, one function per action)
- Modify: `src/Apdlc.Cli/Program.cs` (`service script`), `src/Apdlc.Cli/Apdlc.Cli.csproj` (`EmbeddedResource`)
- Modify: `.github/workflows/ci.yml` (job `service-install` on `windows-latest` and `ubuntu-latest`)
- Test: `tests/Apdlc.Tests/ServiceScriptsTests.cs`

**Interfaces:**
- Consumes: `InstallLayout` (Task 2), `serve --service` (Task 4), `service config` (Task 5).
- Produces: `apdlc service script <install|grant|revoke|upgrade|rollback|uninstall> [--os windows|linux|macos]` prints the script; `public static string ServiceScripts.For(string action, HostOs os)`. Script parameters (named, never defaulted to a machine value):
  - install: `-Binary <path> -Sums <path> [-Import <old data root>] [-User <account>]` (`--binary`, `--sums`, `--import`, `--user` in POSIX);
  - grant / revoke: `-Path <project root>`;
  - upgrade: `-Binary <path> -Sums <path>`; rollback: none; uninstall: `[-RemoveData]`.
- Script behaviour, from the design sections 1, 2a, 5 and builder answers 1, 2, 4, 5: check elevation and stop if missing; check the binary's SHA-256 against its line in `SHA256SUMS`; create the account (Linux, macOS) and the clients group with the user; set the permissions of the layout (binary and config: administrators write, service read; data root: service and administrators only; socket folder: service writes, the clients group or the named user connects); write `service.json` defaults if absent; `--import` copies `audit/`, `claims/`, control state from the old root and refuses a non-empty target; add the binary folder to the machine PATH; register (`New-Service` with `NT SERVICE\apdlc`, automatic start, recovery restart; systemd unit with `Restart=on-failure`, `ProtectSystem=strict`, `NoNewPrivileges=yes`, `ReadWritePaths` for data and socket; launchd plist with `KeepAlive`); start; run `apdlc doctor`. grant: traverse on parents and read with inheritance (Windows ACL; Linux `setfacl` with `-d` defaults); then `apdlc service config --add-project`. upgrade: hash check, stop, keep `apdlc.previous`, swap, start, check `/health` version, put back on failure. uninstall: stop, unregister, remove binary and config, keep data unless `-RemoveData`, print where it is.

- [ ] **Step 1: Write the failing tests**

```csharp
[Theory, MemberData(nameof(AllActionsAllOs))]
public void Script_holds_no_machine_value(string action, HostOs os)  // no "someone", no drive path other than layout variables, no user name; check-names clean
[Theory] ... Install_checks_the_hash_before_copying(HostOs os)  // the hash check line appears before the copy line
[Fact] public void Windows_install_registers_the_virtual_account()  // contains "NT SERVICE\apdlc" and "New-Service"
[Fact] public void Linux_install_writes_a_hardened_unit()  // "Restart=on-failure", "NoNewPrivileges=yes", "ProtectSystem=strict", "/run/apdlc"
[Fact] public void Import_refuses_a_non_empty_target()  // the guard is present in each OS's install
[Fact] public void Uninstall_keeps_data_unless_asked()
[Fact] public void Unknown_action_is_a_usage_error()  // exit 2
```

- [ ] **Step 2: Run, expect FAIL.**
- [ ] **Step 3: Implement** the generator and the three templates.
- [ ] **Step 4: Run, expect PASS.**
- [ ] **Step 5: CI job `service-install`**: publish native, write `SHA256SUMS`, run the generated install elevated (runners are admin), then `curl` health over the socket (or TCP per the spike), `send.sh PreToolUse` with a sample payload, `apdlc doctor`, upgrade to the same binary, rollback, uninstall; fail on any non-zero step. Run it on the branch (the user's word before any push).
- [ ] **Step 6: Clean-machine run** of the Windows install in Windows Sandbox, recorded in the spike file. Ask the user before starting it.
- [ ] **Step 7: Commit** `feat(cli): service install, grant, upgrade, rollback and uninstall scripts`.

### Task 9: CLI over the socket, read endpoints, `doctor`

**Files:**
- Create: `src/Apdlc.Cli/ServiceClient.cs`
- Modify: `src/Apdlc.Cli/Service.cs` (read and tightening endpoints), `src/Apdlc.Cli/Program.cs` (`health`, `control`, `kill`, `revoke`, `resume`, `restore`, `compare`, `backup`, `doctor`, `uninstall-hint`)
- Test: `tests/Apdlc.Tests/ServiceClientTests.cs`, `tests/Apdlc.Tests/DoctorTests.cs`

**Interfaces:**
- Consumes: Tasks 2 to 5.
- Produces:
  - `ServiceClient.Connect(IHostEnvironment host) -> ServiceClient` with the hook's rule (socket if `APDLC_SOCKET` or the layout's socket exists, else TCP on `APDLC_PORT` or 27613); `Task<string> GetAsync(string path)`, `Task<string> PostAsync(string path, string json)`.
  - Endpoints: `GET /control` (the control state), `GET /audit?since=<date>` (JSON lines), `POST /control/kill`, `POST /control/revoke` (tightening, open to local callers). No loosening endpoint.
  - On a service install (the layout's config file exists): `control`, `compare`, `kill`, `revoke` go through `ServiceClient`; `resume` and `restore` write the control state directly and, when that fails for lack of rights, print `run this command elevated (it loosens the guard)` and exit 1; `backup` needs elevation likewise. Elsewhere, today's direct behaviour.
  - `doctor` adds, per the design section 6 and 2a: install kind and transport (from `/health`), a refusal (exit 1) when a service socket and a container both answer, `apdlc` really answering (`product == "apdlc"`, else name what answered), the port outside Windows' excluded ranges (`netsh int ipv4 show excludedportrange protocol=tcp`), the 403 on an `Origin` request, socket permissions, read access to each registered Project and to the transcripts folder, the user's account unable to write binary, config or data root, UAC "never notify" or a NOPASSWD sudo rule as warnings, on macOS a registered Project under `~/Documents`, `~/Desktop` or `~/Downloads` without Full Disk Access for the service as an error, macOS untested.
  - `uninstall-hint` prints the steps of whichever install is present.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task Client_prefers_the_socket()  // both a socket service and a TCP service; request lands on the socket one
[Fact] public async Task Client_falls_back_to_tcp_without_a_socket()
[Fact] public async Task Kill_goes_through_the_service_on_a_service_install()  // GET /control afterwards shows kill on
[Fact] public void Resume_without_rights_says_to_run_elevated()  // control file read-only -> exit 1, message "run this command elevated"
[Fact] public async Task Doctor_names_a_program_that_is_not_apdlc()  // a TCP listener answering "hello" -> output contains "not apdlc", exit 1
[Fact] public async Task Doctor_refuses_two_installs()  // socket service + container-like TCP service both answer -> exit 1
[Fact] public void Doctor_parses_excluded_port_ranges()  // sample netsh text with "27600 27700" -> port 27613 flagged
```

- [ ] **Step 2: Run, expect FAIL.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run, expect PASS.**
- [ ] **Step 5: Commit** `feat(cli): reach the service over its socket; doctor checks the install`.

### Task 10: Records and user documentation

**Files:**
- Create: `docs/architecture-decisions/0012-native-service-install-socket-transport.md`, `docs/installation.md`, `docs/usage.md`
- Modify: `docs/decision-log.md` (two entries, 2026-11-29: the install; the background sandbox direction), `docs/requirements.md` (UR-09), `docs/architecture.md` (deployment view, 7600 to 27613 and the socket), `docs/development.md` (container as the development loop, links), `README.md` (short install path, links), `docs/architecture-decisions/README.md` (index), `CHANGELOG.md` (Unreleased)
- Test: `tests/Apdlc.Tests/UsageDocTests.cs`

**Interfaces:**
- Consumes: every command name and flag from Tasks 4, 5, 8, 9.

- [ ] **Step 1: Write the failing test**

```csharp
[Fact] public void Every_command_in_help_is_in_the_usage_guide()
// lines of Program.Run(["help"]) starting with "  apdlc " -> first word after "apdlc"; each appears as "`apdlc <word>" in docs/usage.md
[Fact] public void Installation_guide_covers_each_script_action()  // install, grant, revoke, upgrade, rollback, uninstall each appear in docs/installation.md
```

- [ ] **Step 2: Run, expect FAIL.**
- [ ] **Step 3: Write ADR 0012** (format of ADR 0011: requirement, decision, alternatives A, B, C of the design, trade-offs, costs, security, migration "after the shadow comparison, about 2026-12-05", reason, revisit when). It supersedes ADR 0008's "fallback" wording and ADR 0011's "one container"; those files stay as they are. Decision-log entries as the design's section 8 words them.
- [ ] **Step 4: Write `docs/installation.md` and `docs/usage.md`** with the contents the design's section 10 lists, examples with `someone` and `example`; the hash check's limit (corruption only) stated plainly. README and development.md link them.
- [ ] **Step 5: Run the tests, `bash .github/scripts/hygiene.sh`, and the private-name check against every registered Project.** Expect all green.
- [ ] **Step 6: Commit** `docs: native service install, socket transport, installation and usage guides`.

### Task 11: Whole-branch check

- [ ] **Step 1:** `dotnet test --configuration Release` green; AOT publish warning-free for win-x64 and linux-x64; `dotnet build-server shutdown`.
- [ ] **Step 2:** `grep -rn "7600" --exclude-dir={bin,obj,.git}` lists only history (spikes, old plans, ADR 0011, the roadmap's past entries, `ShadowComparisonTests` sample, decision log).
- [ ] **Step 3:** dispatch `design-conformance-reviewer` on the branch; fix what it finds.
- [ ] **Step 4:** report to the user: what is done, the spike's outcomes, what was not run (macOS, Windows Sandbox if declined), and that the branch waits for the shadow comparison to end before merge and the switch on the first PC.
