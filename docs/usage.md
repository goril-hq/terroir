# Using terroir

What `terroir` does once it is installed, every command, where its data lives, and what to do when a
hook blocks. Installing, granting a Project, upgrading and removing: `docs/installation.md`.

Examples use the account `someone` and a Project `example` at `D:\work\example` (Windows) or
`/home/someone/work/example` (Linux, macOS).

## Register a Project

A Project is a folder you work in, with its own configuration. Three steps:

1. **Give it a `.agentic/` folder**: copy `templates/.agentic/` from this repository to the
   Project root and fill in `project.json`: at least `project.id` (for example `example`), the
   `packs` that apply (`azure-devops`, `tfvc`, `github`, `gitlab`; `dotnet` is accepted and holds no rule yet), and its own rules.
2. **Let the service see it.** Service install: run the grant script for the Project root
   (`docs/installation.md`, "Grant a Project"). Container install: keep the root under the folder
   `.env` mounts (`TERROIR_PROJECTS_HOST`) and maps (`TERROIR_PATH_MAP`).
3. **Turn the plugin on**, from the Project root:

   ```
   claude plugin install terroir-core@terroir --scope project
   ```

   This writes `"enabledPlugins": { "terroir-core@terroir": true }` to the Project's
   `.claude/settings.json`. The plugin registers three hooks (`PreToolUse`, `PostToolUse`,
   `SessionEnd`). It is on per Project, never for the whole user: a session in another folder does
   not depend on the service. Remove any hand-written copy of the same hooks from the Project's
   settings, or each call is sent twice.

The service finds the Project from what each call targets: its working directory, each `git -C`
directory, the file of an edit, and the main checkout when one of them is in a linked worktree. A call
that can change something is refused when its targets lie in two Projects, or when its Project cannot be told
(`docs/security-and-autonomy.md`, section 2); in shadow this is only recorded.

## What the guard does

Before a tool call runs, the hook sends it to the service, which answers with one of:

- **deny**: refused, with the reason. For what the model can fix itself (an em dash, a commit
  message, a secret written into a file, a write-once file overwritten) and for what is remote and
  cannot be undone (a push, a board or pull request write, a check-in, an MCP write).
