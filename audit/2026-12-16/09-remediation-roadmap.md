# Prioritized Remediation Roadmap

Part of the technical audit of 2026-12-16 (HEAD 5cf217d, v0.3.0). Finding IDs refer to
[04-detailed-findings.md](04-detailed-findings.md). Effort: S under a day, M a few days, L a week or more.
Every rule change follows the project's own rule-slice method (vectors that fail first, then the rule,
then mutations, counts in the roadmap).

## P0: before enforce mode, and before new features

| # | Action | Findings | Expected outcome | Components | Depends on | Effort | Why now |
|---|---|---|---|---|---|---|---|
| P0-1 | Add the 11 reproduced probes (04, "How each finding was checked") and the families they stand for as vectors expecting deny | SEC-A13, SEC-A01 to A03 | Red tests that pin the bypasses | tests/vectors/core | none | S | Proof before fix; prevents regressions |
| P0-2 | Resolve-or-refuse for the program word: after quote removal, a stage whose program word is not a literal (holds `$`, `${`, backtick, `(`, `+`, `[`, or names an alias or function defined earlier in the same command) is refused as unreadable. Apply in one place used by GitCallAnalysis, RemoteWriteAnalyzer and AutonomyRule; extend `Dynamic()` (RemoteWriteAnalyzer.cs:2476) to any `$` inside the word. Refuse `Set-Alias`/`New-Alias`/`function` that shadow a guarded program | SEC-A01, SEC-A02 | Both Critical families denied; future spellings fail closed rather than open | Shell/*, Rules/RemoteWritesRule, Rules/AutonomyRule | P0-1 | M | Critical, reproduced |
| P0-3 | Strip comments before the dry-run and `-WhatIf` exemptions; match verbs after quote removal | SEC-A03 | Deploy rows hold | Rules/AutonomyRule | P0-1 | S | High, reproduced |
| P0-4 | Bound recursion depth in ShellParser (and every recursive reader) and refuse beyond it; add a request body size limit and a server-side deadline on the hook route | CTRL-02, CTRL-08 | One command cannot crash the service | Shell/ShellParser, Cli/Service | none | S | Reproduced crash; affects every session |
| P0-5 | Kill-switch read fails closed: on I/O error with no cache, treat as ON for non-read calls; synchronize the cache; one writer lock shared by CLI and service | CTRL-03, SPEC-06 | The stop control cannot read as off | Control/ControlStore | none | S | Fail-open in the emergency control |

## P1: high priority, next increment

| # | Action | Findings | Expected outcome | Components | Depends on | Effort | Why |
|---|---|---|---|---|---|---|---|
| P1-1 | Give the secret leak rule a real source (secrets registered with the service by name, or a hash list in the data root) and a doctor check that fails when the source is empty | CTRL-01, TEST-11 | The rule detects something, or says it cannot | Hooks/HookContext, Cli/Service, Doctor | decide secret transport (decision log) | M | A rule that silently checks nothing |
| P1-2 | Find the Project from the paths a command touches (`git -C`, file targets) and from registered Project roots, not only cwd; or refuse changing calls outside any Project when the service has Projects registered | SEC-A04 | Temp-folder worktrees keep Project rules | Projects/ProjectConfig, Rules/* | decision on worktree discovery (a worktree's `.git` file points to the main repo) | M | Repo convention puts worktrees outside the tree |
| P1-3 | Read G07 / `restricted_actions` into R11, or record in the decision log that the list is fixed and remove the key from the template | SPEC-01, SPEC-03 | Configuration does what it says | Rules/AutonomyRule, templates/.agentic | user decision | S | Silent misconfiguration |
| P1-4 | Validate kill/revoke targets against known packs and Projects; refuse unknown ones | CTRL-04, ARCH-03 | No false "done" | Cli/Program, Rules/KillSwitchRule | none | S | Emergency controls must not lie |
| P1-5 | Make claims atomic: one compare-and-write under a lock in the store, temp file plus rename | SEC-A05, CTRL-07 | Two sessions cannot both claim | Projects/ClaimStore, Rules/ProjectRules | none | S | Correctness under parallel sessions |
| P1-6 | End-to-end CI job: publish AOT, install, send deny / ask / allow payloads through send.sh and assert the exact output | TEST-01, TEST-07 | Shipped binary proven to decide | .github/workflows/ci.yml | none | M | The binary that runs is not the one tested |
| P1-7 | Concurrency test: N parallel hook calls against one service, with claims and kill switch changes in flight | TEST-02 | Races found by tests, not users | tests/ | P1-5 | M | No concurrency coverage at all |
| P1-8 | Run the whole-service pass on all `shell` and `mcp` vectors, not only `call` vectors; make ask-vs-deny exact | TEST-03, TEST-12 | ~950 vectors also prove the service order | tests/Apdlc.Tests | none | S | Cheap, closes a blind spot |
| P1-9 | Per-Project shadow/enforce (or per-Project opt-in to enforce) | CTRL-06 | Enforce can roll out one Project at a time | Cli/Service, Projects | decision log entry | M | Today enforce is all or nothing |
| P1-10 | Pre-commit hook: match the PowerShell tool and every git commit spelling, reusing the guard's own git-call reader | SEC-A09 | Hygiene and name check always run | .claude/hooks | none | S | Private-name leak protection has a gap |
| P1-11 | Update architecture.md to the decisions of 2026-11-30 and 2026-12-09 before I2 starts from it | DOC-01 | Design target matches decisions | docs/ | none | M | I2 would build on a stale target |

## P2: during ongoing development

| # | Action | Findings | Effort |
|---|---|---|---|
| P2-1 | Differential test of the six shell-word readers on the vector corpus; then converge on one tokenizer | ARCH-01, TEST-13 | M then L |
| P2-2 | Read the command once per call into the context (string and parsed form); key caches on it | PERF-01 | S |
| P2-3 | Bound the regex cache (LRU) or stop building patterns from command text | PERF-02 | S |
| P2-4 | Cache the autonomy policy by file stamp, like ProjectLocator does | PERF-03, SEC-A10 | S |
| P2-5 | Audit lines carry binary version, Project id, latency, rule-error marker; log policy changes with hash (POL-04, §0.3) | CTRL-05, SPEC-02, SPEC-04 | M |
| P2-6 | Single requirement status register (SPEC §15.1) generated or checked in CI | SPEC-10, SPEC-11 | M |
| P2-7 | Release gate: release only a commit with a green `ci` run; test the published Linux binary; sign SHA256SUMS; pin actions by SHA | TEST-08, SEC-A11 | M |
| P2-8 | Mutation testing scheduled in CI (Stryker.NET or the existing agent, results as data) | TEST-04 | M |
| P2-9 | Make OS-dependent skips real skips; run the unelevated door tests on a non-admin runner | TEST-05 | S |
| P2-10 | Replace single-shot wall-clock asserts with budgets on medians, in a non-parallel collection | TEST-06 | S |
| P2-11 | Claims store a hash or a redacted summary, not 90 raw characters of command | SEC-A06 | S |
| P2-12 | Exit criteria for transitional mechanisms (approval marker, legacy claims, shadow) in one table | MAINT-01 | S |
| P2-13 | Docs fixes: security-and-autonomy.md contradictions, roadmap order and open questions, decision-log table, README counts, data-model.md current stores, development.md layout | DOC-02 to DOC-11 | S each |
| P2-14 | Decide Monitor's shell on Windows and test it | SEC-A07 | S |

## P3: long term

| # | Action | Findings | Effort |
|---|---|---|---|
| P3-1 | Split RemoteWriteAnalyzer by concern (word reading, script resolution, HTTP, git) with no shared mutable state | ARCH-02, MAINT-02 | L |
| P3-2 | Pack as one unit (patterns, revocation usage, vectors) so adding a pack is one file | ARCH-03, MAINT-03 | M |
| P3-3 | SQLite per Project (ADR 0004) with one stated increment; backups via the SQLite backup API | SPEC-05, CTRL-10, DOC-06 | L |
| P3-4 | Factor the three install scripts' shared steps (or generate them) | MAINT-05 | M |
| P3-5 | Coverage collection and a fuzzing harness for the shell readers | TEST-10, TEST-13 | M |
| P3-6 | Package lock files; decide whether `latestFeature` roll-forward is wanted | MAINT-04 | S |
| P3-7 | Source-generated regexes where measurement shows a gain | PERF-05 | M |
