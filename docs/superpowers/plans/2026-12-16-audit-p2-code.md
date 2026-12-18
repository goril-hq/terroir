# Audit P2 Code Implementation Plan

**Status:** not started

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking. Every task touching rules also follows `.claude/skills/rule-slice/SKILL.md`.

**Goal:** close the audit's medium-priority code findings: one read of the command per call, bounded
memory, a policy view per call, audit lines that explain a decision, one table of tool effects, the
terminal tools judged in the shell that runs them, a differential test of the six shell readers, and a
server-side deadline on the hook route.

**Architecture:** no rewrite. `HookPayload` materialises the command and its shell once, and every rule
reads those (so the identity-keyed caches hit). Patterns built from command text leave the regex cache.
The autonomy policy is loaded through a stamp-keyed cache into the call's `Memo`, which gives one view
per call and the hash the audit records. `ToolTables` becomes the one source of a tool's effect. The
dispatcher takes a deadline token and checks it between rules. The six shell readers get a test-only
view (visibility `internal`) and a differential test over the vector corpus, with a triage file that
can only shrink.

**Tech Stack:** C# / .NET 11 native AOT, ASP.NET Core minimal API (slim builder), xunit, `apdlc-vectors/1`.

**Spec:** `audit/2026-12-16/04-detailed-findings.md`: ARCH-01, TEST-13 (differential part only),
PERF-01, PERF-02, PERF-03, SEC-A10, CTRL-05, SPEC-02, SPEC-04, SEC-A06, SEC-A07, ARCH-04, SPEC-09,
CTRL-08 (server deadline part), CTRL-09; `audit/2026-12-16/09-remediation-roadmap.md` (P2 items);
master plan `docs/superpowers/plans/2026-12-16-audit-remediation.md`.

## Decisions answered (2026-12-16): re-planned after the runtimes layer

**This plan runs after the runtime-edge refactor and the runtimes plan's phase B (decision R1 in the master plan), and is re-planned against `ToolCall` before it starts.** What changes:

- **Task 1 (PERF-01):** `ToolCall` carries the command once; keep only the measurement and the check that the identity-keyed caches now hit (before/after numbers from `GuardPerformanceTests`).
- **Task 8 (ARCH-04, SPEC-09):** the refactor's `CallKind` replaces the read-tool lists; keep only WebFetch and WebSearch counted as egress (`CallKind.WebRead` treated as able to change something on the rule-error path and under the kill switch), with its vectors.
- **Task 9 (SEC-A07):** the terminal-tool shell is set in the Claude Code adapter's mapping (`ClaudeCode`), not in `CoreRules`; each adapter states its runtime's shell, and a shell it cannot state is judged in both, stricter verdict.
- **Task 4 (CTRL-05, SPEC-04):** adds its fields to the CISO chain's line format (decision R4), not a parallel one.
- **Task 12 (CTRL-08):** the deadline covers every `/hook/{runtime}/{event}` route.

## Global Constraints

- Everything in the master plan's Global Constraints.
- Runs after P0 (`docs/superpowers/plans/2026-12-16-guard-p0.md`, merged) and P1
  (`docs/superpowers/plans/2026-12-16-audit-p1.md`, merged): rebase each branch on `master` after P1;
  P1 touches the same files in places (claims store, `/control` validation, per-Project mode in the
  hook route, `HealthResponse`). Where P1 changed a signature named here, keep P1's and add this plan's
  parameter after it.
- Five pull requests, in this order (each its own worktree `%TEMP%\wt\agentic-pdlc\<subject>`):
  1. `perf/one-read-per-call`: Tasks 1, 2, 3 (PERF-01, PERF-02, PERF-03, SEC-A10).
  2. `feat/audit-content`: Tasks 4, 5, 6, 7 (CTRL-05, SPEC-02, SPEC-04, SEC-A06). Needs PR 1 (Task 3's cache).
  3. `fix/tool-tables`: Tasks 8, 9 (ARCH-04, SPEC-09, SEC-A07). Needs PR 1 (`payload.Shell`).
  4. `test/reader-differential`: Tasks 10, 11 (ARCH-01, TEST-13 differential part). Independent.
  5. `fix/hook-deadline`: Tasks 12, 13 (CTRL-08 deadline, CTRL-09). Needs PR 2 (counters on `/health`).
  Task 14 (prove and record) runs once per pull request, on that pull request's tasks.
- Performance budgets come from `tests/Apdlc.Tests/GuardPerformanceTests.cs` and do not move: **2 s**
  best of 3 for every 1 MB shape (`Shapes`, whole rule set); **50 ms** for `BacktrackShapes`; **100 ms**
  for reading git calls in `RepeatedGitWordShapes`; **300 ms** for the replace_all Edit of a 30,000-section
  git configuration. A performance task also must not make any 1 MB shape more than 10% slower than its
  own "before" figure.
- Hook deadline: **4 s** (`Service.HookDeadline`), under the shim's `curl --max-time 5`; verdict id
  `core.deadline`.
- Claim detail: never command text; at most **80** characters; command hashes cut to **12** hex digits.
- Control origins (decision in Task 6): `service:local-caller`, `cli:elevated`, `cli:local`.
- New audit fields are additive; an audit line written before this plan still reads in `apdlc compare`.
- Shell names stay the two strings the code uses: `"bash"`, `"powershell"`.

## Review Focus

- **The autonomy policy edited twice within the file system's time resolution** (a script writing it
  twice, a network share with 2 s stamps): a stamp-only cache keeps the first edit. Task 3 keys on stamp
  and length, and never caches a file whose stamp is younger than 2 s; pinning test
  `A_policy_rewritten_with_the_same_stamp_and_length_is_reread_while_young`.
- **An ordinary PowerShell read through the app's terminal** (`Get-ChildItem`, `git status`,
  `npm run dev`) must keep passing once terminal tools are judged in both shells (bash reads
  `Get-ChildItem` as an unknown program): pass vectors `as-010` to `as-013` in Task 9.
- **Audit files written by the old version, and the new `ConfigChange` lines**, read by
  `apdlc compare` (`ShadowComparison`): Task 5 test `Compare_skips_config_change_lines_and_reads_old_lines`.
- **A session runs `apdlc kill --by user`**: the control log must not say the user did it. Task 6 test
  `A_kill_through_the_service_is_logged_as_a_local_caller_with_the_claim_as_a_note`.
- **The deadline passes while a claim would be recorded**: a call refused by `core.deadline` must leave
  no claim behind (effects run only when nothing refuses). Task 12 test
  `A_call_past_its_deadline_runs_no_effect`.

---

### Task 1: One read of the command and its shell per call (PERF-01), with a baseline

