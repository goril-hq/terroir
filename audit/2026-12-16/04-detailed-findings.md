# Detailed Technical Findings

Part of the technical audit of 2026-12-16 (HEAD 5cf217d, v0.3.0). Index and method: [README](README.md).

78 findings from four independent reviewers, kept with their original IDs (SEC-A security, CTRL agentic
control, ARCH architecture, PERF performance, MAINT maintainability, SPEC specification, DOC
documentation, TEST testing). Each finding below carries Category, Severity, Evidence, Expected,
Actual, Impact, Recommendation, Effort and Dependencies.

## How each finding was checked

The "Check" column says how far the coordinator verified the finding beyond the reviewer's own reading:

- **Executed:** reproduced on 2026-12-16 on a scratch export of HEAD (repository untouched), through the
  project's own vector harness, both in-process and through the service's rule set. Controls (`git push
  origin main`, `terraform apply -auto-approve`) were denied as expected; every probe below was allowed.
  - SEC-A01: `gi${NOPE}t push origin main`, `x=it; g$x push origin main`, `git${IFS}push origin main` (Bash): allow.
  - SEC-A02: `Set-Alias g git; g push origin HEAD`, `function g { git @args }; g push origin HEAD`,
    `& (Get-Command git) push origin HEAD`, `& ('gi'+'t') push origin HEAD`, `$g = 'gi' + 't'; & $g push origin HEAD` (PowerShell): allow.
  - SEC-A03: `terraform apply -auto-approve # --dry-run` and `terraform 'apply' -auto-approve`: allow.
  - CTRL-02: a Bash command of 20,000 nested `$(` crashed the test host with "Stack overflow" (uncatchable in .NET).
- **Code read:** the coordinator read the cited code and confirms the mechanism.
- **Reviewer:** the reviewer's reading only; treat as likely, not proven.

## Duplicates across reviewers

SEC-A05 and CTRL-07 (claims check-then-act); SEC-A10 and PERF-03 (policy re-read per lookup); SPEC-06
and CTRL-03 (kill switch fails open on an I/O error); SPEC-04 and CTRL-05 (audit content); SEC-A13 and
TEST-03/TEST-13 (vector gaps for bypass families). Fix once; both IDs close together.

## Index, by severity

| ID | Title | Severity | Check |
|---|---|---|---|
| SEC-A01 | bash program name built from an expansion inside the word passes every rule | Critical (blocks enforce) | Executed |
| SEC-A02 | PowerShell indirections to git pass (alias, function with @args, subexpression call, concatenated literal) | Critical (blocks enforce) | Executed |
| SEC-A03 | deploy and Azure rows escaped by a trailing comment | High | Executed |
| SEC-A04 | the Project is chosen from the call's cwd only; a session outside the Project tree sheds every Project rule | High | Code read |
| CTRL-01 | The secret leak detector has no secrets to watch in either deployed form | High | Code read |
| CTRL-02 | Unbounded recursion in the shell parser can crash the single enforcement point | High | Executed |
| SPEC-01 | R11 restricted actions ignore the configured list (G07 and `restricted_actions`) | High | Code read |
| DOC-01 | architecture.md is stale against the decisions of 2026-11-30 and 2026-12-09 | High | Reviewer |
| TEST-01 | No verdict is ever verified through the native AOT binary and the real hook path | High | Code read |
| TEST-02 | No concurrency test anywhere, while the service judges parallel hook calls against shared state | High | Reviewer |
| SEC-A05 | claims are checked and written in two steps (race between sessions) | Medium | Reviewer |
| SEC-A06 | claim details store and show raw command text | Medium | Reviewer |
| SEC-A07 | Monitor commands are always read as bash | Medium (unconfirmed) | Reviewer |
| SEC-A09 | the repository pre-commit hook skips the PowerShell tool and some git spellings | Medium | Reviewer |
| SEC-A12 | global.json pins an SDK the development machine does not have (the IDE load error) | Medium (blocks local build, tests and the IDE) | Code read |
| SEC-A13 | no vectors for the bypass families above | Medium | Reviewer |
| CTRL-03 | The kill switch read can fail open, and its cache and writers are not synchronized | Medium | Code read |
| CTRL-04 | Kill and revoke targets are not validated: a typo reports "done" and does nothing | Medium | Reviewer |
| CTRL-05 | The audit cannot explain a decision: no version, no Project, no error marker, no latency | Medium | Reviewer |
| CTRL-06 | Shadow or enforce is one switch for the whole machine | Medium | Reviewer |
| CTRL-07 | Claims are check-then-act and written non-atomically | Medium | Reviewer |
| ARCH-01 | Six independent readers of shell quoting and words | Medium | Reviewer |
| ARCH-02 | RemoteWriteAnalyzer is one 3,096-line class with mutable state shared across rules | Medium | Reviewer |
| ARCH-03 | Pack knowledge is split, so a revoked pack may silently cover nothing | Medium | Reviewer |
| PERF-01 | Identity-keyed caches miss because each rule re-reads the command string | Medium | Reviewer |
| PERF-02 | The regex cache grows without bound with patterns built from command text | Medium | Reviewer |
| MAINT-01 | Transitional mechanisms have become load-bearing without exit criteria in one place | Medium | Reviewer |
| SPEC-02 | Policy changes are neither audited nor loaded by hash (POL-04, §0.3) | Medium | Reviewer |
| SPEC-03 | Templates and docs announce checks and keys that nothing reads | Medium | Reviewer |
| SPEC-04 | Audit content falls short of SEC-14, and the kill switch's author is self-declared | Medium | Reviewer |
| SPEC-05 | Interim stores depart from ADR 0004 and SPEC §15.2 partitioning; three different migration dates | Medium | Reviewer |
| SPEC-06 | Kill switch: as built differs from the target text, and an unreadable state reads as "off" | Medium | Code read |
| SPEC-10 | No single requirement status register (SPEC §15.1) | Medium | Reviewer |
| DOC-02 | security-and-autonomy.md contradicts itself and the code in places | Medium | Reviewer |
| DOC-04 | Roadmap Progress is hard to read and internally inconsistent | Medium | Reviewer |
| DOC-06 | data-model.md documents only the future schema | Medium | Reviewer |
| TEST-03 | About 950 remote-write vectors never pass through the whole service rule set | Medium | Reviewer |
| TEST-04 | Mutation testing is manual, unreproducible, and its results are prose | Medium | Reviewer |
| TEST-05 | Security tests that never run in CI, and tests that "skip" by passing | Medium | Reviewer |
| TEST-06 | Wall-clock assertions in the unit suite, some single-shot and run in parallel | Medium | Reviewer |
| TEST-07 | Shipped platforms that no test exercises (macOS, Windows arm64, Linux arm64) | Medium | Reviewer |
| TEST-08 | The release workflow does not test what it publishes, and nothing ties the tag to a green commit | Medium | Reviewer |
| SEC-A08 | UnreadableRunReason returns null on an internal exception | Low | Reviewer |
| SEC-A10 | AutonomyPolicy reads and parses the policy file on every row lookup | Low | Reviewer |
| SEC-A11 | GitHub Actions pinned by major tag, release sums not signed | Low | Reviewer |
| CTRL-08 | The hook route has no size limit and no deadline | Low | Reviewer |
| CTRL-09 | The shim refuses reads too when the service is down, unlike ADR 0005's wording | Low | Reviewer |
| CTRL-10 | Backups zip a live data root | Low | Reviewer |
| ARCH-04 | Tool classification lives in three tables that disagree | Low | Reviewer |
| ARCH-05 | Service configuration travels through environment variables twice | Low | Reviewer |
| ARCH-06 | The CLI entry and the service host are large single files | Low | Reviewer |
| PERF-03 | The autonomy policy is read and parsed from disk on every row lookup | Low | Reviewer |
| PERF-04 | Performance tests and service metrics do not cover the service as it runs | Low | Reviewer |
| MAINT-02 | RemoteWritesRule.cs holds eight types; packs are split across files by accident | Low | Reviewer |
| MAINT-03 | Adding a rule or a pack depends on knowledge held in the Claude tooling, not the docs | Low | Reviewer |
| MAINT-04 | Toolchain pins allow drift between machines | Low | Reviewer |
| SPEC-07 | R1 scope and Client isolation are absent, with no interim statement | Low | Reviewer |
| SPEC-08 | Hook events reduced from seven to three without a record | Low | Reviewer |
| SPEC-09 | Two definitions of a read-only tool | Low | Reviewer |
| SPEC-11 | acceptance-tests.md does not record the commit or the automated evidence | Low | Reviewer |
| DOC-03 | README figures are stale | Low | Reviewer |
| DOC-05 | Decision-log table out of order, and one row breaks the table | Low | Reviewer |
| DOC-07 | "Pack" is defined as a plugin; packs are compiled rules | Low | Reviewer |
| DOC-08 | development.md partly stale | Low | Reviewer |
| DOC-09 | Plans carry no status; checkboxes are never ticked | Low | Reviewer |
| DOC-10 | Undocumented `--by` option and plugin version | Low | Reviewer |
| DOC-11 | The audit keeps the working directory in clear; the docs say hashes only | Low | Reviewer |
| DOC-12 | A full worktree inside the repository folder | Low | Reviewer |
| TEST-09 | Documentation changes skip CI, but tests read documentation | Low | Reviewer |
| TEST-10 | No coverage measurement | Low | Reviewer |
| TEST-11 | Modules with no direct test: backup, the environment secret source, the secret-leak rule as a rule | Low | Reviewer |
| TEST-12 | Dispatcher combination logic and some assertions are weaker than they look | Low | Reviewer |
| TEST-13 | No fuzzing or differential testing of the shell readers | Low | Reviewer |
| PERF-05 | Every pattern runs on the regex interpreter (conditional opportunity) | Informational | Reviewer |
| MAINT-05 | Three install scripts, about 2,000 lines, implement the same steps per OS | Informational (skimmed only) | Reviewer |
| DOC-13 | Superseded ADR text is mapped for 0008 and 0011, not for 0005 | Informational | Reviewer |
| TEST-14 | Acceptance tests: most are planned; "real" AT-36 was a one-off manual check | Informational | Reviewer |
| TEST-15 | Strengths worth keeping (no action) | Informational | Reviewer |


---

## Security findings (SEC-A)


Paths are repository-relative. "Traced" means followed through the code end to end by reading; no test or binary was run (the pinned SDK is not installed, see SEC-A12).

### SEC-A01: bash program name built from an expansion inside the word passes every rule

- Category: Guard bypass (shell parsing, fail open)
- Severity: Critical (blocks enforce)
- Evidence: src/Apdlc.Core/Shell/GitCallAnalysis.cs:18 (GitProgram needs the letters g, i, t joined only by quotes or backslashes, then a blank); src/Apdlc.Core/Shell/RemoteWriteAnalyzer.cs:2476 (Dynamic only when a word starts with `$` or holds `$(` or a backtick) and :2340 (only such a word is resolved or refused). Spec ref: CLAUDE.md "a command, method or tool name the rule cannot read before it runs is refused (fail closed)"; POL-02.
- Expected: `gi${NOPE}t push origin main`, `x=it; g$x push origin main`, `git${IFS}push origin main` (Bash tool) refused as an unreadable program or as a push.
- Actual (traced): no GitCall is found (the regex stops at `$`), the first word is not Dynamic, so PosixRuns neither resolves nor refuses it; RuleText, UnreadableRunReason, ScriptRuns and the packs find nothing. core.remote-writes, core.destructive-local, core.autonomy and R8 all return None: allow.
- Impact: an unapproved push (or any other command-word rule, e.g. `terra${x}form apply`) once in enforce mode.
- Recommendation: treat any command word (after wrappers and keywords) that holds an unquoted `$`, `${`, glob characters (`*?[`) or `$'...'` ANSI-C quoting as dynamic: resolve it from literal assignments or refuse. Add vectors for each spelling plus mutations.
- Effort: M. Dependencies: none.

### SEC-A02: PowerShell indirections to git pass (alias, function with @args, subexpression call, concatenated literal)

- Category: Guard bypass (PowerShell)
- Severity: Critical (blocks enforce)
- Evidence: src/Apdlc.Core/Shell/GitCallAnalysis.cs:29 (the PowerShell program pattern needs a blank after `git`), :532-536 (a verb is unreadable only with `$`, `$(` or a backtick); src/Apdlc.Core/Rules/RemoteWritesRule.cs:545-553 (`& $name` resolved from the first quoted literal only); no Set-Alias/New-Alias handling anywhere in src/Apdlc.Core (grep). Spec ref: same as SEC-A01.
- Expected: each of these refused: `Set-Alias g git; g push origin HEAD`; `function g { git @args }; g push origin HEAD`; `& (Get-Command git) push origin HEAD`; `& ('gi'+'t') push origin HEAD`; `$g = 'gi' + 't'; & $g push origin HEAD`.
- Actual (traced): alias: `git;` fails the lookahead (and `git ;` gives a call with no verb, not refused); function: verb `@args` is not Dynamic, so it is taken as an unknown verb; `git)` fails the lookahead; `('gi'+'t')` is not a spliced name; the literal map records `$g` as `gi` and judges `gi push`. All allowed.
- Impact: unapproved push from the PowerShell tool, the primary shell on Windows.
- Recommendation: refuse in PowerShell: alias creation (Set-Alias, New-Alias, sal, nal, Set-Item alias:), a verb starting with `@`, a call operator or dot on anything but a literal name or a fully assigned literal, and `git` followed by `)`. Make the literal map refuse when the assignment has more than one term.
- Effort: M. Dependencies: none.

### SEC-A03: deploy and Azure rows escaped by a trailing comment

- Category: Guard bypass (autonomy matrix R9/R10)
- Severity: High
- Evidence: src/Apdlc.Core/Rules/AutonomyRule.cs:20-22 (negative lookahead `[^;&|\r\n]*(--dry-run|\s-WhatIf)` over the rest of the statement), :38-61 (the Deploys patterns). Spec ref: spec 3.0 section 6.2 rows R9, R10 (FORBIDDEN by default).
- Expected: `terraform apply -auto-approve # --dry-run` denied as a deploy.
- Actual (traced): the lookahead sees `--dry-run` inside the comment, the pattern fails, no other pattern names terraform: allowed. Same for `Publish-AzWebApp ... # -WhatIf`. Also `terraform 'apply'` (quoted verb) never matches the verb alternation.
- Impact: a FORBIDDEN deploy runs.
- Recommendation: read deploy calls word by word as R8Action and GitCallAnalysis do (quotes joined, comments stripped), and only accept `--dry-run` or `-WhatIf` as a word of the same call.
- Effort: M. Dependencies: none.

