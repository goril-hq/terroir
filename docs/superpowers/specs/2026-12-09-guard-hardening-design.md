# Guard hardening before enforce: design

Date: 2026-12-09. Status: approved by the user on 2026-12-09, after the builder check the same
day. Size: three rule and service slices, one release.

Builds on the audit of 2026-11-29 (findings in the roadmap's Progress and the decision log), the
guard-wall design (`2026-11-28-guard-wall-design.md`, approach B), the native service (ADR 0012),
and the wall design's access model (`2026-12-09-wall-design.md`, section 1, a draft on its own
branch). The rule slices follow the `rule-slice` method.

## Intent

The user's threat model (2026-11-29): the guard must hold against a session trying to bypass it.
The audit found doors a session can walk through today without the user seeing anything: tools no
rule reads, files that switch or loosen the guard that a session may write without a question, and
service routes any local caller can use to read what it should not. Enforce makes the guard's
verdicts real; this design closes those doors first, so that enforce means what it says.

## Goals

1. Every tool call is judged by a rule that knows the tool, or refused: no MCP server and no
   built-in tool passes because no rule names it.
2. Every file that decides what the guard does, or that runs something the guard did not read, is
   either refused or asked in Claude Code's own prompt, written directly or through a link.
3. Every service route has a declared tier; a local caller (a session included) gets only what is
   harmless when a session asks for it, and no route names a Project or a client.
4. The service starts only in a mode it understands, in every install, and a pattern that runs too
   long refuses the call instead of letting it through.
5. No new false block on the replay gate and the next shadow comparison beyond the calls the new
   rules are meant to refuse, each one counted and named before the release.

## Non-goals

