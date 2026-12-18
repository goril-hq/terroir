# apdlc as a native OS service: design

Date: 2026-11-29. Status: approved by the user on 2026-11-29.

## Intent

Today `apdlc` runs only in a Linux container on Docker (ADR 0011); the native binary is a fallback
"documented as the exception" (ADR 0008). The user wants a second, first-class install: `apdlc` on
the metal as a background OS service, because it has fewer dependencies (no Docker Desktop, no WSL
VM of a few GB) and is lighter on the hardware. The container stays, as the development form.

A second reason came out of the discussion and decides the shape: if background mode (I7) comes,
each system-started agent runs in its own sandbox, and the coordinator that starts those sandboxes
must not itself be a container holding the Docker socket (root over every container). The
coordinator belongs on the host, under an identity the user's sessions do not have.

## Direction recorded with this design (not built here)

- **Background runs, if any, each run in their own sandbox**: a Linux container started by the
  native service, with only its job's mounts, no credential other than the model access token
  (bounded by scope or routed through `apdlc`), and network limited to what the job needs.
- **Interactive sessions stay on the host**, behind the guard layer, as today. The parser stays
  their main protection; sandboxes add a second line for system-started agents only.
- **Never block a flow, never let a job out of its box.** A background job parks what its box
  cannot do and continues with the rest: a remote write goes to the executor and waits for the
  user's approval (I2); a step that needs the host (a Windows-only build, a host process) becomes a
  handoff that waits for a session the user starts; the control tower shows what is parked.
- **Windows-only Projects never run in the background.** No Windows containers, VMs or second
  accounts for sandboxes.
- **Docker becomes the sandbox runtime**, needed only where background mode runs. A machine that
  runs sessions only needs the native service and nothing else.
- All of it stays gated by J01 (automated use allowed by the subscription terms) and K05 (the
  Client allows background mode). Nothing sandbox-related is built before J01 is confirmed.

## Goals

1. `apdlc` installs as an OS service on Windows, Linux and macOS, starts at boot, restarts on
   failure, and serves the same endpoints over a local Unix domain socket; TCP on `127.0.0.1`
   remains for the container and the control tower, on a configurable port whose default is
   unlikely to collide (section 2a).
2. The service runs under its own identity. Its data root, configuration and binary cannot be
   written by the user's account, so a session (which runs as the user) cannot alter the audit,
   claims, control state, the binary or, later, the executor's credentials.
3. Install, upgrade, rollback and uninstall are each one script the user runs, with the binary's
   SHA-256 checked against the release's `SHA256SUMS`.
4. `apdlc doctor` tells which install is running (service or container), checks the service's
   access to every registered Project, and refuses a state where both run.
5. The container install keeps working for development, on the same configurable port.
6. A user can install, register a Project, run every command and troubleshoot a blocked hook from
   the user documentation alone (section 10), delivered with this slice, not after it.

## Non-goals

- A per-user background process (Task Scheduler, `systemd --user`, LaunchAgent) as a fallback:
  rejected by the user; the service install needs admin rights once.
- Package managers, MSI, winget, Homebrew, WinSW or NSSM (ADR 0008 rejected package managers; a
  wrapper is the dependency this removes).
- Building sandboxes, `apdlc run` or anything of I7.
- Changing the hook shim beyond the transport (section 2a), or the rules and the dispatcher beyond
  what the new locations require of `core.self-protection`.

## Anti-goals

- The service install becomes a second-class path that drifts from the container: both run the same
  binary, the same tests and the same release.
- A session gains a way to change the service: anything that loosens the guard must need a gesture
  the agent cannot make.
- Installing on the first PC while the shadow comparison runs (until about 2026-12-05).

## Constraints

- Machine-wide changes are scripts the user runs (user rule 5); a session never runs them.
- Generic content only: no machine path, user or client name in the repository; scripts take paths
  as parameters.
- Native AOT, one binary per runtime identifier, as released today (`win-x64`, `win-arm64`,
  `linux-x64`, `linux-arm64`, `osx-arm64`, `osx-x64`).
