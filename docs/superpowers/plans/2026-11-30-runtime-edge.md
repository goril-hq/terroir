# One Runtime Edge Implementation Plan

**Status:** to be revised against v0.3.0 before use

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The core rules read a neutral description of a tool call, and everything specific to Claude Code lives in one adapter, with no verdict changed.

**Architecture:** A `ToolCall` (namespace `Apdlc.Core.Calls`) replaces `HookPayload` inside the core. A static `ClaudeCode` adapter (namespace `Apdlc.Core.Runtimes`) turns a Claude Code hook payload into a `ToolCall`, turns a `DispatchResult` back into Claude Code's answer, and reads Claude Code transcripts. Rules move to the call one group at a time behind a transitional `HookContext` constructor; the last tasks remove `HookPayload`.

**Tech Stack:** C# on .NET 11, native AOT, xunit, the JSON vectors in `tests/vectors/`, the replay in `tools/replay/` (Node.js).

**Spec:** `docs/superpowers/specs/2026-11-30-runtime-edge-design.md`

**Execution:** native (the user's choice, 2026-11-30): one session implements every task with superpowers:executing-plans, then one fresh reviewer checks the whole branch.

**Do not start before:** enforce is switched on for the first Project (roadmap I1, design "Timing"). Branch `refactor/runtime-edge` from the `master` of that day; the line numbers below may have moved, the symbol names are the reference.

## Global Constraints

- No verdict changes: every existing test and all vectors pass, and no file under `tests/vectors/` is edited (new vector files only in Task 9). Check at the end of each task: `git diff --exit-code master -- tests/vectors` prints nothing.
- Native AOT, warnings as errors: no reflection-based dispatch. After every build or test run: `dotnet build-server shutdown`.
- Fail closed: an unreadable payload stays an HTTP 400 whose body gives the reason, never the payload.
- Audit lines stay readable by `apdlc compare` for files written before the change: the fields `at`, `session`, `event`, `tool`, `cwd`, `inputSha256`, `inputLength`, `keySha256`, `mode`, `decision`, `rules` keep their names and values (`event` stays `PreToolUse`, `tool` stays `Bash`); `runtime` is added.
- The running service is the user's: no install, restart or rebuild of it; the replay uses its own two services (Task 9).
- No em dash in any file or commit message; English; Conventional Commits `refactor(core): ...`, a body saying why, no `Co-Authored-By`; commits only on the user's word, staged by named paths. The pre-commit hook runs hygiene and the private-name check.

## Review Focus

- An audit file written by the running service before the change (no `runtime` field) must still be joined by `apdlc compare`, or the shadow week's data is lost. Test in Task 7.
- A hook event the adapter does not know (`SessionStart`, a typo) must map to `CallEvent.Other`: no rule runs, the answer is `{}`, the call is audited as today. Tests in Tasks 1 and 7.
- A terminal tool of a revoked integration (`mcp__ide__run_in_terminal` with `ide` revoked) is a shell command and an integration tool at once; the kill switch must still refuse it. Test in Task 6.
- A malformed integration name (`mcp__onlyserver`, `mcp____x`) must stay `CallKind.Other` and count as able to change something, as today. Test in Task 1.
- A `tool_input` that is not an object (a string, an array, missing) must give empty fields, never an exception that turns into a rule error. Test in Task 1.

---

### Task 1: The neutral call and the Claude Code parser

**Files:**
- Create: `src/Apdlc.Core/Calls/ToolCall.cs`
- Create: `src/Apdlc.Core/Runtimes/ClaudeCode.cs`
- Test: `tests/Apdlc.Tests/ClaudeCodeTests.cs`

**Interfaces:**
- Produces (namespace `Apdlc.Core.Calls`):
  - `enum CallEvent { Other, BeforeTool, AfterTool, SessionEnd }` (`Other` first, so a call built without an event matches no rule)
  - `enum CallKind { Other, Shell, FileWrite, Read, WebRead, SessionNote, Integration }` (`Other` first: it counts as able to change something)
  - `enum WriteShape { None, WholeFile, OneEdit, ManyEdits, Notebook }`
  - `sealed record FileEdit(string OldText, string NewText)`
  - `sealed class ToolCall` with init properties: `Runtime`, `Event` (`CallEvent`), `EventName` (the runtime's own name), `SessionId`, `Cwd`, `Tool` (the runtime's own tool name), `Kind`, `Shell` (`"bash"` or `"powershell"` when `Kind` is `Shell`, else `""`), `Command`, `Path`, `Shape`, `NewText` (whole-file text), `Edits` (`IReadOnlyList<FileEdit>`), `Server` and `IntegrationTool` (set for every integration tool, terminal ones included), `Func<string, string> IntegrationInput` (a field of the tool's input, `""` when absent), `RawText` (the whole payload), `InputText` (the raw tool input, `""` when absent), `KeyText`. Every string defaults to `""`, `Edits` to `[]`, `IntegrationInput` to `_ => ""`.
- Produces (namespace `Apdlc.Core.Runtimes`), `static class ClaudeCode`:
  - `const string Runtime = "claude-code"`
  - `ToolCall Parse(string json, string hookEvent)`: throws `JsonException` on unreadable JSON, as `HookPayload.Parse` does
  - `string EventName(CallEvent e)`: `BeforeTool` to `PreToolUse`, `AfterTool` to `PostToolUse`, `SessionEnd` to `SessionEnd`
  - `(string Server, string Tool)? SplitIntegration(string toolName)`: today's `McpTool.Split`, moved unchanged
  - `string BuildPayload(string tool, string cwd, string inputJson)`: the Claude Code payload `ProjectVectors` builds today (`session_id` `vector`), moved here so Project vectors keep their format

The terminal-tool pattern of `HookPayload.IsTerminalTool` moves into `ClaudeCode` unchanged.

The mapping, exactly as today's code reads it (sources: `HookPayload.IsShellTool`, `Dispatcher.ReadTools`, `KillSwitchRule.ReadTools`, `EmDashRule`, `SecretInFileRule`, `ProjectRules.EditTools`):

| Claude Code tool | Kind | Fields |
|---|---|---|
| `Bash` | Shell | `Shell = "bash"`, `Command` = `command` |
| `PowerShell` | Shell | `Shell = "powershell"`, `Command` = `command` |
| an `mcp__` tool matching `HookPayload.IsTerminalTool`'s pattern, with a non-empty `command` | Shell | `Shell = "bash"`, `Command`, plus `Server` and `IntegrationTool` |
| other `mcp__<server>__<tool>` that `SplitIntegration` accepts | Integration | `Server`, `IntegrationTool`, `IntegrationInput` |
| `Write` | FileWrite | `Shape = WholeFile`, `Path` = `file_path`, `NewText` = `content` |
| `Edit` | FileWrite | `Shape = OneEdit`, `Path` = `file_path`, `Edits = [(old_string, new_string)]` |
| `MultiEdit` | FileWrite | `Shape = ManyEdits`, `Path` = `file_path`, `Edits` from `edits[]`, a missing string read as `""` |
| `NotebookEdit` | FileWrite | `Shape = Notebook`, `Path` = `notebook_path`, no text |
| `Read`, `Grep`, `Glob`, `LS`, `NotebookRead`, `ToolSearch` | Read | |
| `WebSearch`, `WebFetch` | WebRead | |
| `TodoWrite`, `AskUserQuestion` | SessionNote | |
| anything else | Other | |

`KeyText` is the first non-empty of the input fields `command`, `file_path`, `notebook_path`, `pattern`, `url` (today's `AuditEvent.KeyFields`, which moves here).

- [ ] **Step 1: Write the failing tests** in `ClaudeCodeTests`, one `[Theory]` row per table line above (tool name, input JSON, expected `Kind`, `Shell`, `Shape`, `Path`, `Server`), plus:
  - `UnknownEventIsOther`: `Parse(json, "SessionStart").Event == CallEvent.Other` and `EventName` stays `"SessionStart"`
  - `EventsMapBothWays`: each of the three names parses to its `CallEvent` and `EventName(e)` gives it back
  - `MalformedIntegrationNameIsOther`: `mcp__onlyserver` and `mcp____x` give `CallKind.Other`, `Server == ""`
  - `InputThatIsNotAnObjectGivesEmptyFields`: `tool_input` as `"text"`, `[1]` and missing: `Command == ""`, `InputText == ""`, `KeyText == ""`, as the audit computes today
  - `MultiEditWithMissingStringsReadsEmpty`: an edit with only `new_string` gives `FileEdit("", "x")`
  - `KeyTextFollowsFieldOrder`: input with both `file_path` and `command` gives the command
  - `UnreadablePayloadThrows`: `Parse("{", "PreToolUse")` throws `JsonException`
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter FullyQualifiedName~ClaudeCodeTests`. Expected: build fails, `ToolCall` and `ClaudeCode` not defined.
- [ ] **Step 3: Implement** `ToolCall.cs` and `ClaudeCode.cs` as above. `Parse` reads the payload once with `JsonDocument` and clones what it keeps; `IntegrationInput` closes over the cloned input element.
- [ ] **Step 4: Run** the same filter, then the whole suite. Expected: all pass, `git diff --exit-code master -- tests/vectors` empty.
- [ ] **Step 5: Commit** `refactor(core): describe a tool call without the runtime's names`, staging the three files.

### Task 2: The context carries the call; the dispatcher and rule events read it

**Files:**
- Modify: `src/Apdlc.Core/Hooks/HookContext.cs`, `src/Apdlc.Core/Rules/IRule.cs`, `src/Apdlc.Core/Hooks/Dispatcher.cs` (`Evaluate`, `CanChange`, the `PreToolUse` checks), every rule's `Events` declaration in `src/Apdlc.Core/Rules/` and every test double implementing `IRule` in `tests/Apdlc.Tests/`
- Test: `tests/Apdlc.Tests/DispatcherFailClosedTests.cs`

**Interfaces:**
- Consumes: `ToolCall`, `CallEvent`, `CallKind`, `ClaudeCode.Parse` (Task 1)
- Produces:
  - `HookContext.Call` (`ToolCall`), set by a new primary constructor `HookContext(ToolCall call, IPathResolver paths, ISecretSource secrets, RuleOptions options, ProjectContext? project = null)`
  - a transitional constructor `HookContext(HookPayload payload, ...)` with the same other parameters, which also sets `Call = ClaudeCode.Parse(payload.RawText, payload.HookEvent)`; `Payload` stays until Task 7
  - `IRule.Events` becomes `IReadOnlyCollection<CallEvent>`; `["PreToolUse"]` becomes `[CallEvent.BeforeTool]`, and so on
  - `Dispatcher.CanChange(HookContext)`: `false` for `CallKind.Read` and `CallKind.WebRead`; `true` for every other non-shell kind; for `Shell`, today's `IsStrictlyReadOnly(call.Command, call.Shell)` test

- [ ] **Step 1: Write the failing test** `CanChangeFollowsKinds` in `DispatcherFailClosedTests`: a rule that throws, `FailClosed = false`, on a `BeforeTool` call; refused for `TodoWrite`, `AskUserQuestion`, `Write`, an integration tool and `mcp__onlyserver`; passed for `Read`, `WebFetch`, `ToolSearch` and `git status` in `Bash`. (This pins today's two different read sets before they move.)
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter FullyQualifiedName~DispatcherFailClosedTests`. Expected: the new test fails to compile against `CallEvent` events.
- [ ] **Step 3: Implement** the context, the event type and `CanChange` as above; `Evaluate` filters rules by `context.Call.Event`.
- [ ] **Step 4: Run** the whole suite. Expected: all pass, vectors untouched.
- [ ] **Step 5: Commit** `refactor(core): rules and the dispatcher read events and kinds from the call`.

### Task 3: The text rules read the call

**Files:**
- Modify: `src/Apdlc.Core/Rules/CoreRules.cs` (`CommitMessageRule`, `EmDashRule`, `SecretLeakRule`, `SecretInFileRule`), `src/Apdlc.Core/Rules/ConfirmRules.cs`, `src/Apdlc.Core/Rules/AutonomyRule.cs`

**Interfaces:**
- Consumes: `HookContext.Call` (Task 2)
- Produces: no new names. These rules no longer read `context.Payload`.

Behaviour to keep exactly:
- `EmDashRule`: `WholeFile` compares `NewText` with the file's current text at `Path`; `OneEdit` compares the edit's texts; `ManyEdits` compares the concatenated old texts with the concatenated new texts; `Notebook` and every non-shell kind pass; a shell command keeps today's `ShellWrites.Targets` check. Reasons name `call.Tool` and `call.Path`.
- `SecretInFileRule`: `WholeFile` checks `NewText`; `OneEdit` checks the new text and ignores a credential already in the old text; `ManyEdits` checks the new texts joined by `"\n"` with no old text; `Notebook` checks nothing; a shell command checks `Command`.
- `SecretLeakRule` keeps searching `call.RawText`.

- [ ] **Step 1: Run** the whole suite before touching the rules and note the passing count (the vectors already pin these rules; no new test is needed for a move).
- [ ] **Step 2: Implement** the move for the three files.
- [ ] **Step 3: Run** the whole suite. Expected: the same count passes, vectors untouched.
- [ ] **Step 4: Commit** `refactor(core): text rules read the neutral call`.

### Task 4: The Project rules read the call

**Files:**
- Modify: `src/Apdlc.Core/Rules/ProjectRules.cs` (write-once, claims, forbidden commit content), `src/Apdlc.Core/Rules/ProjectAccessRule.cs`, `src/Apdlc.Core/Rules/RepositoryScope.cs` if it reads the payload

**Interfaces:**
- Consumes: `HookContext.Call`
- Produces: no new names. A Project's `tool_asks` and `tool_writes` patterns keep matching `call.Tool`, the runtime's own name: a Project's configuration names its own tools (record this in Task 9).

Behaviour to keep exactly: write-once looks at `Shape == WholeFile` only, and at shell overwrites; claims treat all four write shapes as edits of `call.Path`; the claims rule's `PostToolUse` and `SessionEnd` branches become `CallEvent.AfterTool` and `CallEvent.SessionEnd`.

- [ ] **Step 1: Run** the whole suite and note the count.
- [ ] **Step 2: Implement** the move.
- [ ] **Step 3: Run** the whole suite, then `apdlc vectors --project <first Project root>` with the branch's build (`dotnet run --project src/Apdlc.Cli -c Release -- vectors --project <root>`). Expected: same count; 108 of 108 Project vectors match.
- [ ] **Step 4: Commit** `refactor(core): Project rules read the neutral call`.

### Task 5: Remote writes and integration tools

**Files:**
- Modify: `src/Apdlc.Core/Rules/RemoteWritesRule.cs` (`RemoteWritesRule.Evaluate`, `RemoteWritePolicy.McpJudge`, `McpCheck`, remove `McpTool`), `src/Apdlc.Core/Rules/MatrixRows.cs` (`McpAutonomous`), callers of `McpCheck` and `McpTool.Split` in `src/` and `tests/`

**Interfaces:**
- Consumes: `ClaudeCode.SplitIntegration` (Task 1), `HookContext.Call`
- Produces:
  - `RemoteWritePolicy.McpJudge(string server, string tool, Func<string, string> input, IReadOnlyDictionary<string, string>? projectServers) -> (Decision Decision, string Reason)?`
  - `RemoteWritePolicy.McpCheck(string server, string tool) -> string?`
  - `MatrixRows.McpAutonomous(HookContext context, string tool, Func<string, string> input) -> bool`, called only for `CallKind.Integration`

Behaviour to keep exactly: a terminal integration tool is judged as a shell command (it is `CallKind.Shell`), never by `McpJudge`; `CallKind.Other` reaches neither.

- [ ] **Step 1: Run** the whole suite and note the count.
- [ ] **Step 2: Implement** the new signatures and update their callers.
- [ ] **Step 3: Run** the whole suite. Expected: same count, vectors untouched.
- [ ] **Step 4: Commit** `refactor(core): integration tools judged by server and tool`.

### Task 6: The kill switch and self-protection

**Files:**
- Modify: `src/Apdlc.Core/Rules/KillSwitchRule.cs`, `src/Apdlc.Core/Rules/SelfProtectionRule.cs`
- Test: `tests/Apdlc.Tests/KillSwitchTests.cs`

**Interfaces:**
- Consumes: `HookContext.Call`
- Produces: `KillSwitchRule.ReadTools` is removed; the switch lets through `CallKind.Read`, `CallKind.SessionNote`, and strictly read-only shell commands.

Behaviour to keep exactly: the control-file check covers `WholeFile`, `OneEdit` and `ManyEdits`, not `Notebook` (a known gap, recorded in Task 9); a revoked integration matches `call.Server` case-insensitively, for terminal tools too; self-protection covers all four write shapes at `call.Path`.

- [ ] **Step 1: Write the pinning test** `RevokedIntegrationRefusesItsTerminalTool`: `ide` revoked, `mcp__ide__run_in_terminal` with `git status`: denied.
- [ ] **Step 2: Run** `dotnet test --configuration Release --filter FullyQualifiedName~KillSwitchTests`. Expected: it passes on the old code path (it pins today's behaviour before the move); if it fails, stop: today's behaviour differs from this plan's reading and needs the user.
- [ ] **Step 3: Implement** the move for both rules.
- [ ] **Step 4: Run** the whole suite. Expected: same count plus one, vectors untouched.
- [ ] **Step 5: Commit** `refactor(core): kill switch and self-protection read the neutral call`.

### Task 7: Answers, audit and the service route through the adapter

**Files:**
- Modify: `src/Apdlc.Core/Hooks/Dispatcher.cs` (`Answer`, `HookOutput`, `AuditEvent`, `JsonLinesAuditSink`), `src/Apdlc.Core/Hooks/HookContext.cs` (drop `Payload` and the transitional constructor), `src/Apdlc.Core/Runtimes/ClaudeCode.cs`, `src/Apdlc.Cli/Service.cs` (`/hook/{hookEvent}`), `src/Apdlc.Core/Projects/ProjectVectors.cs`, the eight test files that call `HookPayload.Parse`
- Delete: `src/Apdlc.Core/Hooks/HookPayload.cs`
- Test: `tests/Apdlc.Tests/RefusalAuditTests.cs`, `tests/Apdlc.Tests/ShadowComparisonTests.cs`, `tests/Apdlc.Tests/CoreHasNoRuntimeNamesTests.cs` (new)

**Interfaces:**
- Consumes: everything above
- Produces:
  - `Dispatcher.Answer(HookContext context, DispatchMode mode) -> DispatchResult?`: `null` when there is nothing to say (today's `"{}"`), with today's shadow and audit-failure logic unchanged
  - `ClaudeCode.Answer(CallEvent e, DispatchResult? result) -> string`: today's `HookOutput` bytes for a result, `"{}"` for `null`
  - `AuditEvent.From(ToolCall call, DispatchResult result, DispatchMode mode)`, with a new last parameter `string Runtime = ""`; the sink writes `"runtime"` only when non-empty; `tool` is `call.Tool`, `event` is `call.EventName`, `inputSha256` hashes `call.InputText`, `keySha256` hashes `call.KeyText`
  - the service route parses with `ClaudeCode.Parse` and answers with `ClaudeCode.Answer`; its 400 text is unchanged

- [ ] **Step 1: Write the failing tests:**
  - `AuditLineKeepsItsFields` (`RefusalAuditTests`): a `Bash` call's audit line has `event` `PreToolUse`, `tool` `Bash`, the same `inputSha256` and `keySha256` as the committed code computes for the same payload, and `runtime` `claude-code`
  - `CompareReadsAuditWrittenBeforeTheChange` (`ShadowComparisonTests`): a line without `runtime` joins its transcript call
  - `UnknownEventAnswersNothing`: `/hook/SessionStart` answers `{}` and writes one audit line
  - `CoreHasNoRuntimeNames`: no file under `src/Apdlc.Core` outside `Runtimes/` contains `"Bash"`, `"PowerShell"`, `"Write"`, `"Edit"`, `"MultiEdit"`, `"NotebookEdit"`, `"mcp__`, `tool_input`, `tool_name`, `hookSpecificOutput` or `"PreToolUse"`
- [ ] **Step 2: Run** those tests. Expected: `CoreHasNoRuntimeNames` fails (lists `HookPayload.cs`, `Dispatcher.cs`, `ProjectVectors.cs`, `ShadowComparison.cs`), the others fail to compile.
- [ ] **Step 3: Implement** the signatures above, delete `HookPayload`, update the service and the tests to `ClaudeCode.Parse`, and `ProjectVectors` to `ClaudeCode.BuildPayload` and `ClaudeCode.Parse`.
- [ ] **Step 4: Run** the whole suite. Expected: all pass except `CoreHasNoRuntimeNames`, still listing `ShadowComparison.cs` (Task 8); vectors untouched.
- [ ] **Step 5: Commit** `refactor(core): Claude Code's payload and answer live in its adapter`.

### Task 8: Transcripts behind the adapter

**Files:**
- Create: `src/Apdlc.Core/Runtimes/ClaudeCodeTranscripts.cs`
- Modify: `src/Apdlc.Core/Shadow/ShadowComparison.cs`, its callers in `src/Apdlc.Cli/`
- Test: `tests/Apdlc.Tests/ShadowComparisonTests.cs`

**Interfaces:**
- Produces: `ClaudeCodeTranscripts.Read(string directory, DateTimeOffset since) -> List<TranscriptCall>` and `ClaudeCodeTranscripts.KeySha(string inputJson) -> string`, moved unchanged from `ShadowComparison.ReadTranscripts` and `KeySha`; `TranscriptCall` stays where it is. `ShadowComparison` filters audit lines with `ClaudeCode.EventName(CallEvent.BeforeTool)`.

- [ ] **Step 1: Run** the whole suite and note that only `CoreHasNoRuntimeNames` fails.
- [ ] **Step 2: Implement** the move and update the callers.
- [ ] **Step 3: Run** the whole suite. Expected: all pass, `CoreHasNoRuntimeNames` included; vectors untouched.
- [ ] **Step 4: Commit** `refactor(core): Claude Code transcripts read by its adapter`.

### Task 9: Prove it and record it

**Files:**
- Create (only if a mutation survives): a vector file under `tests/vectors/core/` named for what it pins
- Modify: `docs/decision-log.md`, `docs/implementation-roadmap.md` (Progress), `tests/vectors/README.md`, `docs/architecture.md` (component table: the adapter)

- [ ] **Step 1: Mutations.** Use the `mutation-tester` agent on `src/Apdlc.Core/Runtimes/ClaudeCode.cs` with these mutations, one at a time, file restored byte for byte after each: `MultiEdit` mapped to `Other`; `PowerShell` mapped to `Shell = "bash"`; the terminal tool pattern dropped; `NotebookEdit` path read from `file_path`; `WebFetch` mapped to `Read`; `TodoWrite` mapped to `Read`; `KeyText` order with `file_path` before `command`. Expected: each caught by at least one test or vector; for a survivor, add the vector or test that catches it and run again.
- [ ] **Step 2: Replay.** Follow `docs/development.md`, "Release gate: replay of real calls", with `master` as base and the branch as new. Expected: `compare.mjs` reports no changed verdict at all, and the new p99 is within 5 % of the base p99 and under 100 ms. Stop both services; nothing listens on 7611 or 7612.
- [ ] **Step 3: Record.**
  - Decision log: the entry of 2026-11-30 already records the decision; add a dated entry only for what the slice decided beyond it (that a Project's tool patterns name that runtime's tools, and any departure from this plan).
  - Roadmap Progress: the slice, its counts (vectors per layer unchanged, tests), the mutations and the replay result.
  - Vectors README, known gaps kept as they were: the kill switch ignores notebook edits; the em dash and credential rules read no notebook text; the credential rule ignores the replaced text of a multi-edit.
- [ ] **Step 4: Check** `bash .github/scripts/hygiene.sh` and the private-name check for every registered Project; then the `design-conformance-reviewer` agent on the branch.
- [ ] **Step 5: Commit** `docs(core): record the runtime edge` and ship through `/pr-flow` on the user's word.
