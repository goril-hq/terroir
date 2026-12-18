# ADR 0012: A native OS service as the production install, reached over a local socket

Status: accepted (2026-11-29, approved by the user with the design
`docs/superpowers/specs/2026-11-29-native-service-install-design.md`). Proposed 2026-11-29.

Supersedes, without editing them: the "native binary as fallback" wording of ADR 0008 (the native
binary becomes the production install) and the "one container" deployment of ADR 0011 (the
container stays, as the development form and the future sandbox runtime).

**Requirement.** UR-09 as restated on 2026-11-29 (nothing installed on the host beyond Claude Code
and the `apdlc` service; Docker only for development and background sandboxes), UR-04 (reinstall
in one step), UR-08 (any platform), POL-01 and FR-013 (enforcement on every tool call), SEC-05
(isolated execution of system-started work), SEC-11 (only the user lifts the kill switch).

**Decision.**
- `apdlc` installs as a **real OS service under its own account**: a Windows service run by the
  virtual account `NT SERVICE\apdlc`, a systemd system unit run by the system user `apdlc`, a
  launchd daemon run by the system user `_apdlc`. It starts at boot and restarts on failure.
- **The service's data is out of the sessions' reach.** The binary and `service.json` are written
  by administrators only; the data root (audit, claims, control state) is read and written by the
  service account and administrators, and the user's account cannot read or write it. A session,
  which runs as the user, cannot alter the audit, the claims, the kill switch or the binary.
- **Hooks and the CLI reach the service over a Unix domain socket**, on every OS, Windows
  included (`%ProgramData%\apdlc\run\apdlc.sock`, `/run/apdlc/apdlc.sock`,
  `/var/run/apdlc/apdlc.sock`). Who may connect is set on the socket: an ACL naming the user on
  Windows, the group `apdlc-clients` (`_apdlc-clients` on macOS) and mode 0660 elsewhere. A
  browser cannot reach a socket file, and no port can collide.
- **TCP stays where a socket cannot work**, on `127.0.0.1` only: the container install (a socket
  does not cross from a Windows or macOS host into a Linux container) and, later, the control
  tower. The default port becomes **27613** (unassigned by IANA, below the Linux and Windows
  dynamic ranges, not a port development tools take); `APDLC_PORT` moves it. Every TCP endpoint
  refuses a request with an `Origin` header or a foreign `Host` (HTTP 403).
- **The hook is a script in the plugin** (`hooks/send.sh`, run by Git Bash): the socket when
  `APDLC_SOCKET` is set or a service install is present (its `service.json` exists), else TCP on
  `APDLC_PORT`. A chosen socket is never retried over TCP, so a program squatting the port cannot
  answer for a stopped service. Any failure exits 2 (fail closed).
- **The service reads only what it is granted**: each registered Project root (listed in
  `service.json`, changed by an administrator) and Claude Code's transcripts folder, read only.
  A call inside a registered Project the service cannot read is refused (`core.project-access`),
  with the grant script named in the reason.
- **Install, grant, revoke, upgrade, rollback and uninstall are scripts the user runs elevated**,
  printed by `apdlc service script <action>` (PowerShell on Windows, POSIX shell elsewhere). They
  hold no value of the machine that printed them and check the binary's SHA-256 against the
  release's `SHA256SUMS`.
- **Loosening the guard needs elevation** on a service install: `resume` and `restore` write the
  control state directly, which only an elevated command may. Tightening (`kill`, `revoke`) goes
  through the service, open to any local caller. `core.self-protection` asks on elevation
  launchers, service management of `apdlc` and writes to the service's folders, so two prompts
  stand between a session and loosening: Claude Code's and the OS's.
- **The container stays** for development, on the same port and binary, and as the sandbox
  runtime of background runs if they come (decision log, 2026-11-29).

**Alternatives** (design, "Approaches considered").
- A. A real OS service under its own account: chosen.
- B. A per-user process at sign-in (Task Scheduler, `systemd --user`, LaunchAgent): no admin
  rights, but it runs as the user, so the data stays in the sessions' reach and later executor
  credentials would be readable by them.
- C. A or B through a wrapper or a package (WinSW, NSSM, MSI, winget, Homebrew): adds the
  dependencies this install removes; ADR 0008 already rejected package managers.

**Trade-offs.**
- For: no Docker Desktop and no WSL VM of a few GB on a machine that only runs sessions; the
  service's data protected by the OS instead of by the guard alone; no port collision and no
  browser reach on the hook path; the host's paths seen as they are, with no path map; the same
  binary, tests and release as the container.
- Against: admin rights once, at install, and for each grant; read access to each Project and to
  the transcripts must be granted, per path; three service managers to keep working (macOS
  untested); `resume`, `restore` and `backup` need an elevated terminal; the user's account and the
  service account are different, so a misconfigured grant blocks a Project until fixed (fail
  closed, never open).

**Costs.** None in money: no code signing (it needs a paid certificate), no package manager.

**Security and privacy.** The socket is the only hook path of a service install; TCP refuses
browser requests. The hash check catches a corrupt or swapped download only: there is no proof of
origin, since GitHub refuses build attestations for a private repository of a user account and the
binaries are not signed. The service account reads granted Projects and the transcripts, never
writes them. The scripts refuse planted links and folders owned by another account, and put the
previous binary back after any failed swap. Nothing leaves the PC.

**Migration.** The first PC keeps the container, on port 7600, until the shadow comparison ends
(about 2026-12-05): the plugin's new hook (port 27613 or the socket) and the running service must
change together, or that Project's hooks fail closed. Then: install the service with
`-Import`/`--import` of the container's data root, grant the Project, update the plugin, stop the
container.

**Reason.** The user wants fewer dependencies and less weight on the hardware than Docker Desktop
brings, and a coordinator for future background sandboxes that is not itself a container holding
the Docker socket.

**Revisit when.** A Mac or a hosted macOS runner proves or breaks the launchd install; the
repository becomes public or moves to an organisation (attestation, signing); presence-gated
approvals (I2) replace elevation for loosening; Claude Code offers a supported remote hook
transport.