- **ask**: put to you in Claude Code's own prompt, which a session cannot answer. For what only you
  can judge: another session's claim on a checkout, work nobody can get back (`reset --hard`,
  `clean -f`), a shell or mail leaving the PC, a change to what decides the guard (a Project's
  `.agentic/`, Claude Code settings, the service's files, elevation). An edit can wait up to 2 seconds
  while another call records a claim, and is then asked.
- **pass**: everything else, including what git can undo.

Every verdict is recorded in the audit, as hashes, never the command's text.

**Shadow and enforce.** In `shadow` mode, the default of a new install, the service records what it
would decide and lets every call through: compare it with reality first (`terroir compare`, run
elevated on a service install). In `enforce` mode it refuses. To switch a service install, run
`terroir service config --file <service.json> --mode <shadow|enforce>` elevated (below), then restart the service (Windows:
`Restart-Service terroir` elevated; Linux: `sudo systemctl restart terroir`). For the container, set
`TERROIR_MODE` in `.env`. The mode is exactly `shadow` or `enforce`, in lower case, in every install:
anything else (`Enforce`, a typo) stops the start with the reason, and unset means `shadow`.

**One Project at a time.** On a service install, a registered Project can have a mode of its own; the
others follow `mode`. Switch it with `terroir service config` (below), then restart the service.

- A call has the mode of the registered Project it touches: its working directory, the main checkout of
  a worktree, the directory of a `git -C`, the file of an edit. When it touches two, enforce wins: an
  edit from a Project in shadow into an enforced one is judged in enforce.
- A call that touches no registered Project has the global mode.
- When roots nest, the innermost one decides. Without a mode of its own it has the global mode, not
  the mode of the Project around it.
- `TERROIR_MODE` replaces the global mode only, never a Project's own.
- The kill switch and revoked integrations act in every mode. The audit gives each call its own mode.
- `terroir doctor` and `/health` say how many registered Projects are enforced, never which.
- A link, an 8.3 short name or a trailing dot that leads into an enforced Project counts as that Project.
  The other way it loosens nothing: with the global mode in enforce, a link outside every registered
  Project that leads into one in shadow is still judged in enforce.
- Revoking a Project drops its mode. Granting it again gives it the global one.

What this reading does not see is in `docs/known-gaps.md`, section 12.

**Fail closed.** If the service does not answer, the hook exits 2 and Claude Code refuses the call.

## Tools, MCP servers and the Claude app's tools

Every tool call is classified by its name (rule `core.tools`) before the other rules look at it.
Claude Code's own tools pass on to the rules that judge them; a tool nobody knows is refused, so a
new tool needs a line here before a session can use it.

**Map each MCP server you run in `.agentic/project.json`**, under `mcp_servers` (the server name is
the part of `mcp__<server>__<tool>`). An MCP server that is not mapped is refused, with its name in
the reason. The value is one of:

| Value | Meaning |
|---|---|
| a pack name, e.g. `"azure-devops"` | the pack judges its tools: reads pass, anything else is refused (a tool the pack does not list included). The pack must be enabled in `packs`, or the call is refused with "enable the pack" |
| `"read-only"` | a documentation server: every tool passes. Your statement: nothing checks it |
| `"app:<profile>"` | a Claude app connector whose server name is opaque (a UUID, say), judged as the app's profile |

```json
"mcp_servers": { "ado-main": "azure-devops", "docs": "read-only", "a1b2c3": "app:publish" }
```

Any other value makes `project.json` fail to load. In enforce the service then answers HTTP 500 and
every call is refused, reads included; in shadow the call is judged without its Project.
`terroir check-names` and the pre-commit hook refuse too, until the file is fixed. The packs' own
server names (`github`, `plugin_github_github`, and the like) need no line. `terminal` as a profile
exists, but a server mapped `app:terminal` is refused for every tool in this release: use Bash or
the app's own terminal.

**The Claude app's own tools** (servers such as `ccd_session`, `ccd_view`, `visualize`, `terminal`,
`Claude_Browser`, `claude-in-chrome`) are listed in a table in the service, by profile, and need no
mapping:

| Profile | Tools | `app_tools: "refuse"` (default) | `"by-target"` |
|---|---|---|---|
| `ui` | task list, panes, sidebar, widgets | pass | pass |
| `sessions` | list and read sessions, start one in this folder, message one | pass | pass |
| `sessions-out` | start in the cloud, on another host or folder, or with an input key terroir does not know; an `Agent` or `Task` with `isolation` other than `worktree` (a remote agent); hand off; clear, delete or detach a session | refused | asked |
| `guard-loosening` | permission mode, app settings, connectors on or off, auto-merge, change folder | refused | refused |
| `terminal` | the app's terminal panel | judged as a shell command; a tab opened in another folder (`cwd`) is refused | same |
| `browser-pane`, `chrome` | the two browsers | refused | by target (below) |
| `schedule` | scheduled tasks | refused | create, change or run asked; list passes |
| `publish` | artifacts, documents, registry | refused | asked |
| `desktop` | computer use, editor and folder tools | refused | asked |

`app_tools` is `"refuse"` unless you write `"by-target"` in `project.json` (either value ignoring
case). The table wins over a mapping: you cannot map `ccd_settings` to `read-only`. A tool of an app
server that the table does not list is refused.

**Browser targets.** With `by-target`, a call to `navigate`, to `preview_start` or `tabs_create` with
a `url`, or to any item of `browser_batch` passes when its target is local: `http` or `https` on
`localhost`, `*.localhost`, `*.test` or a loopback IP (`127.0.0.1`, `127.1`, `[::1]`). A URL with
`@`, a backslash, a space or a control character is never local, and neither is another scheme or
a host that does not parse; such a call is asked. `back` and `forward` are asked, and so is
`javascript_tool`. Reading a page passes; acting on a page passes in the built-in pane and is asked
in Chrome (it holds your sign-ins). `preview_start` by name runs a command from
`.claude/launch.json` and passes.

