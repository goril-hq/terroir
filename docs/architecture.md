# Architecture

Status: **approved** by the user on 2026-11-28 (at the end of P2 under spec 2.2). Version 1.1,
2026-11-29: section references, boundaries, flows and the Client level brought in line with SPEC.md
3.0, with no change to the technology decisions. Version 1.2, 2026-11-29: the deployment view of
ADR 0012 (a native OS service reached over a local socket; the container for development).
Version 1.3, 2026-12-28: the decisions of 2026-11-30 (one runtime adapter) and 2026-12-09 (the wall,
managed hooks, route tiers), what is built since, and a status line on each section.
Decisions behind it: `docs/architecture-decisions/` (ADR 0001 to 0013) and, for what changed after an
ADR was accepted, `docs/decision-log.md`.

This is the target design. Each section opens with a status line: **built** means the code in this
repository does it today; **designed** means an approved design says how, with no code yet;
**planned** means an increment of `docs/implementation-roadmap.md` will bring it. What is released and
installed is in that file (Progress).

## 1. In one paragraph

Status: built for the service, its hooks and the guard; designed for approvals (I2); planned for the
rest (work items, admission, control tower, background runs, knowledge).

The system runs on the user's machine, on **Windows, Linux or macOS** (UR-08); the first one is a
Windows PC. **Claude Code is the agent runtime** (ADR 0001; amended by ADR 0013: several runtimes,
approved per Project): the user's interactive sessions, the subagents and workflows they start, and,
later, headless runs the system starts. Around it sits a
**deterministic spine**, one **C# program on .NET 11, `terroir`** (ADR 0003), running as a **native
OS service under its own account** (ADR 0012). Its hook **dispatcher** judges every tool call,
reached by a short `curl` hook script over a **local Unix socket** (ADR 0005, 0012). It owns the
state: audit, claims, the kill switch and the secret store today; approvals, work items, admission,
ledgers and a live **control tower** later (ADR 0006, 0007, 0009). On a service install the data root
is one the user's sessions cannot read or write.
**Nothing is installed on the host beyond Claude Code and the `terroir` service** (UR-09, restated
2026-11-29); the same binary runs in a Linux container on Docker for development, and Docker is the
future runtime of background sandboxes (ADR 0011 for the container form).
The hooks, and later the skills and agents, are delivered as **Claude Code plugins** from this
repository; the rules are compiled into the service. There are three layers: core, technology packs,
and each Project's own `.agentic/` and `.claude/` (ADR 0002). State is JSON files today and moves to
**SQLite** from I2 (section 2). Knowledge stays in files, with a references index and per-Project
memory consolidation (ADR 0010).

The guard works in **two layers** (decision log, 2026-12-17). Its rules read what an agent normally
does and are an early warning. What must hold against a session that tries to get around them is kept
out of its reach: the data root today, the write credentials with **the wall** (I2): the service holds
them and runs the approved writes itself (`docs/superpowers/specs/2026-12-09-wall-design.md`, below
"the wall design").

## 2. Components

Status: built, except the runtime adapter, the managed hooks, the executor, the presence page and
SQLite (designed) and `ccusage`, the control tower, background runs and the pack plugins (planned).

```
 USER'S ACCOUNT (Claude Code)                │  SERVICE ACCOUNT (terroir, an OS service)
                                             │
 user ──chat──► Claude Code session          │
                 │  tool call ──► send.sh ───┼─socket─► dispatcher + rules (core, packs): kill switch,
                 │                           │            Project and mode, policy, claims, audit
                 │  terroir kill, revoke ────┼─socket─► tier 1 routes
                 └─ skills, agents (planned) │            state: JSON files in <data root>
                                             │
 user, elevated ── terroir door ─────────────┼─socket─► tier 3 routes, through the nonce door
                                             │
 session ── action propose (designed, I2) ───┼─socket─► action records ──► executor ──► forge, board
 browser ── 127.0.0.1:27613 (designed, I2) ──┼─────────► presence page; the rest of the tower is
                                             │            planned (I5)
 Project roots, transcripts: read access     │            admit / release, usage import (planned, I3)
 granted to the service account, per path    │            job (planned, I4), run (planned, I7)
                                             │
 Development: the same binary in a Linux container on Docker, TCP on 127.0.0.1:27613,
 host folders bind-mounted (ADR 0011).
```

