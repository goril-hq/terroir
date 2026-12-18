# Audit Remediation: Master Plan (P0 to P3)

**Status:** in progress

> **For agentic workers:** this is the index. Execute the priority plans below in order, task by task,
> with superpowers:subagent-driven-development or superpowers:executing-plans. Each plan says which of
> its tasks ship together in one pull request.

**Goal:** close every finding of the 2026-12-16 technical audit (78 findings), safest first: the guard
holds against a bypassing session (P0), no control is silent (P1), the system explains itself and the
process proves it (P2), the structure is ready to grow (P3).

**Architecture:** no rewrite. Two stances change: (1) **resolve or refuse**: a program word the guard
cannot read as a literal is refused, not guessed; (2) **no silent no-op**: a configured control that
cannot act says so. The rest is targeted fixes, tests, CI gates and documentation.

**Tech Stack:** C# / .NET 11 native AOT, xunit 2.9, JSON vectors (`apdlc-vectors/1`), GitHub Actions.

**Spec:** the audit, `audit/2026-12-16/` (findings in `04-detailed-findings.md`, priorities in
`09-remediation-roadmap.md`, target in `10-architecture-and-documentation-recommendations.md`), read with
SPEC.md 3.0, the ADRs and `docs/decision-log.md`.

## The plans

| Priority | Plan | Tasks | Pull requests | Starts when |
|---|---|---|---|---|
| Prerequisite | (none) SEC-A12: the user installs .NET SDK 11.0.101 | | | now |
| **P0** | [2026-12-16-guard-p0.md](2026-12-16-guard-p0.md): bypasses, nesting crash, kill switch fail-open | 7 | 1 (`fix/guard-p0`) | SDK installed; D1 |
| **P1** | [2026-12-16-audit-p1.md](2026-12-16-audit-p1.md): silent controls, atomic claims, end-to-end CI, concurrency, per-Project mode, pre-commit hook, architecture.md | 12 | 6 | P0 merged; D2 to D5 |
| **P2** | [2026-12-16-audit-p2-code.md](2026-12-16-audit-p2-code.md): one read per call, regex cache, policy cache, audit content, claims redaction, tool table, terminal shells, reader differential, hook deadline | 14 | 5 | enforce, the runtime-edge refactor and the runtimes plan's phase B merged; re-planned on `ToolCall` first (decision R1) |
| **P2** | [2026-12-16-audit-p2-process-docs.md](2026-12-16-audit-p2-process-docs.md): honest skips, timing medians, doc tests, release gate and signing, scheduled mutations, status register, documentation sync | 20 | 9 | two PRs now (`test/honest-skips`, `docs/audit-sync`); the rest after P0/P1/P2 code as each task says; P2-a to P2-e |
| **CISO track** | [2026-12-16-ciso-assurance.md](2026-12-16-ciso-assurance.md), design [2026-12-16-ciso-assurance-design.md](../specs/2026-12-16-ciso-assurance-design.md) (approved 2026-12-16): per-Project audit chain, incidents and stopped attempts, evidence bundle, Typst report signed by the operator, CISO-approved policy, onboarding pack | see plan | see plan | P0 merged; phase 3 gating after I2 |
| **P3** | [2026-12-16-audit-p3.md](2026-12-16-audit-p3.md): lock files, coverage, backup tests, configuration path, file splits, pack as one unit, analyzer split, fuzzing, shared command reader, install scripts, generated regexes, SQLite | 30 | 20 | P2 code's reader differential green; D6; SQLite last |

Every finding of the audit is closed by at least one task of these plans, except SEC-A12 (the user's
install, above) and TEST-15 (strengths, no action). Each plan ends with a Coverage table (ID to task).

## Global Constraints

- Every rule change follows `.claude/skills/rule-slice/SKILL.md`: vectors that fail first, the rule,
  3 to 7 mutations, counts recorded in `docs/progress-log.md`.
- Where a plan says "roadmap Progress entry" (or "counts in the roadmap's Progress section"), it now means a
  dated entry in `docs/progress-log.md` plus an update of the increment's row in the roadmap table
  (decision P2-d, 2026-12-16).
