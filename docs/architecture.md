# Architecture

Status: **approved** by the user on 2026-11-28 (at the end of P2 under spec 2.2). Version 1.1,
2026-11-29: section references, boundaries, flows and the Client level brought in line with SPEC.md
3.0, with no change to the technology decisions. Version 1.2, 2026-11-29: the deployment view of
ADR 0012 (a native OS service reached over a local socket; the container for development).
Decisions behind it: `docs/architecture-decisions/` (ADR 0001 to 0013).
This is the target design; what is built so far is in
`docs/implementation-roadmap.md` (Progress).

## 1. In one paragraph

The system runs on the user's machine, on **Windows, Linux or macOS** (UR-08); the first one is a
Windows PC. **Claude Code is the agent runtime** (ADR 0001; amended by ADR 0013: several runtimes,
approved per Project): the user's interactive sessions, the subagents and workflows they start, and
headless runs the system starts. Around it sits a
**deterministic spine**, one **C# program on .NET 11, `terroir`** (ADR 0003), running as a **native
OS service under its own account** (ADR 0012): its hook **dispatcher** enforces policy on every
tool call, reached by a short `curl` hook script over a **local Unix socket** (ADR 0005, 0012), and
it owns state: work items, approvals, admission and ledgers, audit, the kill switch and a live
**control tower** (ADR 0006, 0007, 0009), in a data root the user's sessions cannot read or write.
**Nothing is installed on the host beyond Claude Code and the `terroir` service** (UR-09, restated
2026-11-29); the same binary runs in a Linux container on Docker for development, and Docker is the
future runtime of background sandboxes (ADR 0011 for the container form).
Everything is delivered as **Claude Code plugins** from this repository, in three layers: core,
technology packs, and each Project's own `.agentic/` and `.claude/` (ADR 0002). State lives in
**SQLite** in the service's data root: one system database and one database per Project
(ADR 0004). Knowledge stays in files, with a references
index and per-Project memory consolidation (ADR 0010).

## 2. Components

```
 USER'S ACCOUNT (Claude Code)                │  SERVICE ACCOUNT (terroir, an OS service)
                                             │
 user ──chat──► Claude Code session          │
                 │  tool call ──► send.sh ───┼─socket─► terroir service: dispatcher + rules (core, packs)
                 │  Agent / Workflow tool ───┤            kill switch, policy, approvals, claims
                 └─ skills, agents           │            admit / release ── <data root>/system.db
                    (plugins)                │            job (sole writer)   <data root>/projects/<id>/project.db
                                             │            approve / audit
 browser ──127.0.0.1:27613 (planned, I5) ────┼─────────► control tower (live, SSE), Approve buttons
                                             │            run (planned, I7: a sandbox container per job)
 Project roots, transcripts: read access     │            usage import (I3) ◄── transcripts, read-only
 granted to the service account, per path    │
                                             │
 Development: the same binary in a Linux container on Docker, TCP on 127.0.0.1:27613,
 host folders bind-mounted (ADR 0011).
```