## Commands

Run `terroir help` for the list. On a service install, `terroir` is on the PATH; in a container
install, run each command inside it: `docker compose exec terroir terroir <command>`.

### `terroir doctor`

Checks the install: which one answers (service or container) and over what (socket or port), that
it is `terroir` and only one install, that TCP refuses browser requests, on Windows that the port is
outside the reserved ranges; on a service install also the socket's rights, what the service can
read (each Project, the transcripts), and that your account cannot write the binary, the
configuration or the data root. Exit 1 when it finds an error.

```
terroir doctor
```

Run it **unelevated** for the rights check: elevated, it skips that check, since an administrator can
write everything. What the service can read is the other way round: that is read through the nonce
door, so unelevated doctor prints `not checked (run elevated)` for it, and an elevated one checks it.
Run it both ways on a new install. It warns when UAC never asks (Windows) or a `NOPASSWD` sudo rule exists: elevation is
then no gesture, and elevation is what guards `resume` and `restore`.

### `terroir health`

Exit 0 when the service answers where the hooks reach it, 1 otherwise.

```
terroir health
terroir health --url http://127.0.0.1:27613/health
```

### `terroir control` and `terroir status`

Shows the kill switch and the revoked integrations. On a service install the answer depends on who
asks. Elevated, it is the full state, read through the nonce door (`control.read`): every Project,
who set it, when and why. Unelevated, it is what any local caller may know: the kill switch as
`ON for every session`, `ON for some Projects` or `off`, the number of revoked integrations, and
a line saying the full view needs elevation. `--project <id>` asks for one Project, unelevated too.

```
terroir control
terroir status --project example
```

### `terroir door`

One call through the service's nonce door, for the reads only an elevated caller may make. **Run it
in an elevated terminal**: it writes a one-use nonce file (valid 60 seconds) in the install's nonce
folder, which only an administrator can write, sends the call with it, and prints the answer. It
never creates that folder (the install and the upgrade script do) and a failed call deletes the file
it wrote.

```
terroir door audit.read --since 2026-12-01
terroir door access.check --path /work/example
terroir door access.check
terroir door control.read
terroir door secret.list
terroir door secret.remove --name EXAMPLE_TOKEN
```

`terroir compare`, `terroir control` (elevated) and `terroir doctor` (elevated) make the same calls in
process, and the grant scripts call `terroir door access.check`. `secret.set` has no `terroir door`
form: its value never goes on a command line, so use `terroir secret set`.

### `terroir secret`

The secrets the leak detector watches for: one store for the whole machine, in the data root
(`secrets.json`). It keeps no value, only a hash of each form the value can take in a transcript
(the value, its base64, the base64 of `:value` as in a Basic header, and each with `/` written
`\/`). `set` reads the value from **stdin**, never from the command line: pipe it from a file or
your password manager. Line endings (CR, LF) at the end are trimmed; a trailing space is kept. A
name is 2 to 64 characters of `A-Z`, `0-9` and `_`, starting with a letter; a value is one line of
at least 16 characters. No command prints a value.

```
terroir secret set EXAMPLE_TOKEN < example-token.txt
terroir secret list
terroir secret remove EXAMPLE_TOKEN
```

On a service install the store is the service's: **run these in an elevated terminal**, they go
through the nonce door (`secret.set`, `secret.remove`, `secret.list`). Unelevated, `set` refuses
before it reads stdin. Without a service install they change the store in the data root this
command resolves (`TERROIR_DATA`, as for the control state). `/health` reports how many secrets are
registered (never their names), and `terroir doctor` warns when there are none. A session's
`terroir secret set` or `remove` is put to you in the prompt, so it cannot quietly stop the detector.

### `terroir kill` and `terroir resume`

The kill switch lets only read-only calls through, for one Project or for every session.