- `dotnet test --configuration Release` passes with warnings as errors; then `dotnet build-server shutdown`.
- Before every commit: the private-name check against every registered Project, then
  `bash .github/scripts/hygiene.sh` (the pre-commit hook enforces both).
- No em dash (U+2014) anywhere; English; absolute dates; generic examples (`someone`, `example`).
- Conventional Commits, staged by named paths, no Claude signature; commits, pushes, pull requests and
  any CI run that needs a push only on the user's word. Branch `type/subject`, squash merge on green CI
  (`/pr-flow`).
- A design decision is a new row in `docs/decision-log.md`; accepted ADRs are not edited.
- Do not build, restart or replace the running `apdlc` service; a fix reaches it with the next release
  the user installs.
- Hand-made worktrees live in `%TEMP%\wt\agentic-pdlc\<name>`, one per branch.

## Review Focus (across plans)

- A rule that refuses more must not refuse ordinary reads: every tightening adds pass vectors.
- Shadow mode blocks nothing except the kill switch: every new deny path is checked in shadow.
- In-process and whole-service verdicts agree (P1 Task 7 makes this exact for every vector kind).
- PowerShell 5.1 and 7 differ: PowerShell vectors name the one they assume.
- `VectorFileTests.ExpectedCounts` and the roadmap counts move together; a count that drops is a lost vector.

## Decisions needed from the user

**All answered by the user on 2026-12-16 ("your picks")**, recorded in `docs/decision-log.md`. Where the answer differs from the "Recommended" column below, the answer wins; each affected plan lists it under "Decisions answered" before its Global Constraints.

| ID | Answer (2026-12-16) |
|---|---|
| D1 | **Refuse** an unresolved `& $var` for calls that can change something; the refusal tells the agent to run the locator first and call the literal path (option b). |
| D2 | Yes, the list feeds R11, **only to tighten**; an unknown action name is a configuration error. The P1 action vocabulary is approved. |
| D3 | Recommended option, in the **narrow reading**: refuse only when a target lies under a registered Project whose configuration cannot be read. |
| D4 | Recommended option **simplified**: `apdlc secret set NAME` (value read from stdin, stored hashed); no per-Project list of names for now. |
| D5 | Per Project, as recommended. |
| D6 | Corrected: after I2 (see the row below). |
| P2-a | Local signing with the operator's key, plus an SBOM (see the row below). |
| P2-b | Stryker.NET, limited to `Rules/` and `Shell/`, weekly with a time cap; if it fails on .NET 11, **no custom runner**: keep the per-slice mutations and record their counts as data. |
| P2-c | **Keep the order rows were written in**; fix only the broken row (option b). |
| P2-d | **Move the slice journal to one file, `docs/progress-log.md`**; the roadmap keeps a status table; CLAUDE.md and the rule-slice skill point to the new file. |
| P2-e | **No schedule**: each hook event comes back with the first rule that needs it. |
| P2-f | **CI only**: the status register check runs in CI, not in the pre-commit hook. |

The table below keeps the options as they were offered.

