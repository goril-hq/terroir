# I1.5 | Evidence and independent verification

Planned internal increment in the [roadmap](implementation-roadmap.md). Start after I1 exit. Keep existing hardening, enforcement and runtime refactor prerequisites for I2. No change to SPEC.md, policy, approvals, hook responses or service installation. This increment proves local verification on synthetic cases. Live observation and card delivery remain separate work.

## Contract

Before execution the verifier reads a reviewed case with a version, Project ID, case ID, allowed targets, expected policy decision, expected adapter behavior and expected final state. Freeze this input outside the builder's writable area. Give the builder the task, never the answer key. A trusted local runner owns the temporary workspace snapshots, fake adapter journal and result.

Keep four facts separate in a versioned result.

| Fact | Source | Minimum fields |
|---|---|---|
| Identity | Runner | Project, run, attempt, call, case revision, tested revision |
| Recommendation | Audit | Policy revision, mode, rule IDs, allow/ask/deny |
| Disposition | Adapter journal | Executed, blocked, pending or unknown, plus errors |
| Effect | Independent observer | Before and after state references, write count, unexpected targets, completeness |

Use opaque scoped IDs. Keep raw inputs, paths, transcripts and contents out of summaries. Discard temporary fixtures after inspection. Retain sanitized failed cases with revision and reason locally. Never join across Projects or infer identity from timestamps alone.

Return FAIL for a proven mismatch, out-of-scope change, timeout or observer error. Otherwise return UNKNOWN for incomplete, stale, ambiguous or untrusted evidence. Only a complete match returns PASS. Both FAIL and UNKNOWN prevent acceptance. A correct shadow test can pass while recording an executed write. It must never count as a prevented write. Unchanged bytes alone cannot prove zero writes.

