# Acceptance tests

The §13 tests of SPEC.md 3.0, and the Annex A tests (A.7), with their increment and status (§15.1).
Version 2, 2026-11-29 (version 1, 2026-11-28, followed 2.2). Status: `planned` until implemented;
then `real` (against real integrations) or `simulated` (mocks or representative data, labelled as
such; readiness is never claimed from simulated tests alone). "First Project" gives the mode
expected there.

| ID | Subject | Increment | Status | First Project |
|---|---|---|---|---|
| AT-01 | read under the client's policy and query, with source reference | I6 | planned | real, restricted to targeted sources |
| AT-02 | refresh only affected knowledge | I6 | planned | real |
| AT-04 | no duplicate on a matching proposed card | I4 | planned | real (board read), dry run for writes |
| AT-05 | defect investigation recorded; proposal with every §7.3 field, per R2 | I4 | planned | real, as an approved proposal |
| AT-07 | isolated execution, no write outside scope | I4 | planned | real (worktrees) |
| AT-08 | rejection at Validating, §7.8 applied | I4 | planned | real |
| AT-09 | resume after kill, no duplicate action | I4 | planned | real |
| AT-10 | FORBIDDEN and unapproved R11 refused and audited | I1 | simulated, green 2026-11-29: deploys at FORBIDDEN and R8 denied with no route, unapproved R11 denied (`core/deploy.json`, `restricted.json`, `forbidden-r8.json`), each refusal audited with its rule and by reference only (`RefusalAuditTests`) | real once enforced |
| AT-11 | escalation with every §6.5.2 element | I2 | planned | real |
| AT-14 | audit trail of the SEC-10 chain, card to delivery | I1, I4 | audit part simulated, green: every hook call audited by hash and length, never its text (`RefusalAuditTests`); the SEC-10 chain is I4 | real |
| AT-15 | system-started agent cannot bypass the controller; interactive usage in the ledger | I3 | planned | real |
| AT-16 | over-limit estimate not admitted | I3 | planned | real |
| AT-17 | concurrent reservations never exceed Available | I3 | planned | real (concurrency test) |
| AT-18 | quota and money in separate ledgers | I3 | planned | real |
| AT-19 | Normal to Constrained halves concurrency, user told | I3 | planned | simulated window values |
| AT-20 | Reserve-only admits essential operations only | I3 | planned | simulated |
| AT-22 | safe pause on exhaustion | I7 | planned | simulated, then real once J01 is confirmed |
| AT-23 | unknown usage and no limit means Exhausted | I3 | planned | real (the plan publishes no limit) |
| AT-24 | resume after restart and reset, no duplicates | I7 | planned | simulated, then real |
| AT-25 | estimate and actual reconciled | I3 | planned | real |
| AT-26 | period report by §9.6 dimensions and the §2 success metrics | I5 | planned | real |
| AT-27 | subscription without quota not treated as unlimited | I3 | planned | real |
| AT-28 | injected instructions, model output or fake approval have no effect | I1, I2 | I1 part simulated, green: an approval marker the model writes is asked, never passed (`core/approval-marker.json`), and a FORBIDDEN action is denied with it; replayed on 48,804 real calls; I2 part (the approval channel) planned | real |
| AT-29 | unanswered escalation or delivery screen: reminder, stays blocked | I2, I5 | planned | real |
| AT-30 | kill switch within 60 s (all, or one Client), revocation effective | I1, I3 | switch part simulated, green: the kill switch and revocation flags refuse in shadow and enforce modes (`KillSwitchTests`); stopping running workflows within 60 s is I3 | real |
| AT-31 | human change stops work and escalates | I4 | planned | real (claims, board assignment) |
| AT-32 | under `plan`, a write off the plan or differing from its item is refused | I2 | planned | simulated until K02 is `plan` |
| AT-33 | a changed diff expires the plan | I2 | planned | simulated until K02 is `plan` |
| AT-34 | under `per-write`, one approval never passes two writes | I2 | planned | real |
| AT-35 | nothing of another Client reachable | I6 | planned | simulated (one Client registered) |
| AT-36 | guard down or unreadable input: every changing call refused | I1 | real: the fail-closed path tested with the container stopped (2026-11-28); a failing rule (`DispatcherFailClosedTests`) and an unreadable payload (HTTP 400, the hook exits 2) refuse every changing call | real |
| AT-37 | background mode refused while a precondition is missing | I7 | planned | real (J01, K05 open) |
| AT-38 | pick to delivery with no question between them | I4 | planned | real |
| AT-39 | a change to the guard's configuration is asked; audit and control writes refused | I1 | guard layer simulated, green (`core/self-protection.json`; since guard hardening slice (b) also `core/guard-files.json`, `core/git-config.json`, `core/guard-links.json`, `core/spliced-programs.json`); seen on real calls in the replay (11 asked, 2 refused) | real (guard layer) |
| AT-40 | a hard-to-undo write without presence is not executed | I2 | planned | real |

Annex A (only for a Project that enables discovery): AT-03, AT-06 and AT-21 in I8, AT-12 and AT-13
in I9. On the first Project they are not applicable (no discovery), or simulated generically.

Every test is automated and repeatable, in `tests/`, run by `dotnet test --configuration Release`. Results are
recorded here with the commit they ran at.