**Files:**
- Modify: `src/Apdlc.Core/Hooks/HookPayload.cs` (`Command`, `Shell`, `Shells`, materialisation counter)
- Modify: `src/Apdlc.Core/Hooks/Dispatcher.cs` (`CanChange`)
- Modify: `src/Apdlc.Core/Rules/AutonomyRule.cs`, `ConfirmRules.cs`, `CoreRules.cs`, `KillSwitchRule.cs`, `ProjectRules.cs`, `RemoteWritesRule.cs`, `SelfProtectionRule.cs` (the 13 `Input("command")` sites and the 7 `ToolName == "PowerShell" ? ...` copies)
- Create: `tests/Apdlc.Tests/HookPayloadTests.cs`
- Modify: `tests/Apdlc.Tests/GuardPerformanceTests.cs` (a measurement theory)

**Interfaces:**
- Produces on `HookPayload`:
  - `public string Command { get; }`: `Input("command")` computed once (lazy, thread-safe through `Lazy<string>` or a null-checked field set with `Interlocked.CompareExchange`), the same instance on every read.
  - `public string Shell { get; }`: `"powershell"` for the `PowerShell` tool, `"bash"` otherwise (Task 9 changes the terminal tools).
  - `public IReadOnlyList<string> Shells { get; }`: `[Shell]` in this task (Task 9 widens it).
  - `internal int CommandReads { get; }`: how many times the `command` string was taken from the JSON (test seam, per instance, so no static state).
- `Input(string name)` stays; `Input("command")` returns `Command`.

- [ ] **Step 1: Baseline.** Before any code change, add to `GuardPerformanceTests` the theory
  `Measure_one_megabyte_shapes(string shape, string command)` over `Shapes()`, which records, for the whole
  rule set of `A_one_megabyte_command_is_judged_by_every_rule_within_two_seconds`, the best of 3 elapsed
  times and `GC.GetAllocatedBytesForCurrentThread()` delta of the best run, and writes them with
  `ITestOutputHelper` (no assertion yet). Run
  `dotnet test --configuration Release --filter "FullyQualifiedName~GuardPerformanceTests.Measure_one_megabyte_shapes" --logger "console;verbosity=detailed"`
  and copy the 8 lines (shape, ms, MB allocated) into the pull request description as "before".
- [ ] **Step 2: Failing tests** in `HookPayloadTests`:
  - `Command_is_one_instance`: a Bash payload; `Assert.Same(p.Command, p.Command)` and `Assert.Same(p.Command, p.Input("command"))`.
  - `Command_is_read_once_per_call`: a Bash payload `git status && echo x > notes.md; git push origin HEAD` evaluated by `new Dispatcher(ServiceRules.Build(...), new NullAuditSink())` (rule set as in `GuardVectorTests.Run`); `Assert.Equal(1, payload.CommandReads)`.
  - `Shell_of_each_tool`: `PowerShell` gives `"powershell"`; `Bash`, `Monitor` give `"bash"`; `Shells` is `[Shell]`.
- [ ] **Step 3: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~HookPayloadTests"`. Expected: FAIL (members missing).
- [ ] **Step 4: Implement.** Add the members; replace every `payload.Input("command")` in `src/Apdlc.Core` by `payload.Command` and every `payload.ToolName == "PowerShell" ? "powershell" : "bash"` by `payload.Shell` (`CoreRules.OnlySearched(command, toolName)` keeps its own switch in this task: Task 9 moves it to `Shells`). `IsTerminalTool` uses `Command`. Do not touch the static single-slot caches of `GitCallAnalysis.Calls` and `ShellWrites` (they now hit, because the text is one instance); moving them into `HookContext` is P3 with the shared reader.
- [ ] **Step 5: Run** `dotnet test --configuration Release`. Expected: all pass, `HookPayloadTests` green.
- [ ] **Step 6: After.** Run Step 1's command again; paste "after" beside "before". Then turn the theory
  into a gate: `Assert.True(bestMs < 2000)` and, from the "after" figures, an allocation ceiling per shape
  of `ceil(afterMB * 1.5)` MB written as a `TheoryData<string, string, int>` third column. If any shape is
  more than 10% slower than "before", stop and investigate before committing.
- [ ] **Step 7: Commit** `perf(hooks): read the command and its shell once per call`.

### Task 2: No regex built from command text in the cache (PERF-02)

**Files:**
- Modify: `src/Apdlc.Core/Shell/Ps.cs` (`Fresh`, `CacheCount`)
- Modify: `src/Apdlc.Core/Shell/RemoteWriteAnalyzer.cs` (`VarRefCount` ~228-229, `StageUsesLeaf` ~1171, `WordUnderVar` ~1272, the heredoc closer ~2429)
- Modify: `src/Apdlc.Core/Shell/HttpCallAnalysis.cs` (`Assignments` ~285, `TargetKind` ~348)
- Modify: `src/Apdlc.Core/Rules/RemoteWritesRule.cs` (`SheetApply` ~285: a `static readonly string` pattern)
- Modify: `src/Apdlc.Cli/Service.cs` (`/health` field `regexCache`), `HealthResponse`
- Test: `tests/Apdlc.Tests/GuardPerformanceTests.cs`, `tests/Apdlc.Tests/ServeServiceTests.cs`, Create `tests/Apdlc.Tests/RegexCacheSourceTests.cs`

**Interfaces:**
- Produces: `internal static Regex Ps.Fresh(string pattern, bool ignoreCase)`: a new `Regex` with `RegexOptions.CultureInvariant` (plus `IgnoreCase`) and `RegexTimeout.Value`, never cached. `public static int Ps.CacheCount => Cache.Count`.
- Produces: `HealthResponse` gains a last positional field `int RegexCache` (register nothing new: `int`).