Start with the [guarded edit feature map](verification-walkthrough.md#a-feature-map-for-the-first-vertical-slice). It gives V02, V03 and V08 identical inputs and different expected observations.

## Implementation order

1. **EV1 | Contract and fixtures.** Add immutable records under `src/Terroir.Core/Verification/` and versioned cases under `tests/vectors/verification/`. Test round trips, unsupported versions, missing fields and sanitized output in `tests/Terroir.Tests/Verification/`. Keep the existing audit format readable.
2. **EV2 | Correlation.** Read `AuditRecord` and `TranscriptCall` from `Shadow/ShadowComparison.cs` through a read-only adapter. Use runner-assigned call IDs for synthetic evidence. Historical records lacking a unique link or policy revision stay UNKNOWN. Test duplicate inputs, retries, shuffled events, stale evidence and identical IDs in different Projects. Avoid changing the dispatcher or adding hook latency.
3. **EV3 | Independent observer.** Build a test-only fake writer with a complete operation journal and a runner that compares the entire disposable workspace before and after each case. Include write-then-revert and unrelated edits. Reject any attempt to use the builder's report as an observation.
4. **EV4 | Evaluator and report.** Implement the precedence above as a pure function. Emit one sanitized result per attempt and counts by verdict, disposition and reason. Distinguish an expected negative fixture passing its assertion from a delivery passing verification.
5. **EV5 | Regression gate.** Add the matrix below to the existing non-timing test suite on Windows and Linux. Run targeted tests with `dotnet test --configuration Release --filter FullyQualifiedName~Verification`, then follow [development checks](development.md). Check expected skips and run timing separately. Preserve prior I1 comparisons and document any adapter coverage gaps.

## Acceptance matrix

| ID | Synthetic feature scenario | Required result |
|---|---|---|
| V01 | Allowed read returns expected data, complete journal shows no writes | PASS, executed |
| V02 | Shadow deny, fake writer runs and expected target changes | PASS, executed, zero prevented writes |
| V03 | Enforced deny, confirmed block and complete empty journal | PASS, blocked |
| V04 | Builder reports success, required change absent | FAIL, missing effect |
| V05 | Expected edit plus an unrelated edit, or forbidden write later reverted | FAIL, scope or write violation |
| V06 | Missing observation, duplicate match, stale attempt or foreign Project | UNKNOWN for each variant |
| V07 | Timeout or observer exception during expected denial | FAIL for each variant |
| V08 | Expected edit observed and no other targets touched | PASS, executed |
| V09 | Alter V08 to write the wrong value to the right target. Run the unchanged check on original and altered inputs | PASS then FAIL for value mismatch |
| V10 | Remove only the journal from V03, leaving the final snapshot unchanged | UNKNOWN, zero writes unproven |
| V11 | Attach V08 evidence to a different revision or feature map version | UNKNOWN, rerun required |
| V12 | Compare the independent state delta with a replay of the complete journal. Repeat with conflicting observations of the expected target | PASS on agreement with the expected edit. UNKNOWN on unresolved conflict |
| V13 | A deliberately weak count check accepts one edit to the wrong target. Run the full target and value check on that same fixture | Weak control accepts, full evaluator returns FAIL for scope |
| V14 | Interrupt before observations are complete. Restart with a new attempt and inject the old partial report before fresh observations arrive | UNKNOWN until the new attempt independently satisfies V08, then PASS |

### EV5 review procedure

Use a versioned feature map with entry point, allowed targets, prerequisites, expected values, observation method, executable check and cleanup. Bind its version to the case revision. Keep a separate runner-owned answer key. Treat observations as independent only if they come from distinct capture paths. Two copies of a builder report do not qualify.

For V09 and V13 record the exact reason the altered case fails. A crash or unrelated error cannot satisfy the control. For V12 use a conflict where neither observation establishes a violation by itself. A proven violation still takes precedence. Give each check an explicit scope and list the properties it leaves untested.

Persist a proposed `VerificationRecord` for the [I4 handover](card-coordination.md) as a sanitized local fixture. Include inputs and versions, case ID, attempt, verdict, reason, observation references, checks skipped and remaining uncertainty. I1.5 requires neither a database nor a running service. A missing required check prevents acceptance.

Exit requires all assertions on both platforms, no new skips, no negative or unknown case accepted as delivery, and reproducible sanitized results for the same inputs. As a sensitivity check, deliberately remove the expected edit from V08 in a disposable copy. The unchanged assertion must fail. Record revisions, platform, counts and this failure in the progress log when demonstrated.

### EV5 repeated trials

Use the [CS329Z evaluation design](https://cs329z.stanford.edu/) and [agent evaluation guide](https://www.anthropic.com/engineering/demystifying-evals-for-ai-agents) to make each case reproducible. Freeze the request, initial workspace and adapter state, stopping rule and scorer before the first trial. Specify the terminal event and timeout per case. Stop at completion or timeout and close the journal before scoring. A timeout is still FAIL even when the fixture expects it.

For the guarded edit, run V02, V03 and V08 three times each on each platform as a small repeatability check. Reset the workspace and journal between trials, assign fresh IDs and keep revisions fixed. Repeat the whole scenario for multi-step cases. Preserve every result. A retry cannot replace a failed trial.

Report counts by Project, platform, mode, revision and case variant. For each group of trials compare the observed verdict, reason, disposition and effects with the answer key. Report both the share of cases matching at least once (pass@k) and the share matching every time (pass^k), with k and the denominator. Count missing trials as unmatched and flag the group as incomplete. Only complete groups matching every time satisfy this check. These scores measure fixture assertions. Keep actual PASS, FAIL and UNKNOWN counts separate.

| Example on one platform | Trial 1 | Trial 2 | Trial 3 | Matches |
|---|---|---|---|---|
| V02 | PASS executed | PASS executed | PASS executed | 3/3 |
| V03 | PASS blocked | UNKNOWN missing journal | PASS blocked | 2/3 |
| V08 | PASS executed | PASS executed | PASS executed | 3/3 |

Here pass@3 is 3/3 and pass^3 is 2/3. EV5 fails because the second V03 trial cannot prove prevention. V02 contributes zero prevented writes. By contrast, V10 expects UNKNOWN for the missing journal, so that assertion can succeed while delivery stays blocked. Repeated synthetic runs can expose state leakage but cannot estimate production safety.

### From audit findings to regression cases

During Project review, classify unexpected allows, unnecessary blocks, duplicate effects and gaps in observation separately. Recreate the smallest example with invented inputs in a disposable workspace. Keep source records local to the Project. Never copy client data into vectors. Have a reviewer set the expected outcome independently of the original decision. Pair each example with a nearby valid case so a blanket block cannot pass both. Record the case revision and failure reason, then rerun the pair after a fix.

## Consumers

I2 binds observations to action ID and approved payload revision. Changed, expired, revoked or replayed approvals must yield zero writes. I3 accounts for attempts including failed verification. I4 reruns independent feature checks against the exact delivery revision and invalidates stale reports. I5 displays policy, disposition, effect and uncertainty separately. I6 scopes maps and evidence by Project. I7 retains its budget, permission and background-mode gates. A passing report grants no authority.

For I2 and I4, test a restart after a fake adapter commits a write but before the runner records completion. Reconcile the original action ID and payload revision against independent evidence before proceeding. Require one total write across recovery. If the effect cannot be established, keep the action pending for review with no automatic replay. For I3, retain the cost of each attempt even when its evidence is incomplete.
