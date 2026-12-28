# Implementation roadmap

Increments, in order, each with the acceptance tests it must pass before the next starts. Version
2, 2026-11-29, for SPEC.md 3.0 (version 1, 2026-11-28, followed 2.2). The policy enforcement point
(I1, I2) and the admission controller (I3) come before background mode (I7), as SPEC.md §7.1
requires. Version 2 reorders I2 to I9 around the delivery operator: I2 delivers by plans, I3 is the
seat model, I4 is a card's flow, and I8 and I9 implement Annex A for the Projects that enable it.

For a worked I1.5 case and the I4 recovery trace, follow the [verification walkthrough](verification-walkthrough.md). Its examples are design fixtures. The exit criteria below still apply.

Durations are not given: the user plans; each increment is one or more work items on the first
Project's own work, scoped when it starts.

| Inc. | Content | Acceptance tests | Exit criterion |
|---|---|---|---|
| **I0** Foundations | Repository layout (`plugins/`, `src/` for the .NET 11 solution, `Dockerfile`, `compose.yaml`, `tests/`); the existing harness cases (about 570) extracted into platform-neutral test vectors (JSON) that run against both the old guards and the new rules; the client-name check (UR-06); the `terroir` skeleton as a service in the container image (amd64, arm64), the development form, and as the native service, the install form (ADR 0012); `terroir doctor`, `backup`, `uninstall-hint`; **three spikes**: the `curl` hook shim per OS including a failed call that blocks (fail closed), the host-to-container path map with Git on bind-mounted Windows folders, and Docker Desktop's resource use with the engine started at login; clean-machine runs: the image on Docker Desktop for Windows and on Linux, the native service in Windows Sandbox; macOS listed as untested | internal: vectors green on the old guards; spikes recorded; `doctor` green on both hosts | the user starts the container with `docker compose up`, registers the plugin, and `terroir doctor` is green |
| **I1** Policy enforcement point | Core plugin with the `curl` hooks and the dispatcher in the container (ADR 0005, 0011); the first Project's guards ported to C# rules by parity, guard by guard (core: em dash, commit hygiene, leak detector, claims; packs: Azure DevOps, TFVC; GitLab and GitHub rules added; POSIX-shell vectors added); the first Project's host-process rules (application running, leftover runtime) kept as its own host hooks; `.agentic/` loading; audit events; kill switch and revocation flags; on the first Project the dispatcher runs in shadow mode next to the old hooks for a week of real commands, then the old hooks it replaces are removed | AT-10, AT-28, AT-30 (switch part), AT-14 (audit part), AT-36, AT-39 (guard layer) | every vector green; a week of shadow verdicts agreeing with the old hooks; hook latency measured; the fail-closed path tested with the container stopped |
| **I1.5** [Evidence and verification](evidence-verification.md) | Read-only correlation, independent synthetic observer and regression checks | Internal V01 to V14, including variants | Windows and Linux matrix green, no new skips, false completion rejected and ambiguous evidence withheld |
| **I2** Approvals and delivery plans | First slice, the wall (guard-wall design parts 2 and 4; `docs/superpowers/specs/2026-12-09-wall-design.md`): action records proposed over the service's plain HTTP interface (`POST /actions`, IDs `A-yyyymmdd-nnn`, exact payloads in SQLite), executed by the service with write tokens only it holds, after a presence approval (WebAuthn, Windows Hello) on the smallest tower page for writes at APPROVAL (SEC-16); the policy the executor reads pinned in the service, loosened only with presence; delivery plans (SPEC.md §6.6), approved once under granularity `plan` or per item under `per-write` (K02), expiring on a changed diff, when every item has run, or after 24 h; GitHub pull request create and squash merge first, then the Azure DevOps kinds (a board sheet as one batch) and the TFVC check-in over REST; the migration (SSH pushes, read-only tokens, write tokens enrolled elevated, the guard's hooks machine-wide in managed settings). Then: `UserPromptSubmit` capture and the configured channel for escalation answers (releasing no write); the operator, client and project levels of answers (`operator.json`, `client.json`, the agreement check); escalation records with every §6.5.2 field; the legacy marker asked until then, retired after | AT-11, AT-29, AT-32, AT-33, AT-34, AT-40, AT-28 again | one pull request on this repository created and squash merged through the tower; one sprint of the first Project's remote writes through action IDs or plans without a false block; then the marker is retired |
| **I3** Admission and the seat | `system.db`, the seat's windows, overage as a money resource at 0, local compute; usage import from ccusage; usage import per runtime, one resource per runtime's quota (ADR 0013); budget states with essential operations (§9.4); `admit` and `release` on the Agent and Workflow tools; a record-only week, then enforcement; process stop for the kill switch | AT-15, AT-16, AT-17, AT-18, AT-19, AT-20, AT-23, AT-25, AT-27, AT-30 (complete) | a week of reconciled estimates; the user sees the windows and the overage state |
| **I4** A card's flow | `project.db`; `terroir job` as sole writer of the lifecycle (§7.4, with `Awaiting delivery`); spec, investigation of defect cards (§7.9), implementation in a worktree, independent verifiers and the gate without stopping the user; the delivery screen and the plan's execution; dedup of proposed cards; [claims, dependencies, recovery and human coordination](card-coordination.md); board mapping through the pack; execution profiles (`.agentic/execution-profiles.json`), the per-card record of profile, cost and gate result, `terroir run --runtime --profile`, skills as neutral prompt files (runtimes design, part B) | Internal C01 to C07 plus AT-04, AT-05, AT-07, AT-08, AT-09, AT-14, AT-31, AT-38 | one card of each product line of the first Project goes from pick to delivery in session mode with only the delivery approval and genuine escalations |
| **I5** Control tower | `terroir tower`: Decisions, Work, Resources, Reports; the delivery screen, approved by presence as on the I2 page (a click alone releases nothing); deterministic action buttons; the success metrics of §2 (interventions per card, guard questions per session) and prompt statistics (UR-02); the profile report and its proposals (runtimes design, section 5.4) | AT-26 | the user runs a day of work from the tower |
| **I6** Knowledge and memory | References index, staleness check, memory-curator agent and consolidation skill, the subfolder warning, promotion proposals; partitions per Client (SEC-15) | AT-01 (restricted on the first Project), AT-02, AT-35 (once a second Client exists) | the first Project's two memory folders consolidated into one, with the user's approval of each change |
| **I7** Background mode | `terroir run` for system-started runs, exhaustion pause and resume, reminders; **only for a Client where every precondition of §7.1 holds** (J01 confirmed, K05 yes, admission in force, host-only builds answered) | AT-22, AT-24, AT-37 | J01 and K05 confirmed for one Client; one background run admitted, paused and resumed correctly |
| **I8** Annex A: investigation and selection | For Projects that enable discovery: investigation of findings (A.3) and the investigator agent; prioritisation (A.4) as proposals, provisional until A04, A05 | AT-03, AT-06, AT-21 | proposals shown in the tower |
| **I9** Annex A: outcome, telemetry, intelligence | For Projects that enable discovery and whose Client allows it: outcome measurement (A.5); telemetry and intelligence adapters (A.6) | AT-12, AT-13 | Definition of Done (§16, and A.8 where enabled) with the not-applicable list stated |

