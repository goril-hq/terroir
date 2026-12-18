# Spike: native service transport (2026-11-29)

Task 1 of `docs/superpowers/plans/2026-11-29-native-service-install.md`. A throwaway ASP.NET Core
server (slim builder, Kestrel `ListenUnixSocket`, published native AOT for `win-x64` with .NET
11), answering `GET /health` and `POST /hook/{event}`, on Windows 11 Pro 10.0.26200. The code
stayed in a scratch folder and was deleted.

## Results

| Check | Command | Result |
|---|---|---|
| Kestrel Unix socket under native AOT on Windows | publish `-r win-x64` with `PublishAot`, start, in-process client | **works**, no AOT warning |
| `curl --unix-socket` in Git Bash (curl 8.7.1, mingw) | `curl --unix-socket /d/.../c.sock http://apdlc/health` and the `D:\...\c.sock` form | **works with both forms**; `POST -T -` of a payload too |
| Windows' own curl (8.21.0) | `curl.exe --unix-socket D:\...\c.sock http://apdlc/health` | **works** |
| Socket file ACL limits who connects | `icacls <sock> /inheritance:r /grant:r Administrators:F SYSTEM:F`, then connect as the user (non-elevated) | **refused** ("forbidden by its access permissions", curl exit 7). No elevation was needed to change the ACL: the owner may. |
| Socket path length | Kestrel on a 150-character path | **refused**: a socket path is limited to 108 characters on every OS |
| Socket under the user profile's `Temp` folder | `%TEMP%\...\t.sock`, short or long name | **bind works, every connect fails** ("An invalid argument was supplied"), even in-process. Under `D:\...` and `C:\ProgramData\...` it works. Cause not found (a filter on the profile folder is likely); it does not touch the design's paths, but tests must not put sockets in `%TEMP%` |
| Settings `env` reaches plugin hooks | Claude Code docs (settings reference `#env`, hooks, plugins reference) | **stated in general terms**: `env` values "reach every subprocess Claude Code starts", and a hook "inherits the parent environment". Plugin hooks also get `CLAUDE_PLUGIN_ROOT` exported. Not named for plugin hooks explicitly: the user confirms once by hand (pending) |

## Consequences for the plan

- The Windows service install uses the socket; the TCP fallback branch of Tasks 3, 6 and 8 is not
  needed.
- On Windows the socket file's ACL is the access control (the design's "users named at install"),
  set by the install script.
- `send.sh` may pass the socket path in either form; it uses the form `cygpath -w` gives on
  Windows, so the same string works with both curls.
- Tests create sockets in a short folder outside `%TEMP%` (for example under the test output
  folder, with a check that the path stays within 108 characters), and the service refuses a
  configured socket path longer than 108 characters with a message naming the limit.
- The hook reads `APDLC_SOCKET` and `APDLC_PORT` from the environment; the `transport.env`
  fallback is not built unless the user's hand check fails.

## Clean-machine run in Windows Sandbox (2026-11-29)

The native `win-x64` binary built from the branch, with the scripts it prints, installed in a fresh
Windows Sandbox with networking off (ADR 0008's clean-machine matrix). Two standard users were
created; the install named the first one with `-User`. 24 of 24 checks passed:

- install exits 0, the service runs, the socket exists;
- the named standard user gets `/health` and a `PreToolUse` answer over the socket with Windows'
  own `curl.exe`; the other standard user is refused at the socket (curl exit 7). This settles the
  open point of the socket ACL for a non-admin user;
- the standard user cannot write the binary or configuration folders and cannot read the data root;
- `doctor` exits 0 unelevated (every rights check ok) and elevated; its only warning was that UAC is
  off, which is how Windows Sandbox ships;
- grant gives `NT SERVICE\apdlc` read on the Project with inheritance, revoke removes it;
- upgrade keeps `apdlc.previous.exe`, rollback restores it, the service runs after both;
- a tampered binary is refused by the hash check before any change, and the service keeps running;
- uninstall removes the service, the binary folder and the Event Log source, and keeps the data root.

Not covered: a Claude Code session on a clean machine (the plugin and the hook script), macOS, and
Linux outside CI.