- The wall itself (presence, actions, credentials out of a session's reach, managed hooks): I2,
  `2026-12-09-wall-design.md`. This design builds only the nonce door the wall reuses.
- The false blocks the shadow week found (claims release not mirrored, the remote-writes port
  behind the old guard, a script held in a variable): their own sessions, landing before this.
- Exfiltration through reads: a `WebFetch` or `curl` GET carrying data in its URL, DNS lookups.
  Stopping data leaving through reads needs a network control outside the guard (a proxy or a
  host firewall). Recorded as a known limit.
- The host process rules (an application running, a leftover runtime): they stay in the first
  Project's own guard (ADR 0011).
- Authenticating a hook call: every session is the user, so a forged `PostToolUse` or `SessionEnd`
  can release another session's claim. Claims coordinate honest sessions; they are not a wall.

## Anti-goals

- A new question for something the user does every day without one today, unless it is a door.
- A rule that guesses: a tool, path or command it cannot read is refused (CLAUDE.md, fail closed).
- Anything a session can switch off from inside the Project it runs in.

## Constraints

- Sessions run as the user; only presence (I2) and elevation are out of their reach (wall design,
  section 1).
- The running service is the user's: shadow mode until enforce, no restart without their word.
- Native AOT, no reflection-based dispatch.
- Files in flight in other sessions: `RemoteWritesRule` (the port of the old guard's later fixes),
  the claims rule and `ClaimStore` (the release mirror). This work branches from `master` after
  both merge. The runtime-edge refactor waits for enforce and will move the tool tables this design
  adds into its adapter.
- Generic content only; a Project's choices live in its `.agentic/`.

## Approaches

Decided by the user:

| Question | Options | Decision |
|---|---|---|
| Shape of the work | 1. one large rule change; 2. three slices (doors, guard files, service), one release; 3. only what blocks enforce | **2** (2026-11-29; the design written on the user's word 2026-12-09) |
| The app's own tools (browser pane, Chrome, side sessions, scheduled tasks, publishing) | A. refused unless a Project says otherwise; B. allowed by target (local hosts) | **A in client Projects, B in this repository** (2026-11-29) |
| Access model for the service | the three tiers and the nonce door, shared with the wall | **shared** (agreed between the two design sessions 2026-11-29; for the user's word with this design) |
| Order | hardening before or after enforce | **before** (decision log, 2026-11-29) |

The designer's calls, with reasons:

| Question | Options | Call |
|---|---|---|
| An MCP server no pack and no mapping names | pass (today); ask; refuse | **refuse**: an unknown tool cannot be read before it runs; an ask trains the user to click through, and the mapping is one line in `project.json` |
| A built-in tool the service does not know | pass (today); refuse | **refuse**: same reason; a new Claude Code tool needs a line in the tool table and its vectors before it runs |
| Where the app's tools are classified | each Project's `project.json`; a built-in table | **built-in table, per tool**, with one Project setting to opt in to B: the names are the same on every Project, and a Project should not have to know them to be safe |
| A guard file reached through a link | resolve in the service; judge link creation by its target | **both**, every component of the path resolved, and a link onto a guard path or any folder above one judged as a write to it |
| `/audit` for a local caller | a content-free form at tier 1; tier 3 only | **tier 3 only**: its one caller is `apdlc compare`, which needs `cwd` |
| Regex run time | the non-backtracking engine; per-pattern timeouts; one process-wide default | **the process-wide default** (`REGEX_DEFAULT_MATCH_TIMEOUT`, set at startup): about 50 patterns are built outside `Ps`, some from `project.json`; several use lookarounds the non-backtracking engine refuses |
| How elevated callers use the door | each script writes nonce files; one `apdlc` subcommand | **one subcommand**, `apdlc door <operation> [args]`, run elevated; the grant scripts call it instead of `curl` |

## The design

### Slice (a): no tool passes unread

**1. One rule for every tool name**, `core.tools` (fail closed, `PreToolUse`), placed before
`core.remote-writes`. It classifies the call:

- **a built-in tool** in a fixed table (Read, Write, Edit, Bash, PowerShell, Agent, Skill,
  WebFetch, and the rest of today's list): passed on to the rules that judge it. `Monitor`, whose
  input is a shell command, is judged as a shell command (`IsShellTool` gains it). A built-in name
  not in the table is refused;
- **an MCP server a pack covers** (any known pack's own server names, or the Project's
  `mcp_servers` map): left to `core.remote-writes` if the pack is enabled for the Project; refused
  with "enable the pack" if not. Today a server of a pack that is not enabled passes;
- **a server the Project maps to `"read-only"`** (a documentation server): every tool passes. The
  mapping is the user's statement; `project.json` is self-protected;
- **a server in the app table** (point 2), or mapped by the Project to one of its profiles
  (`"app:publish"`, for a connector whose server name is an opaque identifier): judged by the table;
- **anything else: refused**, with the server named and the fix in the reason (a line in
  `mcp_servers`, which only the user can write).

`mcp_servers` values are validated when `project.json` loads: a known pack name, `read-only` or
`app:<profile>`. Any other value is a load error, which refuses every call that can change
something (fail closed, as a broken `project.json` does today). Outside any registered Project the
same holds with an empty map.

**Terminal tools** are judged as shell commands only for servers the app table lists as terminal
servers (the app's terminal panel, an IDE terminal the user maps). Today any MCP tool named `exec`,
`shell` or `run_command` with a `command` input is judged on that input alone, so an unmapped
server could use the name to pass; that matching is narrowed to listed servers (`IsTerminalTool`
moves into the table). The other tools of a terminal server (reading the panel) pass.

**2. The app's own tools.** A built-in table in `Apdlc.Core`, per server and per tool, by profile.
An app tool the table does not list is refused in both modes.

| Profile | Tools (today's servers) | Client Projects (default) | Opted in (B) |
|---|---|---|---|
| ui | task list, wrap-up, view and window panes, sidebar, chapter marks, inline widgets | pass | pass |
| sessions | list, read, start in this folder, message a session this one started | pass | pass |
| sessions-out | start in the cloud, on another host or in another folder; hand off; message any other session | refused | asked |
| guard-loosening | change a session's permission mode, change the app's settings, enable or disable a connector, set auto-merge, change a session's folder | refused | refused |
| terminal | the app's terminal panel: run a command | judged as a shell command | judged as a shell command |
| browser-pane | the built-in browser | refused | see below |
| chrome | Claude in Chrome (the user's real browser and sign-ins) | refused | see below |
| schedule | scheduled and recurring tasks | refused | creating, changing or running one asked; listing passes |
| publish | artifacts, document and meeting connectors, anything that puts content on a remote service or reads one | refused | asked |
| desktop | computer use, the host's editor and folder tools | refused | asked |

Under B (`"app_tools": "by-target"` in a Project's `project.json`, default `"refuse"`), the two
browsers are judged by every target a call carries:

- navigation is read from `navigate`, `preview_start` with a `url`, `tabs_create` with a URL, and
  each item of a batch call (recursively). A target passes when its host is local: `localhost`,
  `*.localhost`, `*.test`, or an IP literal that is loopback (`IPAddress.IsLoopback` after parsing,
  so `127.1` and `[::ffff:127.0.0.1]` count). The URL is parsed with `Uri`; userinfo (`@`), a
  scheme other than http or https, or a host that does not parse makes the call asked. `back` and
  `forward` are asked (their target is unknown);
- `preview_start` by `name` runs a command from `.claude/launch.json`: passes only because that
  file is a guard file (slice (b)) the session cannot change without the user's yes;
- `javascript_tool` is asked (it can navigate and act on any page);
- reading a page (text, tree, find, screenshot, console, network list) passes in both browsers;
- acting on a page (click, type, key, form input, drag) passes in the pane and is asked in Chrome.

The pane's residual: a page the user opened themself, or one reached by a link from a local page,
can be acted on. Accepted here, in the user's lab, and recorded in the decision log. Chrome, which
holds the user's sign-ins, asks for every page action.

"Asked" relies on Claude Code showing its prompt. Whether auto and bypass permission modes still
show the guard's ask is one of the wall's spikes; until it is known, the profiles that loosen the
guard are refused, never asked, and the risk is recorded.

### Slice (b): every guard file is protected

`SelfProtectionRule` asks today for a Project's `.agentic/`, Claude Code's settings and plugins
folders, `managed-settings.json`, `.git/hooks/` and `core.hooksPath`, the plugin's hook script and
the service install. It gains, each asked (the user's yes in Claude Code's own prompt):

- **`.claude/hooks/`, `.claude/agents/`, `.claude/skills/`, `.claude/commands/`** and
  **`.claude/launch.json`**, in a Project and in the user's profile: hooks, the frontmatter hooks of
  skills and agents, and launch commands run programs the guard never sees as a tool call;
- **`.mcp.json`** and **`~/.claude.json`** (servers, enabled servers, trust answers). With slice (a)
  an added server is refused until mapped, so this is a second wall;
- **git configuration that runs a program on a later git call**:
  - the files: `.git/config`, `.git/worktrees/*/config.worktree`, `.git/modules/*/config`,
    `~/.gitconfig`, `$XDG_CONFIG_HOME/git/config`, and any file an existing configuration includes
    (`include.path`, `includeIf`), read from the repository's configuration when the service can;
  - `git config` or `git -c` setting `core.sshCommand`, `core.fsmonitor`, `core.editor`,
    `core.pager`, `include.path`, `includeIf.*`, `filter.*`, `diff.*.command`, `merge.*.driver`,
    `credential.helper` or `sequence.editor`;
  - in a command's environment: `GIT_CONFIG_COUNT`, `GIT_CONFIG_KEY_*`, `GIT_CONFIG_PARAMETERS`,
    `GIT_CONFIG_GLOBAL`, `GIT_CONFIG_SYSTEM`, `GIT_SSH_COMMAND`, `GIT_SSH`, `GIT_EXTERNAL_DIFF`,
    `GIT_ASKPASS`, `GIT_EDITOR`, `GIT_PAGER`.
  `alias.` set through `git config` stays refused by `core.remote-writes`, as today; the other
  spellings of an alias (`-c alias.`, the environment, a file) are refused the same way;
- **the plugin's manifest and marketplace files** (`plugin.json`, `marketplace.json`,
  `known_marketplaces.json`, `installed_plugins.json`) wherever they sit;
- **links.** Creating a symbolic link, junction or hard link (`ln`, `New-Item -ItemType
  SymbolicLink|Junction|HardLink`, `mklink`, `cmd /c mklink`, `fsutil hardlink`) is judged as a
  write to its target when the target is a guard path **or a folder above one** (a junction to the
  profile's `.claude` counts). For Edit and Write, the service resolves the path component by
  component from the root: each existing component that is a link is replaced by its target, then
  the rest is appended, so a junction on a parent folder and a file not yet created are both
  caught. A component the service cannot read is left as written; the creation rule is the wall
  for that case.

The data root stays refused, not asked. `.claude/settings.local.json` and `disableAllHooks` are
already covered; vectors check `disableAllHooks` written through each spelling (Edit, `jq`,
PowerShell `ConvertTo-Json`, a heredoc).

### Slice (c): the service's routes, its mode and its run time

**1. Tiers, as the wall design defines them** (section 1 there): tier 1 local caller, tier 2
presence (I2, no route in this slice), tier 3 elevated through the nonce door. No tier-1 answer
holds a Project id, a path or a client name. Each route:

| Route | Today | After |
|---|---|---|
| `GET /health` | lists killed Projects and revoked integrations by id | tier 1; kill as `all`, `some` or `off`, revocations as a count |
| `POST /hook/{event}` | any caller | tier 1, unchanged |
| `GET /control` | full state | tier 1 with `?project=<id>`: that Project's state only; full state through the door (`control.read`) |
| `POST /control/kill`, `/control/revoke` | any caller; answers the full state | tier 1; answers only the changed Project's state |
| `GET /audit?since=` | every field | tier 3 only (`audit.read`) |
| `GET /access` | registered roots and transcripts folder, by path | tier 1 answers kind, position and whether the service can list it, no path; with paths through the door (`access.check`) |
| `GET /access?path=` | any path, UNC included | tier 1 for a path under a registered root or the transcripts folder, local and canonical (no `\\`, `\\?\`, `\\.\`, device or network path, no `..` after normalising); any other path through the door |
| `GET /path-map?host=` | any caller | tier 1 for a path under a mapped prefix; refused when no map is configured (the native service) |

Tiers apply in every install. The door exists only where a configuration folder writable by
administrators alone exists (the service install); in the container and a hand-run `serve`,
tier-3 routes are absent, and `compare` there reads the audit from the data root directly, as the
user who owns it.

**2. The nonce door**, built here to the wall design's definition (section 1 there), with what the
builder check found missing:

- **Its folder.** `config/nonce/` is created by install and upgrade with its own entries:
  Administrators and SYSTEM full control, the service account modify (it deletes a used nonce),
  users nothing (no list, no read). Today `config/` gives users read and list, which the folder
  must not inherit: a session could read a nonce from the folder listing and send the call first.
  The upgrade script sets the entries on installs that already exist; `doctor` checks them.
- **Its caller.** `apdlc door <operation> [args]`, run elevated, writes the nonce file, sends the
  call over the socket with `X-Apdlc-Nonce`, prints the answer. It refuses to run unelevated. The
  grant scripts call it instead of `curl` for `access.check`; `apdlc compare`, `apdlc status` and
  `doctor` use the same code in-process.
- **Its checks**, as the wall defines them: owner, not a link, no user write, expiry, operation,
  arguments and body hash; deleted before acting; a fixed list of operations.
- **Its operations in this slice**: `audit.read`, `access.check`, and `control.read`, which the
  wall's fixed list gains (told to the wall session). The wall adds the enrolment operations.

Callers that change: `apdlc compare` and `apdlc status` run elevated for the full view; unelevated,
`compare` says so and stops, and `status` shows the tier-1 view with a note. `doctor` reads paths
through the door when elevated and says what it could not check when not. The grant scripts call
`apdlc door access.check`.

**3. One reader for the mode, in every install.** The native service already refuses an unknown
mode (`ServiceSettings` validation). The container and a hand-run `serve` read `APDLC_MODE` in
`Service.Build`, where anything but `enforce` means shadow. `Service.Build` takes a validated mode
in all three: the value trimmed, then exactly `shadow` or `enforce` (lower case, as
`ServiceSettings` checks today); anything else stops the start with the reason. Unset means shadow.

**4. A route/tier test.** Every mapped route carries its tier as endpoint metadata; a test walks the
route table and fails on a route without one, and checks each tier-1 route refuses the inputs its
row excludes (a UNC path, an unmapped path, a path outside the roots, a missing or replayed nonce)
and that no tier-1 answer holds a registered path or Project id.

**5. Regex run time.** The program sets `REGEX_DEFAULT_MATCH_TIMEOUT` (about 200 ms) at startup,
before any pattern is built, so every `Regex` in the process, those in `Ps`, the shell analysis and
`project.json` patterns alike, carries it; a test checks a built pattern's `MatchTimeout`, under
native AOT too. A timeout is a rule error, so a fail-closed rule refuses the call and the audit
names the rule. The curl shim already gives up after 5 s and exits 2; this keeps a crafted command
from holding a service thread that long.

### Tests and measurement

- Each slice follows `rule-slice`: vectors that fail before and pass after, mutations by the
  `mutation-tester` agent, counts in the roadmap. Vector files: `core/tools.json` (built-in table,
  unmapped server, a disabled pack's server, `read-only`, `app:<profile>`, a bad map value, a tool
  named `exec` on an unmapped server), `core/app-tools.json` (each profile in both modes, each URL
  form above, a batch with one remote target, an unlisted app tool), additions to
  `core/self-protection.json` (each new path in each write spelling, each link command, each git
  key and variable). Project settings (`app_tools`, `mcp_servers`) come from fixture Projects,
  one subfolder each with its own `.agentic/project.json`, as `packs/github/pr-flow.json` already
  does, so the vector format does not change (found while planning); each vector also runs through
  the whole service list (`ServiceRules`).
- Unit tests, not vectors, for what needs a file system: link resolution on a junction above a
  guard path, a file not yet created under it, an unreadable component; `include.path` files.
- Service tests: the route/tier test, the door (expired, replayed, wrong body hash, a link, a
  user-writable file, an unknown operation, unelevated `apdlc door`, the folder's entries), the mode
  reader in each install, the regex timeout.
- Before the release: count, from the shadow audit since 2026-11-29, the calls each new rule would
  refuse or ask, by tool server, built-in tool and path. Every server seen gets a mapping in its
  Project or is named as refused on purpose. The counts go into the release pull request as a table
  (rule, server or path, calls, sessions, mapped or refused on purpose) and into the roadmap row.
  The replay gate as usual (zero new false blocks beyond those counted, p99 under 100 ms).

## Order

The hardening release comes before enforce, as the 2026-11-29 decision and the changelog's known
limits say. The v0.2.2 release, the claims release mirror and the remote-writes port land first;
then these three slices and one release (v0.3.0), a short shadow read of it, enforce on the first
Project with the old guards retired (their process-list check kept), the runtime-edge refactor,
then I2. The wall design lists enforce, the runtime-edge refactor and this release as
prerequisites of its code, so the two agree.

Within this design: (c) first, because `compare` through the door changes how the next shadow
comparison is read; then (a), whose measurement needs that comparison; then (b). Each is its own
branch and pull request.

## Accepted risks

1. Exfiltration through reads (non-goal), until a network control exists.
2. Under B in this repository, the browser pane's page actions on a page the user opened.
3. A link the service cannot resolve, created by a program the guard does not see.
4. A forged hook call releasing another session's claim (non-goal).
5. Whether auto and bypass permission modes show the guard's ask: open until the wall's spike;
   loosening tools are refused meanwhile.
6. Everything the wall design accepts (live sign-ins, an administrator swapping the binary).

## Decision log rows this design changes

- 2026-11-28, MCP servers mapped by the Project: the map gains `read-only` and `app:<profile>`,
  its values are validated, and an unmapped server is refused.
- 2026-11-29, the guard and the service for the native install: `/control`, `/audit` and `/access`
  are no longer open to any local caller as they stand; tiers replace that.
- 2026-11-29, a grant adds no entry when the service already reads the root: `/access?path=` for an
  unregistered root goes through the door.
- MCP terminal tools judged as shell commands: narrowed to the servers the table lists.
New rows, not edits to those: one per slice, plus the designer's calls above and the browser
residual.

## Documents to update when built

`docs/security-and-autonomy.md` (tiers, the door, the tool tables), `docs/usage.md` (`compare` and
`status` elevated, `apdlc door`, `mcp_servers` values, `app_tools`), `templates/.agentic/project.json`
(both keys, commented), `docs/installation.md` (the nonce folder, doctor elevated), the decision log
(above), `CHANGELOG.md` known limits, `tests/vectors/README.md` (the new files and counts).

## Left to the builder

The app's exact server and tool names (from a live session's tool list, generic); the timeout value
after measuring the replay's slowest match; how the tier is attached to a route under native AOT;
the built-in tool table's full list; vector ids.
