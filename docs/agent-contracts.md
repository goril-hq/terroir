# Agent contracts

One contract per agent role (SPEC.md 3.0 §11). Version 1.1, 2026-11-29 (section references for
spec 3.0; the investigator's purpose and the orchestrator's delivery plans). Budgets per invocation are
**estimates** in tokens (input plus output), used as the admission amount before the 50 %
contingency (ECON-07); they are calibrated during the first week of I3.

Common rules for every agent: inputs are file paths, never pasted content; it writes **exactly one
output file**, whose first section is `## Summary` (three to five bullets), and replies with one
line; ingested content is untrusted (SEC-01); no agent holds a write credential for an external
system; a Client's AI policy (K01) narrows its tools further.

| Role | Purpose | Inputs | Output | Tools | Policy rows | Model class | Budget |
|---|---|---|---|---|---|---|---|
| **orchestrator** (the session, not a subagent) | runs skills, proposes actions and delivery plans, calls `terroir job` | the user's request, the work item | stage files, actions, delivery plans | all, under the dispatcher | all rows | the session's model | interactive: local accounting |
| **investigator** | §7.9 for one defect card; under Annex A, A.3 for one finding | card or finding file, Project config, scope paths | `investigation.md` (explanations, evidence, classification, confidence, estimates) | Read, Grep, Glob, read-only Bash | R1 | Sonnet | 150 k |
| **spec-writer** | turn an accepted item into scope and checkable criteria | work item, investigation, Project rules | `spec.md` | Read, Grep, Glob | R1 | Opus | 120 k |
| **implementer** (the session in the item's worktree) | change code and tests within scope | `spec.md`, worktree | commits, `build.md` | edit, build, test in its worktree | R6, R7 local | Opus | interactive |
| **verifier-code** (independent) | correctness, structure, scope of the diff | task, criteria, diff (not the implementer's reasoning) | `review-code.md` | Read, Grep, Glob, read-only Bash | R1 | Sonnet (Haiku for low risk) | 100 k |
| **verifier-evidence** (independent) | which tier proves each criterion | criteria, test results, evidence folders | `review-evidence.md` | Read, Grep, Glob, read-only Bash | R1 | Sonnet | 80 k |
| **verifier-business** (independent) | does the change do what the requirement says | requirement sources, criteria, diff | `review-business.md` | Read, Grep, Glob, read-only Bash | R1 | Fable | 120 k |
| **text-verifier** (Project pack) | client-facing text against the Client's language rules (K03) and the Project's conventions | text files | `review-text.md` | Read, Grep, Glob | R1 | Sonnet | 60 k |
| **memory-curator** | consolidate one Project's memory, flag stale notes, propose promotions; never across Clients (SEC-15) | the Project's memory folder, references index | `memory-report.md` (proposed edits) | Read, Grep, Glob | R1 | Sonnet | 80 k |

## Independence (§3, SEC-13)

Verifiers are started by the dispatcher-gated Agent tool with only the task, the criteria and the
diff paths; they never receive `build.md` or the session's reasoning, and they have no write tool on
the change. The implementer and the verifiers are always separate runs.

## Mapping to today's first-Project agents

`architecture-reviewer` becomes verifier-code; `evidence-reviewer` becomes verifier-evidence;
`business-context-reviewer` becomes verifier-business; `board-text-reviewer` becomes that Project's
text-verifier. Their prompts move to the core or the Project layer (ADR 0002) without change of
behaviour; the contract adds the single output file and the budget.
