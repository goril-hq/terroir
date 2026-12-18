# ADR 0011: Deployment as one container, reached by a curl hook shim

Status: accepted (2026-11-28, approved by the user at the end of P2). Proposed 2026-11-28.

**Requirement.** UR-09 (nothing installed on the host beyond Docker and Claude Code), UR-04
(reinstall in one step, no local dependency failure), UR-08 (any platform), POL-01 and FR-013
(enforcement on every tool call), SEC-05 (isolated execution of system-started work).

**Decision.**
- The whole system runs in **one Linux container**, built from this repository (multi-stage: the
  .NET 11 SDK builds `apdlc` native AOT, the final image is a minimal runtime-dependencies base with
  `apdlc` and the pinned Linux `ccusage`), published for `linux/amd64` and `linux/arm64`, pinned by
  digest, started by `docker compose` with a restart policy.
- It serves, on `127.0.0.1` only (default port 7600): the hook endpoints, the control tower, and the
  `apdlc` command API used by skills.
- **The host keeps only Claude Code and Docker.** The core plugin's hook commands are one line that
  posts the hook payload to the container with **`curl`**, which ships with Windows 10 and later,
  macOS and Linux:
  `curl -sSf --connect-timeout 1 --max-time 5 -X POST -T - http://127.0.0.1:7600/hook/<event> || exit 2`
  (amended 2026-11-28 by the I0 spike: `--data-binary @-` breaks in PowerShell, where `@-` is
  splatting syntax). The container answers with the JSON decision Claude Code expects (allow, ask or
  deny, with the reasons).
- **Fail closed.** If the container does not answer, or answers with an error, the hook exits 2 and
  blocks tool calls that can change something (shell commands, edits, writes, agent launches); reads
  may pass. Spike result (`docs/spikes/2026-11-28-i0-container.md`): the form above fails closed in
  POSIX shells and `cmd`; PowerShell 7.5 turns `|| exit 2` into exit 1 (fail open), so where Claude
  Code runs hooks in PowerShell 7 the plugin uses `curl ...; if (-not $?) { exit 2 }`. I1 confirms
  which shell runs the hooks before anything depends on them.
- **No Git on Windows bind mounts in a hook's path** (spike result): `git status` through the mount is
  about 100 times slower than on the host, and reports false changes unless `core.autocrlf` and
  `core.filemode` match the host. Rules read files and test existence instead.
- **Mounts**, each declared in `compose.yaml` and checked by `doctor`:

  | Host | Container | Mode |
  |---|---|---|
  | the data root (ADR 0004) | `/data` | read-write |
  | each registered Project root | `/work/<mapped path>` | read-write (rules read; system-started runs write only their worktree) |
  | Claude Code's transcripts (`~/.claude/projects`) | `/claude-transcripts` | read-only (usage import) |
  | this repository (plugins, templates) | `/apdlc-repo` | read-only |

  Hook payloads carry host paths; one path map in the configuration translates them
  (`D:\clients\x` to `/work/d/clients/x`).
- **Rules that need the host's processes** (is a Project's application running, a runtime left alive)
  cannot see them from a Linux container on Windows or macOS. They stay as host rules in the Project
  layer that needs them (the first Project keeps its own PowerShell hooks for these), and the core
  relies on claims.
- **Headless runs** (I7) run in the container, seeing only the mounts of their job: system-started
  work is isolated from the rest of the host (SEC-05). Work that must build or run on the host
  (Windows-only Projects) stays with the user's interactive sessions.
- The native binary of ADR 0003, built from the same code, remains the **fallback** for a machine
  without Docker; it serves the same endpoints from the host.

**Alternatives.**
1. Native binary on the host (ADR 0008 as first written): an install on the metal.
2. Claude Code itself inside a dev container: cannot build or run Windows-only Projects (.NET
   Framework, WPF), and the user works in the desktop app and Rider on the host.
3. One container per Project.

**Trade-offs.**
- For: nothing installed or changed on the host beyond Docker and a plugin registration; reinstall
  is `docker compose down` then `up` on a pinned digest; identical on every OS; system-started work
  isolated by construction; HTTP on loopback is faster than today's PowerShell hooks.
- Against: Docker must be running for Claude Code to work safely (fail closed), on Windows a WSL2
  VM using a few GB of RAM; host process checks move to Project layers; Git on bind-mounted Windows
  folders is slower and needs line-ending care, so the container reads repositories but never builds
  Windows-only code; Docker Desktop's licence must be checked for the user's company (free only
  below 250 employees and USD 10 million revenue) and its telemetry switched off.
- Alternative 3 multiplies containers and ports for no isolation gain over per-Project databases and
  mounts.

**Costs.** Docker Desktop: free or a paid subscription depending on the company (to check). Memory
for the VM on Windows and macOS.

**Security and privacy.** Ports bound to `127.0.0.1` only; a token per tower session; transcripts
mounted read-only; no secret in the image or compose file (credentials by name, read from the host
environment at start only where a pack needs them); base images pulled from Microsoft's registry,
pinned by digest; no AI route is added, so a Project's client AI policy is unchanged.

**Migration.** I0 builds the image and the spikes; I1 moves the first Project's hooks to the shim,
in shadow mode first (ADR 0005).

**Reason.** The user's preference for nothing on the metal, met without giving up enforcement.

**Revisit when.** Docker Desktop's licence or resource cost is refused, or Claude Code offers a
supported remote hook transport.
