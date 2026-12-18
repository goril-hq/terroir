# Technical audit, 2026-12-16

Independent technical audit of agentic-pdlc at `master` 5cf217d (v0.3.0). Analysis only: no file outside
this folder was changed, nothing was committed.

## Reports

1. [Executive summary](01-executive-summary.md), with answers to the audit questions
2. [Repository and architecture assessment](02-repository-and-architecture.md)
3. [Specification-to-implementation traceability](03-traceability.md)
4. [Detailed technical findings](04-detailed-findings.md): 78 findings, index by severity
5. [Agentic control architecture assessment](05-agentic-control-architecture.md)
6. [Performance and maintainability assessment](06-performance-and-maintainability.md)
7. [Documentation audit](07-documentation-audit.md), with the documentation hierarchy
8. [Testing and verification assessment](08-testing-and-verification.md)
9. [Prioritized remediation roadmap](09-remediation-roadmap.md)
10. [Architecture and documentation recommendations](10-architecture-and-documentation-recommendations.md)

Appendix: [security review summary](appendix/security-review.md),
[reviewer coverage and open questions](appendix/coverage-and-questions.md).

## Method

Four reviewers worked in parallel, each read-only on the repository and with its own brief:
security of the guard; architecture, agentic control and performance; specification traceability and
documentation; testing and verification. The coordinator then checked the key claims:

- **Executed** on a scratch export of HEAD, through the project's own vector harness (in-process and
  the service's rule set): SEC-A01, SEC-A02, SEC-A03 (11 bypass probes, all allowed; controls denied)
  and CTRL-02 (stack overflow on 20,000 nested `$(`). The export used SDK 11.0.100 in place of the
  pinned 11.0.101 (a patch difference).
- **Code read** by the coordinator: SEC-A04, SEC-A12, CTRL-01, CTRL-03 / SPEC-06, SPEC-01, TEST-01.
- Every other finding rests on the reviewer's reading. Each report states what it read deeply,
  skimmed, or did not read.

No test suite was run locally on the real repository (the local SDK does not match `global.json`); CI
evidence is the green `ci` run of 2026-12-16 on the v0.3.0 merge (Linux 1,074 tests, 1,063 passed and 11
skipped; Windows 1,067 passed and 7 skipped).

## Not covered, or covered lightly

Not reviewed in depth by anyone: GuardPaths, GuardShellTargets, ShellWrites, HttpCallAnalysis,
GitRunConfig, R8Action, ForgePacks, Doctor, DoorClient, the body of the macOS install script, and the
contents of individual vector files. Self-protection bypasses (writing the guard's own files) were not
hunted. This audit is therefore **not complete coverage**; the open items are listed in the appendix.

## Open questions for the user

1. Is G07 meant to feed R11? It decides whether SPEC-01 is a code gap or a documentation gap.
2. Should a changing call outside every registered Project be refused, or judged by the Project it
   touches (SEC-A04)?
3. Where should the service get secrets to watch (CTRL-01)?
4. Was the worktree under `.claude/worktrees/` made by the app or by hand (DOC-12)?
