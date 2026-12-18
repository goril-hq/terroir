# I0 container spikes (2026-11-28)

The three spikes of roadmap I0, on the first development PC: Windows 11, Docker Desktop 29.9.3 (WSL 2
engine, 14 CPUs and 33.5 GB given to it), image `agentic-pdlc/apdlc:0.1.0` built from `Dockerfile`
(1 min 27 s cold, 243 MB).

## Spike 1: the curl hook shim, fail closed

Method: the hook command run through the three shells Claude Code could use on Windows (Git Bash,
`cmd`, PowerShell 7), with a payload on stdin, against the service, in four cases.

First form, `curl -sSf --max-time 5 --data-binary @- <url> || exit 2`: fails in PowerShell 7, where
`@-` is splatting syntax (parser error).

**Retained form**: `curl -sSf --connect-timeout 1 --max-time 5 -X POST -T - http://127.0.0.1:7600/hook/<event> || exit 2`

| Shell | No decision | Deny returned | Malformed payload | Container stopped | Latency (5 runs) |
|---|---|---|---|---|---|
| Git Bash | exit 0, `{}` | exit 0, deny JSON | **exit 2** | **exit 2** (curl 28, about 1.1 s) | 155 ms |
| `cmd` | exit 0, `{}` | exit 0, deny JSON | **exit 2** | **exit 2** (about 1.1 s) | 68 ms |
| PowerShell 7.5 | exit 0, `{}` | exit 0, deny JSON | exit 1 | exit 1 | 492 ms |

- `--connect-timeout 1`: on Windows a refused connection otherwise takes about 2 s.
- **PowerShell 7.5 turns `|| exit 2` into exit code 1**, which Claude Code reads as a non-blocking
  error: fail open. Its working equivalent is `curl ...; if (-not $?) { exit 2 }` (checked: exit 2).
- The retained form is right for POSIX shells (Linux, macOS, Git Bash) and `cmd`. Claude Code's Bash
  tool runs Git Bash on this PC, so hooks almost certainly do too; I1's shadow mode confirms it on
  real hooks before anything depends on it, and the plugin would ship the PowerShell 7 form if needed.

## Spike 2: path map and Git on bind mounts

Path map (`APDLC_PATH_MAP`, probe endpoint `/path-map`): every host spelling maps correctly
(`D:\x`, `D:/x`, `/d/x`, mixed case), a mounted but absent file is reported `missing`, an unmounted
path `not-mounted`. Answers in milliseconds.

Git on the first Project's main checkout, bind-mounted read-only (`git status --short`):

| Where | Time | Modified files reported |
|---|---|---|
| Host (Git for Windows) | about 0.4 s | 0 |
| Container, default settings | 46 to 48 s | 1,051 (false) |
| Container, `core.autocrlf=true`, `core.filemode=false` (the host's values) | 37 to 38 s | 0 |

**Conclusion**: aligning the two settings removes the false changes, but Git through a Windows bind
mount is about 100 times slower. The container never runs Git on a Windows checkout in a hook's path;
rules read files and test existence. Git state of a Windows checkout, when a rule needs it, is read
host-side (the Project layer) or from files Git writes.

## Spike 3: Docker Desktop's resources and settings

| Process | Memory |
|---|---|
| WSL VM (`vmmemWSL`) | 1,626 MB |
| Docker Desktop (window, 5 processes) | 542 MB |
| Docker back end (2 processes) | 240 MB |
| `apdlc` container | 18.5 MB, 0.07 % CPU, 9 PIDs |

- **Start at sign-in was off** (`AutoStart: false`) at the time of the spike: after a reboot nothing
  would answer the hooks, so the shim would block every changing action until Docker is started.
  Rechecked the same day: it is on (`AutoStart: true`, sign-in entry present).
- Telemetry was not set explicitly, so Docker's default applied. Set off the same day on the user's
  request (`AnalyticsEnabled: false`), effective at Docker Desktop's next restart.
- No paid licence is needed: the user's use meets Docker Desktop's free terms.
- No `.wslconfig`: the WSL VM may grow to its default cap. A cap is optional.
- During the spike Docker Desktop restarted itself (10:26:53, an orderly "engine stopping" followed
  by an exit with code 105 and a relaunch at 10:27:23, not a crash). The `apdlc` container came back
  by itself, healthy, thanks to `restart: unless-stopped`.

## Other checks

- Inside the container: Linux, .NET 11.0.0, running as `app` (uid 1654), root filesystem read-only,
  no capabilities, port published on `127.0.0.1` only; `apdlc doctor` sees the data root at `/data`.
- `apdlc backup --to /backup` wrote its archive to the mounted host folder.
- From Git Bash, `docker exec` arguments that look like paths (`/backup`) are rewritten into Windows
  paths before Docker sees them: run such commands with `MSYS_NO_PATHCONV=1`, or from PowerShell.

## Not covered

- macOS (no Mac or runner); Linux hosts (the image runs on Linux by construction, but no Linux host
  was used); an `arm64` image (cross-compiling native AOT needs an arm64 builder).
- `ccusage` in the image: deferred to I3, where usage import first needs it.