| Component | State | What it is | Where |
|---|---|---|---|
| Claude Code | in use | agent runtime; skills, agents and hooks from plugins | installed by the user |
| Runtime adapter | designed | everything specific to Claude Code (hook payload, answer format, tool names, transcripts) in one adapter; the rules read a neutral tool call (decision log, 2026-11-30). Today the core reads Claude Code's payload itself. The refactor comes after enforce and before any I2 code; the adapters of other runtimes, each with a support level, are planned after it (ADR 0013) | `docs/superpowers/specs/2026-11-30-runtime-edge-design.md` |
| `terroir-core` plugin | built (hooks) | hook registration (`hooks/send.sh` for `PreToolUse`, `PostToolUse` and `SessionEnd`: the socket on a service install, else TCP; exits 2 on any failure); generic skills and agents later | this repository, `plugins/terroir-core`, served from the local marketplace `.claude-plugin/marketplace.json` and enabled per Project (`claude plugin install terroir-core@terroir --scope project`) |
| Managed hooks | designed (I2) | the same three hooks registered machine-wide by a Claude Code managed-settings file on the absolute path of `terroir hook`, so no lower setting can remove them; the plugin then ships no hooks and stays per Project for skills and agents. Every session on the PC then calls the service: full rules in a registered Project, core rules elsewhere, blocked when the service is down (decision log, 2026-12-09) | the wall design, section 9 |
| Packs | built (rules) | the rule sets of `azure-devops` (with its MCP server judged by action), `tfvc`, `github` and `gitlab`, compiled into the service (decision log, 2026-11-28) and switched on by `packs` in a Project's `project.json` (a Project that names none gets the service's own list); the name `dotnet` is accepted and brings no rule. Pack plugins with skills and agents are planned | code in `src/` |
| `core.tools` | built | the rule that knows every tool: a tool or MCP server no rule knows is refused, a Project maps each MCP server it runs in `mcp_servers`, and `app_tools` decides whether the Claude app's own tools that act outside are refused or asked (decision log, 2026-12-10) | `src/Terroir.Core/Rules/ToolsRule.cs` |
| `terroir` | built | the OS service: hook dispatcher and rules, control routes, nonce door; run by its own account (`NT SERVICE\terroir`, `terroir`, `_terroir`), listening on a Unix socket only (`%ProgramData%\terroir\run\terroir.sock`, `/run/terroir/terroir.sock`, `/var/run/terroir/terroir.sock`). The same binary is the command line | native binary per runtime identifier, installed by scripts the user runs elevated (ADR 0012, `docs/installation.md`) |
| `service.json` | built | the service's settings: socket, packs, registered Project roots, the global `mode` (`shadow` or `enforce`) and `projectModes`, a mode of its own for a registered root. Changed with `terroir service config`, read at the service's start | the install's configuration folder, written by administrators only |
| `ProjectModes` | built | gives each call its mode from what the call touches (section 4) | `src/Terroir.Core/Projects/ProjectModes.cs` |
| Nonce door | built | the way in for elevated callers: `terroir door <operation>` writes a one-use file that sessions can neither list nor write, and the service checks and deletes it before it acts (section 5) | `config/nonce/` of a service install; absent in the container and a hand-run `serve` |
| Secret store | built | what the leak detector looks for: names, lengths and hashes, never a value; machine-wide, filled by the user with `terroir secret set NAME` (elevated on a service install) | data root, `secrets.json` |
| Executor | designed (I2) | the component of the service that runs an approved write with a token only the service holds; it verifies the approval itself, so it can move to a second service before I7 | the wall design, section 6 |
| Presence page | designed (I2) | the smallest part of the control tower: pending list, action and plan pages, approved with Windows Hello. The rest of the tower is planned (I5) | the service's loopback port 27613, which a service install does not open today |
| Container | built | the same binary in one Linux image (amd64, arm64), base images pinned by digest, started by `compose.yaml`, on TCP `127.0.0.1:27613`: the development form, and the future sandbox runtime | host's Docker (ADR 0008, 0011, 0012) |
| `ccusage` | planned (I3) | usage reader for Claude Code transcripts, `--offline`, telemetry off | image; how a native install imports usage is decided in I3 |
| JSON state files | built | `audit/`, `claims/`, `control.json` with its log, `secrets.json`: a departure from ADR 0004 recorded on 2026-12-09, until they move to SQLite in the first release after I2's (decision log, 2026-12-16) | the service's data root, out of the user's reach (Windows `%ProgramData%\terroir\data`, Linux `/var/lib/terroir`, macOS `/Library/Application Support/terroir/data`); the container's, a host folder mounted at `/data` |
| `system.db` | designed (I2), planned (I3) | presence credentials (I2); resources, periods, reservations, usage, Project registry (I3); the kill switch when the JSON files move | data root |
| `project.db` | designed (I2), planned (I4) | actions, approvals, delivery plans, the pinned policy and the encrypted write tokens (I2); work items, transitions, decisions, escalations, verification, runs, knowledge references (from I4); the audit and claims when the JSON files move | data root, `projects/<id>/` |
| `.agentic/` | built (in part) | per-Project answers, objectives, policy, economics, project config. The guard reads `project.json`, `autonomy-policy.json` and the restricted list of `client.json`; the rest waits for its increment | each Project root |
| Project `.claude/` | in use | cards, line rules, client policy, project agents and tools | each Project root |

