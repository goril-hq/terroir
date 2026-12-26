# Requirements

Status of every requirement, deviations from SHOULD items, and the glossary extensions (SPEC.md
§15.1). Version 2, 2026-11-29, for spec 3.0 (version 1, 2026-11-28, followed 2.2).

## 1. Functional requirements (§5) and their plan

Increment numbers refer to `docs/implementation-roadmap.md`. "First Project" notes apply only where
that Project's answers restrict a requirement. All are `not started` unless the Plan column says
otherwise.

| ID | Priority | Plan | First Project |
|---|---|---|---|
| FR-001 Read and reference documentation as the client's policy allows | Must | I6: references index, not content (ADR 0010) | targeted reads only (E01, K01) |
| FR-002 Retrieve context with references | Must | I6 | targeted |
| FR-003 Board integration within policy | Must | I4, packs | Azure DevOps; writes through the sheet path, approved |
| FR-004 Inspect code and history | Must | done by the runtime; recorded from I4 | yes |
| FR-006 Investigate a defect card before implementing it | Must | I4 (investigator agent, §7.9) | from evidence folders and code |
| FR-007 Propose, update, deduplicate cards within policy | Must | I4 (dedup record), packs | proposals only (C04) |
| FR-009 Implement eligible work items in isolated checkouts | Must | I4 (eligibility, worktree) | per card picked by the user (G01, G02) |
| FR-010 Automated validation | Must | I4 (gate record) | Project checks per product line |
| FR-011 Persist workflow state | Must | I3, I4 (SQLite) | yes |
| FR-012 Record decisions, evidence, actions | Must | partial: I1 (audit); I4 | yes |
| FR-013 Enforce policy independently of the model | Must | partial: I1 (in shadow); I2 | yes |
| FR-016 Update knowledge on source change | Must | I6 | yes |
| FR-017 Escalate unresolved decisions | Must | I2 (escalation records), I5 (tower) | yes |
| FR-018 Measure the system itself, with the success metrics of §2 | Must | I5 (reports, interventions per card, guard questions per session); the replay of real calls (I1) for false blocks | yes |
| FR-019 Configurable models and providers | Should | partial: models per agent contract; one provider | **deviation, see §2** |
| FR-020 Several clients, Projects and repositories | Must | per-Project databases and `.agentic/`; the Client level in I2 | one Client, two products in one Project |
| FR-023 Admission controller, not bypassable by system-started runs | Must | I3 (ADR 0007) | yes |
| FR-024 Inventory and ledgers per resource | Must | I3 | seat windows, overage money, local compute |
| FR-025 Estimate and reconcile | Must | I3 | yes |
| FR-026 Adapt to budget state | Must | I3, I7 | yes |
| FR-027 Attribute and report costs | Must | I3, I5 | yes |
| FR-028 Forecast and learn costs | Should | partial in I5 (trend per job type) | **deviation, see §2** |
| FR-029 Kill switch and revocation | Must | partial: I1 (switch, revocation); I3 (process stop) | yes |
| FR-030 Coordinate with humans | Should | I4 (claims, assignment checks) | yes (C10) |
| FR-031 Delivery screen and delivery of exactly the approved plan | Must | I2 (plans), I4 (screen and execution), I5 (tower) | per write (K02 `per-write`) |
| FR-032 Approval granularity per Client | Must | I2 | `per-write` until the user confirms |
| FR-033 Client isolation | Must | per-Project data roots today; not built: one data root for every Project, so a session can read any file its user can, another Client's Project included; read scope comes with I2 or I6 (roadmap, open questions); partitions per Client in I2 and I6 | one Client registered |
| FR-034 Session mode | Must | I4 | yes |
| FR-035 Background mode for a Client whose preconditions hold | Should | I7 | not before J01 and K05 |

Annex A (only for a Project that enables discovery): FR-005 and FR-014 in I9 (NOT_APPLICABLE on the
first Project: no telemetry, no web), FR-008 in I8, FR-015 in I9, FR-021 not planned. FR-022 is
retired.

## 2. Deviations from SHOULD items (§0.1)

| Item | Deviation | Rationale |
|---|---|---|
| FR-019 | One provider, through one client. Models are configurable per agent role; providers are not. | ADR 0001. The first Project's client policy allows one provider only (K01). Revisit when a Client authorises another. See ADR 0013: each further runtime or provider needs the Client's K01 answer. |
| FR-028 | Trends only, no forecasting model. | Not enough history yet; revisit after three months of ledgers. |
| FR-021 (Annex A) | No experimentation or causal analysis. | No Project has product telemetry or feature flags reachable today; outcomes are reported as associations (A.5). |