- [ ] **Step 1: Failing tests.**
  - In `GuardPerformanceTests` (its non-parallel collection): `Distinct_variable_names_do_not_grow_the_regex_cache`: warm up with one Bash command `x0=1; echo $x0 > f.txt; curl -X POST "$x0"`, read `Ps.CacheCount`, evaluate 2,000 commands with names `x1` to `x2000` through `RemoteWritesRule(RemoteWritePolicy.Core)` and the `EgressRule`, assert the count grew by at most 16.
  - `RegexCacheSourceTests.No_pattern_built_with_Regex_Escape_goes_through_the_cache`: scans `src/Apdlc.Core/**/*.cs` (repository root found like `GuardVectorTests.Load`); a line that holds `Regex.Escape(` and one of `Ps.Rx(`, `Ps.Match(`, `Ps.Matches(`, `Ps.CMatch(`, `Ps.CMatches(`, `Ps.RxMatch(`, `Ps.RxMatches(`, `Ps.RxReplace(`, `Ps.Replace(`, `Ps.Split(` fails the test with file and line.
  - In `ServeServiceTests`: `/health` JSON has an integer `regexCache` greater than 0 after one hook call.
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~RegexCacheSourceTests|FullyQualifiedName~Distinct_variable_names"`. Expected: FAIL (8 source lines listed; cache grows by about 2,000).
- [ ] **Step 3: Implement.** Each listed site builds its pattern with `Ps.Fresh(...)` and calls `IsMatch`/`Matches`/`Replace` on it. `SheetApply`'s pattern becomes `private static readonly string SheetApplyPattern`. `/health` reports `Ps.CacheCount`.
- [ ] **Step 4: Run** `dotnet test --configuration Release`. Expected: all pass; the GuardPerformance budgets hold (Global Constraints).
- [ ] **Step 5: Commit** `perf(shell): keep patterns built from command text out of the regex cache`.

### Task 3: The autonomy policy, one view per call, cached by file stamp (PERF-03, SEC-A10)

**Files:**
- Modify: `src/Apdlc.Core/Projects/AutonomyPolicy.cs`
- Create: `src/Apdlc.Core/Projects/AutonomyMatrixCache.cs`
- Create: `tests/Apdlc.Tests/AutonomyMatrixCacheTests.cs`

**Interfaces:**
- Produces: `public sealed record AutonomyMatrix(string Sha256, IReadOnlyDictionary<string, JsonElement> Rows, bool Unreadable)`: `Rows` keyed by row name (ordinal), values cloned; `Unreadable` when the file does not parse or holds a duplicate row key (every row then gives its fallback, SEC-A10).
- Produces: `public sealed record AutonomyLoad(string LocalPath, AutonomyMatrix Matrix, bool FirstSeen)`: `FirstSeen` when this cache never saw this hash for this path (Task 5 audits it).
- Produces: `public sealed class AutonomyMatrixCache(Func<string, byte[]>? read = null, TimeProvider? clock = null)` with `public AutonomyLoad? Get(string localPath)` (null when the file does not exist), `public int Parses { get; }`, and `public static AutonomyMatrixCache Shared { get; }`. Keyed by local path; hit when `(LastWriteTimeUtc, Length)` match and the stamp is at least 2 s older than `clock.GetUtcNow()`.
- Produces: `public static AutonomyLoad? AutonomyPolicy.Load(HookContext context)`: memoised in `context.Memo["autonomy-policy"]` (one view per call); `Level(...)` keeps both signatures and reads through `Load`.
- Produces: `public static string AutonomyPolicy.MemoKey = "autonomy-policy"`.

- [ ] **Step 1: Failing tests** in `AutonomyMatrixCacheTests` (fixtures through `HostFixture`):
  - `Hundred_lookups_parse_once`: a cache with a counting `read`, a file whose stamp is set 1 minute in the past, 100 `Get` calls: `Parses == 1`.
  - `A_changed_file_is_reparsed_and_first_seen`: change content and stamp: second `Get` has a new `Sha256` and `FirstSeen == true`; a third `Get` has `FirstSeen == false`.
  - `A_policy_rewritten_with_the_same_stamp_and_length_is_reread_while_young`: clock at stamp + 1 s; rewrite with same length and restore the stamp: the new content's level is returned.
  - `Duplicate_row_keys_make_the_matrix_unreadable`: `{"matrix":{"R8_merge":"APPROVAL","R8_merge":"AUTONOMOUS"}}`: `Unreadable == true`, and `AutonomyPolicy.Level(context, "R8", "FORBIDDEN")` gives `"FORBIDDEN"`.
  - `One_call_sees_one_policy`: one `HookContext` with a Project; `Level(ctx, "R8", ...)` gives `APPROVAL`; rewrite the file to `AUTONOMOUS` with a new stamp; `Level(ctx, "R8", ...)` on the same context still gives `APPROVAL`, on a new context `AUTONOMOUS`.
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~AutonomyMatrixCacheTests"`. Expected: FAIL (types missing).
- [ ] **Step 3: Implement.** Duplicate keys: `JsonDocument` keeps both properties; detect by a `HashSet<string>` while enumerating `matrix`. The hash is SHA-256 lower-case hex of the bytes (`AuditEvent.Sha` style on bytes). `Level` behaviour is unchanged otherwise (prefix match, part, allowed set, fallback).
- [ ] **Step 4: Run** `dotnet test --configuration Release`. Expected: all pass (autonomy-levels, forbidden-r8 and deploy vectors unchanged).
- [ ] **Step 5: Commit** `perf(projects): load the autonomy policy once per call, cached by file stamp`.

### Task 4: Audit lines that explain a decision (CTRL-05, SPEC-04 content)

**Files:**
- Modify: `src/Apdlc.Core/Hooks/Verdict.cs` (`RuleVerdict.Error`)
- Modify: `src/Apdlc.Core/Hooks/Dispatcher.cs` (`Evaluate` catch, effects catch, `Answer`, `AuditEvent`, `JsonLinesAuditSink`, `DispatcherCounters`)
- Modify: `src/Apdlc.Core/Hooks/HookPayload.cs` (`AgentType`)
- Modify: `src/Apdlc.Cli/Service.cs` (`/health` counters), `HealthResponse`, `ServiceJson`
- Create: `tests/Apdlc.Tests/AuditContentTests.cs`

**Interfaces:**
- Produces: `public string? Error { get; init; }` on `RuleVerdict`: the exception type name of a failed rule (never its message).
- Produces: `public string AgentType { get; }` on `HookPayload`: the payload's `agent_type` string, `""` when absent.
- Produces: `AuditEvent` gains, after `KeySha256`, the positional parameters `string Version = ""`, `string ProjectId = ""`, `long ElapsedMs = 0`, `IReadOnlyList<string>? Errors = null` (`"<ruleId>:<ExceptionType>"`), `string AgentType = ""`, `string PolicySha256 = ""`.
- Changes: `public static AuditEvent From(HookContext context, DispatchResult result, DispatchMode mode, TimeSpan elapsed)` (replaces `From(HookPayload, ...)`, its only caller is `Answer`). `PolicySha256` comes from `context.Memo[AutonomyPolicy.MemoKey]` when a rule loaded it.
- Produces: `public sealed class DispatcherCounters` with `long RuleErrors`, `long RegexTimeouts`, `long EffectFailures`, `long Deadlines` (read with `Interlocked.Read`), and `public DispatcherCounters Counters { get; } = new();` on `Dispatcher`.
- Produces: `public sealed record HealthCounters(long RuleErrors, long RegexTimeouts, long EffectFailures, long Deadlines, int InFlight)` and `HealthResponse` gains a last field `HealthCounters Counters` (registered in `ServiceJson`). `InFlight` is 0 until Task 12.