## 3. The logical boundaries (§11)

Status: planned, except boundary 2 (in use) and, built, the pack rules of boundary 5, the dispatcher of
boundary 8 and the audit of boundary 10; the writes of 5 and the approvals of 8 are designed.

Boundaries 4 and 7 belong to Annex A of spec 3.0 and exist only for a Project that enables it.

| # | Boundary | Implemented by | Enforcement point? | State |
|---|---|---|---|---|
| 1 | Workflow orchestration | the session's skills drive stages; `terroir job` is the only writer of work-item state and refuses illegal transitions (§7.4) | state transitions: yes | planned (I4) |
| 2 | Agent reasoning and tool execution | Claude Code sessions, subagents, headless runs (ADR 0001) | no | in use; headless runs planned (I7) |
| 3 | Project knowledge and retrieval | files plus the references index and staleness check (ADR 0010) | no | planned (I6) |
| 4 | Product analytics and evidence | evidence folders and test results today; telemetry adapters per pack when a Project allows them (not applicable on the first Project) | no | planned (I9) |
| 5 | Task management integration | packs: read through the board's read-only route, write only as an approved action the executor runs | writes: yes | the packs' rules built; the writes designed (I2) |
| 6 | Engineering execution and testing | worktree per work item, the Project's check command (`project.json`), the verification gate recorded by `terroir` | gate: yes | planned (I4) |
| 7 | Market and technology research | a research skill using only the web sources a Project's policy allows (none on the first Project) | no | planned (I9) |
| 8 | **Policy enforcement and approvals** | the dispatcher (ADR 0005); approval records, the executor and the pinned policy (ADR 0006 as amended on 2026-12-09) | **yes**: the rules are the early warning; the wall keeps the write credentials out of a session's reach (section 5) | dispatcher built; the rest designed (I2) |
| 9 | **Economic control** | `terroir admit` at every system launch point, ledgers and budget states (ADR 0007) | **yes, cannot be bypassed by system-started runs** | planned (I3) |
| 10 | Observability and evaluation | the audit, usage records, tower reports; optional export to an OpenTelemetry stack later | no | audit built (JSON lines); the rest planned (I3, I5) |

## 4. Main flows

Status: built for a tool call and the kill switch; designed for an approved write and a delivery;
planned for the other flows. Each flow says its own state.

**A tool call** (built). Claude Code runs the `PreToolUse` hook, `send.sh`, which posts the payload to
the service over its socket (to the container over TCP in development; a container also maps host
paths to container paths). Then:

1. The service reads the call's **targets** once: the working directory, each `git -C` directory, the
   file of an edit, and the main checkout when one of them is in a linked worktree.
