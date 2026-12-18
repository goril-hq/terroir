# Architecture and Documentation Recommendations

Part of the technical audit of 2026-12-16 (HEAD 5cf217d, v0.3.0). Only changes that concrete findings
justify; no rewrite is recommended. Finding IDs refer to [04-detailed-findings.md](04-detailed-findings.md).

## 1. Keep

- **One dispatcher per event, rules as functions of a context** (ADR 0005). It is why fail-closed on
  rule error and on audit failure could be implemented once (Dispatcher.cs) and tested
  (DispatcherFailClosedTests).
- **The service outside the session's reach**, with the nonce door for privileged operations. The door
  (atomic claim, owner and ACL checks, single use, strict parsing) is the strongest component reviewed.
- **Vectors as the unit of proof**, pinned per file, platform-neutral, shared by in-process and
  whole-service passes.
- **The decision log as the record of change**, separate from accepted ADRs.

## 2. Change in the target architecture

### 2.1 From "detect the dangerous spelling" to "resolve or refuse" (SEC-A01, SEC-A02, SEC-A03, ARCH-01)

Today each analyzer recognizes dangerous programs by matching their text, and refuses only a narrow
set of dynamic forms. An adversarial session needs one spelling the patterns miss. Invert the default
for the program position of every stage:

1. One shared **command reader** turns a command into stages: program word, arguments, redirections,
   each after the shell's own quote removal, for bash and PowerShell, with a recursion bound.
2. A stage whose program word is not a **plain literal** after quote removal, or that names an alias or
   function defined in the same command, is **unreadable**: refused for changing tool calls, as the
   project's rule already says ("a command the rule cannot read before it runs is refused").
3. Rules consume stages from the reader, not raw text. Comments are already gone, so exemptions such as
   `--dry-run` cannot be satisfied by a comment.

Step 1 can start as a differential test (P2-1) that runs the six existing readers against each other on
the 3,356 vectors; disagreement shows where convergence matters most. Steps 2 and 3 are P0-2 and P0-3.

### 2.2 Silent no-ops become loud (CTRL-01, SPEC-01, CTRL-04, ARCH-03, SEC-A04)

Adopt one rule: **a configured control that cannot act says so** (doctor fails, CLI refuses, or the
audit marks it). Concretely: empty secret source fails doctor; an unknown revoke target is refused; a
template key no code reads is either implemented or removed; a changing call outside every registered
Project is either judged against the Project it touches or refused.

### 2.3 Concurrency as a first-class property (SEC-A05, CTRL-03, CTRL-07, TEST-02)

The service judges parallel sessions; its state (claims, control state, caches) needs one owner per
file with atomic write (temp plus rename) and one lock per store, shared by the CLI and the service.
This also prepares the move to SQLite (P3-3), which brings transactions.

### 2.4 Rollout granularity (CTRL-06)

Shadow and enforce per Project, so enforce can start on the first Project while others stay in shadow.

## 3. Documentation structure

The documents are many and mostly good; the problem is drift between three layers. Recommended
precedence and upkeep:

| Layer | Documents | Rule |
|---|---|---|
| Normative | SPEC.md | Changes only on the user's word (already the rule) |
| Decisions | ADRs (accepted, immutable) + decision-log.md (append-only) | Every design change lands here first |
| Current state | **one status register** (new, SPEC §15.1): each FR, R row, POL, SEC, ECON, AT with status, implementing code and proving vectors | Checked in CI against vector files and IDs (SPEC-10) |
| Target design | architecture.md, data-model.md | Updated in the same pull request as the decision-log row that changes them; each carries "valid as of decision-log row X" |
| Guides | README, usage.md, installation.md, development.md | Counts and versions generated, not typed (DOC-03) |
| History | spec-history/, spikes/, superpowers/specs and plans | Each plan gets a status line (done, superseded, abandoned) (DOC-09) |

Two cheap guards against drift: a CI check that every ID cited in the status register exists in SPEC.md
and every vector file it names exists; and a pull request template line "decision-log row or none".
