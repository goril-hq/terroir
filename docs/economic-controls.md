# Economic controls

Resource inventory, limits, reserves, budget-state thresholds and the admission design (SPEC.md 3.0
§15.1, §9); shadow prices only for Projects that enable Annex A. Version 2, 2026-11-29 (version 1,
2026-11-28, followed 2.2). Every figure marked *estimate* is one (§1.2). The resources are the
operator's (`operator.json`, J01 to J08); a Project's `economic-policy.json` only narrows them.

## 1. Resource inventory (first account)

One account serves every Project on this PC. Its resources are recorded once in `system.db`; each
Project's `economic-policy.json` sets its own limits within them.

| Resource | Type | Limit known? | Usage source | Notes |
|---|---|---|---|---|
| Claude Team seat, 5-hour window | quota | no (not published for the tier) | local accounting (ccusage) | tier `default_claude_max_5x` |
| Claude Team seat, weekly window | quota | no | local accounting | |
| Codex (OpenAI), once a Project approves it | quota or money: a ChatGPT plan or a metered OpenAI key | no | to be found by the Codex spike (its session logs, design section 7) | ADR 0013; no account yet; its own resource in `system.db` (I3) |
| Junie (JetBrains AI), once a Project approves it | quota: JetBrains AI quota (Junie Lite free with a JetBrains account) | no | to be found by the Junie spike (`/stats` or what JetBrains AI reports, design section 7) | ADR 0013; no account yet; its own resource in `system.db` (I3) |
| Overage (extra usage) | money | yes: **0 without the user's word** (proposal) | local accounting, priced at API rates as an *estimate* | billed to the organisation |
| Writer sessions | local compute | yes: 2 per PC | claims | G10 of the first Project |
| Builds and test runs | local compute | yes: one per checkout | process list | |
| Free disk on the work drive | local compute | floor: 10 GB (*proposal*) | drive query | 31 GB free on 2026-11-28 |

ECON-05: an unknown quota limit is replaced by a **conservative configured limit**. Until the first
week of local accounting gives a baseline, unattended work treats both windows as `Exhausted`
(nothing unattended runs anyway before J01 is confirmed).

Each agent runtime's quota is its own resource (ADR 0013; design
`docs/superpowers/specs/2026-12-16-runtimes-and-task-fitted-usage-design.md`, section 4.7). I3
imports usage per runtime: Claude Code through ccusage, Codex and Junie from the sources their
spikes find. Where a runtime gives no usage, its runs count as `unknown` and ECON-05 applies.

## 2. Limits and reserves

| Item | Default | Source |
|---|---|---|
| Reserve per resource | 15 % of the window | J05 |
| Warn threshold | 25 % available | §9.4 |
| Contingency on estimates | +50 % | ECON-07 |
| Overage | 0 without approval | J02 (default zero overage) |
| Concurrent paid operations | 2 | J04 proposal, G10 |
| Budget per period (money) | not set | J02 open: no autonomous paid operation until set |

## 3. Budget states (§9.4)

Computed per resource; an operation takes the most restrictive state of the resources it uses.

| State | Behaviour in this implementation |
|---|---|
| Normal | admit eligible work |
| Constrained | halve concurrency; prefer Sonnet or Haiku where the contract allows (R12); warn in the tower and at session start; under Annex A, raise the minimum value ratio to 2.0 and slow scheduled research |
| Reserve-only | admit essential operations only (§3: recovery, essential checks, security incidents, critical production failures); the tower shows the reset time |
| Exhausted | admit nothing that uses the resource; deterministic work continues; resume at reset |

Overage is a separate money resource: reaching its limit (0) makes it `Exhausted`, so the system
never runs into overage by itself; an interactive session that would is warned by the SessionStart
and Stop rules.

## 4. Shadow prices (Annex A, A.4)

Needed only by a Project that enables Annex A, to compare value and cost.

The quota windows need a price per unit to compare value and cost. The default (plan price divided by
plan quota) cannot be computed: the quota is not published. **Proposal**: express quota in API-rate
dollar equivalents (what ccusage reports) and leave the shadow price at 1 equivalent unit per unit
until the user sets one (`PROPOSE_CONFIRM`).

## 5. Admission design

ADR 0007. Launch points: the Agent and Workflow tools (dispatcher), `terroir run` (headless), schedules
(none yet). `terroir admit` computes `Available_r = Remaining_r - Reserve_r - Committed_r` for every
resource the operation uses and inserts all reservations in one transaction, or refuses with the
state and the resource. `terroir release` records the actual usage and reconciles it with the
estimate (ECON-10); while transcripts lag, the larger of the two counts. Interactive sessions are
imported as usage records and lower `Remaining_r` like any other use (ECON-01).

## 6. Cost attribution and reports (§9.6)

Every system launch carries its job and run IDs; usage import attributes by session and run.
Interactive work done in a work item's worktree is attributed to that item; the rest is
"interactive, unattributed". Reports in the tower by provider, model, Client, Project, agent role and
card type, with consumption, remaining capacity, resource-blocked work and the success metrics of
SPEC.md §2 (under Annex A, also by objective, with deferred work and delivered value).

## 7. Execution profiles (I4, I5)

How much AI a piece of work gets (design
`docs/superpowers/specs/2026-12-16-runtimes-and-task-fitted-usage-design.md`, part B, section 5).
A Project's `.agentic/execution-profiles.json`, a guard file the user approves, maps a work class
(card type and size class `S`, `M` or `L`, the size an estimate) to a profile: runtime, model,
effort, maximum parallel agents and verification depth, never below the Project's minimum gate
(ECON-11), with `cheaper` and `stronger` neighbours set by hand. A profile naming a runtime,
provider or model the Project does not approve makes the file fail to load. Each card records its
work class, the profile proposed and used, usage per resource, estimated against actual, the gate
result at first submission, fix rounds, escalations and the delivery outcome (I4). The tower's
report proposes changes and never applies them (I5; R12, ECON-12); under `Constrained` the
`cheaper` neighbour is proposed, never taken silently (section 3 above).

The user chose the approach (a profile table they approve, proposals only, cost per accepted card
with the first-pass rate held). The values below, the neighbours set by hand and the comparison
within one resource are AI (design), the user to confirm (design section 9).

| Item | Default | Source |
|---|---|---|
| Report period | monthly (config) | design section 5.4; AI (design), the user to confirm |
| Fewest accepted cards in a cell before any proposal | 5 (config) | design section 5.4; AI (design), the user to confirm |
| Largest drop of the first-pass rate from its baseline that still counts as quality held | 5 points (config) | design section 5.5; AI (design), the user to confirm |
| First-pass threshold for a `cheaper` proposal, fix-round and escalation thresholds for a `stronger` one | not set yet (config), stated here when I5 is planned | design section 5.4 |

A proposal compares costs within one resource only (one runtime's quota; AI (design), the user to
confirm); across resources the report shows API-rate equivalents labelled as estimates and proposes
nothing from them. Success per
period and Project: cost per accepted card goes down, the first-pass rate does not drop by more
than the points above, and escalations per card do not rise; a cost drop with more fix rounds is
reported as a regression, not a saving (design section 5.5).
