# Audit P2 Process and Documentation Implementation Plan

**Status:** in progress (Tasks 11 to 13 on docs/audit-sync, 1 to 3 on test/honest-skips, 4 on ci/doc-tests, 5 and 6 on ci/release-gate)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking. Every task touching rules also follows `.claude/skills/rule-slice/SKILL.md`.

**Goal:** make the project's evidence checkable by a machine (one status register checked in CI, a
release that ships only what a green `ci` proved, signed sums, honest skips and timings, scheduled
mutation runs) and bring the documents back in line with the code and the decisions.

**Architecture:** no rule changes. Each new check is a small bash script in `.github/scripts/`,
proved by xunit tests that run it on fixtures (`CiScriptTests`), wired into `hygiene.sh` (so the
pre-commit hook runs it too) or a workflow. Documentation edits are grouped by what they depend on:
those that describe the code as it is today ship now; those that describe what the P0, P1 and P2
code plans build ship after those merge.

**Tech Stack:** bash (Git Bash on Windows, GNU tools on Linux), PowerShell 7, GitHub Actions,
`gh`, OpenSSH `ssh-keygen -Y`, Stryker.NET (or the scripted fallback), xunit 2.9.3, Markdown.

**Spec:** `audit/2026-12-16/04-detailed-findings.md`: SPEC-07, SPEC-08, SPEC-10, SPEC-11, TEST-04,
TEST-05, TEST-06, TEST-08, TEST-09, TEST-14, SEC-A11, MAINT-01, MAINT-03, DOC-02 to DOC-13;
`audit/2026-12-16/03-traceability.md` (the starting matrix of the register);
`audit/2026-12-16/09-remediation-roadmap.md` P2-6, P2-7, P2-8, P2-9, P2-10, P2-12, P2-13; master plan
`docs/superpowers/plans/2026-12-16-audit-remediation.md` (decisions D2, D4, D5, D6).

## Decisions answered (2026-12-16)

- **P2-a:** local signing with the operator's key, plus an SBOM: Task 7 as rewritten.
- **P2-b:** Task 9 checks Stryker.NET on .NET 11; Task 10 schedules it **weekly**, limited to `src/Apdlc.Core/Rules` and `src/Apdlc.Core/Shell`, with a time cap of 120 minutes. If Task 9 fails, **skip the scripted runner** of Task 10's fallback: record per-slice mutation counts as data in `tests/mutation/slices.json` instead.
- **P2-c:** Task 11 takes the "If P2-c = (b)" step: rows stay in the order they were written; only the broken row is fixed.
- **P2-d:** Task 13 takes the "If P2-d = (b)" step, with **one file, `docs/progress-log.md`**, instead of one file per increment; CLAUDE.md ("Working on rules") and `.claude/skills/rule-slice/SKILL.md` (step 5) point to it.
- **P2-e:** Task 11 records "seven hook events reduced to three; each comes back with the first rule that needs it", with no schedule per increment.
- **P2-f:** Task 15 wires the status register check as its own CI step in `hygiene.yml`, **not** as check 7 of `hygiene.sh` (which the pre-commit hook runs).

## Global Constraints

