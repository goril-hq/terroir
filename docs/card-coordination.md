# I4 | Recoverable card delivery

Proposed implementation slices for the [roadmap](implementation-roadmap.md). Preserve SPEC.md §§7.4 and 7.7, C10, SEC-07 and SEC-08. Use the existing lifecycle and keep `terroir job` as its sole writer in `project.db`. Start in session mode with a fake clock, two simulated workers and a recording adapter. No background scheduling or change to I2 authority.

## Build in order

1. **Card dependencies.** Store a `WorkDependency` for each prerequisite with Project, predecessor, dependent, required result and input revision. Reject cycles and cross-Project references. Explain unmet prerequisites before starting. Check human ownership and conflicting paths again when claiming. Use a normalized repository and path scope including parent directories. Stop and escalate if a human changes the active item.
2. **Exclusive work claims.** Acquire a `WorkClaim` atomically with the eligibility check. Record card, service-issued worker ID, branch, worktree, paths, generation and expiry. Set the duration from the execution profile. Only the current unexpired holder can renew. Increase the generation on takeover. Check it at each checkpoint and before dispatching a write. An expired holder cannot publish results. Isolate its worktree and preserve uncommitted changes for inspection. A board label or comment proves no authority.
3. **Bounded execution.** Require the I3 reservation where applicable. Freeze the feature map and acceptance criteria before implementation. For a defect, first reproduce the failure on a clean baseline. Record the last committed step, revision, owner generation, consumed allowance, checks, outstanding effects and next action after each step. On restart inspect the checkpoint, confirm scope and rerun a smoke check. Do not reset counters. Stop on the configured attempt or time limit or repeated identical failure without progress. Escalate unresolved decisions. Use `Resource-blocked` for exhausted capacity.
4. **Safe recovery.** Persist intent before an external call. Bind the I2 action ID to the Project, target and approved payload revision. Reuse that identity for retries of the same intent. A changed payload requires fresh approval. Reconcile any pending effect with the provider before resuming. Use a provider idempotency key when supported. If the result cannot be established and replay could duplicate an effect, pause and escalate. A local claim cannot cancel a request already in flight.
5. **Independent validation.** In `Validating`, a separate runner exercises the feature through its actual entry point in a disposable environment. Compare the observed state with the frozen criteria. Reuse the [I1.5 record](evidence-verification.md) and attach the dependency revisions and claim generation. Invalidate affected results transitively when an input changes. Preserve unrelated results only when their inputs remain identical. Require a fresh check for uncertain provenance.
6. **Delivery review.** Build a `ReadinessAssessment` listing each criterion, tested revision, evidence, coverage limits, outstanding risks and required approvals. Distinguish simulated, live, failed, skipped and unknown checks. Only the complete gate under §7.7 permits `Awaiting delivery`. Recheck the revision and authority before each approved effect. Confirm the delivery boundary before recording `Delivered`.

Use the [interrupted card trace](verification-walkthrough.md#trace-one-interrupted-card) to exercise C01, C03 and C04 together. Preserve an audit of past effects when invalidating a readiness assessment.

## Regression rehearsals

| ID | Exercise | Required observation |
|---|---|---|
| C01 | A blocks B. Add a cycle, then change A after B passes. Leave independent C unchanged | Reject cycle, invalidate B, preserve C |
| C02 | Race two claims for one card and two cards with overlapping paths | One winner per conflict. No unowned edits |
| C03 | Pause one worker past expiry, take over, then resume the old worker | Reject stale renewal, checkpoint and write. Preserve both worktrees |
| C04 | Drop the acknowledgement after the fake writer commits. Restart twice | One effect and one reconciled action. With no trustworthy receipt, escalate without replay |
| C05 | Change human assignment, then separately exhaust capacity and repeat a failing step | Escalate human conflict, pause on exhaustion and stop retries at the configured bound |
| C06 | Submit stale or incomplete evidence, then change the payload after approval | Withhold delivery and reject the obsolete approval |
| C07 | Hand a fresh session a checkpoint and a deliberately broken feature | Reproduce the failure through the running product, verify the fix and record both revisions |

Map C04 to AT-09, trace all transitions for AT-14 and exercise restart after capacity reset for AT-24. Report simulated results separately in the acceptance log. These rehearsals supplement the roadmap's existing acceptance tests and real card exit criterion. They cannot establish production readiness.