2. The **Project** of the call comes from these targets. A call that can change something is refused
   when its Project cannot be told or cannot be read (`core.project-scope`, `core.project-access`;
   the cases are in `docs/security-and-autonomy.md`, section 2).
3. The **mode** of the call comes from the same targets, not from the Project found. Each target has
   the mode of the innermost registered root that holds it, and a root without a mode of its own has
   the global one. The strictest mode wins. With no target under a registered root, the global mode
   holds. Links and short names are followed too, which can only make the mode stricter.
4. The dispatcher runs the rules in a fixed order, the kill switch first, reads the claims, and
   combines the verdicts: allow, ask or deny, with every reason. When no rule refuses or asks, the
   claim the call needs is taken by compare-and-set before the answer; a claim lost turns the call
   into an ask.
5. It appends an audit event that holds the call's own mode, then answers. In enforce, a change that
   cannot be audited is refused. In shadow, only the kill switch and revoked integrations are
   answered; every other verdict is only recorded.

If finding the Project throws (a `project.json` that cannot be parsed), the targets are already known,
and so is the mode: in enforce the service answers HTTP 500 and the hook refuses the call, a read
included; in shadow the call is judged without its Project. If the service does not answer, the hook
exits 2 and the call is refused; a chosen socket is never retried over TCP. `PostToolUse` runs the leak
detector against the secret store and records the claims of a call that ran; `SessionEnd` releases the
session's claims. Once the runtime adapter exists, it maps the payload to the neutral call before step
1 and writes the answer after step 5 (designed).

**An approved write** (designed, I2; ADR 0006 and 0009 as amended by the decision log of 2026-12-09).
The service, not the session, runs the write: this is the executor flow.

1. **Propose.** A skill prepares a write (a pull request, a board sheet, a check-in) and records it
   with `terroir action propose`. The service stores the exact payload and its hash under an ID
   (`A-yyyymmdd-nnn`) and reads the level in the Project's pinned policy (section 5): FORBIDDEN is
   refused, AUTONOMOUS runs at once within the daily limits, APPROVAL waits, and so does NOTIFY until
   a notification channel exists. A board sheet is one action.
2. **Approve.** The user opens the action's page on the service's loopback port, reads the payload
   and approves with their **presence** (a WebAuthn assertion, Windows Hello first), bound to that
   payload and usable once. A chat message, a hook call or a click without presence releases no
   write. Refusing needs no presence. An action not approved in 24 h expires.
3. **Execute.** The executor checks the assertion again, the payload's hash, the pinned level and the
   remote state the payload names (a head commit, a revision), then makes the write with a token only
   the service holds. The approval is spent, whether the write succeeds or fails.
4. **Report.** The session reads the action's status and the outcome's identifiers.

Pushes stay with the session, over SSH. They are never actions: at level APPROVAL a push is asked in
Claude Code's own prompt, unless an approved delivery plan covers it.

**Until then** (built), a gated write is refused, and one that carries the approval marker is put to
the user in Claude Code's own prompt and run by the session; a merge or a check-in at FORBIDDEN is
refused with the marker too.

**A delivery** (§6.6; designed: the plans with I2, the delivery screen with I4). When a work item's
gate passes, the session records its delivery plan with `terroir plan propose`: every remote write with
its exact payload. The delivery screen shows it. Under a Client whose granularity is `plan`, one
approval with presence covers the plan: the executor runs each of its items when the session asks for
it, the dispatcher passes a push that matches its item exactly, and nothing else is covered. Under
`per-write`, each item the executor runs is approved on its own, as an action, and a push is asked in
Claude Code's own prompt. A plan expires when the diff changes, when every item has run, or after 24 h.
R11 actions are never items of a plan.

**A subagent or workflow** (planned, I3). The dispatcher calls `terroir admit` with the agent
contract's budget; the reservation is atomic across resources; refused means the call is denied with
the budget state as reason. `SubagentStop`, a hook event not registered yet, and usage import release
it with the actual usage.