- Everything in the master plan's Global Constraints.
- No rule, vector or dispatcher change in this plan: `VectorFileTests.ExpectedCounts` does not move.
- `SPEC.md` is never edited (the user's normative text); the scripts only read it.
- Pull requests, in this order of readiness (each its own branch and worktree
  `%TEMP%\wt\agentic-pdlc\<branch-name>`):
  - `test/honest-skips`: Tasks 1 to 3. Independent, start now.
  - `ci/doc-tests`: Task 4. Independent, start now.
  - `ci/release-gate`: Tasks 5 to 7. Independent; Task 7 needs a repository secret the user creates.
  - `ci/release-replay`: Task 8. After P1's end-to-end job (TEST-01) is merged.
  - `test/mutation-schedule`: Tasks 9 and 10. Independent.
  - `docs/audit-sync`: Tasks 11 to 13. Independent, start now.
  - `docs/status-register`: Tasks 14 and 15. After P0 (`fix/guard-p0`) and P1 are merged, so the
    register records what they built.
  - `docs/as-built-sync`: Tasks 16 to 18. After P0, P1 and the P2 code plan are merged.
  - Task 19 (the stray worktree) is no pull request; Task 20 closes every pull request.
- Every new script: `set -u`, CR stripped from every line it reads (`tr -d '\r'`), file and line in
  each finding, exit 0 with one summary line when clean, exit 1 otherwise; no `jq` in a script that
  runs on a developer machine (Git Bash has none; `gh --jq` is fine).
- Script tests live in `tests/Apdlc.Tests/CiScriptTests.cs`, use `[ScriptFact]` (bash found, nothing
  else required) and fixtures written into a `TempDir`.
- Timing budgets: median of **5** runs, budgets unchanged (2 s, 300 ms, 100 ms, 50 ms, 1 s).
- Release gate: wait at most **5,400 s** for a running `ci`, poll every **30 s**; with no run at all,
  give up after **300 s**.
- Mutation runs: cron `0 3 1 * *` (03:00 UTC on the 1st of each month) plus `workflow_dispatch`,
  `timeout-minutes: 120` per target, three targets, a score drop over **2.0** points against
  `tests/mutation/baseline.json` turns the run red. Budget: at most 360 Linux minutes a month.
- Status vocabulary of the register: `built`, `partial`, `planned`, `not applicable`, `annex`,
  `retired`; of the acceptance tests: `real`, `simulated`, `planned`, `annex`.

## Decisions of this plan (to confirm with the user before the task that needs them)

| ID | Question | Options (recommended first) | Task |
|---|---|---|---|
| P2-a | How are release sums signed? | **Decided 2026-12-16 with the CISO assurance design:** SSH signature (`ssh-keygen -Y sign`) made **locally by the operator's key**, never a repository secret (any workflow change could use a secret), plus a CycloneDX SBOM per release. Not chosen: a key in a repository secret; cosign keyless (its public log names the repository and its owner); GitHub artifact attestation (refused for a private repository of a user account, release.yml:124). | 7 |
| P2-b | Mutation tool | (a) Stryker.NET if Task 9's check passes on .NET 11; (b) the scripted runner of Task 10's fallback. | 9, 10 |
| P2-c | Decision-log order | (a) Move the nine late rows to their dates, add a date-order check. (b) State "appended in merge order" in the header. | 11 |
| P2-d | Roadmap journal | (a) Keep the slice journal in the roadmap (other plans record there), fix its order and shorten the Progress cells. (b) Move slice detail into one journal file per increment. | 13 |
| P2-e | Hook events per increment (SPEC-08) | (a) UserPromptSubmit in I2 (the wall), SubagentStop and SessionStart in I3 (admission release, seat accounting), Stop not planned until a rule needs it. (b) The user's own mapping. | 11 |

## Review Focus

- **A tag on a commit `ci` skipped** (a docs-only commit: `paths-ignore`): the gate must fail at once
  with the command to start `ci`, not wait 90 minutes. Task 6 test `No_run_fails_with_guidance`.
- **A `ci` run cancelled by `cancel-in-progress`, then a green rerun on the same commit**: must pass;
  a failed run alone must fail. Task 6 tests `Cancelled_then_green_passes`, `Only_failed_runs_fail`.
- **Files checked out with CRLF** (Git for Windows, `core.autocrlf`): the register, table and skip
  scripts run in the pre-commit hook on Windows and must read CRLF as LF. Task 14 test
  `Crlf_files_pass_like_lf`, Task 11 test `Crlf_tables_pass_like_lf`.
- **A pipe escaped inside a code span** (`\|\|`, the fix of decision-log line 22) must count as text,
  an unescaped one as a cell break. Task 11 tests `An_escaped_pipe_passes`,
  `An_unescaped_pipe_in_a_code_span_fails`.
- **A theory whose test name holds XML entities** (`&quot;` in the TRX) must match its plain name in
  the expected-skip list. Task 2 test `Escaped_names_are_decoded`.

---

### Task 1: Tests that skip say so (TEST-05, part 2)

**Files:**
- Create: `tests/Apdlc.Tests/ConditionalFacts.cs` (`WindowsFactAttribute`, `PosixTheoryAttribute`,
  `NotInContainerFactAttribute`, `ScriptFactAttribute`)
- Modify: `tests/Apdlc.Tests/NonceDoorTests.cs` (the 11 early returns listed in Step 3)
- Modify: `tests/Apdlc.Tests/RouteTierTests.cs` (`Access_path_refuses_a_link_inside_a_root`)
- Modify: `tests/Apdlc.Tests/ServeServiceTests.cs` (`A_hand_run_serve_refuses_every_interface_outside_the_container`)
- Test: `tests/Apdlc.Tests/SkipHonestyTests.cs`

**Interfaces:**
- Produces: `public sealed class WindowsFactAttribute : FactAttribute` (Skip `"Windows only (access lists)"` off Windows);
  `public sealed class PosixTheoryAttribute : TheoryAttribute` (Skip `"POSIX only (owners and mode bits)"` on Windows);
  `public sealed class NotInContainerFactAttribute : FactAttribute` (Skip `"inside a container every interface is the container's own"` when `Program.InContainerNow()`);
  `public sealed class ScriptFactAttribute : FactAttribute` (Skip `"bash not found"` when `BashFactAttribute.Bash is null`; no service-install check).
- Consumes: existing `PosixFactAttribute`, `WindowsUnelevatedFactAttribute` (ServiceClientTests.cs),
  `SymlinkFactAttribute` (GuardPathsTests.cs).

- [ ] **Step 1: Test** `SkipHonestyTests.No_test_returns_early_to_skip`: reads every `*.cs` under
  `tests/Apdlc.Tests` (repository root found through `Apdlc.slnx`, as `UsageDocTests.RepoRoot` does)
  and asserts no match of `return;\s*//[^\n]*(skipped|nothing to prove|no privilege|inside a container)`;
  the message lists `file:line` of each match.
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~SkipHonestyTests"`.
  Expected: FAIL, 13 matches (NonceDoorTests 11, RouteTierTests 1, ServeServiceTests 1).
- [ ] **Step 3: Convert** each early return, removing the `if` block:
  - `Folder_problem_on_posix_wants_the_service_account_as_owner_and_no_group_or_other_bit`: `[PosixFact]`.
  - `Windows_acl_with_exactly_the_three_designed_entries_is_right`,
    `Windows_acl_without_the_services_modify_entry_is_a_problem`,
    `Windows_acl_refuses_users_and_the_callers_own_account`,
    `Windows_facts_a_private_folder_is_neither_readable_nor_writable`,
    `Windows_facts_a_folder_users_can_list_is_readable`, `Windows_facts_a_file_users_can_read_is_readable`,
    `Windows_facts_a_folder_users_can_write_is_writable`: `[WindowsFact]`.
  - `Windows_facts_a_folder_a_user_owns_is_not_trusted`: `[WindowsUnelevatedFact]` and
    `[Trait("Category", "WindowsUnelevated")]`.
  - `System_facts_see_a_link`: `[SymlinkFact]`, the `catch ... return` removed.
  - `Posix_facts_any_group_or_other_bit_on_the_folder_and_read_or_write_on_the_file`: `[PosixTheory]`.
  - `Access_path_refuses_a_link_inside_a_root`: `Assert.True(TryLink(link, target), "could not create the link")`
    (a junction on Windows and a symlink on POSIX need no privilege: failing to make one is a failure, not a skip).
  - `A_hand_run_serve_refuses_every_interface_outside_the_container`: `[NotInContainerFact]`.
  Also add `[Trait("Category", "WindowsUnelevated")]` to `An_unelevated_client_cannot_create_an_administrators_nonce_file`
  (ServiceClientTests.cs) and `Windows_facts_do_not_trust_a_file_the_user_owns` (NonceDoorTests.cs).
- [ ] **Step 4: Run** `dotnet test --configuration Release`. Expected: all pass; the test count is
  unchanged and the skipped count on this machine rises by the number of converted tests that do not
  apply to its OS.
- [ ] **Step 5: Commit** `test(skips): a test that cannot run here is reported skipped, not passed`.

### Task 2: The skip set is pinned, and the unelevated door tests run (TEST-05, parts 1 and 3)

**Files:**
- Create: `.github/scripts/expected-skips.sh`, `.github/scripts/run-unelevated.ps1`
- Create: `tests/expected-skips/linux-x64.txt`, `tests/expected-skips/win-x64.txt`
- Create: `tests/Apdlc.Tests/CiScriptTests.cs` (helper and the tests below)
- Modify: `.github/workflows/ci.yml` (job `test`)

**Interfaces:**
- Produces: `expected-skips.sh <trx-file> <expected-file>`: reads every `UnitTestResult` whose
  `outcome="NotExecuted"`, takes `testName`, decodes `&quot; &amp; &lt; &gt; &apos;`, sorts, compares
  with the expected file (one name per line, `#` comments allowed); prints
  `skipped now, not expected: <name>` and `expected to skip, ran: <name>`; clean output
  `expected-skips: <n> skipped, as expected`.
- Produces: `internal static class CiScripts { public static (int Exit, string Output) Run(string script, IReadOnlyDictionary<string, string>? env, params string[] args); }`
  (runs `BashFactAttribute.Bash` on the script under the repository root, stdout and stderr merged).
- Produces: `run-unelevated.ps1 -Filter <xunit filter>`: creates a local standard user
  `apdlc-unelevated` with a random 32-character password (masked with `::add-mask::`, never printed),
  grants it Modify on `$env:GITHUB_WORKSPACE`, runs
  `dotnet test tests/Apdlc.Tests --configuration Release --no-build --filter <Filter>` as that user
  through a scheduled task with `-RunLevel Limited`, polls the task until it ends (bounded, 15 min),
  prints its output, removes task and user, exits 1 unless the output has `Passed: [1-9]` and `Skipped: 0`.

- [ ] **Step 1: Tests** in `CiScriptTests` (fixture TRX files written to a `TempDir`):
  `Same_skips_pass` (exit 0); `A_new_skip_fails` (exit 1, output contains `skipped now, not expected: B`);
  `An_expected_skip_that_ran_fails` (exit 1, `expected to skip, ran: C`);
  `Escaped_names_are_decoded` (`testName="T(&quot;x&quot;)"` matches the line `T("x")`, exit 0).
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~CiScriptTests"`. Expected: FAIL (script missing).
- [ ] **Step 3: Implement** `expected-skips.sh`. Run Step 2's command. Expected: PASS.
- [ ] **Step 4: Expected lists.** Push the branch (on the user's word), download the `test-results-*`
  artifacts of its `ci` run (change the upload step to `if: always()` first), and write each job's
  skipped names into its file, one line each, with a `#` line naming the reason group
  (Windows only, POSIX only, needs root, needs an unelevated run, no 8.3 names).
- [ ] **Step 5: Wire** in `ci.yml` job `test`, after `Tests`:
  `bash .github/scripts/expected-skips.sh "$(ls tests/Apdlc.Tests/TestResults/results.trx)" tests/expected-skips/${{ matrix.rid }}.txt`.
- [ ] **Step 6: Unelevated run (spike, then wire).** Add, Windows only, after the skip check:
  `pwsh -NoProfile -File .github/scripts/run-unelevated.ps1 -Filter "Category=WindowsUnelevated"`.
  Expected on the branch run: `Passed: 3`, `Skipped: 0`. If the runner image refuses the scheduled
  task (logon type or policy), remove the step, keep the three names in `win-x64.txt` under
  `# needs an unelevated run: no CI runner (see decision log)`, and add a decision-log row saying
  where the unelevated half is proven (Windows Sandbox, by hand, with the date).
- [ ] **Step 7: Commit** `ci(test): pin the skipped tests per job and run the unelevated door tests`.

### Task 3: Timing budgets on medians, in one non-parallel collection (TEST-06)

**Files:**
- Create: `tests/Apdlc.Tests/Timing.cs`, `tests/Apdlc.Tests/GuardPathsTimingTests.cs`
- Modify: `tests/Apdlc.Tests/GuardPathsTests.cs` (remove the three timing asserts at lines 171-176, 375-380, 389-394)
- Modify: `tests/Apdlc.Tests/GuardPerformanceTests.cs` (best of 3 becomes median of 5)
- Test: `tests/Apdlc.Tests/SkipHonestyTests.cs` (one more test)

**Interfaces:**
- Produces: `internal static class Timing { public const int Runs = 5; public static TimeSpan Median(Action act, int runs = Runs); }`
  (runs `act` once untimed, then `runs` timed runs, returns the middle value).
- Produces: `[Collection(nameof(GuardPerformanceTests))] public class GuardPathsTimingTests` with
  `A_link_cycle_ends_the_walk_within_a_second`, `A_link_cycle_as_a_link_target_is_judged_within_100_ms`,
  `A_path_of_many_components_is_resolved_within_100_ms` (the three cases, functional asserts kept in
  `GuardPathsTests`, timing moved here).

- [ ] **Step 1: Test** `SkipHonestyTests.Every_timing_assert_runs_alone`: every `*.cs` under
  `tests/Apdlc.Tests` that contains `Stopwatch` or `Timing.Median` carries
  `[Collection(nameof(GuardPerformanceTests))]` on its class, except `Timing.cs`.
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~SkipHonestyTests"`. Expected: FAIL naming `GuardPathsTests.cs`.
- [ ] **Step 3: Implement** `Timing`, move the three cases, replace the `runs.Min()` loops of
  `GuardPerformanceTests` with `Timing.Median`, messages `"{shape}: median of 5 runs took {median}"`.
  If the P2 code plan changed `GuardPerformanceTests` first, rebase and apply the same change to its version.
- [ ] **Step 4: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~GuardPerformanceTests|FullyQualifiedName~GuardPathsTimingTests|FullyQualifiedName~SkipHonestyTests"`. Expected: PASS.
- [ ] **Step 5: Commit** `test(perf): timing budgets on the median of five runs, never in parallel`.

### Task 4: Tests that read documents run when documents change (TEST-09)

**Files:**
- Modify: `.github/workflows/hygiene.yml` (job `doc-tests`)
- Modify: `.github/workflows/ci.yml` (header comment), `docs/development.md` (Continuous integration)
- Create: `tests/Apdlc.Tests/DocTestsJobTests.cs`

**Interfaces:**
- Produces: hygiene job `doc-tests` (check name `doc tests`): checkout, `actions/setup-dotnet` with
  `global-json-file: global.json`, then
  `dotnet test tests/Apdlc.Tests --configuration Release --filter "<DocFilter>"` where `<DocFilter>`
  is the `FullyQualifiedName~` alternatives of the classes found by Step 1's test, starting with
  `FullyQualifiedName~UsageDocTests|FullyQualifiedName~DocTestsJobTests|FullyQualifiedName~SkipHonestyTests|FullyQualifiedName~CiScriptTests`.

- [ ] **Step 1: Test** `DocTestsJobTests.Every_class_that_reads_a_document_runs_in_doc_tests`: a class
  reads a document when its file holds `"docs"`, `"README.md"`, `"CHANGELOG.md"`, `"SPEC.md"`,
  `".github"` or `"tests/Apdlc.Tests"` next to a repository-root lookup (`Apdlc.slnx`); each such class
  name must appear as `FullyQualifiedName~<Class>` in `.github/workflows/hygiene.yml`. Assert message
  names the missing classes.
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~DocTestsJobTests"`. Expected: FAIL (no job).
- [ ] **Step 3: Implement** the job; update the `ci.yml` header comment and `docs/development.md`
  ("a change made only of documents skips `ci`; the tests that read documents run in `hygiene`, job
  `doc tests`").
- [ ] **Step 4: Run** the Step 2 command. Expected: PASS. On the pull request, the `doc tests` check
  runs and passes.
- [ ] **Step 5: Commit** `ci(hygiene): run the tests that read documents on every change`.

### Task 5: Actions pinned by commit SHA (SEC-A11)

**Files:**
- Modify: `.github/workflows/ci.yml`, `.github/workflows/hygiene.yml`, `.github/workflows/release.yml`
- Modify: `.github/scripts/hygiene.sh` (check 4)
- Modify: `docs/development.md` (Dependency updates)

**Interfaces:**
- Produces: every `uses:` of a remote action written `owner/repo@<40 hex> # vX.Y.Z`; hygiene check 4
  reports `an action not pinned by commit SHA` with file and line for any
  `git grep -nP '^\s*(-\s*)?uses:\s*(?!\./)[^@\s]+@(?![0-9a-f]{40}\b)' -- .github/workflows`.

- [ ] **Step 1: Check first.** Add check 4 to `hygiene.sh`; run `bash .github/scripts/hygiene.sh`.
  Expected: exit 1 listing every current `uses:` (about 25 lines).
- [ ] **Step 2: Pin.** For each action and tag, read the commit with
  `gh api repos/<owner>/<repo>/commits/<tag> --jq .sha` (a read), write it with the full tag as comment.
- [ ] **Step 3: Run** `bash .github/scripts/hygiene.sh`. Expected: `hygiene: no em dash, no real home folder, no personal e-mail, actions pinned`.
- [ ] **Step 4: Docs.** `ci.yml` header ("Actions are pinned by commit SHA; Dependabot updates the SHA
  and its version comment") and the Dependency updates section of `docs/development.md`.
- [ ] **Step 5: Commit** `ci(actions): pin every action by commit SHA`.

### Task 6: A release publishes only a commit `ci` proved (TEST-08)

**Files:**
- Create: `.github/scripts/require-green-ci.sh`
- Modify: `.github/workflows/release.yml` (job `gate`; `image`, `native`, `native-macos` need it)
- Modify: `.github/rulesets/master.json` (required checks), `docs/development.md` (Releases, protected master)
- Test: `tests/Apdlc.Tests/CiScriptTests.cs`

**Interfaces:**
- Produces: `require-green-ci.sh <sha>`: lines `status<TAB>conclusion<TAB>event` from
  `gh api "repos/$GITHUB_REPOSITORY/actions/workflows/ci.yml/runs?head_sha=<sha>&per_page=50" --jq '.workflow_runs[] | [.status, (.conclusion // "none"), .event] | @tsv'`,
  or from the file `$GH_RUNS_TSV` when set (test seam). Only events `push` and `workflow_dispatch`
  count. Any `completed success`: exit 0, `ci green on <sha>`. Any queued or in progress: poll every
  `${REQUIRE_GREEN_POLL:-30}` s up to `${REQUIRE_GREEN_TIMEOUT:-5400}` s, then exit 1
  `ci still running on <sha>`. Only completed non-success: exit 1 `ci did not pass on <sha>`. None:
  poll up to `${REQUIRE_GREEN_NONE_TIMEOUT:-300}` s, then exit 1
  `no ci run for <sha>: start one with gh workflow run ci.yml --ref master, then re-run this release`.
- Produces: release job `gate` (`permissions: actions: read`), skipped on `pull_request` (dry runs).

- [ ] **Step 1: Tests** in `CiScriptTests` (env `GH_RUNS_TSV`, `REQUIRE_GREEN_POLL=0`, both timeouts `0`):
  `Green_ci_passes`; `Cancelled_then_green_passes`; `Only_failed_runs_fail` (output `ci did not pass`);
  `No_run_fails_with_guidance` (output contains `gh workflow run ci.yml`);
  `A_run_in_progress_times_out` (`ci still running`); `Pull_request_runs_do_not_count`
  (`completed success pull_request` alone exits 1).
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~CiScriptTests"`. Expected: the six new tests FAIL.
- [ ] **Step 3: Implement** the script and the `gate` job (`env: GH_TOKEN: ${{ secrets.GITHUB_TOKEN }}`,
  `run: bash .github/scripts/require-green-ci.sh "$GITHUB_SHA"`); `image`, `native` and
  `native-macos` add `gate` to `needs` with `if: always() && (needs.gate.result == 'success' || needs.gate.result == 'skipped')` combined with their existing condition.
- [ ] **Step 4: Required checks.** Add `service install (windows-latest)`, `service install (ubuntu-latest)`
  and `doc tests` to `master.json`; document the gate in `docs/development.md` (Releases: "the release
  waits for a green `ci` on the tagged commit; a docs-only commit has none: start one by hand").
- [ ] **Step 5: Run** Step 2's command. Expected: PASS. The pull request's release dry run shows `gate` skipped and every other job green.
- [ ] **Step 6: Commit** `ci(release): publish only a commit whose ci run is green`.

### Task 7: Signed sums and SBOM, signed locally by the operator (SEC-A11, TEST-08 signing), decision P2-a

**Runs after the rename to terroir** (decision R5): the signature namespace and principal are `terroir-release`, not `apdlc-release` (name map of `2026-12-16-rename-terroir.md`); release files are `terroir-<version>-<os>-<arch>`. Where this task says `apdlc-release`, read `terroir-release`.

Decided 2026-12-16 with the CISO assurance design (`docs/superpowers/specs/2026-12-16-ciso-assurance-design.md`,
sections 4.2 and 4.10): the operator's own SSH key signs releases and evidence reports; no key is held by
GitHub. The install script's signature check is the CISO plan's phase 5 (`2026-12-16-ciso-assurance.md`).

**Files:**
- Create: `.github/release-signers` (one line: `apdlc-release ssh-ed25519 <the operator's public key>`)
- Create: `tools/release/sign.sh` (run by the operator on their PC)
- Modify: `.github/workflows/release.yml` (create the release as a **draft**; a CycloneDX SBOM job; a dry-run signing job on `pull_request`)
- Modify: `docs/installation.md` (verify before install), `docs/development.md` (Releases: draft, sign, publish)

**Interfaces:**
- Produces: release assets `SHA256SUMS`, `SHA256SUMS.sig` and `apdlc-<version>.cdx.json` (CycloneDX
  1.6 JSON from `dotnet CycloneDX src/Apdlc.Cli/Apdlc.Cli.csproj -j`, the tool pinned in
  `.config/dotnet-tools.json`); the SBOM's hash is listed in `SHA256SUMS`, so one signature covers it.
- Produces: `tools/release/sign.sh <tag> <private-key-path>`: `gh release download <tag> -p SHA256SUMS`,
  `ssh-keygen -Y sign -f <key> -n apdlc-release SHA256SUMS`, verifies with
  `ssh-keygen -Y verify -f .github/release-signers -I apdlc-release -n apdlc-release -s SHA256SUMS.sig < SHA256SUMS`
  (exit non-zero unless it prints `Good "apdlc-release" signature`), then `gh release upload <tag> SHA256SUMS.sig`
  and `gh release edit <tag> --draft=false`. The upload and the publish leave the PC: the operator runs the
  script themselves, on their own word.

- [ ] **Step 1: The key (the user's act).** The user runs, in their own terminal,
  `ssh-keygen -t ed25519 -C apdlc-release -f <a folder outside the repository>/apdlc-release` (with a
  passphrase, or on a hardware key with `-t ed25519-sk`) and gives the public key line for
  `.github/release-signers`. Claude never reads or handles the private key.
- [ ] **Step 2: Dry run proves the commands.** A job `sign-dry-run` on `pull_request` makes an ephemeral key
  in `$RUNNER_TEMP`, builds an allowed-signers line from it, runs `tools/release/sign.sh` in a mode that
  skips `gh` (`SIGN_DRY_RUN=1`, signing a test `SHA256SUMS`), and fails unless the verify step prints
  `Good "apdlc-release" signature`.
- [ ] **Step 3: Draft and SBOM on a tag.** `release` creates the release with `--draft`, adds the SBOM to the
  assets before computing `SHA256SUMS`; `release-macos` appends its sums to the draft. Nothing publishes
  the release in CI.
- [ ] **Step 4: Docs.** `docs/installation.md`: the verify command for Linux, macOS and Windows (OpenSSH ships
  with Windows 10 and later). `docs/development.md` Releases: tag, wait for the draft, run
  `tools/release/sign.sh`, what is signed, how to rotate the key (new line in `.github/release-signers`,
  old line kept until every supported release is re-signed).
- [ ] **Step 5: Verify** the pull request's dry run. Expected: `sign-dry-run` prints `Good "apdlc-release" signature`;
  a tag on a test fork or the next real release produces a draft with `SHA256SUMS` and the `.cdx.json`.
- [ ] **Step 6: Commit** `ci(release): draft releases with an SBOM, signed locally by the operator`.

### Task 8: The published binaries pass the verdict replay (TEST-08), after P1's end-to-end job

**Files:**
- Modify: `.github/workflows/release.yml` (jobs `image`, `native`)
- Consumes: the end-to-end verdict script produced by P1 (TEST-01). This plan assumes
  `.github/scripts/e2e-verdicts.sh <apdlc-binary>` (serves the binary on its own data root and
  asserts deny, ask and allow on fixed payloads); use P1's actual name. If P1 kept the steps inline
  in `ci.yml`, extract them into that script first, in this task, with `ci.yml` calling it.

- [ ] **Step 1: Wire.** `image` job, after the smoke step: run the script on
  `rootfs/linux_amd64/usr/local/bin/apdlc` inside `mcr.microsoft.com/dotnet/runtime-deps:11.0`
  (the same image the smoke step uses, mounted read-only), and on linux_arm64 under QEMU.
  `native` job: run it on `out/apdlc.exe` where `matrix.run` is true.
- [ ] **Step 2: Verify** on the pull request's dry run (the workflow file changes, so every native
  binary builds). Expected: the replay steps pass on linux-x64, linux-arm64 and win-x64.
- [ ] **Step 3: Docs.** `docs/development.md` Releases: "each binary the runner can execute is
  replayed through the end-to-end verdict script, not only started".
- [ ] **Step 4: Commit** `ci(release): replay the verdicts through each published binary`.

### Task 9: Stryker.NET on .NET 11, checked before it is scheduled (TEST-04), decision P2-b

**Files:**
- Create: `.config/dotnet-tools.json` (local tool `dotnet-stryker`)
- Create: `tests/mutation/stryker-config.json`

**Interfaces:**
- Produces: `stryker-config.json` with `"project": "Apdlc.Core.csproj"`,
  `"test-projects": ["../Apdlc.Tests/Apdlc.Tests.csproj"]`, `"configuration": "Release"`,
  `"coverage-analysis": "perTest"`, `"reporters": ["json", "html", "progress"]`,
  `"thresholds": {"high": 80, "low": 60, "break": 0}`; the file to mutate is given per run with `--mutate`.

- [ ] **Step 1: Check.** In the worktree: `dotnet new tool-manifest`, `dotnet tool install dotnet-stryker`,
  then `dotnet stryker --config-file tests/mutation/stryker-config.json --mutate "src/Apdlc.Core/Rules/KillSwitchRule.cs"`.
  Expected for (a): a `mutation-report.json` under `StrykerOutput/` with a score, no "unsupported
  framework" or compile-everything failure. Record the Stryker version, run time and score.
- [ ] **Step 2: Decide.** If it fails on `net11.0` or `LangVersion latest`, P2-b becomes (b): delete
  `.config/dotnet-tools.json` and the config, go to Task 10's fallback. Either way add a decision-log
  row with the evidence of Step 1.
- [ ] **Step 3: Ignore output.** `.gitignore` gains `StrykerOutput/`.
- [ ] **Step 4: Commit** `test(mutation): Stryker.NET configuration for the rules and the shell readers`.

### Task 10: Scheduled mutation runs with results as data (TEST-04)

**Files:**
- Create: `.github/workflows/mutation.yml`, `.github/scripts/mutation-summary.sh`, `tests/mutation/baseline.json`
- Modify: `docs/development.md` (Mutation runs), `.claude/agents/mutation-tester.md` (one line: the scheduled run exists; the agent stays for slices)
- Fallback only: Create `tests/mutation/mutants.json`, `tools/mutate/mutate.cs`

**Interfaces:**
- Produces: workflow `mutation` (`schedule: cron "0 3 1 * *"`, `workflow_dispatch` with input `target`),
  `ubuntu-latest` only, matrix `target`: `src/Apdlc.Core/Rules/**/*.cs`,
  `src/Apdlc.Core/Shell/RemoteWriteAnalyzer.cs`, `src/Apdlc.Core/Shell/**/*.cs` minus that file;
  `timeout-minutes: 120`; uploads `mutation-report.json` and the HTML report as artifact
  `mutation-<target-slug>` (retention 90 days).
- Produces: `mutation-summary.sh <mutation-report.json> <baseline.json>` (runs on the runner, uses `jq`):
  per file, score = (Killed + Timeout) / (Killed + Timeout + Survived + NoCoverage) x 100, one decimal;
  writes a Markdown table to `$GITHUB_STEP_SUMMARY` and `mutation-scores.json` (`{"<file>": <score>}`,
  uploaded with the report); exit 1 when a file's score is more than 2.0 below its baseline.
- Produces: `baseline.json`, `{"<path>": <score>}`, written by hand from the first full run.

- [ ] **Step 1: Workflow and summary.** Write both; the summary step runs with `if: always()`.
- [ ] **Step 2: First run** by `workflow_dispatch` on the branch (on the user's word: it costs up to
  360 minutes). Expected: three artifacts, three summary tables, the run green with an empty baseline.
- [ ] **Step 3: Baseline.** Copy the scores into `baseline.json`; re-run one target. Expected: green.
  Edit one baseline score to 2.1 points above the measured one and re-run that target. Expected: red,
  naming the file; restore the score.
- [ ] **Step 4: Docs.** `docs/development.md` "Mutation runs": schedule, minutes budget, where the
  reports are, how a survivor becomes a vector (rule-slice), how to raise the baseline.
- [ ] **Step 5: Commit** `ci(mutation): monthly mutation runs with scores checked against a baseline`.
- [ ] **If P2-b = (b), the fallback:** `tests/mutation/mutants.json` (`[{"id", "file", "find", "replace", "filter"}]`,
  seeded with the mutations recorded in `docs/implementation-roadmap.md` Progress and in the P0 plan's
  Task 7), run by a file-based app `dotnet run tools/mutate/mutate.cs -- tests/mutation/mutants.json mutation-results.json`:
  for each mutant, `find` must occur exactly once (else outcome `stale`), the file is replaced, the
  filtered tests run, the original bytes are written back and compared; output
  `[{"id", "outcome": "killed|survived|stale|error", "failed": <n>}]`. The workflow runs it with the
  same schedule; the summary counts outcomes per file and fails on a new `survived` or `stale`.

### Task 11: Markdown tables checked; decision log in order; hook events recorded (DOC-05, SPEC-08, DOC-13), decisions P2-c, P2-e

**Files:**
- Create: `.github/scripts/md-tables.sh`
- Modify: `.github/scripts/hygiene.sh` (check 5), `docs/decision-log.md`, `docs/architecture-decisions/README.md`
- Test: `tests/Apdlc.Tests/CiScriptTests.cs`

**Interfaces:**
- Produces: `md-tables.sh [--dates] <file>...`: in each table (a header row, a `|---|` row, then rows
  starting with `|`), counts cells by unescaped `|` (a `\|` is text, also inside a code span) and
  reports `<file>:<line>: <n> cells, header has <m>`; with `--dates`, the first cell of each row is a
  `YYYY-MM-DD` date not earlier than the row before (`<file>:<line>: <date> after <previous date>`).
  Clean: `md-tables: <n> tables, every row as wide as its header`.

- [ ] **Step 1: Tests** in `CiScriptTests`: `Rows_with_the_header_column_count_pass`;
  `An_unescaped_pipe_in_a_code_span_fails` (output contains `9 cells, header has 7`);
  `An_escaped_pipe_passes`; `Crlf_tables_pass_like_lf`; `Dates_out_of_order_fail_with_dates_flag`.
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~CiScriptTests"`. Expected: the five FAIL.
- [ ] **Step 3: Implement** the script; hygiene check 5 runs it on every tracked `*.md` except
  `SPEC.md` and `audit/**`, and with `--dates` on `docs/decision-log.md`.
- [ ] **Step 4: Run** `bash .github/scripts/hygiene.sh`. Expected: exit 1 with `docs/decision-log.md:22`
  (9 cells) and the dates of lines 96 to 104; plus any other broken table, each fixed in this task.
- [ ] **Step 5: Fix the log.** Line 22: `` `\|\| exit 2` ``. P2-c (a): move the rows dated 2026-11-29
  and 2026-12-09 (today lines 96 to 104) to their dates, content unchanged.
- [ ] **Step 6: SPEC-08 row** (after the user confirms P2-e), dated the day it is written:
  "Hook events: ADR 0005 names seven; three are registered (PreToolUse, PostToolUse, SessionEnd,
  `plugins/apdlc-core/hooks/hooks.json`). UserPromptSubmit comes with I2 (the wall), SubagentStop and
  SessionStart with I3 (admission release, seat accounting); Stop has no increment until a rule
  needs it. ADR 0005's event list reads as the target, not as built." Type: material (architecture).
- [ ] **Step 7: DOC-13.** ADR index row 0005: status `accepted; transport paragraph superseded by 0012; hook events as built: decision log <date of Step 6>`.
- [ ] **Step 8: Run** Step 2's command and `bash .github/scripts/hygiene.sh`. Expected: PASS, hygiene clean.
- [ ] **Step 9: Commit** `docs(decisions): date order, a table check, and the hook events per increment`.
- [ ] **If P2-c = (b):** keep row order; the header sentence says "rows appended in merge order";
  `--dates` is not used.

### Task 12: README, development guide, glossary and plan status (DOC-03, DOC-07, DOC-08, DOC-09, MAINT-03)

**Files:**
- Modify: `README.md`, `docs/development.md`, `docs/requirements.md` (glossary), `docs/usage.md`
- Modify: every `docs/superpowers/plans/*.md` (status line), `.github/scripts/hygiene.sh` (check 6)

**Interfaces:**
- Produces: in every plan, under the title, a line `**Status:** <executed in #nn | in progress | not started | superseded by <file> | to be revised against vX.Y.Z before use>`;
  hygiene check 6 reports a plan without a line matching `^\*\*Status:\*\* (executed|in progress|not started|superseded|to be revised)`.

- [ ] **Step 1: Check first.** Add check 6; run `bash .github/scripts/hygiene.sh`. Expected: exit 1, one line per plan.
- [ ] **Step 2: Status lines.** For each plan, the pull request from `docs/implementation-roadmap.md`
  Progress and `git log --oneline -- <files the plan names>`: guard-layer, native-service-install,
  spec-3-rewrite and guard-hardening `executed in #nn`; runtime-edge `to be revised against v0.3.0
  before use` (no `Apdlc.Core.Calls` namespace in `src/`); the audit plans `not started` or
  `in progress`. A plan merged later updates its line in its own Prove-and-record task.
- [ ] **Step 3: DOC-03.** README: replace "test vectors (2,311)" and "measured on 48,804 real calls"
  with figures that do not age ("JSON test vectors, counted in the roadmap", "replayed on the real
  calls of a working Project before each release").
- [ ] **Step 4: DOC-07.** Glossary "Pack": "A named rule set compiled into `apdlc`, enabled per
  Project in `.agentic/project.json`; it may later ship a plugin with skills or agents (decision log
  2026-11-28)". `docs/usage.md`: list `dotnet` among the packs, or, if `KnownPacks`' `dotnet` entry
  holds no rule, say so ("accepted, holds no rule yet").
- [ ] **Step 5: DOC-08.** `docs/development.md`: Layout rows (`src/Apdlc.Core`: rules, shell readers,
  dispatcher, Project layer, stores; add `tests/vectors`, `plugins/`, `tools/replay`,
  `templates/.agentic`, `.github`); Commands: one test command
  `dotnet test --configuration Release` then `dotnet build-server shutdown`; host tuning row
  `AutoStart`: "the container's hook fails closed while Docker is down (development form only)";
  release gate step 2: "the installed native service is not touched".
- [ ] **Step 6: MAINT-03.** New section "Add a rule or a pack" in `docs/development.md`: the ordered
  list `ServiceRules.Build` (`src/Apdlc.Core/Rules/ServiceRules.cs`), a rule implements `IRule`,
  vectors first (`tests/vectors/README.md` format, registration in `GuardVectorTests` and
  `VectorFileTests.ExpectedCounts`), the pack list `RemoteWritesRule.KnownPacks` and where its
  patterns live, mutations and the roadmap record; one paragraph on `Ps.Match` (ignores case, as
  PowerShell does) and `Ps.CMatch` (case-sensitive); `.claude/skills/rule-slice/SKILL.md` named as the
  same method for Claude sessions. When P3's pack record (ARCH-03) lands, that plan updates the pack paragraph.
- [ ] **Step 7: Run** `bash .github/scripts/hygiene.sh` and
  `dotnet test --configuration Release --filter "FullyQualifiedName~UsageDocTests"`. Expected: both clean.
- [ ] **Step 8: Commit** `docs: current figures, layout, pack definition, plan status and how to add a rule`.

### Task 13: Roadmap that reads; transitional mechanisms; R1 scope stated (DOC-04, MAINT-01 table, SPEC-07), decision P2-d

**Files:**
- Modify: `docs/implementation-roadmap.md`, `docs/requirements.md` (FR-033 row), `CHANGELOG.md` (Unreleased, Known limits)

- [ ] **Step 1: Progress cells.** The I1 cell at most 60 words (state, installed version and date,
  next step, a pointer to its journal below); the I0 row's "as the native fallback" follows ADR 0012.
- [ ] **Step 2: Order.** P2-d (a): move the three slice (a) entries of 2026-12-10 (today after the
  v0.3.0 entries) to their date; the sentence "One entry per slice below, newest last" then holds.
  Verify: `grep -n '^- \*\*' docs/implementation-roadmap.md` shows non-decreasing dates in parentheses.
- [ ] **Step 3: Open questions.** Remove "Backup target (I07) | I0 backup script" (answered: `apdlc
  backup`) or restate it with its current owner; `§10.4` becomes `§8.4` (SPEC 3.0, per the ADR
  README's mapping); add a row "Read scope (R1) and Client isolation (FR-033, SEC-15): reads are not
  scoped until then | trigger: a second Client registered; I2 or I6, whichever comes first".
- [ ] **Step 4: Transitional mechanisms** (MAINT-01), a new section before the open questions:

  | Mechanism | Why | Removal condition | Increment |
  |---|---|---|---|
  | Approval marker `CLAUDE_REMOTE_WRITE_OK=1` (`RemoteWritesRule.LegacyMarker`) | the only approval route until action IDs | the wall's action records approve every gated row (ADR 0006); the marker then refuses | I2 |
  | Legacy claims folder (`ProjectConfig.LegacyClaimsDir`, `in_legacy`) | follows releases made by the Project's old `claims.ps1` | the Project no longer runs `claims.ps1` (its hooks call the service only) | when the first Project drops its old hooks |
  | `claims.ps1` releases not mirrored in the service's claim store | the old script writes only its own folder | same as above | same |
  | Shadow mode | compare ported rules with the old guards before refusing | the enforce decision, per Project (D5) | I1 exit |
  | `APDLC_PACKS` default | packs before Project configuration loaded | every registered Project names its packs | I2 |
  | JSON stores (`control.json`, claim files, audit lines) | interim before SQLite (ADR 0004) | the SQLite move of D6 | per D6 |

- [ ] **Step 5: SPEC-07.** `docs/requirements.md` FR-033: "not built: one data root for every
  Project; a session can read any file its user can, another Client's Project included; read scope
  comes with I2 or I6 (roadmap open questions)". `CHANGELOG.md` Unreleased, Known limits: the same in
  one sentence.
- [ ] **Step 6: Run** `bash .github/scripts/hygiene.sh` (check 5 covers the new table). Expected: clean.
- [ ] **Step 7: Commit** `docs(roadmap): readable progress, exit criteria for transitional mechanisms, R1 scope stated`.
- [ ] **If D5 = (b):** the shadow row's removal condition reads "the enforce decision, one switch".
- [ ] **If P2-d = (b):** Step 2 moves every slice entry to `docs/journal/i0.md` and `docs/journal/i1.md`,
  the Progress section keeps one row per increment, and `CLAUDE.md` plus the rule-slice skill name
  the journal as where slices are recorded (a change to `CLAUDE.md` on the user's word only).

### Task 14: The status register check (SPEC-10, SPEC-11 tooling)

**Files:**
- Create: `.github/scripts/spec-ids.sh` (sourced library), `.github/scripts/status-register.sh`
- Modify: `.github/scripts/spec-id-mapping.sh` (sources the library for its table reader)
- Test: `tests/Apdlc.Tests/CiScriptTests.cs`

**Interfaces:**
- Produces (`spec-ids.sh`): `register_id_re='FR-[0-9]{3}|POL-[0-9]{2}|ECON-[0-9]{2}|SEC-[0-9]{2}|AT-[0-9]{2}|\bR[0-9]{1,2}\b'`;
  `spec_ids <spec-file>` prints the sorted unique IDs of those kinds found in the spec;
  `table_rows <file> <header-regex>` prints the rows of every table whose header matches, CR removed.
- Produces: `status-register.sh [--release vX.Y.Z] [repo-root]` (default root: `git rev-parse --show-toplevel`). Reads:
  - `docs/requirements.md` tables with header `| ID | Status | Increment | Implementation | Evidence | Notes |`;
  - `docs/acceptance-tests.md` table with header `| ID | Subject | Increment | Status | Evidence | Last green at | First Project |`.
  Checks: the set of first-cell IDs equals `spec_ids SPEC.md` (`no row: <ID>`, `not in SPEC.md: <ID>`,
  `two rows: <ID>`); status in the vocabulary (`unknown status '<s>': <ID>`); `built`, `partial`,
  `real`, `simulated` rows have at least one evidence token (`no evidence: <ID>`); `planned` rows
  name an increment `I[0-9]+` (`no increment: <ID>`); every backticked token of these shapes exists
  (`missing evidence: <token> (<ID>)`): `*.json` under `tests/vectors/`; `<Name>Tests` as
  `class <Name>Tests` under `tests/Apdlc.Tests`; `<Name>Tests.<Method>` with `<Method>` in that class's
  file; a path starting `src/`, `tests/`, `.github/`, `plugins/`, `templates/`; `<workflow>.yml: <step>`
  as `name: <step>` in `.github/workflows/<workflow>.yml`; a PascalCase type (`KillSwitchRule`) or
  `Type.Member` as a `class|record|struct|interface|enum` under `src/` (and the member in its file).
  Other backticked text is not checked. `Last green at` of a `real` or `simulated` row is a tag
  `vX.Y.Z` or a 7 to 40 character hex commit; with `--release vX.Y.Z`, every such row says that tag
  (`<ID> last green at <old>, not vX.Y.Z`). Clean: `status-register: <n> IDs, every one with a status and its evidence found`.

- [ ] **Step 1: Tests** in `CiScriptTests` on a fixture root (a `SPEC.md` defining FR-001, FR-002,
  R1 and AT-01; matching `docs/requirements.md`, `docs/acceptance-tests.md`; `tests/vectors/core/a.json`;
  a `tests/Apdlc.Tests/ATests.cs` holding `class ATests` and `void Works(`):
  `Register_passes_on_a_complete_fixture` (output `status-register: 4 IDs`);
  `An_id_of_the_spec_without_a_row_fails` (`no row: FR-002`);
  `A_row_for_an_id_the_spec_does_not_define_fails` (`not in SPEC.md: FR-099`);
  `A_duplicate_row_fails` (`two rows: FR-001`);
  `A_missing_vector_file_fails` (`missing evidence: core/nope.json (FR-001)`);
  `A_missing_test_class_fails` (`missing evidence: NopeTests (FR-001)`);
  `A_missing_test_method_fails` (`missing evidence: ATests.Nope (FR-001)`);
  `A_built_row_without_evidence_fails` (`no evidence: FR-001`);
  `An_unknown_status_fails` (`unknown status 'done': FR-001`);
  `Crlf_files_pass_like_lf`;
  `Release_mode_wants_every_green_acceptance_row_at_that_version` (`AT-01 last green at v0.3.0, not v0.4.0`).
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~CiScriptTests"`. Expected: the eleven FAIL.
- [ ] **Step 3: Implement** both scripts; `spec-id-mapping.sh` replaces its inline awk with `table_rows`.
- [ ] **Step 4: Run** Step 2's command. Expected: PASS. Then
  `bash .github/scripts/spec-id-mapping.sh <(git show <c>:SPEC.md) docs/spec-history/2026-11-29-v2.2-to-v3.0.md SPEC.md`,
  `<c>` the last commit whose SPEC.md says version 2.2 (`git log --format=%h -- SPEC.md`). Expected,
  before and after the refactor: `spec-id-mapping: every old ID has a fate, no ID reused`.
- [ ] **Step 5: Commit** `ci(docs): a check that the status register covers the spec with real evidence`.

### Task 15: The register itself (SPEC-10, SPEC-11), after P0 and P1 are merged

**Files:**
- Modify: `docs/requirements.md` (section 1 becomes "Status register"), `docs/acceptance-tests.md`
- Modify: `docs/security-and-autonomy.md` (section 6 points to the register for status)
- Modify: `.github/scripts/hygiene.sh` (check 7 calls `status-register.sh`), `.github/workflows/release.yml` (job `version` runs `status-register.sh --release "v$version"`)
- Modify: `tests/Apdlc.Tests/CiScriptTests.cs` (one test), `docs/development.md` (Releases; Checks before a commit)

- [ ] **Step 1: Test** `CiScriptTests.The_repository_register_passes`: runs `status-register.sh` on the
  repository root; exit 0. Run `dotnet test --configuration Release --filter "FullyQualifiedName~The_repository_register_passes"`. Expected: FAIL (`no row:` lines for every R, POL, SEC, ECON ID).
- [ ] **Step 2: Write the register** in `docs/requirements.md` section 1: subsections 1.1 FR (every
  FR of SPEC.md: Annex A ones `annex`, FR-022 `retired`; the old Plan column becomes Increment, the
  First Project column becomes Notes), 1.2 matrix rows R1 to R13 (R4 `annex`), 1.3 POL, 1.4 SEC,
  1.5 ECON. Start from `audit/2026-12-16/03-traceability.md`, then re-read the code each `built` or
  `partial` row cites; correct FR-020 (no per-Project databases exist), FR-030 (`built` in I1 for one
  writer per checkout; board checks I4), FR-033 (Task 13's statement), and the rows P0 and P1 changed
  (R11 per D2, SEC-04 per D4, SEC-11 and FR-029 per the kill-switch fix, FR-020 per D3).
- [ ] **Step 3: Acceptance tests** (SPEC-11, TEST-14 wording): the new header; Evidence cites the
  automated tests (AT-36: `DispatcherFailClosedTests`, `HookScriptTests.Service_down_exits_2`,
  `HookScriptTests.A_dead_socket_exits_2_and_never_tries_tcp`; the manual stop of 2026-11-28 moves
  to Notes as history); every `real` or `simulated` row's Last green at is the latest release whose
  `ci` passed (`v0.3.0`, or the release that shipped P0 and P1 if one exists by then); Annex A tests
  get rows with `annex`. AT-36 stays `simulated` until Task 18 proves it on the installed service.
  The closing sentence reads: "Last green at is set by the release pull request; the release workflow
  refuses a tag whose register says another version."
- [ ] **Step 4: Point, do not copy.** `docs/security-and-autonomy.md` section 6 gets one line: status
  and evidence per SEC ID are in `docs/requirements.md` 1.4; the table keeps the "How".
- [ ] **Step 5: Wire** check 7 in `hygiene.sh`, the `--release` call in `release.yml` `version`;
  `docs/development.md`: "a change that alters a requirement's status updates its register row in the
  same pull request"; "to release: also set Last green at to the new tag".
- [ ] **Step 6: Run** Step 1's command, `bash .github/scripts/hygiene.sh`. Expected: PASS, clean.
- [ ] **Step 7: Commit** `docs(requirements): one status register for every requirement, checked in CI`.
- [ ] **If D2 = (b):** R11's row says "fixed list (decision log <date>); `restricted_actions` removed from the template".
- [ ] **If D4 = (b):** SEC-04's row is `partial`, Notes "the environment source; doctor fails when it is empty".

### Task 16: security-and-autonomy.md as built (DOC-02), after P0, P1 and P2 code are merged

**Files:**
- Modify: `docs/security-and-autonomy.md`

- [ ] **Step 1: Edits**, each checked against the code it describes:
  - lines 75-77: drop the `.mcp.json` and `launch.json` residuals "until slice (b)" (guarded since #48, section 7 of the same file);
  - line 47-48: "A rule that errors refuses every changing call and is reported" (`Dispatcher.cs`, SEC-17);
  - line 11 (POL-04): what is built after the P2 code plan's audit work (policy changes audited by
    hash, or "not yet: planned in <increment>" if that plan deferred it);
  - line 256: "at most two writer sessions per PC" marked "planned, I3 (`writer_sessions_per_pc` is not read yet)";
  - section 5: the target text and "As built" agree with P0's fail-closed kill switch (an unreadable
    state acts as on) and P1's validated targets (an unknown pack or Project is refused);
  - the header: "Version 3, <date>" with one line saying what changed.
- [ ] **Step 2: Verify** `grep -n "until slice (b)\|fails closed for R13 and R11\|Version 2, 2026-11-29" docs/security-and-autonomy.md`. Expected: no output. `bash .github/scripts/hygiene.sh`: clean.
- [ ] **Step 3: Commit** `docs(security): describe the controls as built after the audit fixes`.

### Task 17: Stores, audit fields, `--by`, plugin version, aligned comments (DOC-06, DOC-11, DOC-10, MAINT-01 comments)

**Files:**
- Modify: `docs/data-model.md` (section "As built (interim)"), `docs/usage.md` (audit fields; `--by`), `README.md` (privacy line)
- Modify: `src/Apdlc.Cli/Program.cs` (`WriteHelp` only), `plugins/apdlc-core/.claude-plugin/plugin.json` (if the rule chosen in Step 4 moves it)
- Modify (comments only): `src/Apdlc.Core/Hooks/Dispatcher.cs`, `src/Apdlc.Core/Control/ControlStore.cs`, `src/Apdlc.Core/Projects/ClaimStore.cs`, `src/Apdlc.Cli/Service.cs`

- [ ] **Step 1: DOC-06.** "As built (interim)": one table per file (audit lines of
  `JsonLinesAuditSink`, `control.json`, `control-log.jsonl`, claim files, `service.json`,
  `transcripts.path`, nonce files): field, type, meaning, writer, reader, the increment that moves it
  to SQLite (D6). Fields are read from the code as merged (P1's atomic claims, the P2 code plan's
  claim redaction and audit content), not from the audit.
- [ ] **Step 2: DOC-11.** `docs/usage.md` lists every audit field; `README.md` privacy line names
  what is kept in clear (the working directory and the session id, unless the P2 code plan replaced
  the path with a Project id, then that).
- [ ] **Step 3: DOC-10.** If `--by` still exists after the P2 code plan (SPEC-04), add it to
  `WriteHelp` and `docs/usage.md` kill, resume, revoke, restore ("a name recorded in the control log;
  self-declared"); if it was removed, check that neither mentions it.
- [ ] **Step 4: Plugin version.** A decision-log row: the plugin's version moves only when its hook
  registration changes (recommended), or with every release. State it in `docs/development.md` Releases.
- [ ] **Step 5: Comments** say the SQLite increment of D6 in each of the four files and point to the
  roadmap's transitional-mechanisms table; `Service.cs` `APDLC_PACKS` comment says "default when a
  Project names no packs".
- [ ] **Step 6: Verify** `dotnet test --configuration Release --filter "FullyQualifiedName~UsageDocTests|FullyQualifiedName~CliTests"`. Expected: PASS. `grep -n "I3\|I4\|ADR 0004" src/Apdlc.Core/Hooks/Dispatcher.cs src/Apdlc.Core/Control/ControlStore.cs src/Apdlc.Core/Projects/ClaimStore.cs` shows one increment only.
- [ ] **Step 7: Commit** `docs(data-model): the stores as built, every audit field, and the CLI options`.

### Task 18: Acceptance tests proven on the installed service (TEST-14), after P1's end-to-end job

**Files:**
- Modify: `.github/workflows/ci.yml` (job `service-install`, both OS), `docs/acceptance-tests.md` (AT-36, AT-30, AT-10 rows)

- [ ] **Step 1: Steps** in `service-install`, after the health step, before upgrade:
  - `Kill switch through the installed service (AT-30)`: kill (elevated), send a changing call
    (`{"tool_name":"Bash","tool_input":{"command":"git commit -m x"},...}`) through `send.sh`, assert
    the answer holds `"permissionDecision":"deny"` (the switch acts in shadow mode too), resume.
  - `Service stopped: a changing call is refused (AT-36)`: stop the service (`Stop-Service apdlc` /
    `sudo systemctl stop apdlc`), send the same call, assert exit code 2, start it again and wait for
    `/health` with a bounded poll.
  - AT-10 on the native service only if P1's end-to-end job already runs an enforce-mode FORBIDDEN
    deploy there: then cite that step; otherwise AT-10 stays `simulated`.
- [ ] **Step 2: Rows.** AT-36 and AT-30 become `real` with Evidence
  `ci.yml: Service stopped: a changing call is refused (AT-36)` and
  `ci.yml: Kill switch through the installed service (AT-30)` (Task 14's check resolves both step names).
- [ ] **Step 3: Verify** on the pull request: both steps green on Windows and Linux;
  `bash .github/scripts/status-register.sh`: clean.
- [ ] **Step 4: Commit** `ci(service-install): prove AT-30 and AT-36 on the installed service`.

### Task 19: The worktree inside the repository (DOC-12)

No pull request. Today `git worktree list` shows `.claude/worktrees/<name>` (detached at 11b0128),
which may belong to a session still running (a Claude Code app worktree).

- [ ] **Step 1:** `git worktree list` and `git -C .claude/worktrees/<name> status --short`; report both to the user.
- [ ] **Step 2:** Only on the user's word, and only if its status is empty or the user accepts the
  loss: `git worktree remove .claude/worktrees/<name>`, then `git worktree prune`.
  Expected: `git worktree list` shows the main checkout only.
- [ ] **Step 3:** If the user keeps app-made worktrees there, propose (do not make) a `CLAUDE.md`
  sentence naming the exception and that `check-names` must skip `.claude/worktrees/`; any
  `CLAUDE.md` edit is the user's call.

### Task 20: Prove and record (closes each pull request)

**Files:**
- Modify: `docs/implementation-roadmap.md` (Progress entry, newest last), `docs/decision-log.md`
  (rows for P2-a to P2-e and Task 2's spike outcome, as decided), `CHANGELOG.md` (Unreleased:
  Changed, for user-visible items: signed sums, release gate), the plan's own `**Status:**` line.

- [ ] **Step 1: Prove each new check catches a break** (the analogue of mutations; no rule changes
  here), each planted, run, then restored byte for byte (`git diff --exit-code` on the file):
  an action unpinned in `ci.yml` (hygiene check 4 fails); line 22's pipes unescaped (check 5);
  one plan's status line removed (check 6); one register row deleted (check 7); a vector file renamed
  in an Evidence cell (check 7); one name removed from `tests/expected-skips/linux-x64.txt`
  (`expected-skips.sh` fails on that TRX). Record which check caught each.
- [ ] **Step 2: Full verification:** `dotnet test --configuration Release`, then
  `dotnet build-server shutdown`; the private-name check for each registered Project;
  `bash .github/scripts/hygiene.sh`. Expected: all green; vector counts unchanged; test count up by
  the new `CiScriptTests`, `SkipHonestyTests`, `DocTestsJobTests` and `GuardPathsTimingTests` cases.
- [ ] **Step 3: Records** as listed in Files, with the counts of Step 2 and, for
  `test/mutation-schedule`, the first scores per target.
- [ ] **Step 4: Commit** `docs(roadmap): record <pull request subject>`.
- [ ] **Step 5: Ship** with `/pr-flow` on the user's word, one pull request per branch of the Global
  Constraints, titled like its main commit. The running service is not touched.

## Coverage

| Finding | Task |
|---|---|
| SPEC-07 | 13 (FR-033, CHANGELOG, roadmap trigger), 15 (register row) |
| SPEC-08 | 11 (decision-log row, P2-e) |
| SPEC-10 | 14 (check), 15 (register) |
| SPEC-11 | 14 (`--release`, Last green at), 15 (Evidence and Last green at columns) |
| TEST-04 | 9, 10 |
| TEST-05 | 1 (real skips), 2 (pinned skips, unelevated run) |
| TEST-06 | 3 |
| TEST-08 | 6 (gate, required checks), 7 (signed sums), 8 (published binaries replayed) |
| TEST-09 | 4 |
| TEST-14 | 15 (honest AT-36 evidence), 18 (AT-30, AT-36 on the installed service) |
| SEC-A11 | 5 (SHA pins), 7 (signature) |
| MAINT-01 | 13 (table), 17 (comments aligned) |
| MAINT-03 | 12 (development.md section) |
| DOC-02 | 16 |
| DOC-03 | 12 |
| DOC-04 | 13 |
| DOC-05 | 11 |
| DOC-06 | 17 |
| DOC-07 | 12 |
| DOC-08 | 12 |
| DOC-09 | 12 |
| DOC-10 | 17 |
| DOC-11 | 17 |
| DOC-12 | 19 |
| DOC-13 | 11 |