- macOS is untested until a Mac or a hosted runner is available (ADR 0008); the launchd part is
  written and marked untested.
- The running service on the first PC is not rebuilt or replaced before the shadow comparison ends.

## Approaches considered

| Approach | Trade-off | Fate |
|---|---|---|
| **A. A real OS service under its own account** (Windows service as `NT SERVICE\apdlc`, systemd system unit with a `apdlc` system user, launchd daemon with a `_apdlc` user) | admin rights once; read access to each Project and to the transcripts must be granted; the service's data is out of the sessions' reach, which closes the risk the guard-wall design accepted for lack of a second account | **chosen by the user** |
| B. A per-user process at sign-in | no admin rights, simplest; runs as the user, so the wall stays where it is and later executor credentials would be readable by sessions | rejected |
| C. A or B through a wrapper or a package | adds the dependencies this removes; package managers already rejected by ADR 0008 | rejected |

## The design

### 1. Identity, locations, permissions

| | Windows | Linux | macOS |
|---|---|---|---|
| Account | virtual account `NT SERVICE\apdlc` | system user `apdlc`, no login shell | system user `_apdlc` |
| Binary | `%ProgramFiles%\apdlc\apdlc.exe` | `/opt/apdlc/apdlc` | `/usr/local/libexec/apdlc/apdlc` |
| Configuration | `%ProgramData%\apdlc\config\service.json` | `/etc/apdlc/service.json` | `/Library/Application Support/apdlc/config/service.json` |
| Data root | `%ProgramData%\apdlc\data` | `/var/lib/apdlc` | `/Library/Application Support/apdlc/data` |
| Registration | Service Control Manager, automatic start, restart on failure | systemd unit, `Restart=on-failure`, hardened (`ProtectSystem`, `NoNewPrivileges`) | launchd daemon, `KeepAlive` |

- The binary and configuration are writable by administrators only, readable by the service. The
  data root is read-write for the service account and administrators, and **not readable or
  writable by the user's account** (audit and claims may hold Project text). The user reads it
  through the service (section 3).
- The service account gets **read** access to each registered Project root and to Claude Code's
  transcripts folder (`~/.claude/projects`, for usage import), granted by the install script per
  path, and nothing else of the user's profile beyond what the OS needs to reach them (see
  "Answers to the builder check", 2).
- The service listens on its socket and, for the control tower, on `127.0.0.1` only (section
  2a); no other interface.

### 2. Configuration

`service.json` replaces the environment variables the container takes (`APDLC_MODE`,
`APDLC_PACKS`, `APDLC_LISTEN`, `APDLC_DATA`); the variables still win when set, so the container
and tests are unchanged. No path map: the service sees host paths as they are. A write to
`service.json` or the service's folders from a session is asked by `core.self-protection`, and
fails anyway for lack of rights.

### 2a. Transport: a local socket, TCP where it must

Loopback TCP has two faults for a guard: ports collide, and any local program, including a web
page in the user's browser (cross-site requests, DNS rebinding), can send requests to
`127.0.0.1`. A Unix domain socket has neither: there is no port, and a browser cannot reach a
socket file. It does not keep the user's own sessions out (they run as the user, who must be able
to connect); the wall of section 1 does that for the data.

