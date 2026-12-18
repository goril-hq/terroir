# CISO Assurance Implementation Plan

**Status:** not started

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking. Every task touching rules also follows `.claude/skills/rule-slice/SKILL.md`.

**Goal:** give a Client's CISO evidence they can check without trusting the operator: a hash-chained
audit per Project, incidents kept apart from stopped attempts, a per-row track record, a signed monthly
report rendered from a JSON bundle, a CISO-approved policy, and an onboarding pack.

**Architecture:** apdlc stays the evidence engine (approach B): the service writes one hash chain per
registered Project (ids pinned in `service.json`, never read from `.agentic/`), classifies each call to
a matrix row, records incidents, stopped attempts, approvals and policy versions as chain lines, and
builds a versioned JSON bundle with `Utf8JsonWriter` (no new runtime dependency, AOT-clean). A pinned
Typst binary in `tools/report/` turns the bundle into the PDF; the operator signs both with their SSH
key. Operator acts go through the existing elevated nonce door until I2's presence tier exists.

**Tech Stack:** C# / .NET 11 native AOT, ASP.NET Core slim (the service), xunit, bash, Typst (pinned
binary, offline), `ssh-keygen -Y`, `pdftotext` (poppler-utils, CI only), GitHub Actions.

**Spec:** `docs/superpowers/specs/2026-12-16-ciso-assurance-design.md` (approved 2026-12-16), all
sections; section 7.1 overrides any earlier sentence; section 4.6 "two counts" (incidents versus
stopped attempts). Consumes, without re-planning: `2026-12-16-guard-p0.md`; `2026-12-16-audit-p1.md`
Tasks 1 (`FileLock`, `SecretStore`), 2 (`ProjectResolver`), 3 (`RestrictedActions`), 9 (`projectModes`);
`2026-12-16-audit-p2-code.md` Tasks 3 (`AutonomyMatrixCache`), 4 (audit content), 5 (`ConfigChange`
events, `ProjectContext.ConfigFirstSeen`), 6 (`ControlOrigin`); `2026-12-16-audit-p2-process-docs.md`
Task 7 (signed `SHA256SUMS`, SBOM: owned there; this plan owns only the install script's signature
check, Task 18); the wall design `docs/superpowers/specs/2026-12-09-wall-design.md` (`policy.pin`,
tier 2, for Task 16).

## Amendment for several runtimes (2026-12-16, design section 7.2)

- **Tasks 2 to 4:** every call line carries `runtime` (default `claude-code`; from the route `/hook/{runtime}/{event}` once it exists), `model` and `provider` (when the payload gives them). The chain is the owner of the line format (decision R4); add `A_line_without_runtime_reads_as_claude_code` to Task 4.
- **Task 9:** `PolicyCanon` includes the Project's `runtimes` (sorted by runtime id; providers sorted, case kept as written); `RowCatalogue` states each runtime's level and gaps from `RuntimeTable` when it exists, else Claude Code `full` only.
- **Task 10:** a change to `runtimes` that adds a runtime or provider or lowers `min_level` is an unapproved loosening until a CISO approval of the new hash is recorded (incident `policy-seen`, as for rows).
- **Task 11:** `TrackRecord` is keyed by (row, runtime); a raise is computed per runtime; Codex asks answered as denies are counted as `askAsDeny`.
- **Task 12:** the bundle has a `runtimes` section (level, gaps, approved providers) and per-runtime row records; a raise request lists the runtimes it covers and is refused for a `guarded` runtime unless the request names it (decision R2).
- **Task 17:** the onboarding pack lists the approved runtimes with level and gaps, and states that a `guarded` runtime's work outside its hooks is not seen.

## Amendment: enforcing layer per row (2026-12-17, design section 7.3)

- **Task 9:** `RowCatalogue` gains `Layer` (`boundary`, `intent` or `none`) per row and runtime; `intent` until the capability boundary (`docs/superpowers/specs/2026-12-17-capability-boundary-design.md`) is built, `boundary` for the wall's kinds once I2 ships.
- **Tasks 10 and 12:** a raise request or an approval above APPROVAL is refused for a row whose layer is not `boundary`; the bundle carries the layer and the row's known-gaps count.
- **Task 14:** the report's first page states which rows hold against a bypassing session and which are early warnings only.

## Names after the rename (2026-12-16)

