# Executive Summary

Technical audit of agentic-pdlc at HEAD 5cf217d (v0.3.0, released and installed 2026-12-16).
Index and method: [README](README.md). All findings: [04-detailed-findings.md](04-detailed-findings.md).

## Verdict in one paragraph

The project is a well-engineered guard layer with an unusually disciplined process (decision log,
ADRs, 3,356 vectors, fail-closed dispatcher, a careful nonce door, CI that installs and uninstalls the
real service on two OSes). But its central claim, that the guard holds against a session that tries to
bypass it, is **not true today**: eleven simple spellings of `git push` and `terraform apply` were
reproduced as allowed, and one deeply nested command crashes the process that every session depends
on. These are not design failures. They come from one approach: recognizing dangerous commands by
their surface text, one pattern at a time. That approach will keep losing to an adversarial session,
so the fix is partly a change of stance (refuse what cannot be resolved), not only more patterns.
**Do not switch from shadow to enforce until the P0 items are closed.**

## Health at a glance

| Dimension | Rating | Basis |
|---|---|---|
| Architecture | Sound for its stage | One dispatcher per event, rules as pure functions over a context, fail-closed on rule error and on audit failure, Core free of CLI dependencies (02, 05) |
| Specification compliance | Early, honestly tracked | 123 rows traced: 14 compliant, 22 partial, 3 divergent, 1 missing, 1 unclear, 3 not applicable, 79 not yet scheduled (03) |
| Security of the guard | **Not ready to enforce** | 2 Critical bypass families and 1 High, all reproduced (04, SEC-A01 to A03); crash by recursion (CTRL-02) |
| Implementation quality | Good, with hot spots | Consistent style and comments; RemoteWriteAnalyzer (3,096 lines) and six separate shell-word readers are the debt (ARCH-01, ARCH-02) |
| Testing | Broad but shallow at the edges | 1,074 tests in CI, green (11 skipped on Linux); no verdict checked through the shipped AOT binary, no concurrency test, mutation testing manual (08) |
| Documentation | Rich, partly stale | architecture.md behind the decision log; no single status register; README counts stale (07) |
| Performance | Adequate, unmeasured end to end | Per-rule re-reads defeat caches; unbounded regex cache; no latency metric against the 5 s hook timeout (06) |

## Main risks

1. **Bypass by indirection** (SEC-A01, SEC-A02, SEC-A03). Variable splicing in bash, aliases, functions,
   `Get-Command` and string-built call targets in PowerShell, and comments that satisfy the dry-run
   exemption all pass every rule. An agent that is told "no" and retries creatively will find these.
2. **Availability of the single enforcement point** (CTRL-02, CTRL-08). One command with deep nesting
   kills the service with an uncatchable stack overflow; every session's tool calls then fail closed
   until it restarts. Safe, but a denial of service on all work.
3. **Rules that silently do nothing** (CTRL-01, SPEC-01, SEC-A04, ARCH-03, CTRL-04). The secret leak
   detector has no secrets to compare against; R11 ignores the configured restricted list; Project rules
   vanish when the cwd is outside the Project (the repo's own temp-folder worktree convention); a
   mistyped revoke target reports success.
4. **Unproven shipped path** (TEST-01, TEST-02, TEST-07, TEST-08). Verdicts are tested in-process under
   JIT, never through the AOT binary that runs; parallel sessions share state no test exercises.
5. **Kill switch can read as off** on an I/O error with an empty cache (CTRL-03 / SPEC-06): a fail-open
   in the one control meant to stop everything.

## Most important recommendations

1. Close the bypass families with a **resolve-or-refuse** stance: when a stage's program name is not a
   literal word after quote removal (contains `$`, `${`, backtick, `(`, `+`, or is an alias/function
   defined in the same command), refuse instead of trying to evaluate it. Add the probes from 04 as
   vectors first (P0-1, P0-2).
2. Bound parser recursion depth and refuse beyond it (P0-3).
3. Make the kill switch read fail closed (P0-4).
4. Make every silent no-op loud: secret source, R11 list, revoke targets, Project discovery outside cwd (P1).
5. Add one end-to-end test job that sends deny/ask/allow payloads through the published AOT binary and
   the hook shim, and a parallel-call test on the service (P1).
6. Install SDK 11.0.101 locally: this is the Rider load error (SEC-A12).

## Answers to the audit questions

| Question | Answer |
|---|---|
| Does the implementation follow the specification? | For the scope built (guard layer, I0 to I2 slices), mostly yes, with 3 divergences (R11 configuration, POL-04 policy audit, interim data model) and one missing clause (configuration changes audited, §0.3). Most of SPEC 3.0 is legitimately not yet scheduled. |
| Where does it deviate from the intended architecture? | Interim JSON stores instead of SQLite per Project (ADR 0004) with three different stated migration increments; hook events reduced from seven to three without a record; one global shadow/enforce switch; architecture.md describes a design the decision log has since changed. |
| Are the architectural decisions sound? | Yes at the macro level (single dispatcher, fail closed, service separate from the session, nonce door). The weak decision is the implicit one: detecting by pattern instead of refusing what cannot be resolved. |
| Is the repository structured appropriately? | Yes: Core / Cli / tests / templates / docs is clear, and dependency direction is right. Two oversized files and pack knowledge split across files are the exceptions. |
| Good engineering practice? | Largely: warnings as errors, regex timeouts, atomic door claims, explicit fail-closed tests. Weak spots: non-atomic claim writes, unbounded caches, unsynchronized kill-switch cache. |
| Is the agentic control architecture robust? | Robust against mistakes, not yet against adversarial sessions or concurrency. See 05. |
| Unnecessary abstraction or debt? | Little over-abstraction. Debt is duplication (six word readers), one god class, and transitional mechanisms with no exit criteria (MAINT-01). |
| Efficient? Bottlenecks? | Fine for normal commands. Confirmed waste: up to five git-call readings per call because caches key on string identity (PERF-01). Needs a measured p95 latency through the service. |
| Maintainable without restructuring? | Yes, if ARCH-01 (one shared tokenizer, or at least a differential test) is done before more packs are added. |
| Does the documentation match the system? | The CLI guide (usage.md) matches exactly. architecture.md, data-model.md, security-and-autonomy.md and the README are partly stale. |
| Are the tests sufficient? | Sufficient for regression of known cases; insufficient for the threat model (no adversarial generation, no concurrency, no AOT verdicts). |
| What must be fixed before more features? | P0 in [09-remediation-roadmap.md](09-remediation-roadmap.md): bypass families, recursion bound, kill-switch fail-open, then the silent no-ops. |

## Rider errors (asked separately)

All three projects fail to load with NETSDK1141: `global.json` pins SDK 11.0.101 (Dependabot, #51) and
this PC has only 11.0.100; `rollForward: latestFeature` never falls back to a lower patch. Install SDK
11.0.101; do not lower the pin (CI and the image build with 11.0.101).