| ID | Question | Recommended | Alternative | Needed by |
|---|---|---|---|---|
| D1 | `& $var` holding a command's output passes by decision (2026-11-28, vswhere). Keep it? | Keep, but resolve what can be read statically (`Get-Command <literal>`, `gcm`, `.Source/.Path`, literal concatenations); record the rest as a residual | Refuse every unresolved `& $var` for changing calls | P0 Task 3 |
| D2 | G07 / `restricted_actions` feeds R11? | Yes, on top of the fixed set; the action vocabulary in P1 Task 3 (`push`, `pull_request`, `board_write`, `check_in`, `merge`, `history_rewrite`, `deploy`, `local_commit`) needs the user's approval | R11 stays fixed; remove the template key | P1 Task 3 |
| D3 | A changing call outside the Project tree (temp-folder worktrees) | Find the Project through the worktree's `.git` file and `git -C` / file targets; refuse **only** when a target lies under a registered root whose configuration cannot be found (narrow reading, so calls outside every Project are not blocked) | Core rules only, documented | P1 Task 2 |
| D4 | Secret values for the leak rule | Per-Project secret names; values registered through the nonce door, stored hashed (SHA-256, linear prefilter) | Environment source; doctor fails when empty | P1 Task 1 |
| D5 | Shadow or enforce per Project? | `projectModes` in `service.json`, global default | One switch | P1 Task 9 |
| D6 | When do the interim stores move to SQLite (ADR 0004)? | **Corrected 2026-12-16:** SQLite already starts with I2 (decision log 2026-12-09); the interim stores move into its databases in the first release after I2's SQLite foundation, under `clients/<client-id>/projects/<project-id>/`, keeping the CISO audit chain | Another release | P3 Task 22 |
| P2-a | Signing the release sums | **Decided 2026-12-16 (CISO design):** signed locally with the operator's SSH key, plus a CycloneDX SBOM; releases are drafts until signed | (not chosen: a repository secret, cosign keyless) | P2 process Task 7 |
| P2-b | Mutation runner | Stryker.NET if it works on .NET 11 (checked first), else the scripted runner | Scripted runner only | P2 process Task 9 |
| P2-c | Decision log out of date order | Move rows into date order | Leave order, fix only the broken row | P2 process Task 11 |
| P2-d | Where the slice journal lives | Keep it in the roadmap | Move it to its own file | P2 process Task 13 |
| P2-e | Hook events reduced from seven to three | Record by increment: UserPromptSubmit I2, SubagentStop and SessionStart I3, Stop not planned | Another schedule | P2 process Task 11 |
| P2-f | Status register enforced on every pull request (pre-commit check 7) | Yes | CI only | P2 process Task 15 |

Decisions the plans take themselves, to be recorded in the decision log when their task lands (the user
may overrule them at review): `set_by` comes from the transport, not from `--by` (P2 code Task 6);
WebFetch and WebSearch count as egress on every path (P2 code Task 8); the shim keeps refusing every
call when the service is down (P2 code Task 13); `control.json` is still written beside `system.db`
for one release so a rolled-back binary sees the kill switch (P3 Task 24).

## Audit corrections found while planning

- **SEC-A07** is mostly wrong: Monitor requires Git Bash on Windows, so judging it as bash is right. The
  real gap is the terminal tool (`run_in_terminal`), which types into the user's shell (PowerShell on
  Windows) and is judged as bash by the remote-write path. P2 code Task 9 judges terminal tools in both
  shells, stricter verdict wins.
- **CTRL-08**: Kestrel's default request body cap (about 28.6 MiB) already applies to the hook route; P0
  sets an explicit 8 MiB limit and P2 code adds the server deadline.
- **More bypasses** found while writing P0 (added to its Task 1): a bash `alias g=git` on its own line,
  `& (gcm git) push`, and `$g = (Get-Command git).Source; & $g push`. Bash functions, `$(echo git)`,
  `Invoke-Expression` and script blocks were already denied.
- **DOC-04**: "not installed" in the roadmap sits in a dated journal entry, so it is history, not stale.

## Several runtimes (PR #61) and the order (decided 2026-12-16)

The runtimes design (`../specs/2026-12-16-runtimes-and-task-fitted-usage-design.md`, plan
`2026-12-16-runtimes.md`) builds on the **runtime-edge refactor** (`2026-11-30-runtime-edge.md`),
which replaces `HookPayload` with a neutral `ToolCall` (`CallKind`, `ClaudeCode` adapter). The
decided order of the project is hardening, enforce, the runtime-edge refactor, then I2 code. Answers
of the user (2026-12-16, "your picks"):

