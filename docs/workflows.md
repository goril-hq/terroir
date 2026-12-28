# Workflows

A card's flow and lifecycle (SPEC.md §7), escalation and approval (§6.5, §6.6), exhaustion (§9.5),
and the Annex A workflows, as the first implementation runs them. Version 2, 2026-11-29, for spec
3.0 (version 1, 2026-11-28, followed 2.2).

## 1. A card's flow (§7.1)

1. The user picks a card (R5). `/task` records the work item, or loads it for an existing board
   card (`Ready`).
2. Without stopping the user: the spec-writer agent writes `spec.md` (scope, checkable criteria); for
   a defect card, the investigator agent runs §7.9 first; the implementer works in the item's
   worktree; the independent verifiers and the Project's checks run; the gate is recorded.
3. The flow stops only on an escalation trigger (§6.5.1) or a question of the guard (§6.4 item 4).
   A failed gate with an attempt left (§7.8) goes back to implementation silently.
4. The gate passed, the session records the delivery plan (`terroir plan propose`) and shows the
   delivery screen: diff summary, criteria with evidence, verifiers' verdicts, the plan.
5. On approval, the plan is executed write by write; the item becomes `Delivered`.

Session mode only on the first Project: one card per session, on the user's PC. Background mode
(`terroir run`, I7) waits for J01, K05, admission and host-only builds (§7.1).

## 2. Work-item state machine (§7.4)

`terroir job` is the only writer of `work_item.state`; it refuses a transition not listed here and
records each one with its trigger and actor (insert-only).

| From | To | Trigger | Actor |
|---|---|---|---|
| (none) | Discovered | a request or proposal is recorded (`/task`, `/found`) | session |
| (none) | Ready | the user picks an existing board card that meets §7.3 | session |
| Discovered | Investigating | a defect card's investigation starts (§7.9) | session |
| Discovered, Investigating | Proposed | the card to publish is ready (R2) | session |
| Investigating | Rejected | not a defect, or not actionable (reason), after escalation | session or user |
| Proposed | Ready | §7.3 fields complete, the board item exists (approved action R2), the user picked it (R5) | `terroir` after approval |
| Ready | In Progress | eligibility §7.5 holds, a worktree is claimed, admission granted where it applies | session via `terroir` |
| In Progress | Validating | the implementer finishes a round | session |
| Validating | In Progress | gate fails and a recovery attempt remains (§7.8) | `terroir` |
| Validating | Awaiting delivery | gate passed (§7.7); delivery plan recorded and shown | `terroir` |
| Awaiting delivery | Delivered | the approved plan executed up to the delivery boundary | `terroir` after approval |
| Awaiting delivery | In Progress | the user refuses the delivery, or the diff must change (the plan expires) | user or session |
| any non-terminal | Blocked, Escalated, Resource-blocked | dependency, escalation trigger, resources | `terroir` |
| Blocked, Escalated, Resource-blocked | previous state | resumption | `terroir` |
| any non-terminal | Rejected, Abandoned | reason mandatory | session or user |

Board mapping comes from each Project's `project.json` (`state_mapping`, C08); the pack writes board
states only as approved actions or plan items.

### Skills to states (first Project)

| Skill | States it moves |
|---|---|
| `/task` | records or loads the item; Discovered, or Ready for an existing board card |
| `/investigate`, `/debug` | Investigating, then Proposed or Rejected (via escalation) |
| `/found` | Discovered to Proposed (a sheet proposal) |
| `/work-item start` | Ready to In Progress (with the sheet row that moves the card to Active) |
| `/implement` | stays In Progress; writes `build.md` |
| `/review` | In Progress to Validating; starts the independent verifiers |
| `/release` | Validating to Awaiting delivery (plan and screen), then Delivered after the approved writes, or back to In Progress |

## 3. Verification gate (§7.7, G08)

Recorded by `terroir gate` before `Validating` can end: every criterion with evidence and the tier
that proves it; the Project's check command passed (first Project: `suite.ps1` for line HMI, the
simulation run for line PP); static checks; the independent verifiers' verdicts; diff within scope;
rollback note when the boundary includes a merge or a check-in. A failure records the evidence and
applies §7.8.

## 4. Escalation, approval and delivery plans (§6.5, §6.6)

An escalation is a record with every §6.5.2 field, shown in the tower and in the session; the item
moves to `Escalated`. An approval (ADR 0006, amended by the decision log of 2026-11-29 and
2026-12-09) refers to an action ID, an escalation ID, or, under granularity `plan` only, a delivery
plan ID.

An action or a plan is approved by the user's presence (Windows Hello first) on its page, served by
the service on the loopback port. A chat message, or a click without presence, releases no write; the
answer to an escalation may come through chat, and releases none either. The service, not the session,
then runs the write. Under `plan`, it runs each item of the approved, unexpired plan when the session
asks for it; under `per-write` (the first Project's Client), each item it runs is approved as its own
action. Pushes stay with the session: the dispatcher passes a push that matches an item of an approved
plan exactly, and asks for any other in Claude Code's own prompt. An action not approved in 24 h
expires; a plan expires when the diff changes, when every item has run, or after 24 h. All of this is
designed (I2, `docs/superpowers/specs/2026-12-09-wall-design.md`); what holds until then is in
`docs/security-and-autonomy.md`, section 3.

No reminder before the full tower exists (I5); afterwards the tower highlights escalations and delivery screens
older than the Project's reminder delay (H08). Silence never approves.

## 5. Exhaustion (§9.5)

When admission refuses for a resource: new non-essential operations stop, state is persisted, no
retry of the blocked operation, the reason is shown in the tower, and work resumes when the window
resets (known reset time) or a check finds capacity. Interactive sessions are not stopped; the tower
and the SessionStart rule tell the user the budget state.

## 6. Annex A workflows (only for a Project that enables discovery)

- **Investigation of findings (A.3).** The investigator agent runs the validation, context, search,
  explanation, evidence, classification and estimation steps and writes `investigation.md`; the
  session decides (update, propose, Investigation card, monitor, dismiss), records and acts within
  policy. Adds the states `Monitoring` (from and back to `Investigating`, or to `Rejected`) and
  `Deferred`.
- **Selection (A.4).** While A04 and A05 are unanswered, priorities are `provisional` and the
  pipeline only proposes: eligible items ordered by class then `ValueRatio`, the budget-state
  filter applied, the list shown in the tower; the user chooses (R5 at APPROVAL). `Deferred` with
  its reason when the value does not justify the cost.
- **Outcome (A.5).** `Delivered` to `Outcome Verified` when the window ends and a result is recorded.

None of these runs on the first Project.