## Progress

One status row per increment. The journal, one dated entry per slice with its counts, is
`docs/progress-log.md`.

A plan's "roadmap Progress entry" (or "counts in the roadmap's Progress section") now means a dated entry in
`docs/progress-log.md`; the increment's row in the table below is updated once, in the release
pull request (decision P2-d, 2026-12-16, amended 2026-12-19).

| Increment | State | Left |
|---|---|---|
| I0 | **done** 2026-11-28 | known gaps, not blocking: a Linux host run, the native service in Windows Sandbox, macOS untested |
| I1 | **built** 2026-11-28; shadow on the first Project; v0.3.0 installed 2026-12-16 11:01:38 UTC; the audit's guard P0 done 2026-12-17 (not released; open spellings in `docs/known-gaps.md`); the repository's pre-commit hook covers PowerShell and every `git commit` spelling 2026-12-18 (audit P1, SEC-A09); the v0.3.1 release gate's new refusals cut from 2,133 to 8 on 2026-12-18 (two user rulings, one real catch, three replay artefacts, one `.reg` import read as a PATH write); the guard protects the `terroir` names before the rename 2026-12-18 (rename plan Task 1); v0.3.1 released and installed 2026-12-19 (about 09:19 UTC); calls judged by every Project they touch and `restricted_actions` held 2026-12-26 (audit SEC-A04, SPEC-01); the product renamed to terroir, with a migration for an installed `apdlc`, 2026-12-26 (rename plan Tasks 2 to 9), all in v0.4.0; v0.4.0 released and the user's install migrated to it 2026-12-26 (20:36:55 UTC); in v0.5.0: claims taken by compare-and-set (SEC-A05, CTRL-07), exact end-to-end verdicts on the published binary (TEST-07), shadow or enforce per registered Project (CTRL-06, D5), the kill switch applied when the Project of a call cannot be told, lifts and reads that no link or pipe diverts or holds, and the suite passing on a Mac, 2026-12-27 and 2026-12-28 | v0.5.0 tagged, released and installed; a shadow read from that install; then enforce, one Project first, the old guards retired, then the runtime-edge refactor (see I2) and the wall; after the refactor: the runtime layer and the Junie and Codex adapters (`docs/superpowers/plans/2026-12-16-runtimes.md`), each after its account and spike. Detail: `docs/progress-log.md` |
| I1.5 | planned, no implementation claimed | after I1 exit, complete [EV1 through EV5](evidence-verification.md) before I2 code. Preserve the existing I2 prerequisites below |
| I2 | wall slice designed 2026-12-09 (`docs/superpowers/specs/2026-12-09-wall-design.md`) | before its code, in this order: the hardening release (`docs/superpowers/specs/2026-12-09-guard-hardening-design.md`: access model, nonce door, app-tool table), enforce on, the runtime-edge refactor merged; then its plan, starting with three spikes (SQLite through the OS library under native AOT, a Windows Hello credential registered by the elevated process and used from the browser, whether auto and bypass modes answer the guard's ask) |
| I3 to I9 | not started | |

## Transitional mechanisms

What exists only for the time before a later increment, and when each goes.

| Mechanism | Why | Removal condition | Increment |
|---|---|---|---|
| Approval marker `CLAUDE_REMOTE_WRITE_OK=1` (`RemoteWritesRule.LegacyMarker`) | the only approval route until action IDs | the wall's action records approve every gated row (ADR 0006); the marker then refuses | I2 |
| Legacy claims folder (`ProjectConfig.LegacyClaimsDir`, `in_legacy`) | follows releases made by the Project's old `claims.ps1` | the Project no longer runs `claims.ps1` (its hooks call the service only) | when the first Project drops its old hooks |
| `claims.ps1` releases not mirrored in the service's claim store | the old script writes only its own folder | same as above | same |
| Shadow mode | compare ported rules with the old guards before refusing | the enforce decision, per Project (D5) | I1 exit |
| `TERROIR_PACKS` default | packs before Project configuration loaded | every registered Project names its packs | I2 |
| JSON stores (`control.json`, claim files, audit lines) | interim before SQLite (ADR 0004) | the SQLite move of D6 | per D6 |

## Open questions to settle before the increment that needs them

| Question | Needed by |
|---|---|
| K01 to K05 of the first Project's Client (AI policy, approval granularity, language rules, approvers, background mode); K02 stays `per-write` until the user confirms a plan approval meets that client's policy | I2 |
| A04, A05 (objectives, KPIs) of the first Project | I8, only if that Project enables Annex A (otherwise the user keeps picking cards) |
| G05, G06 (deployments) | none planned; stay FORBIDDEN |
| J02 (money budget) | I3 enforcement of money beyond the overage rule |
| J07 (model switching) | I3 (Constrained state prefers cheaper models only with approval meanwhile) |
| J01 automated use confirmed, and K05 per Client | I7 |
| Read-only board token (security finding) | I1 (until then, deny rules remain the control) |
| Graph store for the references index (§8.4): evaluate graphify (a Claude Code skill that builds a knowledge graph from code by syntax tree and from docs by LLM) against SQLite relation tables, in an ADR. If kept: it runs in the container, its output lives in the data root and not in the Project, its own `CLAUDE.md` section and PreToolUse hook are not installed (terroir owns the hook), LLM extraction is admitted through I3 (ECON-15) and needs consent on a client Project, and the package source is checked before pinning | I6 |
| Read scope (R1) and Client isolation (FR-033, SEC-15): reads are not scoped until then | trigger: a second Client registered; I2 or I6, whichever comes first |