| ID | Decision |
|---|---|
| R1 | **Order:** P0 and P1, then enforce, then the runtime-edge refactor and the runtimes plan's phase B, then **P2 code, re-planned on `ToolCall`**, and the CISO phases after phase 1. P2 process and P3 are not affected beyond names. |
| R2 | **A CISO-approved raise applies only to runtimes at level `full`**, unless the CISO's approval names a `guarded` runtime; the track record is kept per row and per runtime. |
| R3 | **`runtimes` in `project.json` is pinned like the matrix rows:** adding a runtime or a provider, or lowering `min_level`, is a loosening (presence approval through `policy.pin` from I2; detected as an unapproved policy before that); on a CISO-gated Project it also needs a recorded CISO approval. |
| R4 | **The CISO chain owns the audit line format:** it carries `runtime` (default `claude-code`), `model` and `provider` from its phase 1; the runtimes plan's Task 5 and P2 code's Task 4 fill those fields and add theirs to that format, not a second one. |
| R5 | **The rename to terroir** (`2026-12-16-rename-terroir.md`) fits R1 as: P0, then P1, then v0.3.1 with the rename's Task 1 (the guard learns the `terroir` names) and the release gate fixes, then the rename (v0.4.0) as one window with no other branch open, then enforce, then the runtime-edge refactor, runtimes phase B, P2 code, the CISO track and P3, all written in the new names (`Terroir.*`, `terroir`). The rename before enforce is the user's change of 2026-12-18 (decision log); this row first put enforce first. Plans written before the rename keep their `Apdlc` paths; whoever executes them after it reads them through the rename plan's name map. |
| R6 | **Two layers** (user, 2026-12-17; design `docs/superpowers/specs/2026-12-17-capability-boundary-design.md`, draft for approval): the guard's rules are the intent layer, judged by false blocks; the capability boundary (the wall, a separate agent identity, egress control) is what holds against a bypassing session. **P0 stops after Task 4c**: later bypasses and Tasks 4d, 4e go to `docs/known-gaps.md`; P0 still does Tasks 5, 5b, 6, 7. Enforce is judged by false blocks per Project. A spike on the agent identity (separate OS account or container) runs before I2's code; I2 is extended with it. The shared command reader (P2 code ARCH-01, P3) aims at false blocks, not completeness. The CISO track states each row's enforcing layer, and only `boundary` rows can go above APPROVAL. |

What it changes in the plans:

- **P2 code:** Task 8 (one table of tool effects) is mostly done by the refactor's `CallKind`; what remains is WebFetch and WebSearch counted as egress. Task 9 (terminal tools in both shells) becomes a change to the Claude Code adapter's shell mapping, and each adapter states its shell. Task 1 (one read per call) is mostly done by `ToolCall`; what remains is checking that the caches hit. Tasks 4 and 12 are written against `ToolCall` and the route per runtime. The plan is re-planned when phase B has merged.
- **P3:** ARCH-04 (tool tables) is closed by the refactor.
- **P1 Task 8:** the end-to-end script takes `--runtime` (default `claude-code`), so the runtimes plan's conformance harness (Task 7) reuses it.
- **P0:** the 8 MiB body limit and the nesting pre-check must also hold on `/hook/{runtime}/{event}`; the runtimes plan's Task 5 tests it.
- **CISO track:** the approved policy includes `runtimes`; the track record, the raise requests and the report are per runtime; each runtime's gaps are stated as limits (design section 7.2).

## Sequencing hazards

- Uncommitted work in the main checkout (an em dash documents branch, as of 2026-12-16: `CLAUDE.md`,
  `.claude/hooks/pre-commit-check.sh`, `.github/scripts/hygiene.sh`, `docs/decision-log.md`,
  `docs/development.md`, `docs/requirements.md`, `CoreRules.cs`, `GuardVectorTests.cs`,
  `VectorFileTests.cs`, `tests/vectors/README.md`, `written-text.json`, `em-dash-documents.json`)
  overlaps P0 Task 1, P1 Tasks 7 and 10, P2 code Task 9 and most P2 process documentation tasks: start
  any task that touches one of those files from `master` after that branch merges.
- P2 code rebases on P1's `HealthResponse`, `/control`, hook route and claim store signatures.
- P3's analyzer split and shared reader start only once P2 code's `ReaderDifferentialTests` is green.
- CI runs that need a push (P1 Task 8 runner check, P2 process Tasks 2 and 10, P3's macOS spike) wait
  for the user's word; Task 10's monthly mutation run costs up to 360 Actions minutes.

## Done

All plans merged, a short follow-up audit of the same scope against the new HEAD, and the decision to
switch from shadow to enforce taken on that evidence (after P0 at the earliest, P1 recommended).