**A headless run** (planned, I7). Only `terroir run` starts one, inside a sandbox container the service
starts, with only its job's mounts (decision log, 2026-11-29: the direction, not built), and only on a
runtime of level `full` (ADR 0013):
admit, start `claude -p` with run and job IDs in its environment, watch it, release with actual
usage. This is background mode (§7.1): disabled for a Client until J01 is confirmed, the Client
allows it (K05), admission is in force, and the card's builds can run there. Work that must build
or run on the host (Windows-only Projects) stays in the user's interactive sessions.

**A work item** (planned, I4). The user picks a card; `/task` creates or loads it (`Discovered` or
`Ready`); skills move it through `terroir job` (`In Progress`, `Validating`, `Awaiting delivery`,
`Delivered`) without stopping the user except on an escalation or a question of the guard; the pack
maps states to the board (C08); the verification gate (§7.7) is recorded before `Validating` can end.

**The kill switch** (built for tool calls). `terroir kill [--project p]` sets the switch in
`control.json`. From the next tool call on, the dispatcher denies every call that is not a read, in the
Project or everywhere, in shadow mode too. A control state that cannot be read counts as stopped.
`terroir revoke` refuses one integration for one Project, reads included. When the Project of a
call cannot be told, its own kill and revocations are looked up for every Project the call may belong to
(`docs/known-gaps.md`, section 13, has the limits). Any local caller may tighten; `resume` and `restore`
are the user's act, elevated on a service install. Ending the processes of system-started runs within
60 s is planned (I3), as no such run exists yet.

## 5. Data and isolation

Status: built for the data root, the per-Project mode, tiers 1 and 3 and the secret store; designed
for the pinned policy, tier 2 and the write tokens (I2); planned for the operator's answers and the
storage per Client.

**What is kept, and where**

- The system repository holds generic code and documents only (README, §15.2).
- Answers are held at three levels (§4.1): the operator's in `operator.json` in the data root
  (planned, I2), a Client's in `.agentic/client.json` of each of its Projects (identical across them,
  checked by `terroir doctor`), a Project's in its other `.agentic/` files.
- Each Project's content lives in its root (`.agentic/`, `.claude/`, its repositories) and, from I2,
  its own `project.db`, which belongs to exactly one Client. `system.db` holds identifiers and numbers
  only. No index, memory or credential spans two Clients (SEC-15); the secret store, one file for the
  machine, holds names, lengths and hashes only.
- Deleting a client's data will be deleting its `project.db` folder plus its root, once the audit has
  moved there too. Today claims have a folder per Project, but the audit is one file per day for every
  Project: references, hashes and working directories, never a command's text.
- `terroir backup` archives the data root to a folder the user names, on the user's word (elevated on
  a service install). Adding the Project repositories without a remote is planned.

**What a session cannot reach** (service install, ADR 0012)

- The data root is closed to the user's account; the binary and `service.json` are written by
  administrators only. A session cannot edit the audit, the claims, the control state or the binary,
  and cannot lift a kill or a revocation.
- Through the service, a session's calls are audited and take and release claims, and it may kill or
  revoke. A hook call is not authenticated: a forged one can add an audit line or release another
  session's claim (accepted, `docs/superpowers/specs/2026-12-09-guard-hardening-design.md`).
- The service account is granted read on what it needs, path by path: each registered Project root,
  Claude Code's transcripts, and the scratch folders the user opens so that it can read the scripts
  sessions run from them.
- **Shadow or enforce is an administrator's choice.** The global mode and `projectModes` live in
  `service.json`, never in a Project's `.agentic/`, which a session could write. `TERROIR_MODE` in the
  service's environment replaces the global mode only.
- In development, the container sees only what is mounted: the data root, the Project roots, the
  transcripts (read-only) and this repository (read-only), and a backup folder. There the data root
  is a folder of the user's. Rules that need the host's process list (is a Project's application
  running, a runtime left alive) stay as host rules in the Project layer that needs them.

**Who may call which route** (decision log, 2026-12-09). Every route declares a tier:

| Tier | Caller | Routes | State |
|---|---|---|---|
| 1 | any local caller, sessions included | the hooks; `/health`; kill and revoke; `/control` for one Project; `/access` by position, or by path for a folder under a registered root or the transcripts folder; `/path-map` (container). With I2: proposing and reading actions and plans, running an item of an approved plan, refusing, asking for a challenge | built; the I2 routes designed |
| 2 | the user's presence | approving an action, a plan or a looser policy (which also needs the CISO's approval on a gated Project, below) | designed (I2) |
| 3 | elevated, through the nonce door | the audit and the secret store; the full answers of `/control` and `/access`, two tier 1 routes, need the same door. With I2: enrolling credentials and tokens and pinning a policy | built; the I2 operations designed |

Without a door (the container, a hand-run `serve`), the tier 3 routes do not exist and the full answers
are refused. A tier 1 answer names no Project, path or client that the caller did not give:
`/health` gives counts (enforced Projects, revocations, secrets). There are two exceptions:
`/path-map`, in the container, answers where the caller's own path is mounted; and, with I2, the page of
a pending action must show the user its payload.

**What decides an executed write** (designed, I2). The values the executor reads (its rows of the
autonomy matrix, the daily limits, the approval granularity, the plan expiry, the repositories it may
write to) are **pinned in the service**, in `project.db`, and so is the Project's `runtimes` list
(decision log, 2026-12-16). A stricter value in `.agentic/` applies at once; a looser one counts at its
pinned value until the user approves it with presence. On a Project gated by its Client's CISO, it also
needs that approval, recorded. The write tokens are enrolled elevated and kept encrypted by the
service; the user's own tools keep read-only ones.

**What the wall will not hold against** (accepted, decision log, 2026-12-09): the user's live sign-ins
(browser, account broker, Git Credential Manager, `tf.exe`), a push with the user's SSH key, an
administrator or code running as the service, and a prompt the user approves without having started
it. The full list is in the wall design, "Accepted risks".

## 6. How the first Project's constraints are met

Status: built for the guard's part (remote writes, repository hygiene, local data); designed for
approval by presence (I2); planned for admission, retention and the knowledge rules.

| Constraint | Where it is met |
|---|---|
| One AI provider through one client, nothing new | ADR 0001; no MCP server, connector or web route is added by the core; a further runtime or model provider needs the Client's K01 answer and the Project's approval (ADR 0013) |
| Targeted reads, no bulk ingestion | ADR 0010; FR-001 restricted on that Project |
| Every remote write on the user's word | APPROVAL rows and the remote-writes rule, with Claude Code's own prompt until I2; then an approval by presence for what the service executes (ADR 0006 as amended), a push staying asked in that prompt unless an approved plan covers it; its Client on granularity `per-write` (K02) until the user confirms a plan approval meets the client's policy |
| No unattended run before J01 | ADR 0007; background mode disabled for that Client (K05 no) |
| Data on this PC, deletable, 30-day posture | the data root is local; one database (ADR 0004) and one retention per Project are planned |
| No client data in this repository | layer split, ADR 0002; `terroir check-names` before a commit |
| Rider owns the runtime; the user's PC is not a test bench | the service never builds or runs the Project's Windows code; the Project's host rules for its runtime stay (ADR 0011) |
| The service and Docker are local software, not an AI route | no change to the declared setup; noted in the Project's charter file |

## 7. What it does not do (yet)

Status: planned where an increment is named; the rest is left out by decision.

No Annex A on the first Project (no telemetry, no market intelligence); no deployments (R9, R10
FORBIDDEN); no automatic model switching (R12 APPROVAL, enforced with I3); no per-call admission of
interactive sessions (ECON-01); no host process checks from the core (ADR 0011; the native service
could see the host's processes, but no core rule uses them yet).

The rules do not see every spelling of a command, and are not meant to: `docs/known-gaps.md` lists the
known ones, each with what closes it. Its section 12 is about the mode: a call that reaches an enforced
Project without naming it (a redirect, a `cd`, a directory built at run time) keeps the mode of its
working directory. That gap closes when the global mode is enforce and no Project is in shadow. Its
section 13 is about a Project's own kill or revocation, missed when a call reaches the Project without naming it.

See `docs/requirements.md` for the status of every requirement.