```
terroir kill --project example --reason "checking a leak"
terroir kill
terroir resume --project example
terroir resume
```

`kill` is open to anyone, a session included: stopping does no harm. `resume` is your act alone:
**on a service install, run it in an elevated terminal**, since it writes the service's control
state directly. The guard refuses it from a session, in shadow mode too; text that only names it
(a `grep`, an `echo`, a note) passes.

### `terroir revoke` and `terroir restore`

Cut one integration for one Project: a pack, or an MCP server as `mcp:<server>`.

```
terroir revoke github --project example
terroir revoke mcp:example-board --project example
terroir restore github --project example
```

`revoke` goes through the service. `restore` loosens the guard: **elevated on a service install**,
like `resume`.

### `terroir compare`

Matches the shadow verdicts (the audit) with what the old hooks really did (Claude Code's
transcripts), to judge a rule before enforcing it. Disagreements are listed by time, tool and file
name or input hash; `--show` adds the first words of a command (on screen only).

```
terroir compare --transcripts C:\Users\someone\.claude\projects --project D:\work\example --since 2026-11-29
```

On a service install the audit is read through the nonce door, so run it **elevated**; unelevated it
stops and names `terroir door`. The transcripts are read by the account that runs it, which is the
elevated account when you elevate: pass `--transcripts` to name your own folder. Without a service
install (a container, a hand-run `serve`) it reads the audit files directly, as their owner.

### `terroir backup`

Archives the data root into a folder. It can run while the service writes: lock and temp files are left
out. A file it cannot read, or a link, fails the backup, which then leaves no archive; pipes, sockets and
devices are refused by name.

```
terroir backup --to D:\backups\terroir
```

**On a service install, run it elevated**: the data root is the service's.

### `terroir vectors`

Replays a Project's own test vectors against its `.agentic/project.json`, and prints failures by
id and name only.

```
terroir vectors --project D:\work\example D:\work\example\.claude\vectors
```

A file it cannot read, or one over 16 MB, is named as not run, and the command fails.

### `terroir check-names`

Checks that a repository holds none of a Project's private names (read from its
`.agentic/project.json`). It reports file and line, never the name.

```
terroir check-names --repo . --project D:\work\example
git ls-files -co --exclude-standard | terroir check-names --repo . --project D:\work\example --files-from -
```

With `--files-from`, only the listed paths are scanned (git-ignored files left out). A file it cannot read is
named as not checked, and the command fails.

### `terroir service script` and `terroir service config`