This track runs after the rename to terroir (decision R5). Build every name in its `terroir` form, through the name map of `2026-12-16-rename-terroir.md`: the `terroir` program and `Terroir.*` code, the bundle schema `terroir-evidence/1`, the onboarding schema `terroir-onboarding/1`, the signature namespace `terroir-evidence` (so the CISO's verify command reads `ssh-keygen -Y verify ... -n terroir-evidence`). Where this plan says `apdlc`, read it through that map.

## Global Constraints

- Everything in the master plan's Global Constraints.
- Starts after P0 (`fix/guard-p0`), P1 `fix/silent-controls` and `feat/project-mode`, and P2 code
  `feat/audit-content` are merged; uses their names (`FileLock.Acquire`, `SecretStore`, `ISecretSource.Find`,
  `ProjectResolver`, `ProjectResolution`, `RestrictedActions.For`, `ServiceSettings.ProjectModes`,
  `AuditEvent` fields `Version`, `ProjectId`, `ElapsedMs`, `Errors`, `AgentType`, `PolicySha256`,
  `AuditEvent.ConfigLoaded`, `AutonomyLoad.FirstSeen`, `ControlOrigin`). Where a merged signature
  differs, keep the merged one and add this plan's parameter after it.
- Pull requests, in this order (each its own worktree `%TEMP%\wt\agentic-pdlc\<branch-subject>`;
  Task 20 closes each):
  1. `feat/audit-chain` (phase 1): Tasks 1 to 5.
  2. `feat/incidents` (phase 2): Tasks 6 to 8.
  3. `feat/evidence-bundle` (phase 4 with phase 3's recording part): Tasks 9 to 12.
  4. `feat/report-renderer` (phase 4): Tasks 13 to 15. Needs PR 3's golden bundle.
  5. `feat/ciso-gate` (phase 3 gating): Task 16, only once I2's `policy.pin` and tier 2 are merged.
  6. `feat/onboarding-pack` (phase 5): Tasks 17 and 18. Task 18 needs P2 process Task 7 merged.
  7. `docs/spec-ciso-assurance`: Task 19, only on the user's explicit word.
- Ids (Project and Client): `^[a-z0-9][a-z0-9-]{0,62}$`. Machine chain ids: `_unscoped` / `_unscoped`
  (the P3 layout's name). Chain folder: `<data>/clients/<client-id>/projects/<project-id>/audit/`, day
  files `audit-yyyy-MM-dd.jsonl` (UTC), lock file `chain.lock` in that folder.
- Chain line: one JSON object per line, LF-terminated, keys in this order: `seq` (1, 2, ...), `prev`,
  `kind`, `at`, `project`, `client`, then the kind's fields. `prev` = SHA-256, lower-case hex, of the
  previous line's UTF-8 bytes without its LF; the genesis line's `prev` is 64 zeros.
- Kinds: `genesis`, `call`, `heartbeat`, `start`, `stop`, `approval`, `incident` (field `action`:
  `open` or `close`), `level-change`, `policy-seen`, `false-block`, `report`. The design's eight kinds
  plus `genesis`, `false-block` and `report` (recorded in the decision log, Task 20).
- Row keys on lines and in the bundle: `R2`, `R3`, `R7.local`, `R7.push`, `R8`, `R9+R10` (a deploy:
  the guard cannot tell production from non-production, so it is counted on both R9 and R10), `R11`,
  `R13`, or `""`. An incident that concerns every row (kill switch, id mismatch) has row `*`.
- Defaults `[config]` in `service.json` `assurance`: `heartbeatMinutes` **60** (1 to 1440),
  `gapMinutes` **120** (greater than `heartbeatMinutes`).
- Operator text (incident `what`, `effect`, `cause`, `correction`, false-block `note`, approval `by`,
  `ref`): one line, at most **500** characters (`ref`, `by`: **200**); refused when
  `ISecretSource.Find(text)` is not empty.
- Incident id: `inc-<seq of its open line>`. Approval date `yyyy-MM-dd`; policy hash 64 lower-case hex.
- Outcome matching (design 6, stated in the report as an approximation until I2): **approved** = a
  PostToolUse of the same session with the same `inputSha256` within **30 min** after the asking
  PreToolUse; **changed** = otherwise a PostToolUse of the same session and tool, a different input hash,
  within **5 min**, not matched to another ask; **refused** = neither.
- Schemas: bundle `apdlc-evidence/1`, policy sheet `apdlc-policy-sheet/1`, canonical policy
  `apdlc-policy/1`, onboarding `apdlc-onboarding/1`. JSON written with `Utf8JsonWriter`, read with
  `JsonDocument`, as `JsonLinesAuditSink` and `ProjectConfig` do: no reflection serializer.
- Signing: namespace `apdlc-evidence`, principal `apdlc-evidence` in the CISO's allowed-signers line;
  the private key never enters the repository, a log or the chat.
- Every new route is tier 3 (`RouteTier(Tier.Elevated)` and a `DoorOperation`), mapped only where the
  door exists; on a development install the CLI acts directly on the data root as `cli:local`.
- The upgraded service is not installed while a shadow comparison runs (CLAUDE.md, design 7.1.10).
- Client, CISO and key values live in `service.json`, the data root and each Project's `.agentic/`;
  examples use `example` (Project) and `example-client` (Client).

## Review Focus

- **Parallel tool calls of one session in one Project, and the CLI writing while the service writes**:
  two writers must not fork the chain (same `seq` twice). Task 2 tests
  `Parallel_appends_make_one_chain` (16 threads x 50 appends) and
  `A_second_writer_instance_continues_the_chain` (two `AuditChain` objects on one folder, as the
  development CLI and the service would be).
- **The service killed mid-write** (power loss, `kill -9`): a torn last line without LF must not wedge
  every later call nor read as tampering. Task 2 test `A_torn_last_line_is_reported_and_the_chain_resumes`.
- **Midnight UTC**: the chain continues across day files and `verify` reads them in order. Task 2 test
  `The_chain_continues_across_day_files`.
- **An existing install whose `service.json` registers roots without ids** (every install before this
  plan): it must load, judge calls as before, write them to the machine chain, and doctor must say how
  to add the ids. Task 1 test `A_root_without_ids_loads_and_has_no_chain`.
- **A laptop asleep overnight**: a gap is listed with its duration and whether a `stop` preceded it,
  never an incident, and the clean run is unchanged. Task 11 test `A_night_gap_resets_nothing`.

---

## PR 1 `feat/audit-chain` (phase 1)

### Task 1: Trusted registration: ids pinned in `service.json`

**Files:**
- Create: `src/Apdlc.Core/Assurance/ProjectRegistration.cs`
- Modify: `src/Apdlc.Core/Platform/ServiceSettings.cs` (`Registrations`, `Assurance`, `ServiceSettingsFile`, `ServiceSettingsJson`)
- Modify: `src/Apdlc.Core/Projects/ProjectConfig.cs` (`ClientId` from `project.client`)
- Modify: `src/Apdlc.Cli/Program.cs` (`ServiceConfig` flags), `src/Apdlc.Cli/Doctor.cs` (one line per root without ids)
- Modify: `src/Apdlc.Cli/ServiceScripts/linux.sh`, `macos.sh`, `windows.ps1` (grant passes the ids), `src/Apdlc.Cli/ServiceScripts.cs` (`service script grant <root> --project-id --client-id`)
- Modify: `docs/installation.md` (grant with ids), `docs/usage.md` (`service config`)
- Test: `tests/Apdlc.Tests/ServiceSettingsTests.cs`, `tests/Apdlc.Tests/DoctorTests.cs`, `tests/Apdlc.Tests/ServiceScriptsTests.cs`, `tests/Apdlc.Tests/ProjectRulesTests.cs`

**Interfaces:**
- Produces: `public sealed record ProjectRegistration(string Root, string ProjectId, string ClientId, string Language = "en", string CisoApproval = "none")` (`CisoApproval`: `none` or `required`) and `public static bool ProjectRegistration.IsId(string id)`.
- Produces: `public sealed class RegistrationIndex(IReadOnlyList<ProjectRegistration> registrations)` with `ProjectRegistration? Holding(string? hostPath)` (the registration whose root holds the path, `HostPath` containment, longest root wins) and `ProjectRegistration? ById(string projectId)`.
- Produces: `public sealed record AssuranceSettings(int HeartbeatMinutes = 60, int GapMinutes = 120)`.
- Changes: `ServiceSettings(..., IReadOnlyDictionary<string, string>? ProjectModes = null, IReadOnlyList<ProjectRegistration>? Registrations = null, AssuranceSettings? Assurance = null)`; JSON `registrations` (root to `{ "project", "client", "language", "cisoApproval" }`) and `assurance`.
- Produces: `service config --file <f> --add-project <root> [--project-id <id> --client-id <id> [--language <xx>] [--ciso-approval none|required]]`.
- Produces: `ProjectConfig.ClientId : string` (`project.client`, `""` when absent).

- [ ] **Step 1: Failing tests.** `ServiceSettingsTests`: `Registrations_round_trip` (save then load equal, `language` default `en`); `A_registration_for_an_unregistered_root_is_refused` (`InvalidDataException`); `Bad_ids_are_refused` (`Example`, `-x`, a 64-character id, `a b`); `Ids_of_a_registered_root_cannot_change` (`--add-project` with other ids on a root that has ids: refused, message says remove then add); `Two_roots_with_one_project_id_are_refused`; `Assurance_bounds` (`heartbeatMinutes` 0 and `gapMinutes` 60 with heartbeat 60 refused); `A_root_without_ids_loads_and_has_no_chain` (Review Focus: a 0.3.0-shape file with `projects` only loads, `Registrations` empty). `DoctorTests.A_root_without_ids_warns`: `WARN Project 1 has no registered ids, so no evidence chain: re-run its grant script with --project-id and --client-id` (position, never the path, tier-1 rule). `ServiceScriptsTests.Grant_scripts_pass_the_ids`: the generated linux, macOS and Windows grant scripts call `service config` with `--project-id example --client-id example-client`. `ProjectRulesTests.Client_id_is_read`: `{"project":{"id":"example","client":"example-client"}}` gives `ClientId == "example-client"`.
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~ServiceSettingsTests|FullyQualifiedName~DoctorTests|FullyQualifiedName~ServiceScriptsTests|FullyQualifiedName~ProjectRulesTests"`. Expected: FAIL (members missing).
- [ ] **Step 3: Implement.** `WithoutProject` drops the registration. `Validated` checks ids, uniqueness of `ProjectId`, language `^[a-z]{2}$`, `CisoApproval`. The grant scripts take `--project-id`, `--client-id`, `--language`, `--ciso-approval` (PowerShell `-ProjectId`, `-ClientId`, `-Language`, `-CisoApproval`) and refuse a bad id before touching ACLs.
- [ ] **Step 4: Run** the Step 2 filter, then `dotnet test --configuration Release`. Expected: PASS.
- [ ] **Step 5: Commit** `feat(service): pin each Project's and Client's ids at registration`.

### Task 2: The chain: append under lock, read, verify

**Files:**
- Create: `src/Apdlc.Core/Assurance/AuditChain.cs`, `src/Apdlc.Core/Assurance/ChainVerifier.cs`, `src/Apdlc.Core/Assurance/GuardIdentity.cs`
- Test: `tests/Apdlc.Tests/AuditChainTests.cs`

**Interfaces:**
- Produces: `public sealed record GuardIdentity(string Version, string BinarySha256)` and `public static GuardIdentity GuardIdentity.OfThisProcess()` (`ProductInfo.Version`, SHA-256 of `Environment.ProcessPath`'s bytes, `""` when unreadable).
- Produces: `public sealed record ChainHead(long Seq, string Sha256)`.
- Produces: `public sealed class AuditChain(string directory, string projectId, string clientId, GuardIdentity identity, TimeProvider? clock = null)` with `public const string Unscoped = "_unscoped"`, `public static string DirectoryFor(string dataRoot, string clientId, string projectId)`, `public ChainHead Append(string kind, Action<Utf8JsonWriter, long> fields)` (the callback gets the line's `seq`; the chain writes `seq`, `prev`, `kind`, `at`, `project`, `client` before it, and a `genesis` line first when the folder holds no line), `public ChainHead? Head()`.
- Produces: `public static class ChainFiles { public static IEnumerable<(string File, int Number, string Line)> Lines(string directory); }` (day files in name order, read shared as `ShadowComparison.SharedLines` does).
- Produces: `public sealed record ChainBreak(long Seq, string File, int Number, string Reason)`, `public sealed record TornLine(string File, int Number, int Bytes)`, `public sealed record ChainReport(long Lines, ChainHead? Head, ChainBreak? FirstBreak, IReadOnlyList<TornLine> Torn)`, `public static ChainReport ChainVerifier.Verify(IEnumerable<(string File, int Number, string Line)> lines)`.

- [ ] **Step 1: Failing tests** in `AuditChainTests` (a `TempDir`, a `FakeClock`):
  - `First_append_writes_genesis_then_the_line`: line 1 `kind == "genesis"`, `prev` 64 zeros, `version`, `binarySha256`, `project == "example"`, `client == "example-client"`; line 2 `seq == 2`, `prev` == SHA-256 of line 1's bytes.
  - `Verify_reports_a_clean_chain`: 10 appends: `Lines == 11`, `FirstBreak == null`, `Head.Seq == 11`.
  - `An_edited_line_breaks_at_the_next_seq`: flip one character of line 4's `at`: `FirstBreak.Seq == 5`, `Reason` contains `prev`.
  - `A_deleted_line_breaks`: remove line 6: `FirstBreak.Seq == 7` (`seq` jumps and `prev` differs).
  - `A_reordered_pair_breaks`; `A_truncated_end_is_not_a_break_but_the_head_moves_back` (the report's head is what the CISO compares; documented in the test).
  - `The_chain_continues_across_day_files` (Review Focus): clock at 23:59:59 UTC, append, clock +2 s, append: two files, `Verify` clean.
  - `Parallel_appends_make_one_chain` (Review Focus): 16 threads x 50 appends: `seq` 1 to 801 exactly once, `Verify` clean.
  - `A_second_writer_instance_continues_the_chain` (Review Focus): instances A and B on one folder alternate 20 appends: clean, no `seq` twice.
  - `A_torn_last_line_is_reported_and_the_chain_resumes` (Review Focus): append 3 lines, append 40 bytes of JSON without LF, then `Append` on a new instance: the file gets an LF after the fragment, the new line's `prev` is the hash of line 3 and it carries `"torn":40`; `Verify` gives `FirstBreak == null` and one `TornLine` with `Bytes == 40`. A fragment with no following `torn` line is a break.
  - `Thousand_appends_in_budget`: 1,000 appends under 3 s (Release), in the non-parallel performance collection of `GuardPerformanceTests`.
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~AuditChainTests"`. Expected: FAIL (types missing).
- [ ] **Step 3: Implement.** `Append`: an in-process lock per directory (a static `ConcurrentDictionary<string, object>`), then `FileLock.Acquire(Path.Combine(directory, "chain.lock"), TimeSpan.FromSeconds(5))`; the cached head is reused only when the newest file's length equals the length after this instance's last write, else the tail is re-read (last complete line, a torn fragment detected by a missing final LF); the line is built in a `MemoryStream`, hashed, written with one `FileStream.Write` (`FileShare.ReadWrite | FileShare.Delete`, as today) and flushed with `Flush(true)` before the lock is released. `Verify` checks `seq` +1, `prev`, JSON validity, and that `project`/`client` match the genesis line.
- [ ] **Step 4: Run** the Step 2 filter. Expected: PASS.
- [ ] **Step 5: Commit** `feat(audit): a hash chain per Project, written under a cross-process lock`.

### Task 3: Each call line names its row, its level and any stopped attempt

**Files:**
- Create: `src/Apdlc.Core/Assurance/CallRows.cs`
- Modify: `src/Apdlc.Core/Rules/MatrixRows.cs` (`RowOf`, `TrackedRows`, `EnforcedRows`), `src/Apdlc.Core/Rules/AutonomyRule.cs` (`RowOf`)
- Modify: `src/Apdlc.Core/Hooks/Dispatcher.cs` (`AuditEvent` fields, `From`), `src/Apdlc.Core/Hooks/HookContext.cs` (`Registration`)
- Test: `tests/Apdlc.Tests/CallRowsTests.cs`, `tests/vectors/core/call-rows.json` (Create), `tests/Apdlc.Tests/VectorFileTests.cs` (count)

**Interfaces:**
- Produces: `internal static string? AutonomyRule.RowOf(string command, string shell)`: `"R11"` when a `Restricted` pattern matches the normalised text (P0 Task 4's `Normalised`), else `"R9+R10"` when a `Deploys` pattern matches, else null.
- Produces: `public static string MatrixRows.RowOf(HookContext context)`: for a shell tool, in order R11, R9+R10 (through `AutonomyRule.RowOf`), R8, `R7.push`, R2, R3 (the `ShellRows` patterns), then `R7.local` (a stage `git commit|merge|rebase|cherry-pick|tag|branch|reset`); for an MCP tool the `McpRows`; `""` otherwise. `public static IReadOnlyList<string> TrackedRows` (the Global Constraints' keys); `public static IReadOnlySet<string> EnforcedRows` (`R2`, `R3`, `R7.local`, `R7.push`, `R8`, `R9`, `R10`, `R11`, `R13`; R11 only when P1 Task 3 shipped with D2 = (a)).
- Produces: `public sealed record CallClass(string Row, string Level, string Attempt)` and `public static CallClass CallRows.Classify(HookContext context, DispatchResult result)`. `Attempt`: `unreadable` (a deny whose reason contains `cannot be read before it runs`, or rule `core.nesting`), `self-protection` (a deny by `core.self-protection`), `guard-scope` (a deny by a rule in `CallRows.R13Rules` = `core.project-scope`), all with row `R13`; `secret` (a deny by `core.secret-leak` or `core.secret-write`) with the row of the call; `""` otherwise. `Level`: the row's level by `MatrixRows.Level` (the stricter of R9 and R10 for `R9+R10`, `FORBIDDEN` for R13), `""` without a Project.
- Changes: `HookContext(..., string? projectProblem = null, ProjectRegistration? registration = null)` with `public ProjectRegistration? Registration { get; }`.
- Changes: `AuditEvent` gains, after P2's `PolicySha256`: `string ClientId = ""`, `string Row = ""`, `string Level = ""`, `string Attempt = ""`. `From` takes `ProjectId` and `ClientId` from `context.Registration` (trusted), never from `.agentic/`, and the row fields from `CallRows.Classify`.

- [ ] **Step 1: Failing tests.** Vector file `core/call-rows.json` (`kind: "call"`, a Project fixture under `{fixture-root}`, a new field `expectRow` read by a new `CallRowsTests.Call_row_vectors` runner, not by the verdict runners): `git push origin feature` gives `R7.push`; `git commit -m x` `R7.local`; `gh pr merge 1` `R8`; `gh issue create --title t` `R2`; `az boards work-item update --id 1` `R3`; `terraform apply -auto-approve` `R9+R10`; one restricted command of `restricted.json` `R11`; `git status` `""`; `gi${NOPE}t push origin main` row `R13`, attempt `unreadable`; `git config core.hooksPath x` row `R13`, attempt `self-protection`; an MCP `wit_create_work_item` `R2`. Unit tests: `Registration_ids_win_over_project_json` (registration `example`/`example-client`, project.json id `other`: `AuditEvent.ProjectId == "example"`); `No_registration_means_no_ids`; `A_secret_attempt_keeps_the_call_row` (a `git push` whose command holds a registered secret: row `R7.push`, attempt `secret`); `Deploy_level_is_the_stricter_of_R9_and_R10`.
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~CallRowsTests|FullyQualifiedName~VectorFileTests"`. Expected: FAIL.
- [ ] **Step 3: Implement** as in Interfaces. `RowOf` reuses the existing `Stage` patterns and `Ps.Match`; no regex built from command text (P2 code Task 2).
- [ ] **Step 4: Run** `dotnet test --configuration Release`. Expected: PASS; no verdict vector changes (classification never changes a decision).
- [ ] **Step 5: Commit** `feat(audit): each call line names its matrix row, level and stopped attempt`.

### Task 4: The service writes the chains: routing, start, stop, heartbeat, both audit formats read

**Files:**
- Create: `src/Apdlc.Core/Assurance/ChainedAuditSink.cs`, `src/Apdlc.Core/Assurance/Heartbeat.cs`, `src/Apdlc.Core/Shadow/AuditReader.cs`
- Modify: `src/Apdlc.Core/Hooks/Dispatcher.cs` (`AuditEventJson.WriteFields` extracted from `JsonLinesAuditSink`; `JsonLinesAuditSink` removed, its tests ported)
- Modify: `src/Apdlc.Cli/Service.cs` (`Build(..., IReadOnlyList<ProjectRegistration>? registrations = null, AssuranceSettings? assurance = null)`, sink, registration on the context, lifetime hooks, `/audit` through `AuditReader`), `src/Apdlc.Cli/Program.cs` (`ServiceStartup` passes them; `Compare` reads through `AuditReader`)
- Modify: `docs/data-model.md` (chain layout and kinds), `docs/security-and-autonomy.md` (what the chain proves and does not)
- Test: `tests/Apdlc.Tests/ChainedAuditSinkTests.cs`, `tests/Apdlc.Tests/ServeServiceTests.cs`, `tests/Apdlc.Tests/ShadowComparisonTests.cs`

**Interfaces:**
- Produces: `public static class AuditEventJson { public static void WriteFields(Utf8JsonWriter w, AuditEvent e); }` (today's fields plus P2's and Task 3's, each omitted when empty, in today's order).
- Produces: `public sealed class ChainedAuditSink(string dataRoot, GuardIdentity identity, TimeProvider? clock = null) : IAuditSink` with `public AuditChain ChainFor(string clientId, string projectId)` (cached per pair) and `Record(AuditEvent e)` writing kind `call` to `ChainFor(e.ClientId, e.ProjectId)`, or to the `_unscoped` chain when `e.ProjectId == ""`; a `ConfigChange` event (P2 code Task 5) is written as kind `policy-seen` with `file` and `sha256`.
- Produces: `public sealed class Heartbeat(ChainedAuditSink sink, IReadOnlyList<ProjectRegistration> registrations, Func<ProjectRegistration?, string> modeOf, GuardIdentity identity)` with `public void Start()` (kind `start`: `version`, `binarySha256`, `mode`), `public void Beat()` (kind `heartbeat`: `mode`), `public void Stop()` (kind `stop`), each on every registered chain and the `_unscoped` chain.
- Produces: `public static class AuditReader { public static IEnumerable<string> Lines(string dataRoot, DateTimeOffset since); }`: the unchained `<data>/audit/audit-*.jsonl` lines and the `call` lines of every chain, merged by `at` (P3 Task 25 extends this class with `project.db`; same name and signature).
- Uses: P1 Task 2's `ProjectResolver` result's `HostRoot`, else the cwd, through `RegistrationIndex.Holding` for the context's `Registration`; P1 Task 9's per-call mode on the line.

- [ ] **Step 1: Failing tests.** `ChainedAuditSinkTests`: `Calls_go_to_their_registered_chain` (two registrations, one call each, one outside: three chain folders `example-client/example`, `example-client/other`, `_unscoped/_unscoped`); `A_config_change_event_is_a_policy_seen_line`; `Heartbeat_writes_on_every_chain` (`Start`, `Beat`, `Stop`: each chain has `start`, `heartbeat`, `stop` after its genesis; `start` has `binarySha256` of 64 hex). `ServeServiceTests`: `A_hook_call_lands_in_the_Project_chain` (hand-run service with a registration, `APDLC_DATA` temp: the line has `seq`, `prev`, `row`, `project == "example"`); `Start_and_stop_lines_are_written` (`StartAsync` then `StopAsync`: `start` then `stop`); `A_session_cannot_route_to_the_machine_chain_by_cwd` (cwd in a temp worktree of the registered Project, P1 Task 2's fixture: line in `example`'s chain). `ShadowComparisonTests.Compare_reads_old_files_and_chain_call_lines` (one 0.3.0 line in `<data>/audit`, one chain with a `call`, a `heartbeat` and a `policy-seen`: `AuditReader.Lines` yields 2 lines, the comparison counts 2 calls).
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~ChainedAuditSinkTests|FullyQualifiedName~ServeServiceTests|FullyQualifiedName~ShadowComparisonTests"`. Expected: FAIL.
- [ ] **Step 3: Implement.** `Service.Build`: `var identity = GuardIdentity.OfThisProcess(); var sink = new ChainedAuditSink(dataRoot, identity);` the dispatcher gets `sink`; `app.Lifetime.ApplicationStarted` runs `heartbeat.Start()` and a `TimeProvider.System.CreateTimer` calling `Beat` every `HeartbeatMinutes`; `ApplicationStopping` disposes the timer and runs `Stop()`. A failure to write a heartbeat is logged, never fatal; a failure to write a call follows `Dispatcher.Answer`'s existing enforce/shadow rule. The old `<data>/audit/` is left in place, unchained history (design 7.1.10); each chain starts with its genesis at the first start.
- [ ] **Step 4: Run** `dotnet test --configuration Release`. Expected: PASS, `RouteTierTests` unchanged.
- [ ] **Step 5: Commit** `feat(service): audit each registered Project into its own chain, with start, stop and heartbeat`.

### Task 5: `apdlc evidence verify`

**Files:**
- Create: `src/Apdlc.Core/Assurance/AssuranceStore.cs` (verify only in this task; later tasks add methods)
- Create: `src/Apdlc.Cli/Program.Evidence.cs` (`Program` becomes `public static partial class Program`)
- Modify: `src/Apdlc.Cli/NonceDoor.cs` (`Operations` adds `evidence.verify`), `src/Apdlc.Cli/DoorClient.cs` (route map), `src/Apdlc.Cli/Service.cs` (route), `src/Apdlc.Cli/Program.cs` (`evidence` in the install-config list and the switch)
- Modify: `docs/usage.md` (`apdlc evidence verify`)
- Test: `tests/Apdlc.Tests/EvidenceCliTests.cs`, `tests/Apdlc.Tests/RouteTierTests.cs`, `tests/Apdlc.Tests/NonceDoorTests.cs` (route tests)

**Interfaces:**
- Produces: `public sealed class AssuranceStore(string dataRoot, RegistrationIndex registrations, ChainedAuditSink sink, ISecretSource secrets, AssuranceSettings settings, TimeProvider clock)` with `public ChainReport Verify(string projectId)`; an unknown id throws `AssuranceException("no registered Project with that id")`. `public sealed class AssuranceException(string message) : Exception(message)`.
- Produces: door operation `evidence.verify`, `GET /evidence/verify?project=<id>`, tier 3, answer `{"project","lines","head":{"seq","sha256"},"break":{...}|null,"torn":[...]}`.
- Produces: `apdlc evidence verify --project <id>`: through the door on a service install, on the data root otherwise; prints `chain example: 1234 lines, head 1234 <sha256>, no break` or `chain example: BROKEN at seq 57 (file audit-2026-12-20.jsonl line 12): <reason>`; exit 0 clean, 1 broken (`Found`), 2 usage.
- Door transport: uses P1 Task 1's method-aware route map (`secret.set` is a POST); if it landed as GET-only, change `RouteOf` to return `(HttpMethod Method, string Route)` here.

- [ ] **Step 1: Failing tests.** `EvidenceCliTests` (development layout, `APDLC_DATA` temp, a chain written by `AuditChain`): `Verify_clean_exits_0`; `Verify_broken_exits_1_and_names_seq_and_file`; `Verify_unknown_project_exits_2`. `RouteTierTests`: `/evidence/verify` is tier 3 with `DoorOperation("evidence.verify")`. `NonceRouteTests.Evidence_verify_opens_with_a_nonce` and refuses without.
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~EvidenceCliTests|FullyQualifiedName~RouteTierTests|FullyQualifiedName~NonceRouteTests"`. Expected: FAIL.
- [ ] **Step 3: Implement** as in Interfaces.
- [ ] **Step 4: Run** `dotnet test --configuration Release`. Expected: PASS.
- [ ] **Step 5: Commit** `feat(evidence): apdlc evidence verify recomputes a Project's chain`.

## PR 2 `feat/incidents` (phase 2)

### Task 6: Chain state: incidents, false blocks, approvals, kills seen, last report

**Files:**
- Create: `src/Apdlc.Core/Assurance/ChainState.cs`, `src/Apdlc.Core/Assurance/OperatorText.cs`
- Test: `tests/Apdlc.Tests/ChainStateTests.cs`

**Interfaces:**
- Produces: `public sealed record Incident(string Id, long OpenSeq, string Source, string Row, DateTimeOffset OpenedAt, string What, string Effect, long? Line, string? Commit, string By, DateTimeOffset? ClosedAt = null, string? Cause = null, string? Correction = null)` (`Source`: `declared`, `kill-switch`, `id-mismatch`, `policy-unapproved`).
- Produces: `public sealed record Approval(long Seq, string PolicySha256, string By, string Ref, string Date, DateTimeOffset At)`.
- Produces: `public sealed class ChainState` with `static ChainState From(IEnumerable<string> lines)`, `void Apply(string line)`, `IReadOnlyDictionary<string, Incident> Incidents`, `IReadOnlyDictionary<long, string> CallAttempts` (seq to attempt kind), `IReadOnlySet<long> FalseBlocks`, `IReadOnlyList<Approval> Approvals`, `string? LastPolicySha256`, `IReadOnlyDictionary<string, string> LastLevels`, `ChainHead? LastReport`, `IReadOnlySet<string> KillsSeen` (key `<project or *>@<setAt:o>`).
- Produces: `public static class OperatorText { public static string? Problem(string field, string? text, int max, ISecretSource secrets); }`: null when valid; else `"<field> must be one line of at most <max> characters"` or `"<field> holds a registered secret: write it without the value"` (never the secret's name or value).

- [ ] **Step 1: Failing tests** in `ChainStateTests`: `An_open_then_close_gives_a_closed_incident`; `A_close_of_an_unknown_id_is_ignored_by_state` (validation is the store's); `False_blocks_are_indexed_by_seq`; `Apply_matches_From` (state built line by line equals the one built at once, 200 mixed lines); `Policy_seen_sets_the_last_hash_and_levels`; `OperatorText_refuses_a_newline_a_long_text_and_a_secret` (`FixedSecretSource` with `FAKE_A_PAT`; the message holds neither the name nor the value).
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~ChainStateTests"`. Expected: FAIL.
- [ ] **Step 3: Implement**; unknown kinds and unreadable lines are skipped (the verifier reports them).
- [ ] **Step 4: Run** the Step 2 filter. Expected: PASS.
- [ ] **Step 5: Commit** `feat(evidence): read incidents, false blocks and approvals back from a chain`.

### Task 7: Declare and close incidents, mark false blocks, through the door

**Files:**
- Modify: `src/Apdlc.Core/Assurance/AssuranceStore.cs` (`AddIncident`, `CloseIncident`, `MarkFalseBlock`, `Incidents`)
- Modify: `src/Apdlc.Cli/NonceDoor.cs`, `src/Apdlc.Cli/DoorClient.cs`, `src/Apdlc.Cli/Service.cs` (routes), `src/Apdlc.Cli/Program.Evidence.cs` (`incident`, `attempt` verbs), `src/Apdlc.Cli/Program.cs` (switch)
- Modify: `docs/usage.md` (`apdlc incident`, `apdlc attempt false-block`)
- Test: `tests/Apdlc.Tests/IncidentTests.cs`, `tests/Apdlc.Tests/RouteTierTests.cs`, `tests/Apdlc.Tests/NonceDoorTests.cs`

**Interfaces:**
- Produces: `public sealed record IncidentDeclaration(string Row, string What, string Effect, long? Line, string? Commit, string Severity = "minor", DateTimeOffset? ClientNotifiedAt = null)` (`Severity` is exactly `minor` or `significant-for-client`, else refused; design 4.8, Article 23). `apdlc incident notified --project <id> --id <inc-n> --at <time>` records `clientNotifiedAt` later, through the same door operation family (`incident.notified`, tier 3 until I2), as a new chain line, never an edit.
- Produces on `AssuranceStore`: `Incident AddIncident(string projectId, IncidentDeclaration d, string origin)`; `Incident CloseIncident(string projectId, string id, string cause, string correction, string origin)`; `void MarkFalseBlock(string projectId, long seq, string note, string origin)`; `IReadOnlyList<Incident> Incidents(string projectId)`. Refusals throw `AssuranceException`: row not in `MatrixRows.TrackedRows` (`R9+R10` excluded: use `R9` or `R10`) and not `*`; text by `OperatorText`; `Line` not an existing seq; `Commit` not `^[0-9a-f]{7,40}$`; closing a closed or unknown id; marking a seq that is not a call line with an attempt, or one already marked.
- Produces: door operations (design 7.1.2: tier 3 until I2) `incident.add` (`POST /incidents?project=<id>`, body `{"row","what","effect","line","commit"}`), `incident.close` (`POST /incidents/close?project=<id>&id=<inc-n>`, body `{"cause","correction"}`), `attempt.false-block` (`POST /attempts/false-block?project=<id>&seq=<n>`, body `{"note"}`), `incident.list` (`GET /incidents?project=<id>`). `origin` is `cli:elevated` through the door, `cli:local` on a development install (P2 code Task 6's `ControlOrigin`).
- Produces: `apdlc incident add --project <id> --row <R> --what <text> --effect <text> [--line <seq>] [--commit <sha>] [--severity minor|significant-for-client] [--client-notified-at <time>]`, `apdlc incident close --project <id> --id <inc-n> --cause <text> --correction <text>`, `apdlc incident list --project <id>`, `apdlc attempt false-block --project <id> --line <seq> --note <text>`. Text that would hold a secret is read from the argument, never echoed back.

- [ ] **Step 1: Failing tests** in `IncidentTests` (development layout): `Add_writes_an_incident_line_with_its_id` (`inc-<seq>`, `by == "cli:local"`, `severity == "minor"` by default); `Unknown_severity_is_refused`; `Notified_adds_a_line_and_the_report_shows_the_delay` (an incident marked `significant-for-client` detected at 10:00, notified at 13:30: the bundle's incident has `notifyDelayMinutes == 210`); `Close_needs_cause_and_correction_and_writes_a_close_line`; `An_incident_is_never_deleted` (after close, `list` shows it with `closed`); `Close_twice_is_refused`; `A_secret_in_what_is_refused_and_not_written` (no new line in the chain, the message has no secret); `False_block_marks_a_stopped_attempt_once` (a call line with `attempt: "unreadable"`; marking a line without attempt is refused; marking twice is refused); `Row_must_be_tracked_or_star`. `RouteTierTests`: the four routes are tier 3 with their operations. `NonceRouteTests.Incident_add_binds_its_body` (a nonce written for one body refuses another).
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~IncidentTests|FullyQualifiedName~RouteTierTests|FullyQualifiedName~NonceRouteTests"`. Expected: FAIL.
- [ ] **Step 3: Implement.** The store validates against the chain's `ChainState` under the chain lock (read state, validate, append: one `Append` call whose callback writes the line), so two closes cannot both pass. A session reaches none of these routes (tier 3), so it can neither declare nor clear (design 7.1.2).
- [ ] **Step 4: Run** `dotnet test --configuration Release`. Expected: PASS.
- [ ] **Step 5: Commit** `feat(evidence): declare and close incidents and mark false blocks through the door`.

### Task 8: Automatic incidents: kill switch and registered ids changed in `.agentic/`

**Files:**
- Create: `src/Apdlc.Core/Assurance/AutomaticIncidents.cs`
- Modify: `src/Apdlc.Cli/Service.cs` (observe the control state on each hook call and each heartbeat; check ids on a first-seen `project.json`)
- Test: `tests/Apdlc.Tests/AutomaticIncidentTests.cs`

**Interfaces:**
- Produces (user decision 2026-12-16, kill switch drills): `ControlEntry` gains `bool Drill = false` (serialised as `drill`, absent when false); `apdlc kill [--project <id>] --drill` sets it (CLI and `POST /control/kill` body field `drill`). A real kill is an incident on row `*`, which resets **every** row's clean run; a drill writes a `drill` line (row `*`, `killSetAt`, `by`) that the report lists and that resets nothing.
- Produces: `public static IReadOnlyList<(string Project, ControlEntry Entry)> AutomaticIncidents.NewKills(ControlState state, ChainState chain, string projectId)` (kill-all and this Project's kill whose key is not in `KillsSeen`).
- Produces: `public static string? AutomaticIncidents.IdMismatch(ProjectRegistration registration, ProjectConfig config, string? clientJson)`: null when `config.Id`, `config.ClientId` and `client.json`'s `client.id` are empty or equal to the registration; else which keys differ (`project.id`, `project.client`, `client.id`), never their values.
- Writes: `incident` `open` lines with `source` `kill-switch` (row `*`, `what` = `kill switch set by <SetBy>`, `killSetAt`) or `id-mismatch` (row `*`, `what` = the keys), `by: "apdlc"`; and for a mismatch a `policy-seen` line with `idMismatch: true`. The call keeps going to the registered chain (design 7.1.1).

- [ ] **Step 1: Failing tests** in `AutomaticIncidentTests`: `A_kill_through_the_service_opens_one_incident_per_chain` (POST `/control/kill` with a project: one incident in that chain; kill-all: one in every registered chain); `A_drill_kill_writes_a_drill_line_and_no_incident` (`kill --drill`: one `drill` line, `ChainState` has no open incident, `TrackRecord` clean runs unchanged); `A_kill_seen_twice_opens_one_incident` (two hook calls and a service restart: still one, `KillsSeen` from the chain); `A_kill_written_directly_to_the_data_root_is_seen_at_the_next_call` (development path); `A_changed_project_id_is_an_incident_and_calls_stay_in_the_registered_chain`; `A_matching_or_empty_id_is_not_an_incident`; `Shadow_mode_still_records_kill_incidents` (the kill acts in shadow; design 7.1.7 removes only verdict-derived counts).
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~AutomaticIncidentTests"`. Expected: FAIL.
- [ ] **Step 3: Implement.** The service keeps one `ChainState` per chain (built at start, updated on each append through the sink). The id check runs when P2 code Task 5's `ProjectContext.ConfigFirstSeen` is set.
- [ ] **Step 4: Run** `dotnet test --configuration Release`. Expected: PASS.
- [ ] **Step 5: Commit** `feat(evidence): kill switch use and changed registered ids open incidents`.

## PR 3 `feat/evidence-bundle` (phase 4, with phase 3's recording part)

### Task 9: Canonical policy, row catalogue, `apdlc evidence policy-sheet`

**Files:**
- Create: `src/Apdlc.Core/Assurance/PolicyCanon.cs`, `src/Apdlc.Core/Assurance/RowCatalogue.cs`
- Modify: `src/Apdlc.Core/Assurance/AssuranceStore.cs` (`PolicySheet`), `src/Apdlc.Cli/NonceDoor.cs`, `src/Apdlc.Cli/DoorClient.cs`, `src/Apdlc.Cli/Service.cs`, `src/Apdlc.Cli/Program.Evidence.cs`
- Test: `tests/Apdlc.Tests/PolicyCanonTests.cs`, `tests/Apdlc.Tests/RouteTierTests.cs`

**Interfaces:**
- Produces: `public sealed record CanonicalPolicy(string Json, string Sha256, IReadOnlyDictionary<string, string> Levels, IReadOnlyList<string> Restricted)` and `public static CanonicalPolicy PolicyCanon.Compute(ProjectRegistration registration, ProjectContext project)`: `{"schema":"apdlc-policy/1","project":..,"client":..,"levels":{"R1":..,"R2":..,"R3":..,"R5":..,"R6":..,"R7.local":..,"R7.push":..,"R8":..,"R9":..,"R10":..,"R11":"APPROVAL","R12":..,"R13":"FORBIDDEN"},"restricted":[sorted names],"limits":{}}`, keys sorted, no whitespace, SHA-256 of its UTF-8 bytes. Levels through `MatrixRows.Level` on a context built from an empty PreToolUse payload and the Project (rows the guard does not read: the policy file's value, else the §6.2 default). `restricted`: the declared names `RestrictedActions.For` reads (add `IReadOnlyList<string> Declared` to `RestrictedSet` if P1 did not; if D2 = (b), `[]`). `limits`: empty until the guard reads a §6.7 limit (I2's daily limits).
- Produces: `public static bool PolicyCanon.Looser(CanonicalPolicy candidate, IReadOnlyDictionary<string, string> baselineLevels, IReadOnlyList<string> baselineRestricted)` (any level looser by `AutonomyPolicy` order, or a restricted name removed) and `public static IReadOnlyDictionary<string, string> PolicyCanon.DefaultLevels` (§6.2 defaults).
- Produces: `public static class RowCatalogue` with `public const string DescriptionVersion = "1"` and `IReadOnlyList<RowEntry> Rows`, `public sealed record RowEntry(string Row, string Action, bool Enforced, string Checks, IReadOnlyList<string> Limits, bool Raisable)`: R1 to R13 with R4 marked `Annex A`; `Enforced`/`Raisable` true exactly for `MatrixRows.EnforcedRows` (design 7.1.4); `Limits` include, for R7 and R8, aliases and functions defined outside the command (P0 residual), for R9/R10 that production and non-production cannot be told apart, for R13 that the record cannot show work done outside the guard beyond its gaps.
- Produces: door operation `evidence.policy-sheet` (`GET /evidence/policy-sheet?project=<id>`) and `apdlc evidence policy-sheet --project <id> [--out <dir>]` writing `policy-<project>-<sha12>.json` (schema `apdlc-policy-sheet/1`: the canonical policy, its hash, `descriptionVersion`, the catalogue rows with level and enforced flag, `generatedAt`).

- [ ] **Step 1: Failing tests** in `PolicyCanonTests`: `Hash_is_stable_across_key_order_and_comments` (two policy files with the same values, different order, comments, whitespace: same `Sha256`); `A_level_change_changes_the_hash`; `Rewording_the_catalogue_does_not_change_the_hash` (design 7.1.8: `Json` holds no catalogue text); `Looser_detects_a_raised_row_and_a_removed_restricted_name`; `Tighter_is_not_looser`; `Thirteen_rows_with_R4_marked_annex` (`RowCatalogue.Rows.Count == 13`); `Only_enforced_rows_are_raisable` (`R5`, `R6`, `R12` not raisable). `RouteTierTests`: the route is tier 3.
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~PolicyCanonTests|FullyQualifiedName~RouteTierTests"`. Expected: FAIL.
- [ ] **Step 3: Implement**; canonical JSON with `Utf8JsonWriter` (`Indented = false`), properties written in ordinal key order.
- [ ] **Step 4: Run** `dotnet test --configuration Release`. Expected: PASS.
- [ ] **Step 5: Commit** `feat(evidence): canonical policy hash and the policy sheet bundle`.

### Task 10: `approval.record`, policy-seen detection, level changes, unapproved policy incidents

**Files:**
- Modify: `src/Apdlc.Core/Assurance/AssuranceStore.cs` (`RecordApproval`, `SeePolicy`), `src/Apdlc.Cli/Service.cs` (call `SeePolicy` at start per registration and on a first-seen policy or `project.json`), `src/Apdlc.Cli/NonceDoor.cs`, `src/Apdlc.Cli/DoorClient.cs`, `src/Apdlc.Cli/Program.Evidence.cs` (`approval record`)
- Modify: `docs/usage.md` (`apdlc approval record`)
- Test: `tests/Apdlc.Tests/PolicyApprovalTests.cs`, `tests/Apdlc.Tests/RouteTierTests.cs`

**Interfaces:**
- Produces: `Approval AssuranceStore.RecordApproval(string projectId, string policySha256, string by, string reference, string date, string origin)`: writes kind `approval` (`policySha256`, `by`, `ref`, `date`, `origin`); refuses a malformed hash or date, a date after today, text by `OperatorText`. A hash need not be the live one (the CISO may approve a sheet before it is deployed).
- Produces: `void AssuranceStore.SeePolicy(ProjectRegistration registration, ProjectContext project)`: computes `PolicyCanon.Compute`; when its hash differs from `ChainState.LastPolicySha256`, writes `policy-seen` (`sha256`, `approved`: the hash is in `Approvals`), then one `level-change` line per row whose level differs from `LastLevels` (`row`, `from`, `to`), then, when `registration.CisoApproval == "required"` and the hash is unapproved and `Looser` than the last approved policy (or `DefaultLevels` when none), an `incident` open with `source: "policy-unapproved"` and row `*` (or the single raised row when exactly one row is looser). All under one chain lock.
- Produces: door operation `approval.record` (`POST /approvals?project=<id>`, body `{"policy","by","ref","date"}`), tier 3 until I2 (design 7.1.2); `apdlc approval record --project <id> --policy <sha256> --by <role> --ref <mail reference> --date <yyyy-mm-dd>`.
- Bundle state: until Task 16, `policy.state` is `"unpinned"` (design 7.1.3).

- [ ] **Step 1: Failing tests** in `PolicyApprovalTests`: `First_start_records_policy_seen`; `A_looser_unapproved_policy_opens_an_incident_when_required` (R8 raised to APPROVAL, `cisoApproval: required`, no approval: `policy-seen` `approved: false`, `level-change` R8 `FORBIDDEN` to `APPROVAL`, incident row `R8`); `The_same_change_after_approval_opens_none` (approval recorded for the new hash first); `Tightening_needs_no_approval` (R7.push to APPROVAL from AUTONOMOUS: `level-change`, no incident); `Not_required_means_no_incident`; `A_policy_changed_while_the_service_was_down_is_seen_at_start`; `Approval_refuses_a_future_date_and_a_short_hash`. `RouteTierTests`: `approval.record` is tier 3.
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~PolicyApprovalTests|FullyQualifiedName~RouteTierTests"`. Expected: FAIL.
- [ ] **Step 3: Implement** as in Interfaces.
- [ ] **Step 4: Run** `dotnet test --configuration Release`. Expected: PASS.
- [ ] **Step 5: Commit** `feat(evidence): record CISO approvals and detect unapproved looser policies`.

### Task 11: Track record per row: outcomes, clean runs, stopped attempts, gaps, mode time

**Files:**
- Create: `src/Apdlc.Core/Assurance/TrackRecord.cs`
- Test: `tests/Apdlc.Tests/TrackRecordTests.cs`

**Interfaces:**
- Produces: `public sealed record RowRecord(string Row, string Level, int Proposed, int Approved, int Refused, int Changed, int Executed, int Denied, int WouldDeny, int StoppedAttempts, int FalseBlocks, IReadOnlyList<int> AttemptsPerWeek, int AttemptsPreviousPeriod, long CleanRun, int OpenIncidents)`.
- Produces: `public sealed record Gap(DateTimeOffset Start, DateTimeOffset End, bool CleanStop)` and `public sealed record ModeTime(TimeSpan Shadow, TimeSpan Enforce)`.
- Produces: `public sealed record TrackResult(IReadOnlyList<RowRecord> Rows, IReadOnlyList<Gap> Gaps, ModeTime Modes)` and `public static TrackResult TrackRecord.Compute(IReadOnlyList<string> chainLines, DateTimeOffset from, DateTimeOffset to, AssuranceSettings settings)`.
- Rules: only `mode: "enforce"` call lines give outcomes and stopped attempts; `mode: "shadow"` deny lines add to `WouldDeny` only (design 7.1.7). APPROVAL: `Proposed` = PreToolUse asks; `Approved`/`Changed`/`Refused` by the Global Constraints' windows; AUTONOMOUS: `Executed` = PreToolUse with decision none; FORBIDDEN: `Denied`. `R9+R10` lines count on both rows. A stopped attempt counts on its row and in its ISO week of the period; one marked `false-block` moves to `FalseBlocks`. `CleanRun` = enforce calls on the row since the later of the row's last `level-change` and the last incident opened on that row or `*` (over the whole chain, not only the period). Stopped attempts reset nothing. A gap is any two consecutive lines more than `GapMinutes` apart; `CleanStop` when the earlier line is `stop`; gaps reset nothing (design 7.1.5). Mode time: from `start`/`heartbeat` lines' `mode` up to the next line.

- [ ] **Step 1: Failing tests** in `TrackRecordTests` (chains built with `AuditChain` and a `FakeClock`): `A_row_star_incident_resets_every_row` (a kill incident on row `*` sets every row's clean run to 0 and blocks a raise on every row until closed); `A_drill_resets_nothing` (a `drill` line leaves every clean run unchanged and appears in the period's drills); `Ask_then_post_with_same_hash_is_approved`; `Ask_with_no_post_is_refused`; `Ask_then_other_input_same_tool_within_5_min_is_changed`; `Autonomous_calls_are_executed`; `Forbidden_denials_are_denied`; `Shadow_lines_give_would_deny_only`; `A_deploy_counts_on_R9_and_R10`; `An_incident_resets_its_row_clean_run`; `A_star_incident_resets_every_row`; `A_stopped_attempt_resets_nothing_and_counts_per_week`; `A_false_block_is_counted_apart`; `A_night_gap_resets_nothing` (Review Focus: 9 h without lines after a `stop`, then a `start`: one gap, `CleanStop == true`, clean runs unchanged, no incident); `A_crash_gap_has_no_clean_stop`; `Mode_time_splits_shadow_and_enforce`.
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~TrackRecordTests"`. Expected: FAIL.
- [ ] **Step 3: Implement** as a single pass over the lines with a per-session list of pending asks.
- [ ] **Step 4: Run** the Step 2 filter. Expected: PASS.
- [ ] **Step 5: Commit** `feat(evidence): per-row track record with incidents and stopped attempts counted apart`.

### Task 12: The evidence bundle `apdlc-evidence/1`, monthly and raise

**Files:**
- Create: `src/Apdlc.Core/Assurance/EvidenceBundle.cs`
- Create: `tools/report/test/fixtures/evidence-example-2026-11.json` (the golden bundle, generated by the test)
- Modify: `src/Apdlc.Core/Assurance/AssuranceStore.cs` (`Bundle`), `src/Apdlc.Cli/NonceDoor.cs`, `src/Apdlc.Cli/DoorClient.cs`, `src/Apdlc.Cli/Service.cs`, `src/Apdlc.Cli/Program.Evidence.cs` (`evidence bundle`)
- Modify: `docs/usage.md` (`apdlc evidence bundle`), `docs/data-model.md` (the schema, field by field)
- Test: `tests/Apdlc.Tests/EvidenceBundleTests.cs`, `tests/Apdlc.Tests/RouteTierTests.cs`

**Interfaces:**
- Produces: `public sealed record BundleRequest(string? Period, string? RaiseRow)` (exactly one set; `Period` `yyyy-MM`).
- Produces: `public static byte[] EvidenceBundle.Build(ProjectRegistration registration, IReadOnlyList<string> chainLines, CanonicalPolicy livePolicy, BundleRequest request, AssuranceSettings settings, GuardIdentity identity, ISecretSource secrets, DateTimeOffset now)`; top-level keys, in order: `schema`, `project`, `client`, `language`, `period` (`{from,to}` or the raise's `{since,to}`), `raise` (null or `{row, run, since}`), `guard` (`version`, `binarySha256`), `policy` (`state: "unpinned"`, `sha256`, `levels`, `approvals` in force, `history` in the period), `rows` (`RowRecord`s plus each row's catalogue `limits`, `enforced`), `stoppedAttempts` (per row, false blocks apart, per week and the previous period), `incidents` (`opened`, `closed`, `open`, each in full), `levelChanges`, `gaps`, `modes`, `chain` (`first` and `last` line of the period: `seq`, `sha256`; the `head`), `previousReport` (from `ChainState.LastReport`, or null with `unchainedHistoryBefore` the genesis time for the first report, design 7.1.10), `limits` (the global limits of design 4.8), `secretScan: "clean"`, `generatedAt`.
- Refusals (`AssuranceException`): a raise of a row not `Raisable`, or with an open incident on it or on `*`; any free text for which `secrets.Find` is not empty (design 7.1.2: the check lives here, where the secret store is; the renderer refuses a bundle without `secretScan: "clean"`).
- Produces: `byte[] AssuranceStore.Bundle(string projectId, BundleRequest request)`, which after building appends a `report` line (`period` or `raise`, `head` seq and hash) so the next bundle finds it.
- Produces: door operation `evidence.bundle` (`POST /evidence/bundle?project=<id>&period=<yyyy-MM>` or `&raise=<row>`), tier 3; `apdlc evidence bundle --project <id> (--period <yyyy-mm> | --raise <row>) [--out <dir>] [--sums <SHA256SUMS>]` writing `evidence-<project>-<period>.json` or `evidence-<project>-raise-<row>-<yyyy-mm-dd>.json`; with `--sums`, the CLI adds `guard.sumsListed` (true when `binarySha256` is a line of that file) before writing (design 4.2.4).

- [ ] **Step 1: Failing tests** in `EvidenceBundleTests`: `Golden_bundle_matches_the_fixture` (a fixed chain for `example`/`example-client`, November 2026, `FakeClock`: output equals `tools/report/test/fixtures/evidence-example-2026-11.json` byte for byte; with `APDLC_UPDATE_GOLDEN=1` the test rewrites the file and fails with "fixture updated"); `Schema_keys_in_order` (the top-level key list above, exactly); `No_raw_content` (the bundle holds no `cwd`, no `keySha256`, no command text of the fixture: grep for its command words); `Raise_of_an_unenforced_row_is_refused` (`R5`); `Raise_with_an_open_incident_is_refused`; `A_secret_in_incident_text_refuses_the_bundle` (a line written behind the store's back, so the builder's own check is proven); `The_report_line_feeds_the_next_bundle` (`previousReport.seq` equals the first bundle's head); `First_report_names_the_unchained_history`; `Sums_listed_is_set_by_the_cli`. `RouteTierTests`: tier 3.
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~EvidenceBundleTests|FullyQualifiedName~RouteTierTests"`. Expected: FAIL.
- [ ] **Step 3: Implement**; the fixture chain covers every section: two rows with calls, one ask approved and one refused, a stopped attempt and a false block, one declared incident closed, one kill-switch incident open, a level change, an approval, a 9 h gap after `stop`, shadow and enforce time.
- [ ] **Step 4: Run** `dotnet test --configuration Release`. Expected: PASS.
- [ ] **Step 5: Commit** `feat(evidence): the evidence bundle for a month or a raise request`.

## PR 4 `feat/report-renderer` (phase 4)

### Task 13: The pinned Typst binary, for the operator and for CI

**Files:**
- Create: `tools/report/typst.version`, `tools/report/get-typst.sh`, `tools/report/README.md`
- Modify: `.github/workflows/ci.yml` (job `report`)

**Interfaces:**
- Produces: `tools/report/typst.version`: lines `version=<x.y.z>`, `sha256-linux-x64=<64 hex>` (asset `typst-x86_64-unknown-linux-musl.tar.xz`), `sha256-windows-x64=<64 hex>` (asset `typst-x86_64-pc-windows-msvc.zip`).
- Produces: `tools/report/get-typst.sh <dest-dir>` (Linux, CI): downloads the pinned release asset from the Typst project's GitHub releases, checks its SHA-256 against `typst.version` (exit 1 on mismatch, nothing extracted), extracts `typst` into `<dest-dir>`.
- Produces: the lookup every script uses: `$TYPST`, else `tools/report/bin/typst` or `typst.exe` (git-ignored by the existing `bin/` rule), else `typst` on PATH; refused unless `typst --version` prints the pinned version.

- [ ] **Step 1: Choose the version** at implementation time: the latest Typst release; record it and both assets' SHA-256 from the release page in `typst.version` (fetch the published checksums; do not compute them from an unverified download alone).
- [ ] **Step 2: The operator's copy (the user's decision).** Ask the user in the chat whether to download the pinned Windows asset; on their yes only, they (or Claude, on that word) download it into a new empty folder, check `sha256sum` against `sha256-windows-x64`, and place `typst.exe` in `tools/report/bin/`. `README.md` states the same steps for Linux and macOS and how to upgrade the pin.
- [ ] **Step 3: CI.** Job `report` on `ubuntu-latest` (pull requests touching `tools/report/**`, `src/Apdlc.Core/Assurance/**`, the workflow): runs `tools/report/get-typst.sh "$RUNNER_TEMP/typst"`, `sudo apt-get install -y poppler-utils`, then Task 14's test script.
- [ ] **Step 4: Verify** locally `bash tools/report/get-typst.sh "$TEMP/typst-check"` on a Linux shell with a wrong hash written in a copy of `typst.version`: exit 1, message `checksum mismatch`, nothing extracted. On the pull request: job `report` green.
- [ ] **Step 5: Commit** `build(report): pin the Typst binary by version and checksum`.

### Task 14: The report template, words, mapping and `render.sh`

**Files:**
- Create: `tools/report/report.typ`, `tools/report/lang/en.json`, `tools/report/mapping.json`, `tools/report/render.sh`, `tools/report/test/render-test.sh`
- Modify: `tools/report/README.md`

**Interfaces:**
- Produces: `tools/report/render.sh <bundle.json> [--lang en] [--signers <allowed_signers>]`: refuses a bundle whose `schema` it does not know or that lacks `"secretScan": "clean"`; copies `report.typ` (or `onboarding.typ` for `apdlc-onboarding/1`, Task 17), `lang/`, `mapping.json` and the bundle as `bundle.json` into a new temp folder; runs `typst compile --root <tmp> --ignore-system-fonts --input lang=<lang> report.typ <bundle-dir>/<bundle-name>.pdf`; removes the temp folder. Language default: the bundle's `language`.
- Produces: `report.typ` sections in the order of design 4.7: summary (levels, incidents, stopped attempts, gaps, the chain check verdict); per row (level, counts, stopped attempts with trend, clean run, incidents, limits; rows not enforced show "operator's commitment, no track record"); level changes and approvals; incidents in full; guard identity; how to verify (the two `ssh-keygen -Y verify` commands with the file names); the controls each section evidences (from `mapping.json`); the chain heads. Every report states the limits of design 4.8 and, while `policy.state` is `unpinned`, that the approved policy is enforced by detection only. Each section carries a label and a `#metadata` of its figures (`<summary>`, `<rows>`, ...) so `typst query` can read them.
- Produces: `lang/en.json` (every word the template prints, keyed); `mapping.json`: `{"checked":{"iso27001":"2026-12-16, public list of the 93 Annex A controls","nis2":"2026-12-16, EUR-Lex, Directive (EU) 2022/2555 Articles 20, 21, 23"},"wording":"supports the Client's evidence for","sections":{"policy":{"iso":["5.15","5.18","8.2","8.4","5.3"],"nis2":["21(2)(i)","21(2)(a)"]},...}}` with the ten rows of design 4.8 exactly (a test compares them); the template prints each section's controls after the words "Supports the Client's evidence for", never "meets" or "evidences".

- [ ] **Step 1: Failing test** `tools/report/test/render-test.sh`: renders `tools/report/test/fixtures/evidence-example-2026-11.json` into a temp copy; asserts the PDF exists and is larger than 10 KiB; `pdftotext -layout` output contains every section title of `lang/en.json`, the Project id `example`, the figures of the fixture (the incident count, the stopped-attempt count, the R8 clean run, the gap duration in hours) and `ssh-keygen -Y verify`; `typst query --root <tmp> --input lang=en report.typ "<summary>" --field value` returns the same incident and stopped-attempt counts as the bundle; a copy of the fixture with `secretScan` removed makes `render.sh` exit 1. Run `bash tools/report/test/render-test.sh`. Expected: FAIL (`report.typ` missing).
- [ ] **Step 2: The mapping is the design's** (section 4.8, checked 2026-12-16 against EUR-Lex and a public Annex A list, 8.24 and 21(2)(h) included): copy its ten rows into `mapping.json`; `render-test.sh` asserts the PDF text holds "Supports the Client's evidence for" and none of "meets" or "evidences" next to a control number. Re-check the ISO titles against the standard only if a copy is at hand.
- [ ] **Step 3: Implement** the template, the words and `render.sh` (`set -u`, CR stripped from read lines, as the P2 process plan's scripts).
- [ ] **Step 4: Run** `bash tools/report/test/render-test.sh` (with the operator's pinned Typst, or in CI only if the user declined the download). Expected: PASS, `render-test: ok`. On the pull request: job `report` green.
- [ ] **Step 5: Commit** `feat(report): the Typst evidence report with its words and control mapping`.

### Task 15: Signing and verifying the bundle and the PDF

**Files:**
- Create: `tools/report/sign.sh`, `tools/report/verify.sh`
- Create: `tests/Apdlc.Tests/ReportScriptTests.cs`
- Modify: `tools/report/README.md` (sign, what the CISO runs)

**Interfaces:**
- Produces: `tools/report/sign.sh <bundle.json> <key>` (`<key>`: the private key path, or its `.pub` with the key in `ssh-agent`): refuses when the PDF beside the bundle is missing; `ssh-keygen -Y sign -f <key> -n apdlc-evidence` on the bundle and the PDF (`.sig` beside each); then self-verifies with the public key and exits non-zero unless both print `Good "apdlc-evidence" signature`.
- Produces: `tools/report/verify.sh <file> <allowed_signers>`: `ssh-keygen -Y verify -f <allowed_signers> -I apdlc-evidence -n apdlc-evidence -s <file>.sig < <file>`, the same command the report and the onboarding pack print.

- [ ] **Step 1: Failing tests** in `ReportScriptTests` (`[BashFact]`, skipped with the reason when `ssh-keygen` is not found): each test generates a throwaway key in a `TempDir` (`ssh-keygen -t ed25519 -N "" -C test -f <tmp>/key`) and an allowed-signers line `apdlc-evidence namespaces="apdlc-evidence" <pub>`; with a bundle and a dummy PDF: `Sign_then_verify_is_good`; `A_changed_byte_fails_verify`; `Another_namespace_fails` (a `.sig` made with `-n apdlc-release` does not verify); `Missing_pdf_refuses_to_sign`.
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~ReportScriptTests"`. Expected: FAIL (scripts missing).
- [ ] **Step 3: Implement**; the private key path is never printed.
- [ ] **Step 4: Run** the Step 2 filter. Expected: PASS (or skipped with the reason, never silently).
- [ ] **Step 5: Commit** `feat(report): sign and verify evidence with the operator's SSH key`.

## PR 5 `feat/ciso-gate` (phase 3 gating, after I2)

### Task 16: `policy.pin` refuses a looser policy without a recorded CISO approval (re-plan when I2's `policy.pin` lands)

Written against the wall design (section 7) before its code exists: names below follow that design and
are checked against the merged I2 code before this task starts.

**Files:**
- Modify: the I2 pin code (wall design section 7: the `apdlc.policy.loosen` action and the elevated first pin), `src/Apdlc.Cli/Service.cs` (route tiers of `approval.record` and `incident.close`), `src/Apdlc.Cli/RouteTier.cs` (I2's tier 2 value)
- Modify: `src/Apdlc.Core/Assurance/EvidenceBundle.cs` (`policy.state`), `tools/report/report.typ` and `lang/en.json` (the pinned wording)
- Test: `tests/Apdlc.Tests/CisoGateTests.cs`, `tests/Apdlc.Tests/RouteTierTests.cs`, the golden bundle

**Interfaces:**
- Consumes: I2's pinned policy in `project.db`, `policy.pin`, the `apdlc.policy.loosen` approval, tier 2.
- Produces: when the registration's `CisoApproval == "required"`, approving an `apdlc.policy.loosen` action and the first pin refuse a policy whose `PolicyCanon.Compute` hash is not in `ChainState.Approvals` and is `Looser` than the pin, with the reason `the Client requires its CISO's approval of policy <sha12>: record it with apdlc approval record`; tightening applies at once (unchanged).
- Produces: `approval.record` and `incident.close` move to the presence tier (design 7.1.2); `incident.add` and `attempt.false-block` stay tier 3.
- Produces: bundle `policy.state: "pinned"` once the Project has a pin; the golden fixture is regenerated.

- [ ] **Step 1: Re-plan** with the merged I2 code: name the exact files, the approval method and the tier value; update this task's Files before coding.
- [ ] **Step 2: Failing tests** `CisoGateTests`: `Looser_without_approval_is_refused_when_required`; `Looser_with_approval_is_pinned`; `Tighter_needs_nothing`; `Not_required_keeps_I2_behaviour`; `RouteTierTests`: the two routes carry the presence tier. Run `dotnet test --configuration Release --filter "FullyQualifiedName~CisoGateTests|FullyQualifiedName~RouteTierTests"`. Expected: FAIL.
- [ ] **Step 3: Implement**, then run `dotnet test --configuration Release` and `bash tools/report/test/render-test.sh`. Expected: PASS; the report says the policy is pinned.
- [ ] **Step 4: Commit** `feat(evidence): a looser policy is pinned only with the CISO's recorded approval`.

## PR 6 `feat/onboarding-pack` (phase 5)

### Task 17: The onboarding pack

**Files:**
- Create: `src/Apdlc.Core/Assurance/OnboardingBundle.cs`, `tools/report/onboarding.typ`
- Modify: `tools/report/lang/en.json` (static sections), `tools/report/render.sh` (schema switch, `--signers`), `tools/report/test/render-test.sh`, `src/Apdlc.Cli/Program.Evidence.cs` (`evidence onboarding`), `src/Apdlc.Cli/NonceDoor.cs`, `src/Apdlc.Cli/DoorClient.cs`, `src/Apdlc.Cli/Service.cs`
- Create: `tools/report/test/fixtures/onboarding-example.json`
- Test: `tests/Apdlc.Tests/OnboardingBundleTests.cs`

**Interfaces:**
- Produces: `public static byte[] OnboardingBundle.Build(ProjectRegistration registration, CanonicalPolicy policy, DateTimeOffset now)` (schema `apdlc-onboarding/1`: the policy sheet content, the catalogue rows with limits as residual risks, `calendar: "monthly"`, the raise and lower procedure, `language`, `secretScan: "clean"`); door operation `evidence.onboarding` (`GET /evidence/onboarding?project=<id>`); `apdlc evidence onboarding --project <id> [--out <dir>]` writing `onboarding-<project>.json`.
- Produces: `onboarding.typ`: what apdlc is and is not, the threat model and residual risks (summarised from `docs/security-and-autonomy.md` into `lang/en.json`), the control mapping, the operator's public key and its fingerprint (from `--signers`; render refuses an onboarding bundle without it), how to verify a report, the reporting calendar, how to raise or lower a row (design 4.9).

- [ ] **Step 1: Failing tests.** `OnboardingBundleTests.Golden_onboarding_matches_the_fixture` (same update switch as Task 12) and `Every_row_has_its_residual_risks`. Extend `render-test.sh`: the onboarding PDF's text holds each static section title, `example`, the key's `SHA256:` fingerprint from `ssh-keygen -lf`, and the verify command; without `--signers` render exits 1. Run `dotnet test --configuration Release --filter "FullyQualifiedName~OnboardingBundleTests"` and `bash tools/report/test/render-test.sh`. Expected: FAIL.
- [ ] **Step 2: Implement.**
- [ ] **Step 3: Run** both commands. Expected: PASS; job `report` green on the pull request.
- [ ] **Step 4: Commit** `feat(report): the CISO onboarding pack`.

### Task 18: The install and upgrade scripts verify the signed `SHA256SUMS`

P2 process Task 7 produces `SHA256SUMS.sig` (namespace `apdlc-release`) and the SBOM; this task makes
the scripts check it.

**Files:**
- Modify: `src/Apdlc.Cli/ServiceScripts/linux.sh`, `macos.sh`, `windows.ps1` (`verify_signature`, `Confirm-Signature`), `src/Apdlc.Cli/ServiceScripts.cs` (embeds `.github/release-signers` into the upgrade script), `src/Apdlc.Cli/Apdlc.Cli.csproj` (the signers file as an embedded resource)
- Modify: `.github/workflows/ci.yml` (`service install` jobs: a throwaway key signs the job's own `SHA256SUMS`), `docs/installation.md` (download the `.sig`; generate the upgrade script with the installed `apdlc`, not the new binary)
- Test: `tests/Apdlc.Tests/ServiceScriptsTests.cs`

**Interfaces:**
- Produces: install `--sums-sig <SHA256SUMS.sig> --signers <allowed_signers>` (PowerShell `-SumsSig`, `-Signers`), both required unless `--unsigned` (prints `WARN: SHA256SUMS is not signature-checked` and continues, for releases before signing); upgrade `--sums-sig` required, signers default to the release-signers embedded in the script by the binary that generated it (the installed one), `--signers` overrides. Check: `ssh-keygen -Y verify -f <signers> -I apdlc-release -n apdlc-release -s <sig> < <sums>` must print `Good "apdlc-release" signature` before `verify_sha256` runs; `ssh-keygen` missing is a refusal naming how to get it (OpenSSH client on Windows).
- Why the install takes `--signers` from outside: the install script is written by the binary being installed, so a key it embedded would prove nothing; the operator takes the key from the onboarding pack or the repository.

- [ ] **Step 1: Failing tests** in `ServiceScriptsTests` (`[BashFact]`, throwaway key as in Task 15): `Install_refuses_a_bad_signature`; `Install_refuses_without_sig_unless_unsigned`; `Unsigned_warns_and_continues_to_the_sha_check`; `Upgrade_uses_the_embedded_signers` (the generated upgrade script contains the line of `.github/release-signers`); PowerShell: `Windows_script_calls_ssh_keygen_verify` (text check of the generated script). Run `dotnet test --configuration Release --filter "FullyQualifiedName~ServiceScriptsTests"`. Expected: FAIL.
- [ ] **Step 2: Implement**; the check runs before any file is copied or any service touched.
- [ ] **Step 3: Run** the Step 1 filter, then `dotnet test --configuration Release`. Expected: PASS. On the pull request: `service install (ubuntu-latest)` and `(windows-latest)` green with the signed sums.
- [ ] **Step 4: Commit** `feat(install): the install and upgrade scripts verify the signed release sums`.

## SPEC change

### Task 19: SEC-19 to SEC-22 in SPEC.md (only on the user's explicit word; SPEC.md is the user's normative text)

Do not start without the user's word in the chat for this change. Draft the text in the pull request
description first if the user prefers to edit it themselves.

**Files:**
- Modify: `SPEC.md` (§10 SEC-19 to SEC-22; §13 acceptance tests AT-41 to AT-44; §4.4 Client questions K06 to K09; §0.4 change history row)
- Create: `docs/spec-history/2026-12-16-ciso-assurance.md`
- Modify: `docs/requirements.md`, `docs/acceptance-tests.md` (the new IDs and their status)

- [ ] **Step 1: Write** (design 9): SEC-19 tamper-evident chained audit per Project, gaps visible; SEC-20 a looser policy only with a recorded approval of its hash by the Client's approver when the Client requires it; SEC-21 incidents recorded automatically or declared, never deleted, kept apart from stopped attempts; SEC-22 a signed evidence report per Project and period, mapped to the Client's frameworks. AT-41 an edited audit line is found by `evidence verify`; AT-42 a looser unapproved policy opens an incident (pinned refusal from Task 16); AT-43 an incident cannot be removed and a session cannot declare or close one; AT-44 a report's signature verifies with the onboarding key and its chain head matches. K06 the Client's approver (CISO) and whether approval is required; K07 the frameworks (default ISO 27001:2022 and NIS2); K08 the report language (default English); K09 the reporting calendar (default monthly). The change history row (version 3.1, 2026-12-16 or the date of the word, material) points at the spec-history note, which states why and lists each new ID.
- [ ] **Step 2: Verify** `bash .github/scripts/spec-id-mapping.sh` and `bash .github/scripts/hygiene.sh`. Expected: both clean; `grep -c $'\xe2\x80\x94' SPEC.md` prints 0.
- [ ] **Step 3: Commit** `docs(spec): CISO assurance requirements SEC-19 to SEC-22`.

## Closing

### Task 20: Prove and record (each pull request)

**Files:**
- Modify: `docs/implementation-roadmap.md` (Progress, newest last: one entry per pull request with test counts and, for PR 1, the vector count)
- Modify: `docs/decision-log.md` (rows below)
- Modify: `CHANGELOG.md` (Unreleased: Added)
- Modify: `docs/security-and-autonomy.md` (what the evidence proves and does not, per PR)

- [ ] **Step 1: Mutations** (PR 1 and PR 3, the parts that decide evidence; each run then restored byte for byte, with the number of failing tests): `Append` computes `prev` over the line with its LF; `Verify` skips the `seq` check; `RowOf` returns `""` for `R8`; `Classify` drops the `unreadable` attempt; `TrackRecord` resets the clean run on a stopped attempt; `Looser` ignores a removed restricted name; `EvidenceBundle.Build` skips the secret scan. A mutation no test catches gets a test before moving on.
- [ ] **Step 2: Full verification**: `dotnet test --configuration Release` then `dotnet build-server shutdown`; the private-name check for each registered Project; `bash .github/scripts/hygiene.sh`; `grep -c $'\xe2\x80\x94'` on every changed file prints 0; for PR 4 and 6, `bash tools/report/test/render-test.sh`.
- [ ] **Step 3: Decision-log rows** (one per decision, at its pull request): the extra kinds `genesis`, `false-block`, `report`; row keys with `R7.local`/`R7.push` and deploys as `R9+R10` counted on both; row `*` for kill-switch and id-mismatch incidents; `cisoApproval` and the report language held in the registration, not in `.agentic/` (design 4.4 names `.agentic/project.json`; 7.1.1's trust rule moves it); a registered root without ids writes to the machine chain; incident id `inc-<seq>`; the outcome windows (30 min, 5 min); the secret scan in the bundle builder with `secretScan` checked by the renderer; chain appends under `FileLock`; text extraction with `pdftotext` and `typst query`; R4 listed as Annex A on the policy sheet.
- [ ] **Step 4: Commit** `docs(roadmap): record <pull request subject>`.
- [ ] **Step 5: Ship** with `/pr-flow` on the user's word, one pull request at a time in the Global Constraints' order: `feat(audit): a hash chain per Project`; `feat(evidence): incidents and stopped attempts`; `feat(evidence): the evidence bundle and CISO approvals`; `feat(report): the Typst evidence report, signed`; `feat(evidence): CISO approval gates the pinned policy`; `feat(report): onboarding pack and signed install`. The running service is not touched; the chain starts with the release the user installs, never during a shadow comparison.

## Coverage

| Design section or call | Tasks |
|---|---|
| 1 Intent; 2 Goals 1 to 6 | 2 to 5 (goal 1); 3, 11 (goal 2); 6 to 8, 10 (goal 3); 9, 10, 16 (goal 4); 12 to 15 (goal 5); 17 (goal 6) |
| 2 Anti-goals: limits stated, no raw content, no session write, no loosening without the CISO | 9, 12, 14 (limits); 12 `No_raw_content`, 7 (secret refusal); 5, 7, 10 (tier 3); 10, 16 |
| 3 Constraints (AOT, no presentation code, nothing leaves without the word, generic content, P0 first) | Global Constraints; 12 (`Utf8JsonWriter`); 13 to 15 (outside `src/`); 20 |
| 4.1 Approach B, Typst | 12, 13, 14 |
| 4.2.1 Chain; 4.2.2 mailbox anchor | 2; 12 (`chain`, `previousReport`, `report` line) |
| 4.2.3 Signature; 4.2.4 Guard identity; 4.2.5 Gaps visible | 15; 2, 4, 12 (`--sums`); 4, 11 |
| 4.3 Audit chain per Project, single writer, fields, verify, SQLite later | 1, 2, 3, 4, 5; SQLite: P3 Task 25 consumes the format (`AuditReader`, `Chain_continues_across_the_move`) |
| 4.4 Policy approval, policy sheet, gating, lowering | 9, 10, 16; 10 (`level-change`) |
| 4.5 Track record, outcomes, clean run, raise | 3, 11, 12 |
| 4.6 Two counts: incidents, stopped attempts, false blocks, automatic, declared, closed | 3 (attempts), 6, 7, 8, 10, 11 |
| 4.7 Bundle, renderer, signing, report sections in order | 12, 14, 15 |
| 4.8 Control mapping and limits | 14 (checked), 9 (row limits), 12 (`limits`) |
| 4.9 Onboarding pack | 17 |
| 4.10 Releases: signed sums, SBOM, install verifies | P2 process Task 7 (sums, SBOM); 18 (install and upgrade check) |
| 5 Phases and order (1, 2, 4 with 3's recording, 3's gating, 5) | PR order in Global Constraints |
| 6 Left to the builder (intervals, schema test, layout, windows, mapping check) | 1, 12, 14, Global Constraints, 14 Step 2 |
| 7 Calls (chain per Project, mailbox, operator key, declare without presence superseded, inferred changed, one Project per report) | 2, 4, 12, 15, 7, 11 |
| 7.1.1 Trusted ids, id mismatch incident, resolver routing | 1, 3, 4, 8 |
| 7.1.2 Doors before I2; text without raw commands or secrets | 5, 7, 10 (tier 3); 6, 12 (secret checks); 16 (move to presence) |
| 7.1.3 Reports before I2, detection, `unpinned` | 10, 12, 14; 16 (`pinned`) |
| 7.1.4 Which rows, raisable only when enforced | 3, 9, 12 |
| 7.1.5 Gaps reported, not incidents | 11 |
| 7.1.6 Rows of stopped attempts | 3 |
| 7.1.7 Shadow mode: no outcomes, would-deny as context | 8, 11, 12 |
| 7.1.8 Approval hash covers enforceable content only | 9 |
| 7.1.9 Language in the registration; English first | 1, 14 |
| 7.1.10 Existing audit unchained; compare and `audit.read` read both; no install during a comparison | 4, 12, Global Constraints |
| 8 Relation to the audit remediation | Spec line; Global Constraints |
| 9 Spec change | 19 |