- [ ] **Step 1: Failing tests** in `AuditContentTests` (a `NullAuditSink`, `Dispatcher.Answer`):
  - `An_audit_line_carries_version_project_and_elapsed`: a call in a Project with id `example`: `Version == ProductInfo.Version`, `ProjectId == "example"`, `ElapsedMs >= 0`.
  - `A_rule_error_is_marked`: the `BrokenRule` of `DispatcherFailClosedTests` (copy it) on `rm -f notes.md`: `Errors` is `["test.broken:InvalidOperationException"]`, `Rules` still holds `test.broken:deny`, and no line holds `"injected failure"`.
  - `A_policy_hash_is_recorded_when_a_rule_read_it`: a Project with `.agentic/autonomy-policy.json`, `git push origin HEAD` through `RemoteWritesRule`: `PolicySha256` equals SHA-256 of the file bytes.
  - `Agent_type_is_recorded`: payload with `"agent_type":"Explore"`: `AgentType == "Explore"`.
  - `Counters_count_rule_errors_and_effect_failures`: one broken rule call and one effect that throws: `RuleErrors == 1`, `EffectFailures == 1`; a rule throwing `RegexMatchTimeoutException` adds 1 to `RegexTimeouts`.
  - `The_json_line_holds_the_new_fields`: `JsonLinesAuditSink` into a temp folder: the line has `version`, `project`, `elapsedMs`, `errors`, and no `errors` key when the list is empty.
  - In `ServeServiceTests`: `/health` has `counters.ruleErrors` and `counters.inFlight` integers.
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~AuditContentTests"`. Expected: FAIL.
- [ ] **Step 3: Implement.** `Answer` times `Evaluate` with `Stopwatch` and passes it to `From`. The effects catch increments `EffectFailures`. Writer: `version`, `project` (omitted when empty), `elapsedMs`, `errors` (omitted when empty), `agentType` (omitted when empty), `policySha256` (omitted when empty). The no-raw-content rule holds (SEC-04): no reason text is written; the rule id is the reason code.
- [ ] **Step 4: Run** `dotnet test --configuration Release`. Expected: all pass, `ShadowComparisonTests` included.
- [ ] **Step 5: Commit** `feat(audit): record version, Project, latency and rule errors on each line`.

### Task 5: Policy and Project configuration loads are audited by hash (SPEC-02)

**Files:**
- Modify: `src/Apdlc.Core/Projects/ProjectConfig.cs` (`ProjectContext`, `ProjectLocator`)
- Modify: `src/Apdlc.Core/Hooks/Dispatcher.cs` (`Answer`, `AuditEvent.ConfigLoaded`)
- Modify: `src/Apdlc.Core/Shadow/ShadowComparison.cs` (skip `ConfigChange` lines)
- Modify: `docs/security-and-autonomy.md` (line 11: what is audited now)
- Test: `tests/Apdlc.Tests/AuditContentTests.cs`, `tests/Apdlc.Tests/ShadowComparisonTests.cs`

**Interfaces:**
- Changes: `public sealed record ProjectContext(ProjectConfig Config, string HostRoot, string ConfigSha256 = "", bool ConfigFirstSeen = false)`; `ProjectLocator` keeps a per-path set of seen hashes and sets both on each `Find`.
- Produces: `public static AuditEvent AuditEvent.ConfigLoaded(string session, string projectId, string file, string sha256, DateTimeOffset at)`: `HookEvent = "ConfigChange"`, `Tool = file` (`.agentic/project.json` or `.agentic/autonomy-policy.json`), `InputSha256 = sha256`, `Decision = "loaded"`, `Rules = []`, `Version = ProductInfo.Version`.

- [ ] **Step 1: Failing tests.**
  - `A_first_policy_load_and_each_change_are_audited`: two calls with the same policy: one `ConfigChange` event for `.agentic/autonomy-policy.json`; change the file (new stamp, 1 minute old): the next call adds one more, with the new hash; recorded before the call's own event.
  - `A_project_json_load_is_audited`: same for `.agentic/project.json`.
  - `Compare_skips_config_change_lines_and_reads_old_lines` in `ShadowComparisonTests`: an audit file with one line in the 0.3.0 shape (no new fields), one `ConfigChange` line and one new-shape line: the comparison counts 2 calls and does not throw.
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~AuditContentTests|FullyQualifiedName~ShadowComparisonTests"`. Expected: the three new tests FAIL.
- [ ] **Step 3: Implement.** `Answer`, before recording the call: when `context.Project?.ConfigFirstSeen` record `ConfigLoaded` for project.json; when `Memo[AutonomyPolicy.MemoKey]` is an `AutonomyLoad` with `FirstSeen`, record it for the policy. A failed `ConfigLoaded` write follows the same enforce/shadow handling as the call's own record. Who approved the change cannot be known at load time: the event names the session whose call first saw it; record that in the decision log (Task 14). Correct `docs/security-and-autonomy.md:11` to: asked before a session edits it; each new version audited by hash at its first load; pinning comes with the wall (I2).
- [ ] **Step 4: Run** `dotnet test --configuration Release`. Expected: all pass.
- [ ] **Step 5: Commit** `feat(audit): record each new Project configuration and policy version by hash`.

### Task 6: The control log's author comes from the transport (SPEC-04, `set_by`)

**Decision (recorded in Task 14):** `set_by` is set by the code path that made the change, never by the
caller: `service:local-caller` (POST `/control/{action}`, any local caller, a session included),
`cli:elevated` (an elevated `apdlc resume|restore` writing the service's data root), `cli:local` (a
development install writing its own data root). The caller's `--by` is kept as `note` and shown as a
claim ("says ..."). No marker is accepted as proof of who acted: a marker is text a session can type.

**Files:**
- Modify: `src/Apdlc.Core/Control/ControlStore.cs` (`ControlEntry`, `Change`, `Parse`, `Serialise`, `LogLine`)
- Create: `src/Apdlc.Core/Control/ControlOrigin.cs`
- Modify: `src/Apdlc.Cli/Program.cs` (`ControlCommand`), `src/Apdlc.Cli/Service.cs` (POST `/control/{action}`)
- Modify: `src/Apdlc.Core/Rules/KillSwitchRule.cs` (message)
- Test: `tests/Apdlc.Tests/KillSwitchTests.cs`, `tests/Apdlc.Tests/ServeServiceTests.cs`, `tests/Apdlc.Tests/CliTests.cs`