`service script <install|grant|revoke|read|upgrade|rollback|uninstall|migrate> [<Project root>] [--os windows|linux|macos]`
prints a script to save, read and run elevated (`docs/installation.md`). Printing changes nothing.
`migrate` moves an installed `apdlc` service, the name up to v0.3.x, and its data to `terroir`.
`grant` and `revoke` take a Project root, an absolute path: the script then holds it as the
default of `-Path` (`--path` on Linux and macOS) and runs without arguments. This is the command
the grant hint names ("save the script printed by terroir service script grant ... and run it
elevated"); a `-Path` or `--path` given when the script runs still wins.

```
terroir service script grant "D:\work\example" > terroir-grant.ps1
.\terroir-grant.ps1
```

`service config --file <service.json> --add-project <path>` (or `--remove-project`) edits the
Project list of `service.json`. The grant and revoke scripts call it; you rarely need it yourself,
and it needs an administrator's rights on an installed `service.json`. With `--from <old service.json>`
it writes a new `service.json` from the one of an `apdlc` install: the migrate script calls it.

The same command switches modes:

| Flag | What it does |
|---|---|
| `--enforce-project <root>` | this registered Project is enforced, whatever the global mode |
| `--shadow-project <root>` | this registered Project is in shadow, whatever the global mode |
| `--default-project <root>` | this registered Project follows the global mode again |
| `--mode <shadow\|enforce>` | the global mode |

```
terroir service config --file "$env:ProgramData\terroir\config\service.json" --enforce-project "D:\work\example"
```

Flags are applied in the order given. A root that is not registered is refused and nothing is written:
write it as `projects` in `service.json` lists it. On Windows the file keeps its owner and
access list. On Linux and macOS it keeps its mode bits, not its owner and group: run the command with
`sudo`, and keep the file readable by the service (the install makes it root's, mode 0644). When they
cannot be kept, nothing is written. The command does not restart the
service: the change takes effect at the next restart (Windows: `Restart-Service terroir` elevated; Linux:
`sudo systemctl restart terroir`; macOS: `sudo launchctl kickstart -k system/terroir`). A session that
runs it is asked where the call is in enforce; in shadow it is only recorded, and the rights on the
installed file are what stops it.

In `service.json` the modes are in `projectModes`, for example
`"projectModes": { "/home/someone/example": "enforce" }`. The service does not start when a key is not a
registered root or a value is neither `shadow` nor `enforce`. **v0.4.0 does not know this field and does
not start with it**: see "Roll back" in `docs/installation.md`.

### `terroir uninstall-hint`

Prints the removal steps for the install present.

```
terroir uninstall-hint
```

### `terroir serve`

Runs the service by hand, for development and the release gate. It listens on `TERROIR_LISTEN`, else
on `127.0.0.1:TERROIR_PORT` (default 27613), and keeps its data in your own data root (below), not
the service's.

```
TERROIR_PORT=27614 terroir serve
TERROIR_LISTEN=http://127.0.0.1:7611 TERROIR_MODE=enforce TERROIR_DATA=/tmp/terroir-data terroir serve
```

(Bash syntax; in PowerShell, set `$env:TERROIR_PORT = '27614'` first, then run `terroir serve`.) Stop
it with Ctrl+C when you are done.

`terroir serve --service` is what the service manager starts: the socket, the data root and
`service.json` of the install. Do not run it by hand.

### `terroir version`

```
terroir version
```

## Settings

| Variable | What it sets | Where |
|---|---|---|
| `TERROIR_SOCKET` | the socket path the hook and the CLI use (and the service, if set in its own environment; on a service install `kill`, `revoke`, `status` and an elevated `doctor` ignore it and use the install's own socket); at most 103 bytes in UTF-8 on macOS, 107 elsewhere (the OS limit, 104 or 108 bytes, counts the terminating NUL) | Claude Code's settings `env`; for the service, `socket` in `service.json` |
| `TERROIR_PORT` | the TCP port, default 27613 | `.env` and Claude Code's settings `env` (container); a hand-run `terroir serve` honours it |
| `TERROIR_LISTEN` | the one address a hand-run `serve` or the container listens on: `http://<loopback IP address>:<port>` or `http://localhost:<port>`; any other address (`0.0.0.0`, `*`, `+`) only inside the container: a hand-run `serve` refuses it. A list or a host name is refused | the container image; a hand-run `serve` |
| `TERROIR_MODE` | `shadow` or `enforce` | `.env`; `mode` in `service.json`. It does not replace a Project's own mode (`projectModes`) |
| `TERROIR_PACKS` | packs on for every Project, comma-separated | `.env`; `packs` in `service.json` |
| `TERROIR_DATA` | the data root of a hand-run `serve` or the container | process environment |

A set variable wins over `service.json`. A service install reads `service.json` at start:
restart the service after editing it.

**A variable of the old name stops the program.** Up to v0.3.x these variables began with `APDLC_`.
While one of them is set, whatever its case, every `terroir` command and the hook refuse to run (exit
2) and name it with its replacement, never its value. The exception is `terroir kill` and
`terroir revoke` on a service install: they do not read these variables, so they warn and go on.

**On a service install the hook and the CLI use the socket only, never TCP**, so a port taken by
another program cannot answer for a stopped service.

## Where the data lives

| Install | Data root | How you read it |
|---|---|---|
| Service, Windows | `%ProgramData%\terroir\data` | through the service: `terroir control` (full view elevated), `terroir compare` (elevated); `terroir backup` elevated |
| Service, Linux | `/var/lib/terroir` | the same |
| Service, macOS | `/Library/Application Support/terroir/data` | the same |
| Container | the host folder `TERROIR_DATA_HOST` of `.env`, mounted at `/data` | directly, or the commands above |
| Hand-run `serve` | `TERROIR_DATA`, else `%LOCALAPPDATA%\terroir\data` (Windows), `$XDG_DATA_HOME/terroir/data` (Linux), `~/Library/Application Support/terroir/data` (macOS) | directly |

In it: `audit/` (one JSON line per verdict: time, session, tool, decision, rules, hashes of the
input), `claims/` (which session holds which checkout), `control.json` and `control-log.jsonl` (the
kill switch, revocations, and who changed them). A session never writes there.

## Troubleshooting

### A hook blocks every call

Claude Code shows a hook error and refuses each tool call: the hook could not reach the service and
failed closed. Run `terroir doctor` in a terminal (not through the blocked session) and read its
`hooks` and `service` lines.

- **The service is down.** Windows: `Get-Service terroir`, then `Start-Service terroir` elevated; look
  in the Event Log (Application, source `terroir`) for why it stopped. Linux:
  `systemctl status terroir` and `journalctl -u terroir`, then `sudo systemctl start terroir`. macOS:
  `sudo launchctl print system/terroir`. Container: `docker compose ps`, then `docker compose up -d`.
- **The wrong socket or port.** `doctor`'s `hooks` line shows what the hook uses. A `TERROIR_SOCKET`
  or `TERROIR_PORT` in Claude Code's settings `env` must match the service (`socket` in
  `service.json`, or `TERROIR_PORT` in `.env`). A service install never falls back to TCP: if its
  `service.json` exists, the hook uses the socket even when you meant the container.
- **Your account may not use the socket** ("forbidden by its access permissions", permission
  denied). Linux and macOS: your account joins the clients group at install, which applies after
  you sign in again; check with `id someone`. Windows: the socket accepts the account named with
  `-User` at install; if the install ran as another administrator, uninstall and install again
  with `-User someone`.
- **The Project is not granted.** Calls inside one registered Project are refused with "terroir cannot
  read this Project": save the script printed by `terroir service script grant "<root>"` and run it
  elevated (`docs/installation.md`). `doctor`'s
  `access` lines say what the service can read.
- **A variable from before the rename is still set.** The hook names it ("variables from before the
  rename to terroir are still set"). Remove each `APDLC_*` variable, or give it its `TERROIR_` name,
  where it is set: your shell profile, your user or machine variables, the `env` of Claude Code's
  settings. Then start Claude Code again.
- **The old plugin is still on.** The hook of `apdlc-core` calls a service that is gone. `doctor`'s
  `plugin` lines say where it is enabled and how to replace it.
- **Two installs answer.** `doctor` says so: stop one (`docker compose down`, or uninstall the
  service).

While a session is blocked, work from a terminal outside Claude Code, or turn the plugin off for
that Project from a terminal outside Claude Code (`claude plugin disable terroir-core@terroir --scope
project`) until it is fixed.

### A call is denied by mistake

A false block is a rule bug. Turn it into a test vector before anyone fixes it:

1. Note the reason Claude Code showed and the command or edit, with any client or private name
   replaced by a neutral one (`example`, `Contoso`). The rule that decided (for example
   `core.remote-writes`) is in the reason or, by time, in the audit.
2. Write a vector in the format of `tests/vectors/README.md`: the input, its context, and the
   verdict you expected. A case tied to one Project's layout goes in that Project's
   `.claude/vectors/` and is replayed with `terroir vectors`; a general one goes in a new file under
   `tests/vectors/`.
3. Open an issue, or a pull request with the vector, which fails until the rule is fixed. Until
   then, an asked call can be approved in Claude Code's prompt; a denied one waits for the fix or,
   if it really must run, for you to run it yourself in a terminal.