- **The service install talks over a Unix domain socket** for the hooks and the CLI. Kestrel
  listens on Unix sockets on Windows (10 1803 and later), Linux and macOS.

  | | Windows | Linux | macOS |
  |---|---|---|---|
  | Socket | `%ProgramData%\apdlc\run\apdlc.sock` | `/run/apdlc/apdlc.sock` | `/var/run/apdlc/apdlc.sock` |
  | Who may connect | the service account, administrators, and the users named at install (ACL on the file) | group `apdlc-clients` (the install adds the user), mode 0660 | group `_apdlc-clients`, mode 0660 |

  `APDLC_SOCKET` overrides the path (in Claude Code's settings `env`, like the port).
- **TCP stays where a socket cannot work**, on `127.0.0.1` only and a configurable port:
  - the **container install**, since a socket does not cross from a Windows or macOS host into a
    Linux container;
  - the **control tower** (I5), since a browser needs TCP: it gets a per-session token and checks
    the `Host` and `Origin` headers.
- **The port**: default **`27613`**, chosen because it is unassigned in the IANA registry (checked
  2026-11-29), below Linux's ephemeral range (32768 and up) and Windows' dynamic range (49152 and
  up, where Hyper-V and WSL reserve blocks at boot), not a port development tools commonly take
  (3000, 5000, 7xxx, 8xxx), and not a round number someone else would also pick. Today's `7600`
  is replaced. `APDLC_PORT` sets it: `port` in `service.json` for the tower, the variable winning
  when set; compose publishes `127.0.0.1:${APDLC_PORT:-27613}` (`APDLC_LISTEN` stays for the
  process inside the container).
- **Every TCP endpoint refuses browser requests** from this slice on, the container's hook
  endpoints included: a request carrying an `Origin` header, or a `Host` other than `127.0.0.1`,
  `localhost` or `[::1]` with the configured port, gets HTTP 403, so the hook fails closed rather
  than being driven by a page.
- **The hook** becomes a short script shipped in the plugin
  (`bash "${CLAUDE_PLUGIN_ROOT}/hooks/send.sh" <event>`; Git Bash is already forced), because one
  line can no longer pick the transport. Its rule:
  1. if `APDLC_SOCKET` is set, or this is a service install (its configuration file of section 1
     exists), post over the socket (`APDLC_SOCKET`, else the OS default; `curl --unix-socket`);
  2. otherwise post over TCP to `127.0.0.1:${APDLC_PORT:-27613}`;
  3. **no fallback from a socket to TCP**: if a socket is chosen and the call fails, or its file
     is missing, exit 2. A program squatting the port can then never answer for a stopped service.
     (Corrected 2026-11-29 in review: the first rule chose the socket when its file existed, so a
     service that removes its socket on stop fell back to TCP.)
  4. any failure exits 2 (fail closed), with the same timeouts as today.
- **The CLI** follows the same rule (the socket on a service install or with `APDLC_SOCKET`,
  else TCP) to reach the service.
- **Verify first** (the plan's first task): that Git Bash's `curl` on Windows supports
  `--unix-socket`; that Kestrel's Unix socket listener works under native AOT on Windows; that a
  Claude Code settings `env` value reaches plugin hook processes. If `curl` cannot use a socket on
  Windows, the Windows service install uses TCP with the Origin and Host checks, and the design
  says so.
- Changing `APDLC_SOCKET` or `APDLC_PORT` in settings is a change to Claude Code settings, already
  asked by `core.self-protection`; the socket's folder is one of the service locations it protects
  (section 7).
- **Switching the first PC from 7600** happens with the service install, after the shadow
  comparison (about 2026-12-05): the plugin's new hook and the running service must change
  together, or the first Project's hooks fail closed.

### 3. Commands that touch the data root

With the data root out of the user's reach, the CLI commands that read or write it change:

- **Reading** (`control`, `compare`, `doctor`, `backup`): the CLI asks the service over loopback
  (new read endpoints), or runs elevated.
- **Tightening** (kill switch on, revoke an integration): through the service's endpoint, open to
  any local caller, since a session that stops itself does no harm.
- **Loosening** (kill switch off, un-revoke): only from an elevated command (UAC on Windows, `sudo`
  elsewhere), which writes the control state directly. The elevation prompt is a gesture a session
  cannot make. When presence-gated approvals exist (I2, guard-wall design part 2), they may replace
  elevation.

### 4. Hosting

`apdlc serve` detects that it was started by the service manager and integrates with it (Windows
Service Control Manager, systemd notify and journal; launchd needs nothing): start, stop, restart
on failure, logs to the platform's log (Event Log, journal, unified log). Whether this uses
`Microsoft.Extensions.Hosting.WindowsServices` and `.Systemd` or a few direct calls is left to the
builder, under one condition: it stays native-AOT clean with warnings as errors.

### 5. Install, upgrade, rollback, uninstall

- `apdlc service script <install|upgrade|uninstall|grant> [--os <os>]` prints the script for the
  current OS (PowerShell on Windows, POSIX shell elsewhere), versioned with the binary and holding
  no machine-specific value. The user saves and runs it elevated. A session may print it; running
  it is asked by `core.self-protection` and needs elevation anyway.
- **install**: create the account (Linux, macOS) and the clients group with the installing user in
  it (Linux, macOS) or the socket ACL naming that user (Windows), copy the binary after checking its SHA-256
  against `SHA256SUMS`, write a default `service.json` (mode `shadow`), set the permissions of
  section 1, register and start the service, then print `apdlc doctor`'s result.
- **grant `<path>`**: give the service read access to a Project root (run once per registered
  Project; `doctor` says which are missing).
- **upgrade**: check the new binary's hash, stop, keep the previous binary as `apdlc.previous`,
  swap, start, check `/health` reports the new version; on failure, put the previous binary back.
- **rollback**: the same swap in reverse.
- **uninstall**: stop, unregister, remove the binary and configuration; keep the data root unless
  the script is given `--remove-data`, and say where it is. `apdlc uninstall-hint` prints the steps
  for whichever install is present.

### 6. `doctor`

Adds: which install answers, over the socket or the configured port (service or container, from
`/health`), and a refusal if both are present (a socket and a running container, or the port
taken by a second instance); the transport the hooks will use and that `apdlc` (not another
program) answers there; the socket's permissions (the user may connect, nobody else); that the
port is not inside one of Windows' excluded port ranges; that TCP endpoints refuse a request with
an `Origin` header; the service's
account and binary path; read access to each registered Project and to the transcripts; the
permissions of section 1 (the user's account must not be able to write the binary, the
configuration or the data root).

### 7. Self-protection

`core.self-protection` today recognises the data root by its `apdlc/data` path segment. It is
extended to the service's locations of section 1 (binary, configuration, data root), the socket's
folder of section 2a, and to the
service management commands (`sc`, `New-Service`, `Stop-Service`, `systemctl`, `launchctl` on
`apdlc`), as asks. This is a rule change: vectors first, mutations, counts in the roadmap
(`rule-slice`).

### 8. Records

- **ADR 0012**: native OS service as the production install, the container as the development
  form and the future sandbox runtime. It supersedes the "fallback" wording of ADR 0008 and the
  "one container" deployment of ADR 0011 without editing them.
- **Decision log**: one entry for the install (UR-09 restated: "nothing installed on the host
  beyond Claude Code and the `apdlc` service; Docker only for development and background
  sandboxes; how usage is imported natively is decided in I3"), one for the background sandbox
  direction above.
- `docs/requirements.md` UR-09, README install section (two installs, service first),
  `docs/development.md` (the container as the development loop), `docs/architecture.md`
  (deployment view).

### 9. Tests

- Unit tests for the configuration file, the data root per install, the service detection, and
  the script generator (each OS's script contains the right paths and no machine value).
- Vectors for the self-protection extension.
- CI: on Windows and Linux runners, install the service from the built binary with the generated
  script, call `/health`, a `PreToolUse` hook, `doctor`, then upgrade, roll back and uninstall.
  macOS: script generated and checked, not run.
- Clean-machine run on Windows Sandbox (ADR 0008's matrix).
- The hook script's transport rule, tested in Git Bash on Windows and in bash on Linux: socket
  when present, TCP otherwise, exit 2 when the chosen socket fails (never a TCP retry), exit 2
  when the service is down; and the 403 on a request with an `Origin` header or a foreign `Host`.
- A test that every command `apdlc help` lists appears in the usage guide (section 10), so a new
  command cannot ship undocumented.

### 10. User documentation

Written in this slice, in English, generic (the synthetic user `someone`, no machine path):

- **`docs/installation.md`**: choosing an install (service for daily use, container for
  development); the service install per OS, step by step, with the scripts of section 5; granting
  a Project; how the hooks reach the service (socket or port) and changing either; importing a container install's data; upgrade, rollback,
  uninstall; the container install for development.
- **`docs/usage.md`**: registering a Project and enabling the plugin; what the guard does (deny,
  ask, pass, shadow and enforce); every user-facing command with an example (`doctor`, `control`,
  kill switch and revocation, `compare`, `backup`, `check-names`, `service script`); where the
  data lives and how to read it; troubleshooting: a hook that blocks everything (service down,
  wrong socket or port, user not allowed on the socket, Project not granted), a call denied by mistake (how to report it as a vector).
- **README**: the install section shrinks to the short path and links both guides.
  `docs/development.md` keeps the container as the development loop and links them.

## Answers to the builder check (my calls, for the user to check)

1. **Project registry.** A `projects` list in `service.json` (host paths), so only an
   administrator changes it. `apdlc service script grant <path>` both adds the path to the list and
   grants read access; `revoke <path>` does the reverse. A hook call whose working directory is
   inside no registered Project is judged by the core rules only, as today. A call inside a
   registered Project the service cannot read is **fail closed**: the service answers a deny (not
   an HTTP 500) for calls that can change something, with a reason naming the `grant` script; reads
   pass (ADR 0011). Worktrees and new clones under a granted root inherit the access.
2. **Access on Linux and macOS.** Linux: the `grant` script gives the service account traverse
   (execute, not read) on each parent folder and read with default ACLs (`setfacl -d`) on the
   Project root, so files git creates later stay readable; this is accepted and printed by the
   script. macOS: a Project under `~/Documents`, `~/Desktop` or `~/Downloads` needs Full Disk
   Access for the service, a manual step in System Settings that `doctor` detects and the docs
   describe; elsewhere the Linux scheme applies. macOS stays untested.
3. **Elevation is not a wall by itself.** A session can start an elevation prompt. So
   `core.self-protection` also asks on elevation launchers (`sudo`, `Start-Process -Verb RunAs`,
   `runas`, `gsudo`) and on the loosening commands (`apdlc` kill switch off, un-revoke), and
   `doctor` warns when UAC is set to never notify or the user has a NOPASSWD sudo rule. Two
   gestures then stand between a session and loosening: Claude Code's prompt and the OS prompt.
   Presence-gated approvals (I2) replace this later.
4. **Migration.** `install --import <old data root>` copies audit, claims and control state from
   the container's data root into the new one and sets ownership; it refuses a non-empty target.
   Without `--import`, the service starts empty and says so. `compare` reads the imported audit.
5. **The CLI on a service install.** The install script adds the binary's folder to the machine
   PATH (a machine-wide change, made by the script the user runs). The CLI detects a service
   install (its `service.json` exists) and goes over loopback for the commands of section 3. A
   native `apdlc serve` started by hand, outside the service manager, keeps today's per-user data
   root: it stays the development and replay form (`tools/replay/`), not an install.
6. **Proof of origin.** The script takes the paths of a binary and a `SHA256SUMS` the user
   downloaded (no repository URL in generated content) and checks the hash. No GitHub build
   attestation: GitHub refuses them for a private repository of a user account (noted in
   `release.yml`), so the hash catches corruption only, and the docs say so. No code signing (it
   needs a paid certificate). Revisit if the repository becomes public or moves to an
   organisation.
7. **ccusage.** Not part of this slice: it is not in the image yet either. I3 decides how usage is
   imported on a native install (a pinned standalone binary, or a reader inside `apdlc`).

## Left to the builder

- The hosting libraries of section 4, under the AOT condition.
- The exact shape and names of the read endpoints of section 3, and how the CLI finds the service.
- The systemd hardening options beyond those named.
- How `doctor` tells a service from a container answering on the same port.
- If section 2a's check finds settings `env` does not reach hooks: a one-line file next to the
  plugin holding `APDLC_SOCKET` and `APDLC_PORT`, its name and location the builder's.
- How the CLI's HTTP client connects to a Unix socket.