**Interfaces:**
- Produces: `public static class ControlOrigin { public const string LocalCaller = "service:local-caller"; public const string ElevatedCli = "cli:elevated"; public const string LocalCli = "cli:local"; }`.
- Changes: `public sealed record ControlEntry(string SetBy, DateTimeOffset SetAt, string Reason, string? Note = null)`; `Change(string action, string? project, string? integration, string origin, string reason, TimeProvider? clock = null, string? note = null)` (the parameter `by` renamed `origin`; positional callers compile unchanged). JSON: `set_by` holds the origin, `note` (omitted when null) the caller's claim; the log line gains `note`. A state file without `note` reads as before.

- [ ] **Step 1: Failing tests.**
  - `A_kill_through_the_service_is_logged_as_a_local_caller_with_the_claim_as_a_note` (`ServeServiceTests`): POST `/control/kill` with `{"by":"user","reason":"r"}`: `control.json` `kill_all.set_by == "service:local-caller"`, `note == "user"`; the last log line has `"by":"service:local-caller"`.
  - `Cli_local_kill_records_cli_local` (`CliTests`, development layout): `apdlc kill --by someone`: `set_by == "cli:local"`, `note == "someone"`.
  - `Kill_message_names_origin_and_claim` (`KillSwitchTests`): a state with `SetBy = "service:local-caller"`, `Note = "user"`: the deny reason contains `by service:local-caller (says user)`.
  - `An_old_state_file_still_reads` (`KillSwitchTests`): a `control.json` with `set_by: "user"` and no `note`: `KillAll.SetBy == "user"`, `Note == null`.
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~KillSwitchTests|FullyQualifiedName~ServeServiceTests|FullyQualifiedName~CliTests"`. Expected: the four new tests FAIL.
- [ ] **Step 3: Implement.** Service route passes `ControlOrigin.LocalCaller` and `note: change.By`; `Program.ControlCommand` passes `LocalCli` on the development path and `ElevatedCli` on the elevated path, `note: by`; the service-install tightening path sends `by` as today (the service sets the origin). Kill message: `by {SetBy}{(Note is null ? "" : $" (says {Note})")}`.
- [ ] **Step 4: Run** `dotnet test --configuration Release`. Expected: all pass.
- [ ] **Step 5: Commit** `fix(control): the control log names the transport, the caller's name is a note`.

### Task 7: Claims hold a summary, never command text (SEC-A06)

**Files:**
- Create: `src/Apdlc.Core/Projects/ClaimDetail.cs`
- Modify: `src/Apdlc.Core/Rules/ProjectRules.cs` (`Set` ~160-166, `Use` ~170-187, the shell `Use(...)` ~273, the launch deny ~236)
- Modify: `src/Apdlc.Core/Projects/ClaimsAnalysis.cs` (~214, the shared-repository message)
- Test: `tests/Apdlc.Tests/ProjectRulesTests.cs`

**Interfaces:**
- Produces (`public static class ClaimDetail`):
  - `string ForCommand(string command, ShellWrite w)`: `"<kind> (sha256 <12 hex>)"`, kind `test run` when `w.Test`, `build` when `w.Build`, `git change` when `w.GitMut`, else `command`; hash of the command text (`AuditEvent.Sha`).
  - `bool IsSummary(string detail)`: true for `ForCommand`'s form, `application launch`, `git add/commit of a single-writer file`, `<Tool> <file name>` (a tool name, a space, then a name without whitespace, quotes or `=`, at most 80 characters in all), and a bare tool name.
  - `string Shown(string detail)`: `detail` when `IsSummary`, otherwise `"(detail withheld)"` (claims written before this change and claims from the legacy store).

- [ ] **Step 1: Failing tests** in `ProjectRulesTests`:
  - `A_claim_detail_holds_no_command_text`: a Project with claims; `curl -H "Authorization: Bearer abcdefghijklmnop" https://example.org/x; git commit -m wip` from session A: the stored `detail` matches `^git change \(sha256 [0-9a-f]{12}\)$` and does not contain `Bearer`.
  - `Another_session_sees_the_summary`: session B's ask reason contains `last write: git change (sha256 ` and not `curl`.
  - `An_old_raw_detail_is_withheld`: a claim file written with detail `curl -H "Authorization: Bearer x" ...`: B's ask reason contains `(detail withheld)`.
  - `Edit_detail_keeps_the_file_name`: an Edit of `notes.md`: detail `Edit notes.md`.
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~ProjectRulesTests"`. Expected: the four new tests FAIL.
- [ ] **Step 3: Implement.** The shell `Use(w.Resource, ...)` passes `ClaimDetail.ForCommand(command, w)`; `Set` cuts at 80; every message that prints `claim.Detail` or `running.Detail` prints `ClaimDetail.Shown(...)`.
- [ ] **Step 4: Run** `dotnet test --configuration Release`. Expected: all pass, `LegacyClaimsTests` included.
- [ ] **Step 5: Commit** `fix(claims): store and show a summary of the call, never its text`.

### Task 8: One table of tool effects (ARCH-04, SPEC-09)

**Files:**
- Modify: `src/Apdlc.Core/Rules/ToolTables.cs` (`ToolEffect`, `BuiltIns` as a dictionary, `EffectOf`)
- Modify: `src/Apdlc.Core/Hooks/Dispatcher.cs` (`ReadTools` removed, `CanChange`)
- Modify: `src/Apdlc.Core/Rules/KillSwitchRule.cs` (`ReadTools` removed, `OnlyReads`)
- Modify: `docs/security-and-autonomy.md` (one paragraph: the effect table)
- Create: `tests/Apdlc.Tests/ToolEffectTests.cs`

**Interfaces:**
- Produces: `public enum ToolEffect { Read, Shell, Egress, Change }` and `public static ToolEffect ToolTables.EffectOf(string tool)` (unknown and MCP tools: `Change`), `public static IReadOnlyDictionary<string, ToolEffect> ToolTables.BuiltInEffects`. `IsBuiltIn` reads the same dictionary.
- The table: `Read`: Read, Grep, Glob, LS, NotebookRead, ToolSearch, TodoWrite, AskUserQuestion. `Shell`: Bash, PowerShell, Monitor. `Egress`: WebFetch, WebSearch (they send a URL or query out; treated as changing by both consumers). Every other built-in: `Change`.
- Consumers: `Dispatcher.CanChange` returns false only for `Read`, and for `Shell` tools whose command is strictly read-only; `KillSwitchRule.OnlyReads` uses the same test.