| Component | What it is | Where |
|---|---|---|
| Claude Code | agent runtime; skills, agents and hooks from plugins | installed by the user |
| `terroir-core` plugin | hook registration (`hooks/send.sh` per event: the socket on a service install, else TCP; exits 2 on any failure), generic skills and agents, core rules configuration | this repository, `plugins/terroir-core`, served from the local marketplace `.claude-plugin/marketplace.json` and enabled per Project (`claude plugin install terroir-core@terroir --scope project`) |
| Packs | `terroir-azure-devops`, `terroir-tfvc`, `terroir-github`, `terroir-gitlab`, `terroir-dotnet`: skills, agents, rule sets and subcommands | `plugins/` (planned), code in `src/`; today the rule sets of `azure-devops` (with its MCP server judged by action), `tfvc`, `github` and `gitlab` exist, compiled into the service (decision log, 2026-11-28). Every tool call first meets `core.tools`: a tool or MCP server no rule knows is refused, a Project maps each MCP server it runs in `mcp_servers`, and `app_tools` decides whether the Claude app's own tools that act outside are refused or asked (decision log, 2026-12-10) |
| `terroir` | the OS service: hook dispatcher and rules, spine API, pack tools, tower server; run by its own account (`NT SERVICE\terroir`, `terroir`, `_terroir`), listening on a Unix socket (`%ProgramData%\terroir\run\terroir.sock`, `/run/terroir/terroir.sock`, `/var/run/terroir/terroir.sock`) | native binary per runtime identifier, installed by scripts the user runs elevated (ADR 0012, `docs/installation.md`) |
| Container | the same binary in one Linux image (amd64, arm64), pinned by digest, started by `compose.yaml`, on TCP `127.0.0.1:27613`: the development form, and the future sandbox runtime | host's Docker (ADR 0008, 0011, 0012) |
| `ccusage` | usage reader for Claude Code transcripts | image, `--offline`, telemetry off; how a native install imports usage is decided in I3 |
| `system.db` | resources, periods, reservations, usage, kill switch, Project registry | the service's data root, out of the user's reach (Windows `%ProgramData%\terroir\data`, Linux `/var/lib/terroir`, macOS `/Library/Application Support/terroir/data`); the container's, a host folder mounted at `/data` |
| `project.db` | work items, transitions, decisions, approvals, escalations, verification, runs, knowledge references, audit | data root, `projects/<id>/` |
| `.agentic/` | per-Project answers, objectives, policy, economics, project config | each Project root |
| Project `.claude/` | cards, line rules, client policy, project agents and tools | each Project root |

## 3. The logical boundaries (§11)

Boundaries 4 and 7 belong to Annex A of spec 3.0 and exist only for a Project that enables it.

| # | Boundary | Implemented by | Enforcement point? |
|---|---|---|---|
| 1 | Workflow orchestration | the session's skills drive stages; `terroir job` is the only writer of work-item state and refuses illegal transitions (§7.4) | state transitions: yes |
| 2 | Agent reasoning and tool execution | Claude Code sessions, subagents, headless runs (ADR 0001) | no |
| 3 | Project knowledge and retrieval | files plus the references index and staleness check (ADR 0010) | no |
| 4 | Product analytics and evidence | evidence folders and test results today; telemetry adapters per pack when a Project allows them (not applicable on the first Project) | no |
| 5 | Task management integration | packs: read through the board's read-only route, write only through the pack's dry-run-then-apply path, each write an approved action | writes: yes |
| 6 | Engineering execution and testing | worktree per work item, the Project's check command (`project.json`), the verification gate recorded by `terroir` | gate: yes |
| 7 | Market and technology research | a research skill using only the web sources a Project's policy allows (none on the first Project) | no |
| 8 | **Policy enforcement and approvals** | the dispatcher (ADR 0005) and approval records (ADR 0006) | **yes, cannot be bypassed by agents** |
| 9 | **Economic control** | `terroir admit` at every system launch point, ledgers and budget states (ADR 0007) | **yes, cannot be bypassed by system-started runs** |
| 10 | Observability and evaluation | audit tables, usage records, tower reports; optional export to an OpenTelemetry stack later | no |

## 4. Main flows

**A tool call.** Claude Code runs the `PreToolUse` hook, `send.sh`, which posts the payload to the
service over its socket (to the container over TCP in development; a container also maps host
paths to container paths); the dispatcher finds the Project, refuses a change inside a registered
Project the service cannot read, checks the kill switch, runs the rules, reads approvals and
reservations from the databases, and answers allow, ask or deny with every reason; it appends an
audit event. `PostToolUse` runs the leak detector and records results. If the service does not
answer, the hook exits 2 and the call is refused; a chosen socket is never retried over TCP.

**An approved write.** A skill prepares a write (a push, a sheet, a pull request) and records it with
`terroir action propose`, getting an ID. The user approves in chat (`approve A-...`, captured by
`UserPromptSubmit`) or in the tower. The dispatcher lets the matching command through once.

**A delivery** (§6.6). When a work item's gate passes, the session records its delivery plan with
`terroir plan propose`: every remote write with its exact payload. The tower (or the session) shows
the delivery screen. Under a Client whose granularity is `plan`, one approval covers the plan: the
dispatcher passes each write that matches an item exactly, and nothing else; presence (SEC-16)
releases the write key once for the plan's hard-to-undo writes. Under `per-write`, each item is
approved on its own, as an action. A plan expires when the diff changes, when executed, or after
24 h.