## 3. Requirements from the user, beyond the spec

From the first Project's A07 and the user's requests of 2026-11-28 and 2026-11-29. They are
product requirements of this system; several are now carried by spec 3.0, noted in the last column.

| ID | Requirement | Plan | In spec 3.0 |
|---|---|---|---|
| UR-01 | A live view of every work item in progress, with its cost and the decisions waiting on the user. | I5 (ADR 0009) | FR-018, FR-031 (delivery screen) |
| UR-02 | Fewer irrelevant permission prompts: allow local and read-only work broadly, and keep prompts for what policy gates. | I1 (rules decide, so permissions can be broad), I5 (prompt statistics) | §2 success metrics, §6.4 |
| UR-03 | No overage and no PC blocked by too many agents: warn before limits, refuse beyond them, count writer sessions, builds and disk. | I3 | §9, J02 default zero overage |
| UR-04 | One reusable setup for every project, reinstallable in one step, with no local dependency failure. | I0 (ADR 0008), ADR 0002 | none |
| UR-05 | Memory consolidated locally, isolated per client. | I6 (ADR 0010) | FR-033, SEC-15 |
| UR-06 | No client, customer or host name in this repository. | every increment; a repository check in `tests/` | §15.2 |
| UR-07 | The user's rules for every project hold in every Project: no em dash in text others read (documents, commit messages; code and data files are free since 2026-12-16), no Claude attribution, French for client-facing text and English inside, absolute dates, configuration scoped to the repository, Rider owns the runtime, nothing leaves the PC without the user's word. | core rule modules (I1); language rules per Client (K03) | operator level (`operator.json`), K03 |
| UR-08 | Every core and pack tool runs on Windows, Linux and macOS; the system code is C# on .NET 11 (user, 2026-11-28). Project-layer tools may stay platform-specific when the Project itself is. | ADR 0003, 0005, 0008; I0 test matrix (macOS untested until a Mac or runner exists) | none (an ADR matter) |
| UR-09 | Nothing installed on the host beyond Claude Code and the `terroir` service; Docker only for development and background sandboxes; how usage is imported natively is decided in I3 (user, restated 2026-11-29; first written 2026-11-28 as "nothing beyond Docker and Claude Code, the system in a container"). | ADR 0012 (superseding parts of 0008 and 0011); `docs/installation.md`; I3 for usage import | none (an ADR matter) |

## 4. Glossary extensions (§3)

| Term | Definition |
|---|---|
| **Core** | The `terroir-core` plugin: what is true on every Project. |
| **Pack** | A named rule set compiled into `terroir`, enabled per Project in `.agentic/project.json`; it may later ship a plugin with skills or agents (decision log 2026-11-28). |
| **Project layer** | A Project's `.agentic/` and `.claude/` folders: its facts, policy and conventions. |
| **Dispatcher** | The single process per hook event that runs every rule module and returns one decision (ADR 0005); the guard of spec 3.0. |
| **Rule module** | One policy rule set inside `terroir`, proved by its own test vectors, run by the dispatcher. |
| **Test vector** | A platform-neutral sample (a command or an edit, its shell, the expected verdict) used to prove a rule, and the parity of a port. |
| **Action ID** | The identifier of an action at level APPROVAL, for example `A-20261128-007` (ADR 0006). A delivery plan has an ID of the same form. |
| **Launch point** | A place where the system starts AI work: the Agent and Workflow tools, `terroir run`, a schedule (ADR 0007). |
| **Local accounting** | Usage measured from Claude Code's transcripts on this PC (§9.2). |
| **Container** | The one pinned Linux image that runs the whole system on the host's Docker (ADR 0011). |
| **Hook shim** | The small script (`send.sh`, one `curl` call) each hook runs on the host to reach the dispatcher: over the service's Unix socket on a service install, else over TCP on `127.0.0.1:TERROIR_PORT` to the container (ADR 0005, 0011, 0012). |
| **Native service** | The same `terroir` built as a native binary and installed as an OS service under its own account: the production install (ADR 0012, which supersedes the "fallback" wording of ADR 0008). The container is the development form. |
| **Control tower** | The live local web app (ADR 0009); it shows the delivery screen. |
