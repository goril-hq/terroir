# From a policy verdict to a verified delivery

Design walkthrough for [I1.5](evidence-verification.md) and [I4](card-coordination.md). Only I1 policy behavior is available in this sequence. The records below are synthetic examples for future tests. Follow the [roadmap](implementation-roadmap.md) for status and [SPEC.md](../SPEC.md) for requirements.

## What each component can establish

| Boundary | Producer | Consumer and limit |
|---|---|---|
| Tool call to policy | Hook and dispatcher | The audit establishes a recommendation for a received call. It cannot observe a missed call. |
| Policy to execution | Adapter | A disposition records what the adapter attempted. A success message alone cannot prove state. |
| Execution to effect | Independent runner | Compare a complete journal with separate snapshots. Missing coverage remains visible. |
| Effect to readiness | Verifier | Check every required criterion at the chosen revision. A synthetic pass applies only to its fixture. |
| Readiness to delivery | Job writer and authorized executor | Check current ownership, approval and intent again at dispatch. Record the observed delivery boundary. |

Keep policy evaluation deterministic. Runtime adapters translate tool calls into shared inputs. Skills may choose a check but cannot change a verdict, grant authority or write the answer key. A future adapter should run the same fixtures before selection for a Project.

## A feature map for the first vertical slice

Proposed EV1 fixture. The runner owns this record outside the builder's writable area. All identifiers below refer to a temporary fake Project. The logical entry point describes a test seam, not a CLI command.

```json
{
  "map": "guarded-edit/v1",
  "owner": "verification",
  "entry": "fake-writer",
  "scope": ["target-a"],
  "initial": {"target-a": "old", "target-b": "keep"},
  "request": {"target": "target-a", "value": "new"},
  "observations": ["complete-operation-journal", "independent-workspace-delta"],
  "cases": [
    {"id":"V02","mode":"shadow","decision":"deny","disposition":"executed","writes":1,"finalA":"new"},
    {"id":"V03","mode":"enforce","decision":"deny","disposition":"blocked","writes":0,"finalA":"old"},
    {"id":"V08","mode":"enforce","decision":"allow","disposition":"executed","writes":1,"finalA":"new"}
  ],
  "cleanup": "dispose-runner-workspace"
}
```

1. Seed a new workspace for each case. Select a reviewed policy fixture that produces the expected decision. Capture the actual decision separately. Require target B to remain untouched and no additional operations.
2. Run V02 and V03 with identical requests. Both should pass their assertions. Only V03 counts as prevention. If both appear blocked, inspect the disposition before trusting the test.
3. In V08 set the observed value to an incorrect value for V09. Preserve the target and write count. The evaluator must fail on value. Redirect the single write to B for V13. A count-only control still passes, demonstrating its blind spot.
4. Withhold the V03 journal for V10. The unchanged snapshot cannot exclude a reverted write. Expect UNKNOWN. Kill the observer for V07 and expect FAIL for observer error. Preserve the distinction in the result.
5. For each attempt store the identity and versions from the contract, expected and actual observations, reason, coverage and cleanup result. Export only scoped opaque references. Do not copy fixture values into real execution summaries.

## Checkout claims and card ownership

The I1 dispatcher already reserves a checkout by compare-and-set before it answers the call. A lost or unrecordable reservation changes the verdict to ask. Check [the dispatcher](../src/Terroir.Core/Hooks/Dispatcher.cs) and [claim store](../src/Terroir.Core/Projects/ClaimStore.cs) when tracing this decision. An ask establishes neither a blocked effect nor an approved delivery.

The proposed I4 claim also needs to identify the card, generation, declared scope and pending intents. A checkout reservation cannot establish that a previous external effect is absent. Exercise both layers in C02 and C03. If the card owner loses the checkout race, stop before dispatch and reconcile ownership. A late worker must not advance the checkpoint even if it still has a worktree.

## Trace one interrupted card

Use a fake clock and a recording adapter. The example joins the [I4 rehearsals](card-coordination.md) without changing the lifecycle.

| Step | Durable fact | Decision to test |
|---|---|---|
| 1 | Card B depends on A at revision a1. Claim generation 4 owns B. | Freeze map v1 and record the reservation before running. |
| 2 | B passes verification at b1. A human approves action q1 for that payload. | Persist intent before dispatch. A verification record cannot stand in for approval. |
| 3 | The adapter applies q1 once. Its acknowledgement is lost. | Keep q1 pending. Neither transport failure nor expiration proves the effect absent. |
| 4 | Generation 5 takes over. Generation 4 submits a late checkpoint. | Reject the old checkpoint. Query the receipt for q1. A matching receipt closes that effect without another write. If ambiguous, escalate. |
| 5 | A changes to a2 before any remaining actions. | Retain the history of q1. Invalidate B's dependent checks and reassess remaining approvals. Preserve unrelated work. |

Recovery has two separate jobs. First reconcile what already happened. Then decide whether anything else may happen. Resetting the task or increasing a generation cannot undo a write.

## Checks worth automating

- **Boundary test.** Inspect project references and namespace use. A temporary dependency from core policy into a concrete runtime must fail with a diagnostic pointing to the adapter seam. Remove it and rerun. Keep this proposal separate from existing CI checks.
- **Model experiment.** Enumerate two workers, two generations, one intent and a lost acknowledgement. Check that obsolete generations never advance state and the effect count never exceeds one. Remove the generation check or receipt lookup separately. A surviving mutation calls the model or the underlying assumptions into question. Replay any counterexample as a concrete regression.
- **Runtime trial.** On an explicitly selected disposable instance, compare the actual entry point with the fake adapter. Capture resource identity, readiness and output separately. A healthy process with unchanged target state must fail the requested edit. Missing telemetry cannot prove prevention. Never use a running personal service for the rehearsal.

These checks are proposals. Keep the first implementation small by starting with the V02/V03 pair, then exercising the full matrix before I1.5 exit. A model or simulation alone cannot satisfy the real delivery gate.