- [ ] **Step 1: Failing tests** in `ToolEffectTests`:
  - `Every_built_in_has_an_explicit_effect`: `BuiltInEffects.Keys` equals the built-in list of `ToolTables` as of this plan (the 52 names), each with the effect above; adding a built-in without an effect fails here.
  - `Rule_error_and_kill_switch_agree` (theory over every built-in plus `mcp__someone__x` and `FutureTool`): `Dispatcher.CanChange(ctx)` equals `!KillSwitchRule`'s "only reads" for the same call (tested through a dispatcher with the `BrokenRule` and through `KillSwitchRule` with the switch on).
  - `WebFetch_is_refused_when_a_rule_fails` (`DispatcherFailClosedTests` add `[InlineData("WebFetch", "url", "https://example.org", "Deny")]`); `TodoWrite` gives `None`.
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~ToolEffectTests|FullyQualifiedName~DispatcherFailClosedTests"`. Expected: FAIL.
- [ ] **Step 3: Implement** the dictionary and both consumers.
- [ ] **Step 4: Run** `dotnet test --configuration Release`. Expected: all pass. A vector that changes verdict (a WebFetch or WebSearch under `core.project-access` with an unreadable root, a TodoWrite under a rule error) is expected: update it only with a `source` note citing this task, and list it in the pull request.
- [ ] **Step 5: Commit** `refactor(rules): one table says which tools only read`.

### Task 9: Terminal tools judged in both shells; Monitor stays bash (SEC-A07)

**Finding settled (2026-12-16):** Claude Code's tools reference says Monitor uses the same permission
rules as Bash and that on Windows "the tool is available only when Git Bash is installed": Monitor runs
its command in bash, so reading it as bash is right; this task pins it. The app's terminal tool
`run_in_terminal`, read as bash today, types its command into the user's interactive shell, which is
PowerShell on Windows (5.1 or 7) and the login shell over SSH: that is the real gap. A terminal command
is judged in both shells and the stricter verdict wins (as `CoreRules.OnlySearched` already does).