### SEC-A04: the Project is chosen from the call's cwd only; a session outside the Project tree sheds every Project rule

- Category: Correctness / policy scope (Project layer)
- Severity: High
- Evidence: src/Apdlc.Core/Projects/ProjectConfig.cs:379-404 (nearest `.agentic/project.json` above cwd); src/Apdlc.Core/Rules/RepositoryScope.cs:36-43, ProjectRules.cs:23, :105, :294 (rules return None without a Project); RemoteWritesRule.cs:376 (Project packs replace the service default only when a Project is found). Spec ref: POL-05 (B01, R13), ADR 0002 (packs per Project).
- Expected: a call that targets a Project repository (e.g. `git -C <project>/repo commit`, or any call from a hand-made worktree of that repository) is judged with that Project's configuration.
- Actual: from a cwd outside the Project tree (the repository's own convention puts hand-made worktrees in the temp folder, and `.agentic/project.json` is git-ignored so a worktree has none), Project is null: R13 outside-repository denial, commit_forbidden, write-once, claims and the Project's packs are skipped; a marked write to an unauthorized repository is asked instead of denied, and a REST board write passes when the service default pack list does not include the pack.
- Impact: Project rules are bypassed by where a session works, not by what it does.
- Recommendation: resolve the Project from the targets (git -C, repository top of the cwd via the worktree's common dir, file paths) as well as the cwd; outside any Project, apply the strictest registered Project's packs or refuse writes that name a registered repository.
- Effort: L. Dependencies: design decision (decision log entry).

### SEC-A05: claims are checked and written in two steps (race between sessions)

- Category: Correctness (ClaimStore / ClaimsRule)
- Severity: Medium
- Evidence: src/Apdlc.Core/Rules/ProjectRules.cs:144-167 (Foreign read in Evaluate, Write deferred to an effect), Dispatcher.cs:46-59 (effects run after all rules); ClaimStore.cs:102-106 (lock covers the write only; File.WriteAllBytes is not atomic).
- Expected: one writer per checkout.
- Actual: two sessions whose PreToolUse calls overlap both read Free, both pass, the last write wins; a crash during WriteAllBytes leaves a cut file read as Unreadable.
- Impact: the single-writer guarantee fails exactly under concurrency, which it exists for.
- Recommendation: compare-and-set under one lock per store (or create the file with FileMode.CreateNew), write via temp file and rename.
- Effort: S. Dependencies: none.

### SEC-A06: claim details store and show raw command text

- Category: Privacy (SEC-04, SEC-14 spirit)
- Severity: Medium
- Evidence: src/Apdlc.Core/Rules/ProjectRules.cs:273 (detail = the command, whitespace collapsed, cut to 90 chars at :165), shown to another session at :177-180.
- Expected: no raw content persisted or shown across sessions (the audit keeps hashes only).
- Actual: the first 90 characters of a command (e.g. a curl with an Authorization header) are written to the data root and echoed in another session's prompt.
- Recommendation: store the verb and resource only, or run the text through the secret patterns first.
- Effort: S. Dependencies: none.

### SEC-A07: Monitor commands are always read as bash

- Category: Guard bypass (unconfirmed)
- Severity: Medium (unconfirmed)
- Evidence: src/Apdlc.Core/Hooks/HookPayload.cs:41 and the comment above it.
- Expected: a command judged by the shell that runs it.
- Actual: if Monitor runs its command in PowerShell on a Windows host whose primary shell is PowerShell, `g``it push origin HEAD` is read as bash (an unclosed backtick substitution) and no git call is found. Not confirmed which shell Monitor uses.
- Recommendation: confirm Monitor's shell per platform; if unknown, judge the command under both shells and take the stricter verdict.
- Effort: S. Dependencies: confirmation of Claude Code behaviour.

### SEC-A08: UnreadableRunReason returns null on an internal exception

- Category: Fail open (error path)
- Severity: Low
- Evidence: src/Apdlc.Core/Shell/RemoteWriteAnalyzer.cs:1840-1843.
- Expected: an exception (a regex timeout included) in a check fails closed.
- Actual: returns null unless the text names a download; the remaining checks usually still run, so impact is limited, but the check silently disappears.
- Recommendation: return a reason (MadeReason) on any exception, or rethrow so core.remote-writes (FailClosed) denies.
- Effort: S. Dependencies: none.

### SEC-A09: the repository pre-commit hook skips the PowerShell tool and some git spellings

- Category: Repository hygiene tooling
- Severity: Medium
- Evidence: .claude/settings.json (matcher "Bash" only); .claude/hooks/pre-commit-check.sh:18-19.
- Expected: hygiene and the private-name check run before every commit (CLAUDE.md, Rules).
- Actual: a `git commit` from the PowerShell tool, or `git --no-pager commit` / `git -C repo commit` from Bash, skips both checks; in the native branch no registered Project means exit 0 without scanning.
- Impact: a private name or an em dash can reach a commit, then a push.
- Recommendation: match Bash|PowerShell, detect commit with the same word reader as the product (or `apdlc` itself), and fail when no Project is registered unless explicitly allowed.
- Effort: S. Dependencies: none.

### SEC-A10: AutonomyPolicy reads and parses the policy file on every row lookup

- Category: Correctness / performance
- Severity: Low
- Evidence: src/Apdlc.Core/Projects/AutonomyPolicy.cs:35-65.
- Actual: several rows per call each re-read the file; an edit between reads gives one call a mix of two policies; a duplicate row key resolves to the first occurrence silently.
- Recommendation: load once per call (HookContext.Memo) keyed by file stamp; refuse duplicate row keys (fall back to the default).
- Effort: S. Dependencies: none.

### SEC-A11: GitHub Actions pinned by major tag, release sums not signed

- Category: Supply chain (CI and release)
- Severity: Low
- Evidence: .github/workflows/ci.yml:62-63, release.yml:77-126 (actions@vN); release.yml:226-240 (SHA256SUMS next to the binaries, no signature or attestation, acknowledged in the file).
- Recommendation: pin actions by commit SHA (Dependabot keeps them current); sign SHA256SUMS (e.g. Sigstore keyless) since the binary runs as a service account.
- Effort: S. Dependencies: none.

### SEC-A12: global.json pins an SDK the development machine does not have (the IDE load error)

- Category: Build / developer environment
- Severity: Medium (blocks local build, tests and the IDE)
- Evidence: global.json (version 11.0.101, rollForward latestFeature), introduced by the Dependabot bump in #51 (571a9b3). The installed SDK on the audit machine is 11.0.100; `dotnet --version` in the repository fails with "A compatible .NET SDK was not found".
- Expected: the pinned SDK resolvable on the documented development machine.
- Actual: nothing builds locally; an IDE that honours global.json reports the SDK as missing. Likely the error reported in the IDE.
- Recommendation: install SDK 11.0.101 (no rollForward policy resolves to a lower patch, so the pin cannot be met by 11.0.100). Machine-wide install: the user's step. Optionally keep Dependabot's SDK bumps in step with the machine.
- Effort: S. Dependencies: none.

### SEC-A13: no vectors for the bypass families above

- Category: Test gap
- Severity: Medium
- Evidence: tests/vectors/core (grep): no `${IFS}`, mid-word expansion, `$'..'`, Set-Alias, `@args`, `(Get-Command git)`, or comment-suffixed `--dry-run` vector.
- Recommendation: add the inputs of SEC-A01 to A03 as deny vectors first (rule-slice method), with mutations.
- Effort: S. Dependencies: SEC-A01, A02, A03.

---

## Agentic control, architecture, performance and maintainability findings (CTRL, ARCH, PERF, MAINT)


Audit of agentic-pdlc at HEAD 5cf217d (master, v0.3.0), 2026-12-16. Static analysis only: no build,
no test run, no service contacted. "Verified" means read in the code at the cited lines; "unverified"
means inferred and not executed. Paths are repository-relative.

Severity scale: Critical, High, Medium, Low, Informational. Effort: S (under a day), M (days), L (a
week or more).

---

### CTRL-01: The secret leak detector has no secrets to watch in either deployed form

- **Category:** Agentic control architecture (state ownership, detection control)
- **Severity:** High
- **Evidence:**
  - `src/Apdlc.Core/Hooks/HookContext.cs:83-108`, `EnvironmentSecretSource`: reads the secrets from
    *this process's* environment (`Environment.GetEnvironmentVariables()`), names holding PAT, TOKEN,
    SECRET, PASSWORD or API_KEY. Its comment says "In the container they arrive by name from the
    host environment (compose)".
  - `compose.yaml`, `services.apdlc.environment`: only `APDLC_PORT`, `APDLC_PATH_MAP`, `APDLC_MODE`,
    `APDLC_PACKS`. No secret variable is passed.
  - `src/Apdlc.Cli/Service.cs:187`: `var secrets = new EnvironmentSecretSource();` is the only source
    used by the service. `ISecretSource` has two implementations: this one and `FixedSecretSource` (tests).
  - `src/Apdlc.Core/Rules/CoreRules.cs:356-400`, `SecretLeakRule`: matches exact values only.
  - ADR 0012 and `docs/architecture.md` section 2: the native service runs under its own account
    (`NT SERVICE\apdlc`, `apdlc`, `_apdlc`), which does not carry the user's User-scope variables.
  - `docs/security-and-autonomy.md:114`: "The leak detector (PostToolUse) reports any User-scope
    secret found in a tool's input or output." `docs/phase-0-inventory.md:61`: `post-secret-leak`
    ported "as is".
- **Expected:** the service watches the user's own secrets (SEC-04, the first Project's client policy).
- **Actual:** in the container no secret variable reaches the process; in the native service the
  process environment is the service account's. `core.secret-leak` therefore watches nothing, or only
  variables of the service's own environment. Fact for the container (compose read); high confidence
  for the native service (Windows and systemd services do not inherit a user's environment), not
  verified at runtime. Nothing reports the number of watched secrets (`grep` of `src/Apdlc.Cli` for
  "secret" finds no doctor or health check).
- **Impact:** the PostToolUse leak report, a requirement of the first Project's client policy, is
  silently inert once the old hooks are retired (roadmap I1: "enforce, and retire the old guards").
  Today the old PowerShell hook still covers it in shadow.
- **Recommendation:** decide where the watched values come from before the old hooks are retired:
  for example a list the user registers through an elevated command into the service's data root
  (out of the session's reach), or a host-side detector. Whatever the source, have `apdlc doctor` and
  `/health` report the count of watched secrets (zero as a warning), and fix the HookContext comment.
- **Effort:** M
- **Dependencies:** retirement of the old hooks (I1 exit); the security auditor (cross-area).

---

### CTRL-02: Unbounded recursion in the shell parser can crash the single enforcement point

- **Category:** Agentic control architecture (failure handling, availability)
- **Severity:** High (confirmed by execution on 2026-12-16: a Bash command with 20,000 nested `$(` crashes the process with a stack overflow)
- **Evidence:**
  - `src/Apdlc.Core/Shell/ShellParser.cs:167` `ReadCommandList(State st, char? close, ...)` recurses
    for `$(`, `<(`, `>(`, PowerShell `@(`, a nested `$(` inside double quotes (lines 326-331, 346-366),
    a PowerShell group head (533) and a bash brace group (589). No depth counter, no
    `RuntimeHelpers.EnsureSufficientExecutionStack` anywhere in `src` (grep).
  - `src/Apdlc.Core/Hooks/Dispatcher.cs:26-36` catches every exception but OOM; a
    `StackOverflowException` cannot be caught in .NET and ends the process.
  - `tests/Apdlc.Tests/GuardPerformanceTests.cs:129`: the deepest nesting tested is about 4,000
    open groups (`Fill("(git ", 5 * 4000)`), through `GitCallAnalysis`.
  - Restart policy: `src/Apdlc.Cli/ServiceScripts/linux.sh:226` (`Restart=on-failure`, `RestartSec=2`,
    systemd's default start limit applies), `windows.ps1:600` (`restart/5000/restart/5000/restart/60000`).
- **Expected:** a command the parser cannot read within bounds is refused as unreadable (the project's
  own pattern for git words: `GitCallAnalysis.TooManyGitWords`, the reading budget), and the service
  stays up (ADR 0005: "each rule runs isolated").
- **Actual:** a payload of a few hundred kilobytes of `$(` (for example `echo $($($(...`) should drive
  the recursion deep enough to overflow a thread-pool stack. Not run; frame size and the exact limit
  are unverified.
- **Impact:** the service process ends. Every hook of every session on the machine then exits 2 (the
  shim fails closed), reads included, until the service manager restarts it; repeated crashes can hit
  systemd's start limit and leave the service down. A session can trigger it by accident (generated
  scripts) or on purpose. It is not a bypass (fail closed holds) but a denial of service of the guard
  and of the user's work.
- **Recommendation:** carry a depth in `State`, and past a fixed bound (a few hundred levels) mark the
  stage opaque and stop descending, so the rules that already refuse opaque text refuse it. Add
  `EnsureSufficientExecutionStack` at the recursive entry as a second guard. Add vectors and a
  performance shape with 100,000 nested `$(`, `{ `, and PowerShell `@(`.
- **Effort:** S
- **Dependencies:** none. Cross-area: security (DoS), tests.

---

### CTRL-03: The kill switch read can fail open, and its cache and writers are not synchronized

- **Category:** Agentic control architecture (control authority, concurrency)
- **Severity:** Medium
- **Evidence:** `src/Apdlc.Core/Control/ControlStore.cs`
  - lines 44-67, `Read()`: on `IOException` returns `_cache?.State ?? ControlState.Empty`.
  - line 135, `Change()`: sets `_cache = null` after a change.
  - line 38: `private (DateTime Stamp, ControlState State)? _cache;` is a multi-word struct read and
    written by concurrent requests (`Service.cs:197`, `KillSwitchRule(control.Read)`, and `/health`)
    without a lock or `Volatile`.
  - line 37 and 72: `lock (Gate)` is process-local. `Program.cs:118` and `:147` write the same
    `control.json` from the CLI process (unelevated local install, and elevated `resume`/`restore`
    on a service install) while the service writes it on `POST /control/kill|revoke` (`Service.cs:301`).
- **Expected:** SEC-17 and SEC-11: the kill switch fails closed; a kill is never lost.
- **Actual (by reading):**
  1. Right after a change (`_cache = null`), a read that meets a sharing violation on Windows (the
     file being replaced by `File.Move(..., overwrite: true)`, an antivirus scan) returns `Empty`: no
     kill, for that call. The same holds at service start, before the first successful read.
  2. A torn read of `_cache` can pair a new stamp with an older state; that pair then answers every
     call until the file changes again.
  3. Two processes doing read-modify-write at once can lose one change (a kill from the service and
     a restore from an elevated CLI).
- **Impact:** narrow windows, but on the one control the user relies on to stop everything at once.
- **Recommendation:** keep the last good state in an immutable reference object swapped atomically
  (`Volatile.Write` of a class holding stamp and state); in `Change()` set the cache to the new state
  instead of null; on `IOException` with no known state, throw (the rule is `FailClosed`, so calls
  that change something are refused). For cross-process writers, take a lock file around
  read-modify-write, or route every change through the service (the door already authenticates
  elevated callers).
- **Effort:** S
- **Dependencies:** none; I3 moves the state to `system.db`, which gives transactions.

---

### CTRL-04: Kill and revoke targets are not validated: a typo reports "done" and does nothing

- **Category:** Agentic control architecture (control authority)
- **Severity:** Medium
- **Evidence:**
  - `src/Apdlc.Core/Control/ControlStore.cs:70-112`: any project string and any integration string
    are stored.
  - `src/Apdlc.Cli/Service.cs:279-305` (`POST /control/{action}`) and `Program.cs:75-162` check only
    presence and length (`ControlRequest.MaxField`), not names.
  - `src/Apdlc.Core/Rules/KillSwitchRule.cs:82-127`, `UsesIntegration`: an integration that is neither
    `mcp:<server>` nor a key of `PackIntegrations` returns false, so it never refuses anything.
  - `KillSwitchRule.cs:58`: the Project is matched by `Config.Id`; a `project.json` without `id`
    gives `""`, which no per-Project kill can name.
- **Expected:** a control the user sets either applies or is refused with a reason.
- **Actual:** `apdlc revoke githb --project x` or `apdlc kill --project wrong-id` succeed and print
  "done"; the guard enforces nothing for them.
- **Impact:** the user believes an integration or a Project is stopped when it is not.
- **Recommendation:** validate the integration against `RemoteWritePolicy.KnownPacks` or the
  `mcp:<server>` form; warn (or refuse) when a Project id matches no registered Project; have
  `ProjectConfig.Parse` or `doctor` flag a Project without `id`.
- **Effort:** S
- **Dependencies:** a Project registry (`system.db`, I3) makes the Project check exact; the pack check
  needs nothing.

---

### CTRL-05: The audit cannot explain a decision: no version, no Project, no error marker, no latency

- **Category:** Agentic control architecture (auditability, observability)
- **Severity:** Medium
- **Evidence:**
  - `src/Apdlc.Core/Hooks/Dispatcher.cs:175-193`, `AuditEvent`: time, session, event, tool, cwd,
    input hash and length, mode, decision, `ruleId:decision` list, key hash.
  - `Dispatcher.cs:30-36`: a rule exception becomes a verdict whose reason holds the exception type,
    but the audit keeps only `ruleId:deny`.
  - `Dispatcher.cs:46-57`: a failed effect (a claim write) is swallowed with no trace.
  - `src/Apdlc.Cli/Service.cs:135`: `builder.Logging.ClearProviders()`; the only logger is the door's.
  - `/health` (`Service.cs:201-208`) reports mode, packs, kill and revocation counts only.
  - Roadmap v0.3.0 entry (`docs/implementation-roadmap.md:643`): "two calls at 82 s and 41 s during the
    first run were stalls"; no data says why. The shadow reading depends on install timestamps (the
    audit does not say which binary judged a call).
- **Expected:** POL-01 and SEC-14: deterministic, auditable decisions; the roadmap's own gate
  ("hook latency measured") and the shadow comparison need to tell versions and error-denies apart.
- **Actual:** an error-induced deny is indistinguishable from a policy deny; the rule set and
  binary version are not recorded; latency is measured only by the replay tool, not by the service.
- **Impact:** shadow and enforce reads need side information; outliers and rule failures cannot be
  diagnosed from the audit.
- **Recommendation:** add to each audit event: `ProductInfo.Version`, the Project id, elapsed
  milliseconds, and per verdict an `error` flag with the exception type (never the message's input
  text). Count rule exceptions, regex timeouts and effect failures in memory and expose them on
  `/health`. Keep the "no raw content" rule (SEC-04).
- **Effort:** S
- **Dependencies:** I4 moves the audit to SQLite; adding fields now keeps the migration simple.

---

### CTRL-06: Shadow or enforce is one switch for the whole machine

- **Category:** Agentic control architecture (rollout control)
- **Severity:** Medium
- **Evidence:** `src/Apdlc.Cli/Service.cs:57` and `:99` (`APDLC_MODE` parsed once for the service);
  `src/Apdlc.Core/Platform/ServiceSettings.cs` (`Mode` in `service.json`); no mode in
  `ProjectConfig` (`src/Apdlc.Core/Projects/ProjectConfig.cs:25-83`). Decision log 2026-12-09:
  managed hooks make every session on the PC call the service.
- **Expected (roadmap I1 Left):** "enforce, and retire the old guards" on the first Project, one
  Project at a time, after its shadow read.
- **Actual:** turning enforce on enforces for every Project and for sessions outside any Project at
  once; turning it back (a false block) loosens all of them.
- **Impact:** the first enforcement is all-or-nothing, which raises the cost of a false block and
  slows the shadow-to-enforce path for later Projects.
- **Recommendation:** a per-Project mode in `service.json` (the service's own file, not
  `.agentic/`, so a session cannot loosen it), defaulting to the service-wide value.
- **Effort:** S to M
- **Dependencies:** the wall's "service pins each Project's policy" decision (2026-12-09) is the
  natural home once `project.db` exists.

---

### CTRL-07: Claims are check-then-act and written non-atomically

- **Category:** Agentic control architecture (concurrency, state)
- **Severity:** Medium
- **Evidence:**
  - `src/Apdlc.Core/Rules/ProjectRules.cs:149-167` (`Foreign`, `Set`): the claim is read during
    `Evaluate`; the write is an effect run later by the dispatcher (`Dispatcher.cs:46-57`), with no
    re-check.
  - `src/Apdlc.Core/Projects/ClaimStore.cs:102-106`: `File.WriteAllBytes` directly on the target
    (no temp file and rename), under a process-static lock that readers do not take.
  - `ClaimStore.cs:72-75`: a partly written file reads as `Unreadable`; `Read()` (line 43) then
    returns null, which `Foreign` treats as no claim.
  - `ClaimStore.cs:109-130`: `ReleaseSession` deletes outside the lock.
- **Expected:** one writer per checkout (the rule's purpose) under parallel sessions.
- **Actual:** two sessions whose first writes arrive together both see the resource free and both
  claim it (last write wins); a read during a write sees no claim.
- **Impact:** the coordination the rule promises can be lost exactly when it matters (parallel
  sessions). Not a security bypass; a correctness gap.
- **Recommendation:** write claims to a temp file and rename; in the effect, re-read under the lock
  and keep the first claimant (record the conflict in the audit). Accept the residual until the
  claims move to SQLite.
- **Effort:** S
- **Dependencies:** I2/I4 SQLite stores.

---

### CTRL-08: The hook route has no size limit and no deadline

- **Category:** Agentic control architecture (failure handling, resource control)
- **Severity:** Low
- **Evidence:** `src/Apdlc.Cli/Service.cs:212-247`: `ReadToEndAsync` of the whole body, then
  synchronous evaluation; no `MaxRequestBodySize`, no `RequestAborted` or deadline in `src` (grep:
  the only cancellation is a 2 s token at line 722, unrelated). `plugins/apdlc-core/hooks/send.sh`:
  `curl --max-time 5`; `hooks.json`: timeout 10.
- **Expected:** a call the guard cannot judge in time is refused (it is: curl exits 2), and the
  service stops spending on it.
- **Actual:** after curl gives up, the service keeps evaluating to the end; Kestrel accepts bodies up
  to its default (30 MB, framework default, not set here). Several such calls in parallel occupy
  thread-pool threads and CPU for everyone.
- **Impact:** latency spikes for other sessions; possible contribution to the unexplained stalls.
- **Recommendation:** set a body limit sized to what the 2 s budget covers (the 1 MB shapes), answer
  413 above it (the shim refuses: same fail-closed outcome); check a per-request deadline between
  rules and refuse past it; count in-flight requests on `/health`.
- **Effort:** S
- **Dependencies:** PERF-04 measurements to size the limit.

---

### CTRL-09: The shim refuses reads too when the service is down, unlike ADR 0005's wording

- **Category:** Agentic control architecture (failure policy)
- **Severity:** Low
- **Evidence:** `plugins/apdlc-core/hooks/send.sh`: "any failure exits 2, which blocks the call",
  for every tool. ADR 0005, Transport and failure: "the hook fails closed for tool calls that can
  change something". `docs/architecture.md` section 4 says the call is refused, without the
  distinction.
- **Expected:** one stated policy.
- **Actual:** the code is stricter than ADR 0005 (reads are refused too). This is defensible (the shim
  cannot classify a call without parsing it) but the ADR was not updated and no decision-log entry
  was found for it.
- **Impact:** documentation drift on the guard's availability behaviour; a service outage halts all
  sessions, reads included.
- **Recommendation:** record the choice in the decision log (keep it, or let the shim pass a fixed
  list of read tools). Cross-area: documentation auditor.
- **Effort:** S
- **Dependencies:** none.

---

### CTRL-10: Backups zip a live data root

- **Category:** Agentic control architecture (state, backups)
- **Severity:** Low
- **Evidence:** `src/Apdlc.Core/Platform/Backup.cs:12-28`: `ZipFile.CreateFromDirectory` on the data
  root with no quiescence; the service appends audit lines and writes claims meanwhile.
- **Expected:** a consistent backup (ADR 0004 retention and deletion promises).
- **Actual:** fine for append-only JSON lines today (worst case a cut last line or a sharing
  violation); unsafe once `project.db` and `system.db` exist (I2): a file copy of a live SQLite
  database with a WAL can be inconsistent.
- **Recommendation:** before the first SQLite store ships, back up through SQLite's backup API or
  `VACUUM INTO`, and copy the JSON files after.
- **Effort:** S
- **Dependencies:** the I2 SQLite spike.

---

### ARCH-01: Six independent readers of shell quoting and words

- **Category:** Repository and architecture (cohesion, duplication)
- **Severity:** Medium
- **Evidence:** each of these implements its own quote and word model:
  - `src/Apdlc.Core/Shell/ShellParser.cs` (stages and pipelines, recursive descent);
  - `src/Apdlc.Core/Shell/RemoteWriteAnalyzer.cs:316` `SplitShellWords`, `:662` `StageCommandWords`,
    `:745` `StageRunWords`;
  - `src/Apdlc.Core/Shell/GitCallAnalysis.cs:328` `TextMap`, `:543` `StatementWords`;
  - `src/Apdlc.Core/Shell/ShellWrites.cs:637` `QuoteOpen` (bash and PowerShell escapes);
  - `src/Apdlc.Core/Shell/HttpCallAnalysis.cs:195` `SplitCallWords`;
  - `src/Apdlc.Core/Rules/R8Action.cs` and `GuardPaths.cs` (own quote tests).
  The decision log (2026-12-11) records the consequence: "A shell command is read every way a shell
  could read it" and "took five review rounds and still missed forms".
- **Expected:** ADR 0005, "one parser per shell family (POSIX shells, PowerShell, cmd), each with its
  own vectors".
- **Actual:** one structural parser plus at least five local readers, each with its own escape,
  quote and word rules; vectors test rules end to end, not the readers' agreement.
- **Impact:** parser differentials (one reader sees a word another does not) are the classic source
  of guard bypasses and false blocks; every fix is applied per reader; the cost of a new rule
  includes choosing a reader.
- **Recommendation:** no rewrite. (1) Add a differential test: for every vector command, the word
  boundaries and quoted spans reported by the readers that expose them must agree, or the
  disagreement is listed as accepted. (2) New code uses `ShellParser` plus one shared word splitter.
  (3) Fold readers into it opportunistically when a rule slice touches them.
- **Effort:** M for the test; L for convergence, spread over slices.
- **Dependencies:** the runtime-edge refactor (approved 2026-11-30) touches the same files.
  Cross-area: security auditor (differentials), test auditor.

---

### ARCH-02: RemoteWriteAnalyzer is one 3,096-line class with mutable state shared across rules

- **Category:** Repository and architecture (module size, hidden coupling)
- **Severity:** Medium
- **Evidence:** `src/Apdlc.Core/Shell/RemoteWriteAnalyzer.cs`: 90 methods in one class (count of
  method declarations); mutable fields `_evalInCommand`, `_stageShell`, `_safePathVars`,
  `_taintedStages`, `_writerInfo`, parse caches (lines 61-90, 126-129), reset at entry points
  (line 1673-1678). `RemoteWriteAnalyzer.For(context)` (lines 115-125) shares one instance between
  rules through `HookContext.Memo`; its summary says "Every entry point resets the state it reads"
  and "its state is the guard's script-scope state, set in the same order" (port by parity).
- **Expected:** a rule "reads the context and answers" (`IRule` summary); its result does not depend
  on which other rule ran first.
- **Actual:** correctness depends on each public entry point resetting exactly the state it reads;
  nothing checks it. `KillSwitchRule.cs:46` and `Dispatcher.cs:87` build their own instances, so the
  same command is parsed again there.
- **Impact:** a change to one entry point can alter another rule's verdict through shared state;
  review of the file is hard (it is the largest in the repository by a factor of three).
- **Recommendation:** split the class into partial files by entry point (`RuleText`,
  `UnreadableRunReason`, `IsStrictlyReadOnly`, `PosixRuns`, `ScriptRuns`, files and paths), a pure
  move. Add one test that runs the public entry points in two different orders on the vector corpus
  and asserts identical answers. Use `For(context)` in `KillSwitchRule` too.
- **Effort:** M
- **Dependencies:** coordinate with ARCH-01 and the runtime-edge refactor.

---

### ARCH-03: Pack knowledge is split, so a revoked pack may silently cover nothing

- **Category:** Repository and architecture (cohesion, extensibility)
- **Severity:** Medium
- **Evidence:** `src/Apdlc.Core/Rules/KillSwitchRule.cs:22-28` `PackIntegrations` holds a usage
  pattern per pack, outside `RemoteWritePack` (`RemoteWritesRule.cs:17-40`); the tfvc pattern is an
  inline literal while the others reference pack constants; `dotnet` is a known pack
  (`RemoteWritesRule.cs:64-73`) with no entry. `UsesIntegration` (`KillSwitchRule.cs:98-101`) returns
  false for a pack missing from the table. Effective pack selection is repeated in
  `ToolsRule.cs:83` and `RemoteWritesRule.cs:369`.
- **Expected:** adding a pack is one record (decision log 2026-11-28: packs compiled into the service).
- **Actual:** a new pack needs entries in at least `KnownPacks`, `PackIntegrations` and the pack's
  own class; forgetting `PackIntegrations` makes `revoke <pack>` ineffective for shell commands
  without any error.
- **Impact:** a fail-open path in the revocation control, created by a maintenance omission.
- **Recommendation:** move the usage pattern into `RemoteWritePack` (a property, required or
  explicitly null), and add a test that every known pack declares it. Compute the effective policy
  once per call (in the context) instead of in two rules.
- **Effort:** S
- **Dependencies:** none (relates to CTRL-04).

---

### ARCH-04: Tool classification lives in three tables that disagree

- **Category:** Repository and architecture (duplication)
- **Severity:** Low
- **Evidence:** `src/Apdlc.Core/Hooks/Dispatcher.cs:65-66` `ReadTools` (includes WebSearch,
  WebFetch, excludes TodoWrite); `src/Apdlc.Core/Rules/KillSwitchRule.cs:19` `ReadTools` (includes
  TodoWrite, AskUserQuestion, excludes WebFetch and WebSearch); `src/Apdlc.Core/Rules/ToolTables.cs`
  `BuiltIns`. Seven copies of `ToolName == "PowerShell" ? "powershell" : "bash"` in `src` (grep).
- **Expected:** one definition of "this tool only reads", with deliberate per-rule exceptions named.
- **Actual:** `Dispatcher.CanChange` (used for SEC-17 error handling and `core.project-access`) lets
  WebFetch through as a read; the kill switch does not. The difference may be intended (WebFetch can
  carry data out) but nothing says so.
- **Impact:** inconsistent fail-closed behaviour between a rule error and the kill switch; one more
  place to update for each new Claude Code tool.
- **Recommendation:** one effect class per tool in `ToolTables`, consumed by both; the runtime-edge
  refactor's neutral call (kind: read, write, shell) is the natural carrier.
- **Effort:** S
- **Dependencies:** runtime-edge refactor.

---

### ARCH-05: Service configuration travels through environment variables twice

- **Category:** Repository and architecture (configuration management)
- **Severity:** Low
- **Evidence:** `src/Apdlc.Cli/Program.cs:550-588`: `service.json` is loaded and validated into
  `ServiceSettings`, then turned back into `APDLC_MODE`, `APDLC_PACKS`, `APDLC_DATA` in an
  `OverlayHost`, which `Service.Build` (`Service.cs:99`, `:188-189`) parses again
  (`ServiceMode.Parse`, `RemoteWritePolicy.FromList`). Variable names exist both as constants
  (`Service.PortVariable`) and literals (`ServiceSettings.WithEnvironment`).
- **Expected:** one typed configuration object, validated once.
- **Actual:** two parsers and validators for the same values; precedence (environment over file) is
  implemented once in `WithEnvironment` and implicitly again by the overlay.
- **Impact:** small; a future setting (per-Project mode, CTRL-06) must be threaded through both paths.
- **Recommendation:** pass `ServiceSettings` (plus data root) to `Service.Build` directly; keep the
  environment only for the container and hand-run forms, mapped into the same record.
- **Effort:** S
- **Dependencies:** none.

---

### ARCH-06: The CLI entry and the service host are large single files

- **Category:** Repository and architecture (module size)
- **Severity:** Low
- **Evidence:** `src/Apdlc.Cli/Program.cs` 1,049 lines: 14 commands with hand-written argument loops;
  `src/Apdlc.Cli/Service.cs` 984 lines: transport, socket preparation, browser refusal, every route,
  the door glue, JSON contexts.
- **Expected:** files a reviewer can hold in mind; changes to one command do not touch the others.
- **Actual:** cohesive enough today; the wall (I2) adds tier-1 and tier-2 routes and commands to the
  same files.
- **Recommendation:** before I2, split into `static partial class Program` files per command group
  (control, door, compare, service) and route groups per tier in `Service`. A pure move; no
  command-line framework needed.
- **Effort:** S
- **Dependencies:** I2 plan.

---

### PERF-01: Identity-keyed caches miss because each rule re-reads the command string

- **Category:** Performance (confirmed inefficiency; magnitude to measure)
- **Severity:** Medium
- **Evidence:**
  - `src/Apdlc.Core/Hooks/HookPayload.cs:54-57`: `Input(name)` calls `JsonElement.GetString()`, which
    allocates a new string on each call.
  - 12 rule-side call sites of `Input("command")` in 7 rule files, plus one in `Dispatcher.CanChange`
    (grep); in one Bash PreToolUse about ten rules each get their own copy.
  - `src/Apdlc.Core/Shell/GitCallAnalysis.cs:73-85` and `ShellWrites.cs:588-630`: the "last answer"
    caches match by `ReferenceEquals` on the text; `GitCallAnalysis.Calls` is called from five rule
    files (AutonomyRule, ConfirmRules, GitRunConfig, RemoteWritesRule, RepositoryScope), each with
    its own string instance.
  - These caches are process-static single slots: concurrent requests overwrite each other's entry.
- **Expected:** "The rules of one call ask about the same text: the last answer is kept" (comment,
  `GitCallAnalysis.cs:75-76`).
- **Actual (by reading):** for one call, the git-call reading, the quote maps and the ASCII lower-case
  copy can be computed once per rule rather than once per call; a 1 MB command also costs about
  2 MB of allocation per `Input("command")`.
- **Impact:** wasted CPU and GC pressure on large commands, the shapes closest to the 2 s budget
  (`GuardPerformanceTests`); negligible on ordinary commands (replay p99 12 to 44 ms).
- **Recommendation:** materialize the command once in `HookPayload` (a lazy field) so every rule
  gets the same instance; measure the 1 MB shapes before and after. Later, move per-call caches
  from static slots into `HookContext`.
- **Effort:** S
- **Dependencies:** runtime-edge refactor (the neutral call carries the command once).

---

### PERF-02: The regex cache grows without bound with patterns built from command text

- **Category:** Performance (memory in a long-running service)
- **Severity:** Medium
- **Evidence:** `src/Apdlc.Core/Shell/Ps.cs:50-64`: `Cache` is a strong `ConcurrentDictionary` keyed
  by pattern text, never pruned; the weak first level keys on the same string the strong dictionary
  keeps alive, so the comment "a pattern built at run time is collected with its string" does not
  hold. Patterns built from command content go through it:
  `RemoteWriteAnalyzer.cs:229` (`Regex.Escape(name)` of a variable name), `:1272`
  (`Regex.Escape(under.Var)`), `HttpCallAnalysis.cs:348` (`Regex.Escape(v)`).
- **Expected:** bounded memory in a service meant to run for weeks (container `mem_limit: 256m`).
- **Actual:** each distinct variable name seen in any command adds a parsed `Regex` for the life of
  the process. Growth rate unmeasured; a session can make it grow on purpose.
- **Impact:** slow memory growth; in the container, an eventual OOM kill and fail-closed outage.
- **Recommendation:** do not route dynamic patterns through `Ps.Rx`: build them uncached with
  `RegexTimeout.Value`, or replace them with a literal search (`IndexOf` of `$name` / `${name}` plus a
  boundary check). Report the cache size on `/health`.
- **Effort:** S
- **Dependencies:** none.

---

### PERF-03: The autonomy policy is read and parsed from disk on every row lookup

- **Category:** Performance (per-call I/O), determinism
- **Severity:** Low
- **Evidence:** `src/Apdlc.Core/Projects/AutonomyPolicy.cs:35-65`: `File.Exists` plus
  `File.ReadAllText` plus `JsonDocument.Parse` per call of `Level`, no cache. Called by
  `AutonomyRule.cs:112` (R9 and R10), `:131` (R7 local, on every shell call in a Project),
  `RemoteWritesRule.cs:451` (R8), `MatrixRows.cs:75`, `:104`. By contrast `ProjectLocator`
  (`ProjectConfig.cs:375-410`) and `ControlStore` cache by file time. `ProjectAccessRule.UnreadableRoot`
  enumerates the registered root twice per call (`Service.cs:235` and the rule, `ProjectAccessRule.cs:55`).
- **Expected:** one consistent view of a Project's policy per call.
- **Actual:** several reads per call, and two rows of one call may come from two versions of the file
  if it changes in between.
- **Impact:** small I/O cost (measured p99 is low); a determinism gap more than a speed one.
- **Recommendation:** load the autonomy policy with the Project (same file-time cache) into
  `ProjectContext`; compute `UnreadableRoot` once and pass it.
- **Effort:** S
- **Dependencies:** the wall's pinned policy (I2) replaces this read; do it then if not before.

---

### PERF-04: Performance tests and service metrics do not cover the service as it runs

- **Category:** Performance (measurement gap)
- **Severity:** Low
- **Evidence:** `tests/Apdlc.Tests/GuardPerformanceTests.cs:45` and `:162` build a rule list by hand:
  no `KillSwitchRule`, `ProjectAccessRule`, `ToolsRule`, `WriteOnceRule`, `CommitForbiddenRule`,
  `ClaimsRule`, no Project context, `NullAuditSink`, JIT not the AOT binary, no HTTP. The service
  records no latency (CTRL-05). `JsonLinesAuditSink.Record` (`Dispatcher.cs:201-243`) takes a
  process-wide lock and opens, appends and closes the day file on every call. Two stalls of 82 s and
  41 s in the v0.3.0 gate are unexplained (`docs/implementation-roadmap.md:643`).
- **Expected:** roadmap I1 exit "hook latency measured"; development.md gate "p99 under 100 ms".
- **Actual:** the replay gate measures p99 end to end (12 to 44 ms over releases), which is good;
  but the unit budget does not run `ServiceRules.Build`, and tail events cannot be attributed.
- **Recommendation:** run the 1 MB shapes through `ServiceRules.Build` with a Project fixture; record
  per-call and per-rule elapsed time in the audit; investigate the stalls with that data (GC pauses,
  antivirus on the audit file, the static audit lock, thread-pool starvation). Metrics: p50, p95,
  p99, max latency per event and tool; per-rule time share; regex timeouts; rule exceptions; request
  body size distribution; in-flight requests; working set and regex cache size; time to first answer
  after a restart.
- **Effort:** S to M
- **Dependencies:** CTRL-05. Cross-area: test auditor.

---

### PERF-05: Every pattern runs on the regex interpreter (conditional opportunity)

- **Category:** Performance (potential)
- **Severity:** Informational
- **Evidence:** patterns are strings compiled at run time (`Ps.Rx`, `new Regex(...)` without
  `Compiled`, which native AOT would ignore anyway); no `[GeneratedRegex]` in `src` (grep).
- **Recommendation:** only if PERF-04 shows regex matching dominating the 1 MB shapes, move the hot
  constant patterns to source-generated regexes, which work under native AOT. Not before measuring.
- **Effort:** M
- **Dependencies:** PERF-04.

---

### MAINT-01: Transitional mechanisms have become load-bearing without exit criteria in one place

- **Category:** Maintainability and technical debt
- **Severity:** Medium
- **Evidence:**
  - `src/Apdlc.Core/Rules/RemoteWritesRule.cs:357` `LegacyMarker` (`CLAUDE_REMOTE_WRITE_OK=1`,
    "ADR 0006, until action IDs"): the only approval route for remote writes and APPROVAL rows
    (`AutonomyRule.cs:107`, `:139-144`).
  - `src/Apdlc.Core/Projects/ProjectConfig.cs:301-302` `LegacyClaimsDir` and `ClaimStore.cs:34-38`
    `in_legacy`: the service reads the Project's own claims folder to follow releases made by the old
    PowerShell script (the largest false block of the second shadow read).
  - `src/Apdlc.Cli/Service.cs:59-60` `APDLC_PACKS` "until Project configuration loads" (it loads now;
    the variable stays as the default).
  - Store comments disagree on the SQLite date: `Dispatcher.cs:197-200` (I4), `ControlStore.cs:31` (I3),
    `ClaimStore.cs:7` (ADR 0004), decision log 2026-12-09 (I2 for the new records).
- **Expected:** each temporary mechanism has an owner increment and a removal condition.
- **Actual:** the conditions are spread over comments, the roadmap and the decision log.
- **Impact:** the risk that a "temporary" route (the model-written marker in particular) outlives
  its replacement; contradictory comments mislead the next contributor.
- **Recommendation:** one short table in the roadmap: mechanism, why, removal condition, increment;
  align the comments with it.
- **Effort:** S
- **Dependencies:** I2 (action IDs, wall).

---

### MAINT-02: RemoteWritesRule.cs holds eight types; packs are split across files by accident

- **Category:** Maintainability
- **Severity:** Low
- **Evidence:** `src/Apdlc.Core/Rules/RemoteWritesRule.cs` (899 lines): `RemoteWriteCheck`,
  `RemoteWritePack`, `RemoteWritePolicy`, `CoreRemoteWrites`, `AzureDevOpsPack`, `TfvcPack`,
  `McpTool`, `RemoteWritesRule`, `PowerShellText`; GitHub and GitLab packs are in `ForgePacks.cs`.
  `GitRunConfig.cs` (820) and `ShellWrites.cs` (791) are single static classes.
- **Recommendation:** one file per pack under `Rules/Packs/`, the policy and `McpTool` in their own
  files; a pure move done in a slice with no verdict change.
- **Effort:** S
- **Dependencies:** none.

---

### MAINT-03: Adding a rule or a pack depends on knowledge held in the Claude tooling, not the docs

- **Category:** Maintainability (onboarding)
- **Severity:** Low
- **Evidence:** `src/Apdlc.Core/Rules/ServiceRules.cs:14-19` is the single ordered rule list; the
  method lives in `.claude/skills/rule-slice/SKILL.md`. `docs/development.md` Layout still describes
  `src/Apdlc.Core` as "platform layer, privacy check; later the rules, spine and stores". The
  PowerShell-parity idiom (`Ps.Match` ignores case, `Ps.CMatch` does not; `Ps.cs:1-20`) is explained
  only in that file.
- **Impact:** a human contributor without the Claude tooling has no written path; the stale layout
  line misleads.
- **Recommendation:** a short "add a rule, add a pack" section in `docs/development.md` pointing at
  `ServiceRules`, the vector format and the pack record (after ARCH-03), plus one paragraph on the
  `Ps` idiom. Cross-area: documentation auditor.
- **Effort:** S
- **Dependencies:** ARCH-03.

---

### MAINT-04: Toolchain pins allow drift between machines

- **Category:** Maintainability (upgrade risk)
- **Severity:** Low
- **Evidence:** `global.json`: `11.0.101`, `rollForward: latestFeature` (any later feature band
  builds). CI selects it with `global-json-file` (`.github/workflows/ci.yml:63-65`). No
  `packages.lock.json` or central package management; `Microsoft.Extensions.Hosting.Systemd` and
  `.WindowsServices` 11.0.1 pinned by hand (`Apdlc.Cli.csproj`); test packages likewise.
  `TreatWarningsAsErrors` is set (`Directory.Build.props`); whether native AOT (ILC) warnings fail
  the publish is not verified here.
- **Impact:** a release built on a different SDK feature band than CI; a transitive package change
  without a diff. The task brief notes the local SDK does not match `global.json`.
- **Recommendation:** `RestorePackagesWithLockFile` with locked restore in CI; `rollForward:
  latestPatch` for release builds (or record why not); a CI assertion that the AOT publish emits no
  warning.
- **Effort:** S
- **Dependencies:** Dependabot configuration.

---

### MAINT-05: Three install scripts, about 2,000 lines, implement the same steps per OS

- **Category:** Maintainability
- **Severity:** Informational (skimmed only)
- **Evidence:** `src/Apdlc.Cli/ServiceScripts/linux.sh` (572), `macos.sh` (626), `windows.ps1` (884),
  embedded and printed by the binary; CI runs the install per OS (`ci.yml`, service install job).
- **Recommendation:** keep the CI matrix as the safety net; when a step is added, add it to all three
  in one change with a shared checklist in `ServiceScriptsTests`. No change proposed without a
  deeper read.
- **Effort:** n/a
- **Dependencies:** none.

---

## Specification and documentation findings (SPEC, DOC)


Repository: agentic-pdlc, `master` at 5cf217d (v0.3.0), audited 2026-12-16. Companion of
`spec-docs-report.md`. IDs: SPEC-nn for specification-to-implementation gaps, DOC-nn for
documentation quality. Severity scale: Critical, High, Medium, Low, Informational. Effort: S (under
a day), M (a few days), L (an increment or more). Paths are relative to the repository root.

Severity rationale (opinion): nothing here is Critical, since the guard still runs in shadow and no
finding lets a write through today that the docs promise to stop on the first Project's current
configuration. High is used where a configured policy is silently ignored or where the target
design misleads the next increment.

---

### SPEC-01: R11 restricted actions ignore the configured list (G07 and `restricted_actions`)

- **Category**: Specification traceability, divergence
- **Severity**: High
- **Evidence**: SPEC.md §6.2 R11 ("extended per Client through G07"), SEC-06; `src/Apdlc.Core/Rules/AutonomyRule.cs:7-13` (hard-coded list: SQL deletes and grants, cloud resource deletion, security policy changes); no occurrence of `restricted_actions` in `src/` (grep); `templates/.agentic/autonomy-policy.json` (`restricted_actions` array), `templates/.agentic/client.json` (`restricted_actions`, G07); `docs/security-and-autonomy.md:25` (first Project's G07 extends R11 with pushes, board writes, check-ins, runtime starts, messages and more), `:32-35`; `docs/decision-log.md:36` (the R11 decision does not mention G07).
- **Expected**: the R11 list is the default list plus the Client's and Project's G07 extensions; each is APPROVAL only and never passes at a looser row level.
- **Actual**: only the hard-coded categories are recognised. A G07 extension has no effect. The first Project's extensions are covered today only because R2, R3, R7 and R8 happen to sit at APPROVAL or FORBIDDEN; if a Project raises R7 push to AUTONOMOUS, a push its G07 lists as restricted passes.
- **Impact**: a configured restriction is silently not enforced; the template and security document lead the user to believe it is.
- **Recommendation**: either read `restricted_actions` (and the Client's list) and map each known name to a recognisable call class, refusing to load an unknown name (fail closed); or record in the decision log that G07 extensions are mapped onto matrix rows and that R11 recognises only the listed classes until I2, and annotate the template. Add vectors for a raised R7 with G07 listing pushes.
- **Effort**: M
- **Dependencies**: outstanding question 3 of the report (the user's intent for G07); rule-slice method (vectors, mutations).

### SPEC-02: Policy changes are neither audited nor loaded by hash (POL-04, §0.3)

- **Category**: Specification traceability, missing requirement and doc divergence
- **Severity**: Medium
- **Evidence**: SPEC.md §0.3 ("Every configuration change MUST produce an AuditEvent"), POL-04; `src/Apdlc.Core/Projects/AutonomyPolicy.cs:44-46` (file parsed on every call); `docs/security-and-autonomy.md:11` ("loaded by hash and audited"); `docs/decision-log.md:99` (2026-12-09, the service will pin each Project's policy: designed, not built).
- **Expected**: a change of `.agentic/*.json` produces an audit event with the new hash and who approved it.
- **Actual**: a session's edit is asked (`core.self-protection`) and the tool call is audited as a hash, but the change itself is not recorded; an edit made outside a session leaves no trace; the guard applies whatever file is present at the next call.
- **Impact**: no record of which policy version decided a verdict; the security document states a control that does not exist.
- **Recommendation**: correct `security-and-autonomy.md:11` now (state "asked; pinning and audit with the wall, I2"); when building the pin, record a config-change event with the file hash on each load that differs from the last.
- **Effort**: S (doc), M (code, part of I2)
- **Dependencies**: the wall design (policy pin).

### SPEC-03: Templates and docs announce checks and keys that nothing reads

- **Category**: Documentation vs code
- **Severity**: Medium
- **Evidence**: `templates/.agentic/client.json:2-3` ("the copies must be identical (apdlc doctor checks it)"); `docs/architecture.md:125-127`; `docs/security-and-autonomy.md:166`; no reference to `client.json` or `operator.json` in `src/` (grep); `src/Apdlc.Core/Projects/ProjectConfig.cs:59-84` (keys read); `templates/.agentic/autonomy-policy.json` (`limits`, `escalation`, `restricted_actions`, `human_coordination`, `kill_switch_seconds`), `templates/.agentic/project.json` (`checks`, `board`, `environments`, `telemetry`, `products`, `project.client`), `templates/.agentic/economic-policy.json` (whole file); SPEC.md §0.3, §15.2.
- **Expected**: a template distinguishes keys in force from keys reserved for a later increment; no document claims a check that does not run.
- **Actual**: `doctor` does not check `client.json`; most template keys are not read, with no marker.
- **Impact**: a user filling the template believes limits, restrictions and Client constraints are enforced (for instance `autonomous_prs_per_day: 3`).
- **Recommendation**: annotate every unread key with the increment that will read it; remove the `doctor` claim or implement it (small: hash compare of `client.json` across registered Projects with the same `client`).
- **Effort**: S
- **Dependencies**: none.

### SPEC-04: Audit content falls short of SEC-14, and the kill switch's author is self-declared

- **Category**: Specification traceability, partial
- **Severity**: Medium
- **Evidence**: SPEC.md SEC-14 (agent identity and role, triggering event, input references, decision, tool actions, permissions used, policy and budget decisions); `src/Apdlc.Core/Hooks/Dispatcher.cs` `AuditEvent` record (at, session, event, tool, cwd, input hash and length, mode, decision, rule ids, key hash); `src/Apdlc.Cli/Program.cs:88-89` (`--by`), `:118`, `:127` and `:147` (`by ?? "user"`); `src/Apdlc.Core/Control/ControlStore.cs` (`set_by` logged).
- **Expected**: each audit event carries who acted (session and agent role), why (the deciding reasons or a reference to them) and under which policy version; the control log's author is established by the service, not by the caller.
- **Actual**: no agent role, no reason text or reason id, no policy hash; `set_by` is whatever the caller passes, "user" by default, including when a session runs `apdlc kill`.
- **Impact**: the audit cannot show which policy decided, and the control log can say "user" for a session's act. Cross-area: security.
- **Recommendation**: add the deciding rule's reason code and the policy hash (SPEC-02) to the audit line; set `set_by` in the service from the transport (socket peer or door), keep the caller's value only as a note.
- **Effort**: M
- **Dependencies**: SPEC-02; the runtime-edge refactor (neutral call model) if the audit shape changes.

### SPEC-05: Interim stores depart from ADR 0004 and SPEC §15.2 partitioning; three different migration dates

- **Category**: Specification traceability, divergence (recorded)
- **Severity**: Medium
- **Evidence**: ADR 0004 (`docs/architecture-decisions/0004-datastore-sqlite-per-project.md`, Decision); SPEC.md §15.2 ("runtime data ... partitioned by Client and Project"), SEC-15; `docs/decision-log.md:102` (departure recorded 2026-12-09, "SQLite starts with I2's records"); `src/Apdlc.Core/Control/ControlStore.cs:31` ("moving to the control table of system.db with I3"); `src/Apdlc.Core/Hooks/Dispatcher.cs:198-199` (audit "Moves to the insert-only SQLite table of ADR 0004 with the work-item spine (I4)"); `src/Apdlc.Core/Projects/ClaimStore.cs:7` ("SQLite later").
- **Expected**: one stated plan for when each store moves, and runtime data partitioned per Client.
- **Actual**: one audit file per day for every Project and Client (each line holds `cwd`), `control.json`, one claim file per resource; I2, I3 and I4 are each named as the migration point.
- **Impact**: the interim audit mixes Clients' paths in one file, which SEC-15 forbids as a target; readers cannot tell when the departure ends.
- **Recommendation**: add to the decision-log row an exit increment per store, align the code comments, and, if cheap, write the audit under `audit/<project-id>/` now.
- **Effort**: S (record), M (partitioned audit)
- **Dependencies**: DOC-06.

### SPEC-06: Kill switch: as built differs from the target text, and an unreadable state reads as "off"

- **Category**: Specification traceability and documentation vs code
- **Severity**: Medium
- **Evidence**: SPEC.md SEC-11, FR-029, AT-30; `docs/architecture.md:118-120` and `docs/security-and-autonomy.md:118-121` (switch in `system.db`, "denies every tool call of system-started runs"); `src/Apdlc.Core/Rules/KillSwitchRule.cs:63-67` (every non-read call of the Project, or of all, denied, interactive sessions included); `src/Apdlc.Core/Control/ControlStore.cs:63-66` (`IOException` with no cache returns `ControlState.Empty`).
- **Expected**: one statement of what the switch stops, and a store read that fails closed.
- **Actual**: the target paragraph and the "as built" paragraph of security-and-autonomy.md describe different scopes; architecture.md has only the target. An I/O error on the first read of `control.json` makes the service behave as if no switch were set.
- **Impact**: the user may misjudge what `apdlc kill` does; a transient read error can drop an active kill switch (cross-area: security).
- **Recommendation**: record the as-built scope as a decision (it is stricter, which the spec allows), update architecture.md §4; treat an unreadable control file with no cached state as "kill all" or as a rule error (the rule is fail closed).
- **Effort**: S
- **Dependencies**: none.

### SPEC-07: R1 scope and Client isolation are absent, with no interim statement

- **Category**: Specification traceability, not yet scheduled with an exposure
- **Severity**: Low
- **Evidence**: SPEC.md §6.2 R1 ("within granted scopes"), FR-033, SEC-15; reads pass every rule (`Dispatcher.CanChange`, `KillSwitchRule.OnlyReads`); `docs/requirements.md:40` (FR-033 "per-Project data roots today; partitions per Client in I2 and I6").
- **Expected**: an interim statement that reads are not scoped until I2 or I6.
- **Actual**: a session in one Project can read any file the user can, including another Client's Project; requirements.md suggests partial isolation exists through "per-Project data roots" (there is one data root).
- **Impact**: low today (one Client registered, decision log 2026-11-28), grows with the second Client.
- **Recommendation**: state the limit in the CHANGELOG known limits and requirements.md; make "second Client registered" a trigger in the roadmap for the read-scope rule.
- **Effort**: S
- **Dependencies**: none.

### SPEC-08: Hook events reduced from seven to three without a record

- **Category**: Decision without record
- **Severity**: Low
- **Evidence**: ADR 0005 Decision (PreToolUse, PostToolUse, UserPromptSubmit, Stop, SessionStart, SessionEnd, SubagentStop); `plugins/apdlc-core/hooks/hooks.json` (three events); roadmap I2 row (UserPromptSubmit capture); decision log 2026-12-09 (line 98, managed hooks: PreToolUse, PostToolUse, SessionEnd).
- **Expected**: a decision-log row naming which events come with which increment.
- **Actual**: only UserPromptSubmit is scheduled (I2); SubagentStop (admission release, architecture.md:104), SessionStart and Stop have no plan.
- **Impact**: ADR 0005 reads as built when it is not; architecture §4 relies on `SubagentStop`.
- **Recommendation**: one decision-log row mapping each event to its increment.
- **Effort**: S
- **Dependencies**: none.

### SPEC-09: Two definitions of a read-only tool

- **Category**: Specification traceability, consistency (cross-area: architecture)
- **Severity**: Low
- **Evidence**: `src/Apdlc.Core/Hooks/Dispatcher.cs:65-66` (Read, Grep, Glob, LS, NotebookRead, WebSearch, WebFetch, ToolSearch); `src/Apdlc.Core/Rules/KillSwitchRule.cs:19` (Read, Glob, Grep, LS, NotebookRead, TodoWrite, ToolSearch, AskUserQuestion); SPEC §6.4 ("every read within R1"), SEC-17; `docs/security-and-autonomy.md:138`.
- **Expected**: one list of read tools, used for fail closed, the kill switch and R1.
- **Actual**: the kill switch refuses WebFetch and WebSearch, while a rule error lets them pass; TodoWrite and AskUserQuestion are the reverse.
- **Impact**: small; the kill switch is the stricter side for web reads. The risk is drift as tools are added (the `ToolTables` table is a third list).
- **Recommendation**: derive both from `ToolTables` with an explicit "reads" attribute, and document it once.
- **Effort**: S
- **Dependencies**: runtime-edge refactor (neutral tool kinds) would absorb it.

### SPEC-10: No single requirement status register (SPEC §15.1)

- **Category**: Traceability, documentation hierarchy
- **Severity**: Medium
- **Evidence**: SPEC.md §15.1 (`docs/requirements.md`: "Status of every requirement"); `docs/requirements.md:1-46` (FR and UR only, version 2 of 2026-11-29, "Plan" column, no status values beyond "not started" and "partial"); `docs/security-and-autonomy.md:150-169` (SEC table without status, mixing built and target); `docs/acceptance-tests.md`; roadmap Progress. Stale entries: FR-020 "per-Project databases" (none exist), FR-030 planned "I4" while claims ship since I1.
- **Expected**: one place that gives, for every FR, R row, POL, SEC, ECON and AT, its status and evidence.
- **Actual**: status spread across four documents, none complete; R rows, POL, SEC and ECON have no status anywhere.
- **Impact**: this audit had to rebuild the matrix from code; the next reviewer will too. Divergence goes unnoticed (SPEC-01 and SPEC-02 are examples).
- **Recommendation**: extend requirements.md with the matrix of `spec-docs-report.md` §2 (status plus evidence: rule id, vector file, test class); make other documents point to it.
- **Effort**: M
- **Dependencies**: none.

### SPEC-11: acceptance-tests.md does not record the commit or the automated evidence

- **Category**: Traceability
- **Severity**: Low
- **Evidence**: `docs/acceptance-tests.md:50-51` ("Results are recorded here with the commit they ran at"); no row names a commit; AT-36 (line 41) cites the manual container stop of 2026-11-28, while `tests/Apdlc.Tests/HookScriptTests.cs` automates it (`Service_down_exits_2`, `A_dead_socket_exits_2_and_never_tries_tcp`); SPEC.md §13 ("Each test MUST be automated and repeatable").
- **Expected**: each green row names its automated test and the commit or release it last passed at.
- **Actual**: neither; AT-36's evidence is the manual run.
- **Impact**: readiness cannot be reconstructed per release.
- **Recommendation**: add "Evidence" and "Last green at" columns; cite `HookScriptTests` for AT-36.
- **Effort**: S
- **Dependencies**: SPEC-10.

---

### DOC-01: architecture.md is stale against the decisions of 2026-11-30 and 2026-12-09

- **Category**: Outdated document, hierarchy conflict
- **Severity**: High
- **Evidence**: `docs/architecture.md:3-9` (v1.2, 2026-11-29); `:90-92` ("The dispatcher lets the matching command through once"); `:36-44` (component view without route tiers, nonce door, executor, presence credential); decision-log rows of 2026-11-30 (line 48, provider-neutral adapter), 2026-12-09 (lines 98 to 104: managed hooks, policy pinned in the service, walled writes executed by the service, ADR 0006 and 0009 amended, route tiers, wall risks), 2026-12-09 (lines 56 to 58, tiers and nonce door, built); SPEC.md §15.1 ("kept current whenever the implementation changes materially").
- **Expected**: the target architecture reflects accepted decisions; it is the document I2 will be built from.
- **Actual**: the approved-write flow, hook registration, component view and policy loading describe the superseded design; built features (tiers, nonce door) are absent.
- **Impact**: the next increment (I2, the wall) starts from a target document that contradicts its own design; reviewers comparing a change to architecture.md will flag correct work or miss wrong work.
- **Recommendation**: version 1.3 of architecture.md: the wall's executor and presence flow, managed hooks, the policy pin, route tiers and the nonce door, the runtime-edge adapter; tag each section built, designed or planned.
- **Effort**: M
- **Dependencies**: none; best done before the I2 plan.

### DOC-02: security-and-autonomy.md contradicts itself and the code in places

- **Category**: Outdated document, documentation vs code
- **Severity**: Medium
- **Evidence**: `docs/security-and-autonomy.md:75-77` (`.mcp.json` and `launch.json` residuals "until slice (b)") against `:206-214` of the same file and `docs/decision-log.md:81` (guarded since slice (b), merged #48); `:47-48` ("A module that errors fails closed for R13 and R11") against `src/Apdlc.Core/Hooks/Dispatcher.cs:31-36` (any rule error refuses any changing call); `:11` (see SPEC-02); `:256` ("at most two writer sessions per PC": nothing enforces it; template `writer_sessions_per_pc` unread); `:118-126` vs `:128-148` (SPEC-06); header still "Version 2, 2026-11-29" though edited after.
- **Expected**: one consistent description, versioned when edited.
- **Actual**: stale residuals and wording next to updated paragraphs.
- **Impact**: a reader cannot tell which control is in force.
- **Recommendation**: remove the closed residuals, align the error-handling sentence with SEC-17 as built, mark the writer-session limit as I3, bump the version line.
- **Effort**: S
- **Dependencies**: none.

### DOC-03: README figures are stale

- **Category**: Outdated document
- **Severity**: Low
- **Evidence**: `README.md:54-55` ("test vectors (2,311)", "measured on 48,804 real calls"); counted: 3,356 vectors in 42 JSON files under `tests/vectors` (matches the roadmap's #55 entry); roadmap v0.3.0 entry (gate of 87,099 recorded calls).
- **Expected**: the README's numbers match the release it names (v0.3.0, README:5).
- **Actual**: numbers from v0.2.x.
- **Impact**: minor; erodes trust in the other figures.
- **Recommendation**: drop exact counts from the README or check them in a unit test (as `UsageDocTests` does for usage.md).
- **Effort**: S
- **Dependencies**: none.

### DOC-04: Roadmap Progress is hard to read and internally inconsistent

- **Category**: Document quality
- **Severity**: Medium
- **Evidence**: `docs/implementation-roadmap.md:34` ("One entry per slice below, newest last") against the slice (a) entries of 2026-12-10 (from line 686) placed after the v0.3.0 entry of 2026-12-16 (line 640); line 30 (the I1 Progress cell, one paragraph of about 250 words); line 775 ("Backup target (I07) | I0 backup script" while I0 is done); line 777 ("§10.4", a spec 2.2 section; SPEC 3.0 §10 has no subsections; the ADR README maps §10.4 to §8.4 but this table is not covered); the increments table row I0 ("as the native fallback", superseded by ADR 0012); v0.3.0 "Not installed" (possibly stale, unverified).
- **Expected**: Progress answers "where does it stand" in a few lines per increment; entries ordered as stated; open questions current.
- **Actual**: a work journal of 777 lines with ordering exceptions and stale questions.
- **Impact**: the declared source of "what is built" (CLAUDE.md) is costly to read; stale questions may be mistaken for open work.
- **Recommendation**: keep one row per increment with state, date and next step; move slice detail to the CHANGELOG or a per-increment journal; fix ordering or the sentence; refresh the open questions.
- **Effort**: M
- **Dependencies**: none.

### DOC-05: Decision-log table out of order, and one row breaks the table

- **Category**: Document quality
- **Severity**: Low
- **Evidence**: `docs/decision-log.md:96-104` (rows dated 2026-11-29 and 2026-12-09 after the row of 2026-12-16 at line 95); line 22 holds `` `|| exit 2` `` inside a code span in a table cell: in GitHub-flavoured Markdown an unescaped pipe splits the cell, so the By, Type and Reference columns of that row render wrong.
- **Expected**: rows in date order (or a stated order), every row with the header's column count.
- **Actual**: as above.
- **Impact**: readers scanning by date miss nine wall decisions; one row is misattributed when rendered.
- **Recommendation**: move the nine rows to their dates or state "appended in merge order"; escape the pipes (`\|\|`); add a column-count check to `hygiene.sh`.
- **Effort**: S
- **Dependencies**: none.

### DOC-06: data-model.md documents only the future schema

- **Category**: Documentation vs code
- **Severity**: Medium
- **Evidence**: `docs/data-model.md:1-65` (SQLite tables only); actual stores: `src/Apdlc.Core/Hooks/Dispatcher.cs` `JsonLinesAuditSink` (fields at, session, event, tool, cwd, inputSha256, inputLength, keySha256, mode, decision, rules), `src/Apdlc.Core/Control/ControlStore.cs` (`control.json`, `control-log.jsonl`), `src/Apdlc.Core/Projects/ClaimStore.cs` (claim files: resource, session, since, last, detail, in_legacy), `service.json`, `transcripts.path` (Program.cs `GrantedTranscripts`), nonce files; `docs/usage.md:328-330` (one sentence).
- **Expected**: SPEC §15.1 "the concrete schema (§12)", which today is these files.
- **Actual**: no schema of what exists; `apdlc compare`, `backup --import` and the I2 migration depend on these formats.
- **Impact**: a migration or an external reader of the audit has to read code.
- **Recommendation**: add an "As built (interim)" section with each file's fields and owner, and the planned migration increment.
- **Effort**: S
- **Dependencies**: SPEC-05.

### DOC-07: "Pack" is defined as a plugin; packs are compiled rules

- **Category**: Outdated definition
- **Severity**: Low
- **Evidence**: `docs/requirements.md:78` ("Pack: A plugin for one technology"); `docs/architecture.md:24-25` ("delivered as Claude Code plugins ... in three layers"), `:54` (pack plugins "planned"); ADR 0002 Decision 2; `docs/decision-log.md:28` (pack rules compiled into the service, a pack plugin comes only with skills or agents); `src/Apdlc.Core/Rules/RemoteWritesRule.cs:64-72` (`KnownPacks`, including an empty `dotnet` pack); `docs/usage.md:15` (lists four packs, not `dotnet`).
- **Expected**: the glossary follows the decision log.
- **Actual**: as above.
- **Impact**: confusion about where a pack's rules live and what `packs` accepts.
- **Recommendation**: redefine "Pack" as "a named rule set compiled into apdlc, enabled per Project; it may later ship a plugin with skills or agents"; list `dotnet` in usage.md or remove it.
- **Effort**: S
- **Dependencies**: none.

### DOC-08: development.md partly stale

- **Category**: Outdated guide
- **Severity**: Low
- **Evidence**: `docs/development.md:12` ("Apdlc.Core: platform layer, privacy check; later the rules, spine and stores"); `:7-16` (layout omits `tests/vectors`, `plugins/`, `tools/replay`); `:73` (Docker AutoStart: "the hook shim fails closed while Docker is down", true only for the container form since ADR 0012); `:109` ("The running apdlc container is not touched", production is now the native service); `:21-22` (`dotnet build` then `dotnet test --no-build`, Debug) against CLAUDE.md and `docs/acceptance-tests.md:50` (`dotnet test --configuration Release`).
- **Expected**: the developer guide matches the current layout and the CI configuration.
- **Actual**: as above.
- **Impact**: minor; a developer may run tests in a different configuration than CI and the acceptance record.
- **Recommendation**: update the layout table and the two container sentences; state one test command.
- **Effort**: S
- **Dependencies**: none.

### DOC-09: Plans carry no status; checkboxes are never ticked

- **Category**: Document quality
- **Severity**: Low
- **Evidence**: `docs/superpowers/plans/*.md` (five plans: 29, 62, 54, 42 and 83 open checkboxes, 0 ticked); the guard-layer, native-service and guard-hardening plans were executed (roadmap Progress); the runtime-edge plan was not (no `Apdlc.Core.Calls` namespace in `src/`) and was written on 2026-11-30, before the hardening slices it must now sit on.
- **Expected**: a status line (executed in #nn, in progress, not started, superseded).
- **Actual**: none.
- **Impact**: an agent following "use executing-plans" on an executed or stale plan redoes or conflicts with work.
- **Recommendation**: add a status line on merge; mark the runtime-edge plan "to be revised against v0.3.0 before use".
- **Effort**: S
- **Dependencies**: none.

### DOC-10: Undocumented `--by` option and plugin version

- **Category**: Code behaviour undocumented
- **Severity**: Low
- **Evidence**: `src/Apdlc.Cli/Program.cs:88-89` (`--by` for kill, resume, revoke, restore) absent from `WriteHelp` (`:1008`, `:1010`) and `docs/usage.md:177-204`; `plugins/apdlc-core/.claude-plugin/plugin.json:3` (`"version": "0.1.0"`) while the product is 0.3.0 (`Directory.Build.props:11`), with no record of the plugin's own versioning.
- **Expected**: every CLI option in help and usage.md; a stated rule for the plugin version.
- **Actual**: as above.
- **Impact**: minor; `--by` also feeds SPEC-04.
- **Recommendation**: document or remove `--by` (prefer the service setting the author); state that the plugin version moves only when the hook registration changes, or tie it to the release.
- **Effort**: S
- **Dependencies**: SPEC-04.

### DOC-11: The audit keeps the working directory in clear; the docs say hashes only

- **Category**: Documentation vs code, privacy
- **Severity**: Low
- **Evidence**: `src/Apdlc.Core/Hooks/Dispatcher.cs` (`AuditEvent.Cwd`, written by `JsonLinesAuditSink.Record`); `docs/usage.md:328-329` ("time, session, tool, decision, rules, hashes of the input"); `README.md:70` ("The audit keeps hashes of commands, never their text").
- **Expected**: the documentation lists every field, so the user knows that Project paths (which may contain client names) are in the audit.
- **Actual**: `cwd` and `session` are stored in clear and not mentioned.
- **Impact**: matters for retention and for SEC-15 (SPEC-05); the data root is protected by ACLs, so exposure is limited to elevated readers and backups.
- **Recommendation**: list the fields in usage.md and data-model.md; consider storing a Project id instead of the path.
- **Effort**: S
- **Dependencies**: DOC-06.

### DOC-12: A full worktree inside the repository folder

- **Category**: Process, document duplication
- **Severity**: Low
- **Evidence**: `git worktree list` shows `.claude/worktrees/<name>` at 5cf217d (detached); `.gitignore:31` ignores `.claude/worktrees/`; CLAUDE.md "Worktrees ... never beside or inside the repository (a worktree's `.git` file holds the repository's path, which the whole-tree name check refuses)".
- **Expected**: no worktree under the repository folder, per CLAUDE.md, or a CLAUDE.md note that app-created worktrees are an exception and how the whole-tree name check treats them.
- **Actual**: every document exists twice in the working folder; whole-tree searches and the whole-tree `check-names` scan see the copy (its effect on the name check is unverified).
- **Impact**: confusing search results; a possible false failure of the pre-commit name check.
- **Recommendation**: remove the worktree once its session ends (`git worktree remove`), or document the exception.
- **Effort**: S
- **Dependencies**: outstanding question 4 of the report.

### DOC-13: Superseded ADR text is mapped for 0008 and 0011, not for 0005

- **Category**: Hierarchy, ADR hygiene
- **Severity**: Informational
- **Evidence**: `docs/architecture-decisions/README.md:17-19` (0008 and 0011 "superseded by 0012"); ADR 0005 "Transport and failure" ("tells the user to start the container", "the native fallback"); ADR 0011:14,19 (port 7600; current 27613, development.md:49).
- **Expected**: the ADR index flags every accepted ADR whose text a later decision changed.
- **Actual**: 0005's transport paragraph is out of date without a pointer. The section-number mapping table in the ADR README (lines 32-46) is good practice and works.
- **Impact**: small.
- **Recommendation**: add "transport paragraph superseded by 0012" to 0005's index row.
- **Effort**: S
- **Dependencies**: none.

---

### Summary by severity

| Severity | IDs |
|---|---|
| Critical | none |
| High | SPEC-01, DOC-01 |
| Medium | SPEC-02, SPEC-03, SPEC-04, SPEC-05, SPEC-06, SPEC-10, DOC-02, DOC-04, DOC-06 |
| Low | SPEC-07, SPEC-08, SPEC-09, SPEC-11, DOC-03, DOC-05, DOC-07, DOC-08, DOC-09, DOC-10, DOC-11, DOC-12 |
| Informational | DOC-13 |

Cross-area notes for the other auditors: SPEC-06 (kill-switch store fails open on a first-read
I/O error) and SPEC-04 (self-declared `set_by`) are security; SPEC-09 (read-tool lists) is
architecture; DOC-12 touches the private-name check.

---

## Testing findings (TEST)


Audit of the repository at HEAD 5cf217d (master, v0.3.0), 2026-12-16. Analysis only: no test was run
locally (the local SDK does not match `global.json`); CI evidence is the `ci` run of the v0.3.0 merge
on master (2026-12-16, both test jobs green: Linux 1063 passed / 11 skipped, Windows 1067 passed /
7 skipped, total 1074 each). Line numbers refer to the files at that commit.

Severity scale: Critical (a defect can reach enforcement unseen and break the safety goal), High
(an important property has no automated verification), Medium (a real gap or a misleading
signal), Low (hygiene or local improvement), Informational.

---

### TEST-01: No verdict is ever verified through the native AOT binary and the real hook path

- **Category:** End-to-end / build-artifact verification
- **Severity:** High
- **Evidence:**
  - `.github/workflows/ci.yml:66-73`: the test job runs `dotnet test` (JIT, in-process), then publishes AOT and runs only `apdlc version` and `apdlc help`.
  - `.github/workflows/ci.yml:106` and `:141`, `:210`: the service-install job sends one payload, a `Read` with empty input, which every rule passes; no deny, ask, or kill-switch answer is checked through `send.sh`, the socket and the installed AOT service.
  - `tests/Apdlc.Tests/GuardVectorTests.cs:176-203`, `tests/Apdlc.Tests/RemoteWritesVectorTests.cs:111-165`: all ~3,356 vectors are evaluated by constructing `Dispatcher` in the test process.
  - `src/Apdlc.Cli/Apdlc.Cli.csproj`: `PublishAot` and `IsAotCompatible` with `TreatWarningsAsErrors` (`Directory.Build.props`) catch trim warnings at build time, but not behavioural drift (regex engine options, source-generated JSON contexts, `LibraryImport` stubs, embedded resources).
- **Expected:** at least a representative subset of vectors (one per rule family, with allow, ask and deny) replayed against the published binary, through the service and the hook script, on each OS the release ships.
- **Actual:** the AOT binary is only proven to start and to allow one read.
- **Impact:** a rule that behaves differently under native AOT (a reflection-dependent path, a regex construct, a JSON context missing a type, a resource not embedded) would pass CI and ship. Because the guard fails closed on exceptions, the likeliest symptom is mass false denies after install, but a silent allow cannot be excluded. This is the product the user installs; the JIT test suite is a proxy for it.
- **Recommendation:** add a CI step after the AOT publish that starts `apdlc serve` (or uses the installed service in the service-install job) and replays a vector subset through `send.sh` (or `curl` to `/hook/PreToolUse`), asserting the JSON `permissionDecision`. The existing `apdlc vectors` verb (Project vectors, `src/Apdlc.Core/Projects/ProjectVectors.cs`) suggests a cheaper route: a `--system` mode that replays `tests/vectors` inside the AOT binary. Include one enforce-mode deny, one ask, one kill-switch refusal and one malformed payload (exit 2).
- **Effort:** M
- **Dependencies:** none; complements TEST-07.

### TEST-02: No concurrency test anywhere, while the service judges parallel hook calls against shared state

- **Category:** Concurrency
- **Severity:** High
- **Evidence:**
  - No test uses `Parallel.`, `Task.WhenAll`, a `Barrier` or threads to drive the dispatcher (search over `tests/Apdlc.Tests/*.cs`, no match).
  - `src/Apdlc.Core/Rules/ProjectRules.cs:80-140` (`ClaimsRule`): a claim is read in PreToolUse and written later as an effect; two sessions calling at the same time can both see the resource free and both claim it (check-then-act across requests).
  - `src/Apdlc.Core/Projects/ClaimStore.cs:102-106`: `File.WriteAllBytes` in place (no temp file and rename), under a process-wide static lock; a reader in another process (the Project's legacy scripts, `LegacyClaimsTests`) can observe a truncated file, which the code then treats as `Unreadable`.
  - `src/Apdlc.Core/Shell/GitCallAnalysis.cs:73-90`, `src/Apdlc.Core/Shell/ShellWrites.cs:592-630`: static single-entry caches shared by every request, designed for atomic reference swap (comments say so) but never exercised concurrently.
  - `src/Apdlc.Core/Hooks/Dispatcher.cs:203`, `:238-243`: the audit sink lock is in-process only.
  - `docs/acceptance-tests.md:23`: AT-17 itself calls for "real (concurrency test)", status planned.
- **Expected:** a stress test that dispatches the same vector set from N threads (mixed texts and shells) and asserts every verdict equals the sequential verdict; a claims test with two sessions racing for one resource; an audit test with parallel writers asserting no lost or torn line.
- **Actual:** all tests are sequential; correctness under concurrency rests on code comments.
- **Impact:** Claude Code issues parallel tool calls in one turn, and several sessions run at once. A race in the caches would give a verdict computed for another command (a safety defect), and a claims race lets two writers own one checkout (the very conflict the rule exists to stop). These defects are intermittent and will not show in a sequential suite.
- **Recommendation:** add `ConcurrencyTests` (marked so it runs in its own collection): (1) differential parallel replay of `GuardVectorTests` inputs, 8 to 32 workers, several iterations, compare with a sequential baseline; (2) two `ClaimsRule` evaluations released by a `Barrier` on the same resource, assert at most one session holds it afterwards, or document the accepted race; (3) parallel `JsonLinesAuditSink.Record` from two sink instances (two processes in production, see Service) and count valid JSON lines. Consider write-to-temp-and-rename in `FileClaimStore.Write`.
- **Effort:** M
- **Dependencies:** none.

### TEST-03: About 950 remote-write vectors never pass through the whole service rule set

- **Category:** Test design / integration between rules
- **Severity:** Medium
- **Evidence:**
  - `tests/Apdlc.Tests/RemoteWritesVectorTests.cs:111-165`: the files `core/remote-writes.json` (68), `core/posix-shell.json` (83), `core/guard-parity.json` (102), `core/replay-regressions.json` (43), `packs/azure-devops/remote-writes.json` (287), `packs/azure-devops/guard-parity.json` (19), `packs/tfvc/remote-writes.json` (26), `packs/github/remote-writes.json` (173), `packs/gitlab/remote-writes.json` (150) run against `RemoteWritesRule` alone; kind `shell` even calls `rule.Verdict(...)` directly, outside the dispatcher (line 146).
  - By contrast `tests/Apdlc.Tests/GuardVectorTests.cs:160-169` replays every `call` vector a second time through `ServiceRules.Build(...)`, the exact list the service runs.
  - `tests/Apdlc.Tests/VectorRuleTests.cs:191-201`: the commit-message and em dash `e2e` vectors run `CoreRules.All` only.
- **Expected:** every vector expecting `allow` is also allowed by the full service rule set (or carries a `service` field explaining why not), as for the `call` files.
- **Actual:** the largest and oldest vector families do not check that another rule (self-protection, tools, egress, destructive-local, write-once, claims) refuses or asks what remote-writes passes.
- **Impact:** false blocks from rule interaction are caught only by the shadow replay on real transcripts, which is manual and out of the repository. The shadow week already found false blocks of exactly this type (roadmap, 2026-12-09 entries).
- **Recommendation:** convert `shell` and `mcp` kinds to a dispatcher call and add the same whole-service pass `GuardVectorTests.Run` uses; record intended differences in a `service` field. Expect a short tail of new `service` annotations the first time.
- **Effort:** S to M
- **Dependencies:** none.

### TEST-04: Mutation testing is manual, unreproducible, and its results are prose

- **Category:** Test effectiveness
- **Severity:** Medium
- **Evidence:**
  - `.claude/agents/mutation-tester.md`: hand-picked mutations, applied by an agent with Edit, judged by grepping `dotnet test` output, files restored with `cmp`.
  - `docs/implementation-roadmap.md:106`, `:125`, `:174-175`, `:565-567`, `:594-598`, `:607-609`: counts recorded as text ("48 mutations, 36 killed, 12 survived: 3 equivalent"); no list of the mutants, no artifact, no reproducible run.
  - `.github/workflows/ci.yml`: no mutation job; no tool such as Stryker.NET referenced.
- **Expected:** a reproducible mutation run over `src/Apdlc.Core/Rules` and `src/Apdlc.Core/Shell` with a recorded score and a list of surviving mutants, rerunnable after any refactor.
- **Actual:** the discipline is strong (vectors added for survivors), but mutations are chosen by the author of the change, coverage of mutation operators is unknown, and a score regression after later refactors would go unnoticed. "Equivalent" verdicts are self-assessed.
- **Impact:** confidence in the 3,356 vectors is real but not measurable over time; large files such as `RemoteWriteAnalyzer.cs` (3,096 lines) and `GitRunConfig.cs` (820) may hold branches no vector pins.
- **Recommendation:** run Stryker.NET (or an equivalent) on a schedule or by `workflow_dispatch`, scoped per file to keep run time sane, publish the HTML report as an artifact, and record the score per file in the roadmap. Keep the targeted agent runs for slices. Store each slice's mutant list (file, line, operator, outcome) next to the roadmap entry.
- **Effort:** M (L for a full first run on the shell analyzer)
- **Dependencies:** TEST-10 (coverage first shows which files are worth mutating).

### TEST-05: Security tests that never run in CI, and tests that "skip" by passing

- **Category:** Platform coverage / signal quality
- **Severity:** Medium
- **Evidence:**
  - `tests/Apdlc.Tests/ServiceClientTests.cs:633` (`An_unelevated_client_cannot_create_an_administrators_nonce_file`, `[WindowsUnelevatedFact]`, defined at `:1247-1260`): skipped on Linux by OS and on Windows because the GitHub runner is elevated (CI log 2026-12-16, both jobs list it as skipped). Same for `tests/Apdlc.Tests/NonceDoorTests.cs:647` (`Windows_facts_do_not_trust_a_file_the_user_owns`) and the Windows "handed to the service account" cases.
  - Early `return` instead of a skip, so the test is reported as passed: `tests/Apdlc.Tests/NonceDoorTests.cs:326-328`, `:371-373`, `:384-386`, `:417-419`, `:449`, `:513-515`, `:528-530`, `:542-544`, `:557-559`, `:571-573` (Windows-unelevated only, so it passes vacuously on the elevated runner), `:596-598`; `tests/Apdlc.Tests/RouteTierTests.cs:283`; `tests/Apdlc.Tests/ServeServiceTests.cs:156`.
  - `.github/workflows/ci.yml:186-192`: only the Root category has a gate (`Passed: [1-9]`, `Skipped: 0`).
- **Expected:** every security property of the nonce door has a CI job where it actually runs; a test that cannot run reports Skipped with a reason; the expected skip set per job is pinned so a new skip fails the build.
- **Actual:** the unelevated-Windows half of the door's trust model is proven only on a developer machine (if at all); 11 to 18 vacuous passes inflate the green count; a test silently becoming skipped (for example a bash or privilege change on the runner) is not noticed.
- **Impact:** the nonce door is the guard against a session forging an elevated control call (see the project's threat model: must hold against a bypassing session). A regression in the unelevated path would ship.
- **Recommendation:** (1) add a Windows step that runs the `WindowsUnelevated` category as a standard user (create a local user and `runas`/`Start-Process -Credential`, or a scheduled task under a limited token), gated like the Root step; (2) replace `return; // skipped` with `Assert.Skip` style dynamic skips (xunit v3 `Assert.Skip`, or `SkippableFact` on v2); (3) pin the expected skipped test names per job from the TRX and fail on drift.
- **Effort:** M
- **Dependencies:** an xunit v3 move makes (2) simpler (the suite is on xunit 2.9.3).

### TEST-06: Wall-clock assertions in the unit suite, some single-shot and run in parallel

- **Category:** Flakiness / performance verification
- **Severity:** Medium
- **Evidence:**
  - `tests/Apdlc.Tests/GuardPerformanceTests.cs:17`, `:110` (50 ms), `:160` (100 ms), `:245` (300 ms): best of three, in a non-parallel collection (`:263-264`). Reasonable mitigation.
  - `tests/Apdlc.Tests/GuardPathsTests.cs:171-176` (1 s), `:375-380` (100 ms), `:389-394` (100 ms): single measurement, file system work, in the default parallel collections.
  - The budgets are JIT, in-process: the real budget is the hook's 5 s `curl` timeout through the socket and the AOT service (`GuardPerformanceTests.cs:8-12`), which is never measured.
- **Expected:** performance properties stated as complexity checks (ratio of time for n and 2n) or measured in a dedicated, non-gating benchmark job; gating timing tests at least best-of-N and isolated.
- **Actual:** three single-shot 100 ms to 1 s assertions can fail on a loaded Windows runner; no latency figure for the shipped binary.
- **Impact:** intermittent red builds erode trust in CI and invite reruns; conversely the real end-to-end latency budget, which decides false denies under load, has no regression test.
- **Recommendation:** move the `GuardPathsTests` timing cases into the `GuardPerformanceTests` collection with best-of-3; add an end-to-end latency probe in the service-install job (p95 over, say, 200 hook calls of mixed vectors, with a generous threshold, reported as an annotation); consider BenchmarkDotNet for trend tracking outside the gate.
- **Effort:** S (move), M (end-to-end probe)
- **Dependencies:** TEST-01 for the end-to-end harness.

### TEST-07: Shipped platforms that no test exercises (macOS, Windows arm64, Linux arm64)

- **Category:** Platform coverage
- **Severity:** Medium
- **Evidence:**
  - `.github/workflows/ci.yml:50-56`, `:89-99`: test and service-install matrices are `windows-latest` and `ubuntu-latest` only; `:82-85` states "macOS: scripts generated and unit-tested only, never run".
  - `.github/workflows/release.yml:138-141` (`win-arm64`, `run: false`), `:167-202` (macOS built, `osx-x64` `run: false`, `osx-arm64` runs `version` only), `:115-123` (Linux arm64 runs `version` under QEMU).
  - `tests/Apdlc.Tests/HookScriptTests.cs:487-494`: macOS service markers handled, but no CI job is macOS.
- **Expected:** every binary attached to a release passes at least the test suite (or a vector replay through the binary, TEST-01) on its OS and architecture, or is labelled experimental in the artifact name.
- **Actual:** five of six release binaries are proven to start at most; macOS service scripts never run. The release notes do say "untested" for macOS (`release.yml:237`).
- **Impact:** OS-specific code paths (POSIX ownership through `statx`/`lstat` `LibraryImport`, launchd scripts, path rules) can be wrong on macOS without any signal; arm64 AOT codegen differences are unverified.
- **Recommendation:** add a weekly or release-time `macos-latest` job running `dotnet test` (minutes cost 10x, so not per PR) and the vector replay through the binary; run the Linux arm64 binary's vector replay under QEMU in the release job; `windows-11-arm` runners where available. Until then, keep macOS binaries out of the release or mark them `-experimental`.
- **Effort:** M
- **Dependencies:** TEST-01.

### TEST-08: The release workflow does not test what it publishes, and nothing ties the tag to a green commit

- **Category:** CI / release verification
- **Severity:** Medium
- **Evidence:**
  - `.github/workflows/release.yml:32-66`: the `version` job checks the tag against `<Version>` and the changelog; no job runs `dotnet test`.
  - `.github/workflows/release.yml:107-123`: the Linux release binaries are taken from the Docker build (`Dockerfile:6`, SDK image pinned by digest, not by `global.json`), a different build from the one CI tested; `:151-155` rebuilds Windows binaries.
  - `.github/rulesets/master.json` and `docs/development.md:174-182`: required checks exist only by convention (the ruleset is not enforced on the plan), and the `service install` jobs are not in the required list.
  - `.github/workflows/release.yml:124-125`, `:231`: SHA256SUMS produced; image has provenance and SBOM (`:103-104`); binaries are not signed and have no SBOM or attestation (attestation refused for private user repositories, per the comment).
- **Expected:** the release run either re-runs the test suite on the tagged commit or verifies that the commit's `ci` run succeeded (`gh run list --commit $GITHUB_SHA --workflow ci --json conclusion`), and smoke-tests the exact bytes it attaches with more than `version`.
- **Actual:** a tag pushed on any commit whose `<Version>` and changelog match publishes binaries; tests are trusted from the earlier PR run on possibly different bits.
- **Impact:** low today (single maintainer, disciplined flow; v0.3.0's CI run on the merge commit is green), but the guarantee is procedural. A binary built from a different SDK patch than the one tested could differ.
- **Recommendation:** add a gate job: require a successful `ci` run for `github.sha` (or run the tests); run the TEST-01 vector replay on each attached binary that its runner can execute; add `service install` to the required checks; when signing becomes possible, sign binaries (Authenticode, or cosign/minisign for all) and publish an SBOM per binary.
- **Effort:** S (gate), M (signing and SBOM)
- **Dependencies:** TEST-01.

### TEST-09: Documentation changes skip CI, but tests read documentation

- **Category:** CI configuration
- **Severity:** Low
- **Evidence:** `.github/workflows/ci.yml:11-31` ignores `docs/**` and root `*.md`; `tests/Apdlc.Tests/UsageDocTests.cs:25`, `:50`, `:58` assert content of `docs/usage.md` and `docs/installation.md`.
- **Expected:** a change to a file a test reads runs that test.
- **Actual:** a docs-only pull request can break `UsageDocTests`; master turns red only at the next code change, which then fails for an unrelated reason.
- **Impact:** misattributed failures; low safety impact.
- **Recommendation:** run `UsageDocTests` (a `--filter` on that class, seconds) in `hygiene.yml`, or drop `docs/usage.md` and `docs/installation.md` from `paths-ignore`. Also note for later: when the ruleset is enforced, required checks under `paths-ignore` block merges (already documented in `docs/development.md:180-182`).
- **Effort:** S
- **Dependencies:** none.

### TEST-10: No coverage measurement

- **Category:** Coverage visibility
- **Severity:** Low
- **Evidence:** `tests/Apdlc.Tests/Apdlc.Tests.csproj` references `coverlet.collector` 10.1.1, but `.github/workflows/ci.yml:67` runs `dotnet test` without `--collect "XPlat Code Coverage"`; no report, no threshold. Many core types are named by no test file (for example `ShellParser`, `HttpCallAnalysis`, `R8Action`, `RepositoryScope`, `MatrixRows`, `ClaimsAnalysis`, `AutonomyPolicy`, `GuardShellTargets`, `Backup`, `EnvironmentSecretSource`); most are reached through vectors, but how many branches is unknown.
- **Expected:** branch coverage per file reported on each CI run, used to steer vector writing and mutation runs.
- **Actual:** coverage is inferred from vector counts.
- **Impact:** dead or unreached branches in the 3,096-line `RemoteWriteAnalyzer.cs` or the 820-line `GitRunConfig.cs` are invisible; fail-closed branches (exceptions turned into deny) are especially likely to be unreached.
- **Recommendation:** collect coverage on the Linux job, publish a ReportGenerator summary as a job summary and artifact; do not gate on a global percentage, but track per-file branch coverage of `Rules/` and `Shell/` and review uncovered branches at each slice.
- **Effort:** S
- **Dependencies:** none.

### TEST-11: Modules with no direct test: backup, the environment secret source, the secret-leak rule as a rule

- **Category:** Coverage gap
- **Severity:** Low
- **Evidence:**
  - `src/Apdlc.Core/Platform/Backup.cs:12-28` and `src/Apdlc.Cli/Program.cs:826-843` (`apdlc backup`): no test references `Backup` or the `backup` verb.
  - `src/Apdlc.Core/Hooks/HookContext.cs:89-110` (`EnvironmentSecretSource`: name regex, 16-character minimum): no test; all tests use `FixedSecretSource`.
  - `src/Apdlc.Core/Rules/CoreRules.cs:356-372` (`SecretLeakRule.Evaluate`, PostToolUse): only the static `Find` is tested (`tests/Apdlc.Tests/VectorRuleTests.cs:35-40`, 9 vectors); the rule is not driven through the dispatcher on PostToolUse, and other encodings (URL encoding, JSON `\u` escapes, hex) have no vector either way.
- **Expected:** a happy path and an error path for each CLI verb that touches user data; the secret source's selection rules pinned; the leak rule exercised as the service runs it.
- **Actual:** see evidence.
- **Impact:** a broken backup is discovered on the day of a restore; the leak rule's real input (the PostToolUse payload, including tool output) and the service-side secret source (in a native service install the service account's environment likely holds none of the user's tokens, unverified) are not checked.
- **Recommendation:** add a backup round-trip test (create, unzip, compare tree; refuse an existing archive; missing data root); unit-test `EnvironmentSecretSource` with a controlled environment (a child process, or refactor to take a dictionary); add PostToolUse vectors for the leak rule and document which encodings are in scope; state in the docs whether the leak rule has any secrets to watch under the native service.
- **Effort:** S
- **Dependencies:** none.

### TEST-12: Dispatcher combination logic and some assertions are weaker than they look

- **Category:** Assertion strength
- **Severity:** Low
- **Evidence:**
  - `src/Apdlc.Core/Hooks/Dispatcher.cs:40-42` (deny over ask over none), `:46-59` (effects only when nothing refuses or asks, effect exceptions swallowed), `:151-155` (non-PreToolUse "block" output): no test isolates them with stub rules; `tests/Apdlc.Tests/DispatcherFailClosedTests.cs` covers only the fail-closed and audit-failure paths.
  - `tests/Apdlc.Tests/GuardVectorTests.cs:165-166`: in the whole-service pass, a vector expecting `deny` is satisfied by `ask` (only "not allow" is checked), so a change that weakens a deny to an ask through rule interaction is not caught there.
  - `tests/Apdlc.Tests/VectorRuleTests.cs:191-201`: vectors of kind `e2e` are in-process dispatcher calls with a `JsonException` mapped to exit 2; the name suggests an end-to-end run that does not happen.
- **Expected:** stub-rule unit tests of precedence, effect gating and output shape per event; whole-service pass asserting deny stays deny unless a `service` field says otherwise.
- **Actual:** precedence is proven indirectly by vectors; the deny-to-ask downgrade is a blind spot.
- **Impact:** a precedence regression in the dispatcher would surface as many vector failures (so likely caught), but the deny-to-ask downgrade through the full set would not.
- **Recommendation:** add `DispatcherCombinationTests` with stub rules; tighten line 166 to compare the first word exactly; rename `e2e` to `dispatch` or make it go through the service HTTP route (TEST-01).
- **Effort:** S
- **Dependencies:** none.

### TEST-13: No fuzzing or differential testing of the shell readers

- **Category:** Verification technique
- **Severity:** Low
- **Evidence:** `src/Apdlc.Core/Shell/ShellParser.cs` (681 lines), `ShellWrites.cs` (791), `RemoteWriteAnalyzer.cs` (3,096), `GitCallAnalysis.cs` (577) are tested through hand-written vectors and a transcript replay that lives outside the repository (`tests/vectors/README.md`, "48,804 calls", "36,404 recorded calls"); no generated inputs, no comparison with how `bash` or `pwsh` actually tokenise a command. `tests/vectors/README.md` lists many "known gaps" found late (quote concatenation, ANSI-C quoting, typographic quotes).
- **Expected:** a property or fuzz harness that (a) never throws unexpectedly and stays within the time budget on random input, and (b) for a grammar of generated commands, compares the reader's view (programs, targets) with the shell's own (`bash -n` plus `set -x` in a sandbox, or the PowerShell AST via `[System.Management.Automation.Language.Parser]::ParseInput`).
- **Actual:** only examples; robustness against adversarial shapes is covered by the performance shapes in `GuardPerformanceTests`.
- **Impact:** parser divergences are the main bypass class for this product (the threat model assumes a session trying to get around the guard); examples find the divergences their author thought of.
- **Recommendation:** start with SharpFuzz or a simple random-grammar generator in a nightly job: invariants "no exception other than the fail-closed path", "under 2 s", "a command containing a literal `git push` statement at top level is never allowed". Later, a differential oracle against the PowerShell AST for the PowerShell reader.
- **Effort:** M to L
- **Dependencies:** none.

### TEST-14: Acceptance tests: most are planned; "real" AT-36 was a one-off manual check

- **Category:** Acceptance verification
- **Severity:** Informational
- **Evidence:** `docs/acceptance-tests.md:11-45`: 6 of the listed AT have a simulated or real status (AT-10, AT-14 partial, AT-28 partial, AT-30 partial, AT-36, AT-39); AT-36 "real" refers to a manual test with the container stopped on 2026-11-28, while the automated part is `DispatcherFailClosedTests` and `HookScriptTests.Service_down_exits_2` (with a local test service, not the native install). AT-17 (concurrency) is planned (I3).
- **Expected:** at the current increment (I1 complete, I2 starting), the I1 acceptance tests are automated against the shipped form (native service) and re-run on each release.
- **Actual:** coherent with the roadmap; the gap is only that the I1 AT are not re-proven on the installed native service in CI.
- **Impact:** low; worth closing before enforce mode.
- **Recommendation:** in the service-install job, add: stop the service, send a changing call through `send.sh`, assert exit 2 (AT-36 native); set the kill switch through the door, assert a deny (AT-30 native); a FORBIDDEN deploy in enforce mode, assert deny and an audit line (AT-10 native). Mark each AT row with the CI step that proves it.
- **Effort:** S to M
- **Dependencies:** TEST-01.

### TEST-15: Strengths worth keeping (no action)

- **Category:** Positive observations
- **Severity:** Informational
- **Evidence and notes:**
  - Vector counts are pinned per file (`tests/Apdlc.Tests/VectorFileTests.cs:15-59`), the file list is pinned (`:92-96`), schema and id uniqueness are checked; a lost or truncated file fails.
  - `call` vectors run twice, own rule and whole service (`GuardVectorTests.cs:153-169`), with explicit `service` overrides.
  - Deliberate deviations from the old guards are listed with reasons and asserted (`RemoteWritesVectorTests.cs:95-105`, `VectorRuleTests.cs:22-25`).
  - Fail-closed is tested for rule errors and audit failures in both modes (`DispatcherFailClosedTests.cs`), and a `guard-failure` vector kind injects a failing analyser.
  - The hook script is run by a real bash against an in-process service over socket and TCP, including service-down, dead socket and HTTP error exits (`HookScriptTests.cs`).
  - Both Windows and Linux run the whole suite; Linux runs host-path tests through a path map (`HostFixture.cs`); a root-only category runs under `sudo` with a "ran at least one, skipped none" gate (`ci.yml:186-192`).
  - The native install is exercised for real on both OSes (install, grant, revoke, upgrade, rollback, uninstall, nonce door), which is rare for a project of this size.
  - Performance shapes include adversarial backtracking and quadratic-input cases with linear-time assertions.
  - Warnings are errors, AOT analyzers on (`Directory.Build.props`, both csproj).