**A subagent or workflow.** The dispatcher calls `terroir admit` with the agent contract's budget; the
reservation is atomic across resources; refused means the call is denied with the budget state as
reason. `SubagentStop` and usage import release it with the actual usage.

**A headless run.** Only `terroir run` starts one, inside a sandbox container the service starts, with
only its job's mounts (decision log, 2026-11-29: the direction, not built):
admit, start `claude -p` with run and job IDs in its environment, watch it, release with actual
usage. This is background mode (§7.1): disabled for a Client until J01 is confirmed, the Client
allows it (K05), admission is in force, and the card's builds can run there. Work that must build
or run on the host (Windows-only Projects) stays in the user's interactive sessions.

**A work item.** The user picks a card; `/task` creates or loads it (`Discovered` or `Ready`);
skills move it through `terroir job` (`In Progress`, `Validating`, `Awaiting delivery`, `Delivered`)
without stopping the user except on an escalation or a question of the guard; the pack maps states
to the board (C08); the verification gate (§7.7) is recorded before `Validating` can end.

**The kill switch.** `terroir kill [--project p]` sets the switch in `system.db`; every dispatcher
denies every tool call of system-started runs at once and `terroir` ends their processes within 60 s;
revocation of an integration is a per-Project flag the dispatcher enforces.

## 5. Data and isolation

- The system repository holds generic code and documents only (README, §15.2).
- Answers are held at three levels (§4.1): the operator's in `operator.json` in the data root, a
  Client's in `.agentic/client.json` of each of its Projects (identical across them, checked by
  `terroir doctor`), a Project's in its other `.agentic/` files.
- Each Project's content lives in its root (`.agentic/`, `.claude/`, its repositories) and its own
  `project.db`, which belongs to exactly one Client. `system.db` holds identifiers and numbers only.
  No index, memory or credential spans two Clients (SEC-15).
- Deleting a client's data is deleting its `project.db` folder plus its root.
- Backups of the data root, and of Project repositories without a remote, by `terroir backup` to a
  folder the user names, run on the user's word (elevated on a service install).
- The service account reads only what the install granted: each registered Project root and Claude
  Code's transcripts, read only. Its data root, binary and configuration are out of the user's
  account's reach, so a session cannot alter them (ADR 0012). In development, the container sees
  only what is mounted: the data root, the Project roots, the transcripts (read-only) and this
  repository (read-only). Rules that need the host's process list (is a Project's application
  running, a runtime left alive) stay as host rules in the Project layer that needs them.

## 6. How the first Project's constraints are met

| Constraint | Where it is met |
|---|---|
| One AI provider through one client, nothing new | ADR 0001; no MCP server, connector or web route is added by the core; a further runtime or model provider needs the Client's K01 answer and the Project's approval (ADR 0013) |
| Targeted reads, no bulk ingestion | ADR 0010; FR-001 restricted on that Project |
| Every remote write on the user's word | APPROVAL rows, ADR 0006, the remote-writes rule module; its Client on granularity `per-write` (K02) until the user confirms a plan approval meets the client's policy |
| No unattended run before J01 | ADR 0007; background mode disabled for that Client (K05 no) |
| Data on this PC, deletable, 30-day posture | ADR 0004; retention per Project |
| No client data in this repository | layer split, ADR 0002 |
| Rider owns the runtime; the user's PC is not a test bench | the service never builds or runs the Project's Windows code; the Project's host rules for its runtime stay (ADR 0011) |
| The service and Docker are local software, not an AI route | no change to the declared setup; noted in the Project's charter file |

## 7. What it does not do (yet)

No Annex A on the first Project (no telemetry, no market intelligence); no deployments (R9, R10
FORBIDDEN); no automatic model switching (R12 APPROVAL); no per-call admission of interactive
sessions (ECON-01); no host process checks from the core (ADR 0011; the native service could
see the host's processes, but no core rule uses them yet). See `docs/requirements.md` for the status of every requirement.