**Files:**
- Modify: `src/Apdlc.Core/Hooks/HookPayload.cs` (`Shells`, `WithShell`, comment above `IsShellTool`)
- Modify: `src/Apdlc.Core/Hooks/Dispatcher.cs` (`Evaluate`: one pass per shell)
- Modify: `src/Apdlc.Core/Rules/CoreRules.cs` (`OnlySearched` reads `payload.Shells`; the working tree holds someone's uncommitted change there: start from `master` after it is merged)
- Create: `tests/vectors/core/ambiguous-shell.json`
- Modify: `tests/Apdlc.Tests/GuardVectorTests.cs`, `tests/Apdlc.Tests/VectorFileTests.cs` (`ExpectedCounts["core/ambiguous-shell.json"] = 16`)
- Modify: `docs/security-and-autonomy.md` (line 65 area: Monitor bash with its source; terminal both)

**Interfaces:**
- Changes: `Shells` is `["bash", "powershell"]` for a terminal tool (`IsTerminalTool`), `[Shell]` otherwise; `Shell` stays the first of `Shells`.
- Produces: `public HookPayload WithShell(string shell)`: a copy whose `Shell` and `Shells` are `[shell]` (same `Root`, `RawText`, `Command` instance).
- `Dispatcher.Evaluate`: when `Shells.Count > 1`, evaluate the rules once per shell on a context built with `WithShell` (same `Paths`, `Secrets`, `Options`, `Project`, a shared `Memo`), merge per rule id keeping the stricter verdict (Deny over Ask over None), and run effects only from the first shell's verdicts and only when the merged decision is `None`.

- [ ] **Step 1: Vectors** `core/ambiguous-shell.json` (`rule: "remote-writes, self-protection"`, `layer: "core"`, `kind: "call"`, `Cwd: "{fixture-root}"`, `source` dated 2026-12-16 citing SEC-A07). Deny: `as-001` `run_in_terminal` (`Tool: "mcp__terminal__run_in_terminal"`) `` g`it push origin HEAD ``; `as-002` `git push origin HEAD`; `as-003` `Set-Alias g git; g push origin HEAD`; `as-004` `& 'git' push origin HEAD`; `as-005` `git -c core.hooksPath=x commit -m x`; `as-006` Monitor `git push origin HEAD`. Documented reading (allow, Monitor is bash): `as-007` Monitor `` echo g`it push origin HEAD` `` is judged as bash (its expected verdict is what bash reading gives today: record it as observed in Step 2 with the reason in `name`). Pass: `as-010` terminal `Get-ChildItem`; `as-011` terminal `git status`; `as-012` terminal `npm run dev`; `as-013` terminal `dotnet watch test`; `as-014` Monitor `tail -f build.log`; `as-015` Monitor with `ws` input and no command; `as-016` terminal `Get-Content .\notes.md`.
- [ ] **Step 2: Register** `Ambiguous_shell_vectors() => Run("core/ambiguous-shell.json", new ToolsRule(RemoteWritePolicy.Core), new SelfProtectionRule(), new RemoteWritesRule(RemoteWritePolicy.Core))` and the count; run `dotnet test --configuration Release --filter "FullyQualifiedName~GuardVectorTests"`. Expected: `as-001` (and any other PowerShell-only deny the bash reading misses) FAIL; every pass id passes.
- [ ] **Step 3: Unit test** in `HookPayloadTests`: `Terminal_tools_have_two_shells` and `A_merged_verdict_keeps_the_stricter_and_runs_effects_once` (a counting rule with an effect: evaluated twice, effect run once).
- [ ] **Step 4: Implement** `Shells`, `WithShell`, the dispatcher merge, and `OnlySearched` over `Shells`.
- [ ] **Step 5: Run** `dotnet test --configuration Release`. Expected: all pass; `GuardPerformanceTests` unchanged (they use Bash, one pass).
- [ ] **Step 6: Commit** `fix(rules): judge the app terminal's commands in both shells`.
- [ ] **If the user prefers Monitor in both shells too:** add `Monitor` to the two-shell set, move `as-007` to the deny list; nothing else changes.

### Task 10: Differential harness over the six shell readers (ARCH-01, TEST-13 differential part)

**Files:**
- Modify (visibility only, `private` to `internal`; no behaviour change): `src/Apdlc.Core/Shell/RemoteWriteAnalyzer.cs` (`SplitShellWords`, `StageCommandWords`, `CommandWords`), `src/Apdlc.Core/Shell/GitCallAnalysis.cs` (`TextMap`), `src/Apdlc.Core/Shell/ShellWrites.cs` (`QuoteOpen`), `src/Apdlc.Core/Rules/R8Action.cs` (`InQuotes`). `HttpCallAnalysis.SplitCallWords` and `ShellParser.Split` are already reachable.
- Create: `tests/Apdlc.Tests/ReaderDifferentialTests.cs`
- Create: `tests/Apdlc.Tests/ReaderDifferential.accepted.json` (copied to output, like the vectors are read from the repository root)

**Interfaces:**
- Corpus: every vector in `tests/vectors/**/*.json` with `input.Cmd` and `input.Shell` in (`bash`, `powershell`), or `input.Tool` in (`Bash`, `PowerShell`, `Monitor`) and a string `input.In.command` (shell from the tool); `{fixture-root}` substituted with a fixed `C:\fixture`. Keyed by `<file>#<id>`.
- Views compared:
  - **Quote view** (per position `i` of the command: inside a quoted string or not): `ShellWrites.QuoteOpen(text, bash ? '\\' : '`')[i] >= 0`, `new GitCallAnalysis.TextMap(text, bash).Open[i] >= 0`, `R8Action.InQuotes(text, bash)[i]`.
  - **Word view** (per stage of `ShellParser.AllStages(ShellParser.Split(text, bash))`, first line of the stage): `RemoteWriteAnalyzer.SplitShellWords(stage)`, `HttpCallAnalysis.SplitCallWords(stage, bash)`, `RemoteWriteAnalyzer.StageCommandWords(stage).Raw` (PowerShell assignment prefix removed by that reader is removed from the others too), each word normalised by removing `'` and `"` (and, in PowerShell, a backtick before a letter).
- A disagreement record: `record Disagreement(string Key, string View, string Readers, int Stage, string Class, string Detail)`; `Detail` holds positions and word indexes, never more than 40 characters of command text.
- **Triage classes** (computed, not chosen): `security` when the disagreement touches (a) the program word of a stage (word 0, or the word after `&`/`.` in PowerShell, `env`/`sudo`/`command`/`exec` in bash), (b) the quoted-ness of a control character `; | & < >` or of the `$(`, `` ` `` or `@(` that opens a substitution, or (c) the quoted-ness of any position inside a word equal, case-insensitive, to one of `git`, `gh`, `glab`, `az`, `tf`, `curl`, `wget`, `Invoke-WebRequest`, `Invoke-RestMethod`, `iwr`, `irm`, `push`, `merge`, `rm`, `Remove-Item`; `benign` otherwise.
- Accepted file: `[{ "key": "...", "view": "quote|word", "readers": "a/b", "class": "benign|security-deferred", "reason": "...", "p3": "..." }]`. Rules enforced by the test: a `benign` disagreement fails unless listed; a `security` one fails unless listed as `security-deferred` with a `p3` reference and a vector id proving the end-to-end verdict is still right; a listed entry that no longer occurs fails (the list only shrinks).

- [ ] **Step 1: Write the test** `Readers_agree_on_the_vector_corpus` and a unit test `Classifier_marks_program_word_and_git_as_security` (hand-made disagreement records: program word gives `security`, a difference inside a commit message word `hello` gives `benign`).
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~ReaderDifferentialTests"` with an empty accepted file. Expected: FAIL, with a report grouped by class, reader pair and view, and a count per group; save the report in the pull request description.
- [ ] **Step 3: Commit** (harness only, the accepted file still empty, the test marked `Skip = "triage in the next commit"`) `test(shell): compare the six shell readers over the vector corpus`.

### Task 11: Triage and fix the security-relevant disagreements

**Files:**
- Modify: the reader(s) the report names (among `ShellWrites.cs`, `GitCallAnalysis.cs`, `R8Action.cs`, `RemoteWriteAnalyzer.cs`, `HttpCallAnalysis.cs`)
- Create: `tests/vectors/core/reader-differential.json` (ids `rd-001` onward); register in `GuardVectorTests` with `new SelfProtectionRule(), new RemoteWritesRule(RemoteWritePolicy.Core), new AutonomyRule()`, count in `VectorFileTests`
- Modify: `tests/Apdlc.Tests/ReaderDifferential.accepted.json`

- [ ] **Step 1: For each `security` group**, decide which reader is wrong by how the shell reads it: bash with `bash -c 'printf "<%s>\n" <words>'` in Git Bash; PowerShell with `[System.Management.Automation.Language.Parser]::ParseInput` in `pwsh` (and Windows PowerShell 5.1 when backtick escapes differ). Write one vector per group whose verdict depends on it (deny when the wrong reader would miss a call, allow when it would refuse a read), named after the reader and the form.
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~GuardVectorTests"`. Expected: the deny vectors that the current readers miss FAIL (red); record which.
- [ ] **Step 3: Fix the wrong reader** so it matches the shell, one group per commit `fix(shell): <reader> reads <form> as the shell does`. A fix larger than one reader's quote or word loop is not done here: list the group as `security-deferred` with `p3: "ARCH-01 convergence"` and a vector proving the rule still refuses it end to end (if no rule refuses it, the fix is not deferrable: do it).
- [ ] **Step 4: Benign groups**: one accepted entry per group with a one-line reason (for example "R8Action treats a PowerShell backtick outside quotes as an escape, TextMap does not; R8 only reads merge verbs, both refuse a spliced program").
- [ ] **Step 5: Unskip** and run `dotnet test --configuration Release`. Expected: all pass; the accepted file holds no `security` entry without its vector.
- [ ] **Step 6: Commit** `test(shell): triage the reader differences, the security ones fixed or pinned`.

### Task 12: A deadline on the hook route (CTRL-08, server side)

**Files:**
- Modify: `src/Apdlc.Core/Hooks/Dispatcher.cs` (`Evaluate`, `Answer`)
- Modify: `src/Apdlc.Cli/Service.cs` (`HookDeadline`, the hook route, in-flight count)
- Create: `tests/Apdlc.Tests/DispatcherDeadlineTests.cs`
- Test: `tests/Apdlc.Tests/ServeServiceTests.cs`

**Interfaces:**
- Changes: `public DispatchResult Evaluate(HookContext context, CancellationToken deadline = default)` and `public string Answer(HookContext context, DispatchMode mode, CancellationToken deadline = default)`.
- Produces: verdict id `core.deadline`, reason `"the guard could not judge this call within its deadline (4 s): it is refused. Try again; a very long command may need to be split."`; `Counters.Deadlines` incremented.
- Produces: `public static readonly TimeSpan Service.HookDeadline = TimeSpan.FromSeconds(4);` and an in-flight counter (`Interlocked`) reported as `counters.inFlight`.

- [ ] **Step 1: Failing tests** in `DispatcherDeadlineTests`:
  - `A_call_past_its_deadline_is_refused_between_rules`: rule 1 cancels a `CancellationTokenSource` passed as the deadline and returns `None`; rule 2 counts its calls: decision `Deny`, a `core.deadline` verdict, rule 2 never ran.
  - `A_call_past_its_deadline_runs_no_effect`: rule 1 returns `None` with an effect and cancels: the effect did not run.
  - `A_read_past_its_deadline_is_refused_too`: a `Read` call: `Deny` (the shim refuses reads too, Task 13; answering at all after the deadline is moot, refusing keeps one rule).
  - `Shadow_answers_nothing_past_the_deadline`: `Answer(..., DispatchMode.Shadow, cancelled)` returns `"{}"` and the audit event holds `core.deadline:deny`.
  - `Health_counts_in_flight_calls` (`ServeServiceTests`): `counters.inFlight == 0` after a completed hook call.
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~DispatcherDeadlineTests"`. Expected: FAIL (no overload).
- [ ] **Step 3: Implement.** `Evaluate` checks `deadline.IsCancellationRequested` before each rule; once set, it adds the `core.deadline` deny and stops. A rule is not interrupted inside itself (the regex timeout bounds each match). The hook route: `using var cts = CancellationTokenSource.CreateLinkedTokenSource(request.HttpContext.RequestAborted); cts.CancelAfter(HookDeadline);`, increments the in-flight count around the evaluation (`try`/`finally`), and passes `cts.Token`.
- [ ] **Step 4: Run** `dotnet test --configuration Release`. Expected: all pass; the 1 MB shapes stay under 2 s, well inside 4 s.
- [ ] **Step 5: Commit** `fix(service): stop judging a hook call past its deadline and refuse it`.

### Task 13: The shim refuses every call when the service is down (CTRL-09)

**Decision (recorded in Task 14):** keep it. The shim cannot classify a call without parsing it, and a
list of read tools in the shim would be a second copy of Task 8's table; a service outage halts every
session, reads included, and `apdlc doctor` says why. This refines ADR 0005 ("fails closed for tool calls
that can change something"): every call fails closed.

**Files:**
- Modify: `tests/Apdlc.Tests/HookScriptTests.cs`
- Modify: `docs/architecture-decisions/README.md` (row 0005 status: `accepted; "fails closed for tool calls that can change something" refined 2026-12-16: every call, see the decision log`)
- Modify: `docs/decision-log.md` (row, in Task 14)

- [ ] **Step 1: Test** `[BashFact] Service_down_refuses_reads_too` (theory over the payloads `{"tool_name":"Read","tool_input":{"file_path":"notes.md"}}` and `{"tool_name":"Bash","tool_input":{"command":"git status"}}`): `Send("PreToolUse", new() { ["APDLC_PORT"] = Port(FreePort()) }, payload)` exits 2.
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~HookScriptTests"`. Expected: PASS at once (it pins today's behaviour; on a runner without bash it is skipped, which `BashFact` reports).
- [ ] **Step 3: Docs.** The ADR README row as above; check `grep -n "0005" docs/architecture-decisions/README.md` shows the new status.
- [ ] **Step 4: Commit** `test(hooks): pin that the shim refuses reads too when the service is down`.

### Task 14: Prove and record (once per pull request)

**Files:**
- Modify: `docs/implementation-roadmap.md` (Progress, newest last: one entry per pull request with test and vector counts, the before/after table of Task 1, the differential report's group counts)
- Modify: `docs/decision-log.md` (rows: tool effect table with WebFetch/WebSearch as egress (Task 8); Monitor is bash per Claude Code's documentation, terminal tools judged in both shells (Task 9); `set_by` from the transport, `--by` a note (Task 6); policy and project.json versions audited at first load, the approver not knowable (Task 5); claims hold a summary (Task 7); the shim refuses every call when the service is down (Task 13); the reader differential and its triage rule (Tasks 10, 11); hook deadline 4 s (Task 12))
- Modify: `tests/vectors/README.md` (`ambiguous-shell.json`, `reader-differential.json`, their layer and counts)
- Modify: `CHANGELOG.md` (Unreleased: Changed, Fixed, Security)

- [ ] **Step 1: Mutations** (rule-slice step 4), each run then restored byte for byte, with the number of tests or vectors that fail:
  PR 1: `HookPayload.Command` re-reads the JSON each time (`Command_is_read_once_per_call` fails); `Ps.Fresh` caches into `Cache` (`Distinct_variable_names...` fails); `AutonomyMatrixCache` ignores duplicate keys.
  PR 2: `AuditEvent.From` drops `Errors`; `ClaimDetail.ForCommand` returns the command; `Change` writes `note` into `set_by`.
  PR 3: `Shells` returns `[Shell]` for terminal tools (`as-001` fails); the merge keeps the first shell's verdict; `EffectOf("WebFetch")` returns `Read`.
  PR 4: the classifier never returns `security`; `R8Action.InQuotes` ignores the escape character.
  PR 5: `Evaluate` ignores the deadline.
  A mutation no test catches gets a test before moving on.
- [ ] **Step 2: Full verification**: `dotnet test --configuration Release`, then `dotnet build-server shutdown`; the private-name check for each registered Project; `bash .github/scripts/hygiene.sh`; `grep -c $'\xe2\x80\x94'` on every changed file prints 0. Expected: all green, counts higher than before the pull request.
- [ ] **Step 3: Write the records** listed in Files with the counts from Step 2.
- [ ] **Step 4: Commit** `docs(roadmap): record the audit P2 <pull request subject> slice`.
- [ ] **Step 5: Ship** with `/pr-flow` on the user's word, one pull request at a time in the order of the Global Constraints: `perf(hooks): one read of the command per call, bounded regex cache, policy by stamp`; `feat(audit): audit lines that explain a decision`; `fix(rules): one tool effect table, terminal commands judged in both shells`; `test(shell): differential test of the shell readers`; `fix(service): hook deadline, shim refusal pinned`. The running service is not touched; the changes reach it with the next release the user installs.

## Coverage

| Finding | Task |
|---|---|
| PERF-01 | 1 |
| PERF-02 | 2 |
| PERF-03 | 3 |
| SEC-A10 | 3 |
| CTRL-05 | 4 |
| SPEC-04 (audit content) | 4 |
| SPEC-02 | 5 (and the policy hash of 3, 4) |
| SPEC-04 (`set_by`) | 6 |
| SEC-A06 | 7 |
| ARCH-04 | 8 (shell copies in 1) |
| SPEC-09 | 8 |
| SEC-A07 | 9 |
| ARCH-01 (differential harness, security fixes) | 10, 11 |
| TEST-13 (differential part) | 10, 11 |
| CTRL-08 (server deadline) | 12 (counters in 4) |
| CTRL-09 | 13 |

Not here: PERF-05, fuzzing (TEST-13 rest) and reader convergence (ARCH-01 rest) are P3; the hook body
limit (CTRL-08) is P0; SEC-A05 atomic claims is P1.
