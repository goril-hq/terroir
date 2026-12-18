# Guard hardening Implementation Plan

**Status:** executed in #39, #46, #48

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Close the doors the 2026-11-29 audit found (unread tools, unprotected guard files, open service routes) so that enforce means what it says, shipped as one release (v0.3.0) before enforce.

**Architecture:** Three slices, each its own branch and pull request, in the order (c) service, (a) tools, (b) guard files. Slice (c) adds route tiers, the nonce door and a process-wide regex timeout to the service; slice (a) adds one fail-closed rule, `core.tools`, with a built-in tool table and an app tool table; slice (b) extends `SelfProtectionRule` with new guard paths, git configuration and links. Rule work follows the `rule-slice` skill (vectors first, rule, mutations, counts in the roadmap).

**Tech Stack:** C# on .NET 11, native AOT, ASP.NET Core minimal APIs, xunit, JSON vectors (`apdlc-vectors/1`), PowerShell and POSIX install scripts.

**Spec:** `docs/superpowers/specs/2026-12-09-guard-hardening-design.md` (approved 2026-12-09). Read it with this plan; section names below refer to it.

## Global Constraints

- Start only after the v0.2.2 release, the claims release mirror and the remote-writes port have merged on `master`; branch each slice from the `master` of that day.
- Branches: `fix/service-tiers` (slice c), `fix/tools-unread` (slice a), `fix/guard-files` (slice b). Pull requests titled like commits, squash merge on green CI.
- Commits, pushes, pull requests and merges only on the user's word in the same turn (CLAUDE.md). Each "Commit" step below means: stage by named paths, then ask.
- Conventional Commits, no Claude signature, no em dash (U+2014) in any file or message, English, absolute dates.
- Generic content only: examples use `someone`, `example`; before each commit run check-names against every registered Project and `bash .github/scripts/hygiene.sh`.
- `dotnet test --configuration Release` must pass with warnings as errors; run `dotnet build-server shutdown` after builds.
- Never build, restart or replace the running `apdlc` service; one-off runs only.
- Native AOT: no reflection-based dispatch; endpoint metadata as plain objects.
- Fail closed: a tool, path or value a rule cannot read is refused.
- Values pinned by the spec: regex timeout about 200 ms; nonce expiry 60 s; nonce name 32 random bytes as hex; nonce file `config/nonce/<nonce>.json`; header `X-Apdlc-Nonce`; operations `audit.read`, `access.check`, `control.read`; `project.json` keys `app_tools` (`"refuse"` default, `"by-target"`) and `mcp_servers` values (a known pack name, `read-only`, `app:<profile>`); local hosts `localhost`, `*.localhost`, `*.test`, loopback IP literals.

## Review Focus

1. **A new Claude Code built-in tool** (a name not in the table): refused, and the reason names the table and how to add the tool, so the user is not left guessing. Test in Task 11.
2. **MCP server names in their real spellings** (`claude-in-chrome`, `plugin_github_github`, a mixed-case name, an opaque identifier): matched exactly but case-insensitively, never by prefix. Test in Task 11.
3. **A guard path in every spelling a session uses** (`C:\Users\someone\.claude\...`, `/c/Users/someone/.claude/...`, `~/.claude/...`, `$HOME`, `%USERPROFILE%`, `$env:USERPROFILE`, forward and back slashes mixed): judged the same. Test in Task 14.
4. **Nonce files left behind** (the elevated caller crashed between writing and calling, or the clock moved): an expired nonce is refused and removed on the next door call; a nonce never outlives 60 s by more than one call. Test in Task 5.
5. **URL host forms** (`LOCALHOST`, `localhost.`, `localhost:5173`, `[::1]:8080`, `127.1`, `http://user@localhost`, `file:///`): the first five local, the last two asked. Test in Task 12.

---

## Slice (c): service tiers, nonce door, mode, regex time (branch `fix/service-tiers`)

### Task 1: Process-wide regex timeout

**Files:**
- Create: `src/Apdlc.Core/Platform/RegexTimeout.cs`
- Test: `tests/Apdlc.Tests/RegexTimeoutTests.cs`

**Interfaces:**
- Produces: `internal static class RegexTimeout { public static readonly TimeSpan Value; }` with a `[ModuleInitializer]` that calls `AppContext.SetData("REGEX_DEFAULT_MATCH_TIMEOUT", Value)` unless already set. A module initializer in `Apdlc.Core` covers the service, the CLI and the tests without touching `Main`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void A_new_pattern_carries_the_default_timeout() =>
    Assert.Equal(TimeSpan.FromMilliseconds(200), new Regex("a").MatchTimeout);

[Fact] public void A_pattern_that_runs_too_long_is_a_rule_error_that_refuses()
{
    // A rule whose Evaluate runs Ps.Match on a catastrophic pattern, FailClosed = true,
    // through Dispatcher.Answer in enforce mode on a Bash call: the answer is a deny naming the rule.
}
```

- [ ] **Step 2: Run** `dotnet test --configuration Release --filter "FullyQualifiedName~RegexTimeoutTests"`. Expected: FAIL (timeout is infinite).
- [ ] **Step 3: Implement** `RegexTimeout` (Value 200 ms). Check `Ps`'s cache builds its `Regex` without an explicit timeout so the default applies.
- [ ] **Step 4: Run** the same filter, then the whole suite. Expected: PASS; also `dotnet publish` the CLI for the host RID and run `apdlc vectors` once to confirm the default holds under native AOT.
- [ ] **Step 5: Commit** `fix(core): give every pattern a match timeout so a slow one refuses`.

### Task 2: One validated mode reader in every install

**Files:**
- Create: `src/Apdlc.Core/Platform/ServiceMode.cs`
- Modify: `src/Apdlc.Cli/Service.cs:167-169`, `src/Apdlc.Core/Platform/ServiceSettings.cs:47-50,102-105`
- Test: `tests/Apdlc.Tests/ServiceSettingsTests.cs`

**Interfaces:**
- Produces: `public static class ServiceMode { public static DispatchMode Parse(string? value); }`: null or empty gives `Shadow`; the value trimmed must be exactly `shadow` or `enforce`; anything else throws `InvalidDataException("APDLC_MODE must be 'shadow' or 'enforce', not '<value>'")`. `ServiceSettings.Validated` and `Service.Build` both call it.

- [ ] **Step 1: Write the failing tests**: `Parse(null) == Shadow`, `Parse(" enforce ") == Enforce`, `Parse("Enforce")`, `Parse("enforced")`, `Parse("shadow;")` throw; `Service.Build` with `APDLC_MODE=enforced` under `ServiceInstall.Manual` throws before listening.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~ServiceSettingsTests"`. Expected: the Build case FAILS (falls back to shadow).
- [ ] **Step 3: Implement** `ServiceMode.Parse` and call it from both places.
- [ ] **Step 4: Run** the filter and the suite. Expected: PASS.
- [ ] **Step 5: Commit** `fix(service): refuse to start in a mode it does not know, in every install`.

### Task 3: Every route declares its tier

**Files:**
- Create: `src/Apdlc.Cli/RouteTier.cs`
- Modify: `src/Apdlc.Cli/Service.cs` (every `Map*` call)
- Test: `tests/Apdlc.Tests/RouteTierTests.cs`

**Interfaces:**
- Produces: `public enum Tier { Local = 1, Elevated = 3 }` and `public sealed record RouteTier(Tier Tier)`; routes attach it with `.WithMetadata(new RouteTier(Tier.Local))`. Tier 2 is I2's and has no value yet.

- [ ] **Step 1: Write the failing test** `Every_route_declares_a_tier`: build the app (`Service.Build(FakeHost…)`), take `app.Services.GetRequiredService<EndpointDataSource>().Endpoints`, assert each `RouteEndpoint` has exactly one `RouteTier` in its metadata, and that the set of patterns equals the table in the spec's slice (c) point 1.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~RouteTierTests"`. Expected: FAIL.
- [ ] **Step 3: Implement**: tag `/health`, `/hook/{hookEvent}`, `/control`, `/control/{action}`, `/access`, `/path-map` as `Local`; `/audit` as `Elevated`.
- [ ] **Step 4: Run** the filter. Expected: PASS.
- [ ] **Step 5: Commit** `test(service): every route declares its access tier`.

### Task 4: Tier-1 answers name no Project, path or client

**Files:**
- Modify: `src/Apdlc.Cli/Service.cs:185-300`, `src/Apdlc.Core/Control/ControlStore.cs` (a per-Project view)
- Test: `tests/Apdlc.Tests/RouteTierTests.cs`, `tests/Apdlc.Tests/ServiceTests.cs`

**Interfaces:**
- Consumes: `RouteTier` (Task 3).
- Produces: `ControlStore.ToJson(ControlState state, string project)` (one Project's view: killed or not, its revoked integrations); `HealthResponse` with `kill` in `all|some|off` and `revoked` as an `int` count; `AccessEntry(string Kind, int Position, bool CanList)` for tier 1; `static bool Service.InsideKnownRoots(string path, IReadOnlyList<string> roots, string? transcripts)` (canonical, local, under a root).

- [ ] **Step 1: Write the failing tests** (one per row of the spec's table):
  - `/health` with a killed Project `example`: body has `"kill":"some"`, no `example`.
  - `/control?project=example` answers that Project only; `/control` with no project answers 403 with a reason naming `apdlc status` run elevated.
  - `POST /control/revoke` answers the changed Project's view only (assert another revoked Project's id is absent).
  - `/access` holds no registered path (assert each registered path string is absent from the body).
  - `/access?path=` refuses (403) `\\server\share`, `\\?\C:\x`, `\\.\pipe\x`, `C:\root\..\other`, a path outside the roots; answers for a folder under a registered root.
  - `/path-map?host=` with no map configured answers 404.
  - `No_local_answer_names_a_project_or_path`: call every `Local` GET route with fixtures holding a Project id and root, assert neither string appears.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~RouteTierTests|FullyQualifiedName~ServiceTests"`. Expected: the new tests FAIL.
- [ ] **Step 3: Implement** the answers; `InsideKnownRoots` uses `Path.GetFullPath`, rejects any path starting with `\\` or `//`, and compares with `HostPath.Relative`.
- [ ] **Step 4: Run** the filter, then the suite. Fix `DoctorTests`, `CliTests` that read the old shapes in Task 6, not here: mark them in the failing list and continue only if those are the sole failures.
- [ ] **Step 5: Commit** `fix(service): local callers get no Project id, path or client name`.

### Task 5: The nonce door, service side

**Files:**
- Create: `src/Apdlc.Cli/NonceDoor.cs`
- Modify: `src/Apdlc.Cli/Service.cs` (`/audit`, full `/control`, `/access?path=` outside the roots), `src/Apdlc.Core/Platform/InstallLayout.cs` (`NonceDir`)
- Test: `tests/Apdlc.Tests/NonceDoorTests.cs`

**Interfaces:**
- Produces:
  - `public interface INonceFileFacts { bool OwnedByAdministrators(string path); bool IsLink(string path); bool UserCanWrite(string path); }` with an OS implementation (`SystemNonceFileFacts`: Windows owner SID in Administrators or SYSTEM, `FileAttributes.ReparsePoint`, an ACL entry granting write to Users or Authenticated Users or Everyone; POSIX owner uid 0, `LinkTarget != null`, mode bits).
  - `public sealed class NonceDoor(string nonceDir, INonceFileFacts facts, TimeProvider clock)` with `public NonceResult Open(string? nonce, string operation, IReadOnlyDictionary<string,string> args, ReadOnlySpan<byte> body)`; `public enum NonceResult { Ok, Missing, Expired, WrongOperation, WrongArguments, WrongBody, Untrusted }`.
  - The file: `{ "operation": "...", "args": { ... }, "bodySha256": "<hex>", "expires": "<ISO-8601 UTC>" }`.
  - `public static readonly string[] Operations = ["audit.read", "access.check", "control.read"];`
  - `NonceDoor` is built only for `ServiceInstall.Service`; under other installs the `Elevated` routes are not mapped (Task 3's test gains a case per install).

- [ ] **Step 1: Write the failing tests**: `Ok` for a fresh matching file, and the file is gone afterwards; `Missing` for no header; `Expired` at `expires + 1 ms`; a second `Open` with the same nonce is `Missing` (single use); `WrongOperation`, `WrongArguments`, `WrongBody`; `Untrusted` for each fact false; an operation outside `Operations` refused before any file is read; a nonce that is not 64 hex characters refused before any path is built (no `..`, no separator); **expired files in the folder are removed on every call** (Review Focus 4). Route tests: `/audit` without a nonce answers 403; with a valid `audit.read` nonce answers the lines.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~NonceDoorTests"`. Expected: FAIL (type missing).
- [ ] **Step 3: Implement** `NonceDoor`: validate name, resolve file, check facts, parse, compare, `File.Delete`, then return `Ok`. Delete before the route acts.
- [ ] **Step 4: Run** the filter and the suite. Expected: PASS.
- [ ] **Step 5: Commit** `feat(service): an elevated nonce door for full reads`.

### Task 6: `apdlc door` and its callers

**Files:**
- Modify: `src/Apdlc.Cli/Program.cs` (new `door` command; `Compare` at :203-260, `ShowControl` at :169-180), `src/Apdlc.Cli/Doctor.cs` (access and control checks), `src/Apdlc.Cli/ServiceClient.cs`
- Test: `tests/Apdlc.Tests/CliTests.cs`, `tests/Apdlc.Tests/DoctorTests.cs`

**Interfaces:**
- Consumes: `NonceDoor` file format and `Operations` (Task 5), `InstallLayout.NonceDir`.
- Produces: `static Task<string?> DoorClient.Call(IHostEnvironment host, string operation, IReadOnlyDictionary<string,string> args, byte[] body, TextWriter error)`: refuses unless `Environment.IsPrivilegedProcess`; writes the nonce file (32 random bytes hex, expiry now + 60 s), sends with `X-Apdlc-Nonce`, deletes its own file if the call failed. CLI: `apdlc door audit.read --since <date>`, `apdlc door access.check --path <p>`, `apdlc door control.read`.

- [ ] **Step 1: Write the failing tests**: `apdlc door` unelevated exits 1 with "run elevated"; `apdlc compare` unelevated exits 1 naming `apdlc door`; `apdlc status` unelevated prints the tier-1 view and a line saying the full view needs elevation; `doctor` unelevated reports the access check as "not checked (run elevated)" instead of failing.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~CliTests|FullyQualifiedName~DoctorTests"`. Expected: FAIL.
- [ ] **Step 3: Implement** `DoorClient` and switch `Compare`, `ShowControl`, `Doctor` to it when elevated.
- [ ] **Step 4: Run** the suite. Expected: PASS, including the tests Task 4 left failing.
- [ ] **Step 5: Commit** `feat(cli): apdlc door, and compare, status and doctor through it`.

### Task 7: Install scripts: the nonce folder and the grant call

**Files:**
- Modify: `src/Apdlc.Cli/ServiceScripts/windows.ps1` (install at :521-523, upgrade, `Test-ServiceReads` at :298-318), `linux.sh` (:231-233, grant at :106), `macos.sh` (grant at :112)
- Test: `tests/Apdlc.Tests/ServiceScriptsTests.cs`

**Interfaces:**
- Consumes: `apdlc door access.check --path` (Task 6).
- Produces: the folder `config/nonce/`: Windows `Administrators:(OI)(CI)F`, `SYSTEM:(OI)(CI)F`, `NT SERVICE\apdlc:(OI)(CI)M`, inheritance from `config/` removed, no Users entry; Linux and macOS `root:<service group>` mode `0730`. Install and upgrade both create or correct it. `doctor` checks it (elevated).

- [ ] **Step 1: Write the failing tests** (script text tests, as the file does today): each script creates `nonce` with those entries in install and in upgrade; the grant path calls `apdlc door access.check` and no longer `curl …/access?path=`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~ServiceScriptsTests"`. Expected: FAIL.
- [ ] **Step 3: Implement** the script changes; on Windows use the existing `Set-FolderAcl` with `/inheritance:r` semantics (check the helper removes inherited entries; extend it with a switch if not).
- [ ] **Step 4: Run** the suite; CI runs the real install on Windows and Linux. Expected: PASS.
- [ ] **Step 5: Commit** `fix(install): a nonce folder users cannot list, and grants through apdlc door`.

### Task 8: Slice (c) records and pull request

**Files:**
- Modify: `docs/security-and-autonomy.md`, `docs/usage.md`, `docs/installation.md`, `docs/decision-log.md` (new rows: tiers replace "any local caller"; grants through the door; regex timeout; mode reader), `docs/implementation-roadmap.md` (Progress row with test counts), `CHANGELOG.md` (Unreleased)
- Test: `tests/Apdlc.Tests/UsageDocTests.cs` if it pins command names

- [ ] **Step 1:** Write the docs; run `design-conformance-reviewer` on the branch; fix what it finds.
- [ ] **Step 2:** Run the suite, check-names, hygiene. Expected: all clean.
- [ ] **Step 3: Commit** `docs: record the service tiers and the nonce door`, then on the user's word push and open the pull request with `/pr-flow`.

---

## Slice (a): no tool passes unread (branch `fix/tools-unread`)

### Task 9: Measure what the new rule would refuse

**Files:**
- Create (scratchpad only, not committed): a count script and its output table.

- [ ] **Step 1:** With `apdlc door audit.read` (once slice c is installed) or the running service's `/audit` (before), read every `PreToolUse` record since 2026-11-29 per registered Project and count tool names: built-in names, and MCP servers with their tools.
- [ ] **Step 2:** Produce the table (Project, server or tool, calls, sessions, proposed class: pack, `read-only`, `app:<profile>`, app table entry, refused on purpose). This fixes the built-in tool table and the app table's tool lists for Tasks 11 and 12. Show it to the user; each mapping in a Project's `project.json` is the user's write.

### Task 10: `project.json` gains validated `mcp_servers` values and `app_tools`

**Files:**
- Modify: `src/Apdlc.Core/Projects/ProjectConfig.cs:36-70`, `templates/.agentic/project.json`
- Test: `tests/Apdlc.Tests/ProjectRulesTests.cs`

**Interfaces:**
- Produces: `ProjectConfig.AppTools` (`public enum AppToolsMode { Refuse, ByTarget }`, default `Refuse`); `McpServers` values validated on load against `RemoteWritePolicy.KnownPackNames`, `"read-only"`, or `"app:" + AppProfile` name; any other value throws `InvalidDataException` naming the key and value (the load error path already fails closed).

- [ ] **Step 1: Write the failing tests**: `"app_tools": "by-target"` loads as `ByTarget`; missing gives `Refuse`; `"app_tools": "yes"` throws; `"mcp_servers": { "x": "azure-devop" }` throws naming `azure-devop`; `read-only` and `app:publish` load.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~ProjectRulesTests"`. Expected: FAIL.
- [ ] **Step 3: Implement**; add both keys to the template, commented, `app_tools` at `"refuse"`.
- [ ] **Step 4: Run** the suite. Expected: PASS.
- [ ] **Step 5: Commit** `feat(projects): validate MCP server mappings and add app_tools`.

### Task 11: `core.tools`: built-in table and MCP classification

**Files:**
- Create: `src/Apdlc.Core/Rules/ToolsRule.cs`, `src/Apdlc.Core/Rules/ToolTables.cs`, `tests/vectors/core/tools.json`
- Modify: `src/Apdlc.Core/Rules/ServiceRules.cs` (insert before `RemoteWritesRule`), `src/Apdlc.Core/Hooks/HookPayload.cs:40-44` (`IsShellTool` gains `Monitor`; `IsTerminalTool` reads `ToolTables.IsTerminal(server, tool)`), `src/Apdlc.Core/Rules/RemoteWritesRule.cs` (`McpTool` made internal for reuse), `tests/Apdlc.Tests/GuardVectorTests.cs`

**Interfaces:**
- Consumes: `ProjectConfig.McpServers`, `AppTools` (Task 10); `McpTool.Split`.
- Produces: `public sealed class ToolsRule(RemoteWritePolicy policy) : IRule` with `Id = "core.tools"`, `Events = ["PreToolUse"]`, `FailClosed = true`; `public static class ToolTables { public static bool IsBuiltIn(string tool); public static bool IsTerminal(string server, string tool); public static AppTool? App(string server, string tool); }`; `public sealed record AppTool(string Profile, string Server, string Tool);` (the app part is filled in Task 12; here an app server returns `None` and is left to Task 12's branch of `Evaluate`). Server names compare with `StringComparison.OrdinalIgnoreCase`, exact.

- [ ] **Step 1: Write the vectors** (`kind: call`, fixture Projects as subfolders with their own `.agentic/project.json`, the way `packs/github/pr-flow.json` holds two): `tl-001` an unmapped server's tool: deny, reason names the server and `mcp_servers`; `tl-002` a tool named `exec` with a `command` on an unmapped server: deny; `tl-003` a `plugin_github_github` tool in a Project whose packs are `["azure-devops"]`: deny, reason "enable the pack"; `tl-004` a server mapped to `read-only`: allow; `tl-005` a server mapped to a pack, a read tool: allow; `tl-006` `FutureTool` (unknown built-in): deny, reason names the tool table (Review Focus 1); `tl-007` `Monitor` running `git push`: the remote-writes verdict; `tl-008` `Read`: allow; `tl-009` the same unmapped server written `Example-Server` and `example-server`: both deny, and a mapping in one case matches the other (Review Focus 2); `tl-010` a Project whose `mcp_servers` has a bad value: deny.
- [ ] **Step 2: Add** `[Fact] Tools_vectors() => Run("core/tools.json", new ToolsRule(RemoteWritePolicy.Core), new RemoteWritesRule(RemoteWritePolicy.Core));` and run `--filter "FullyQualifiedName~GuardVectorTests"`. Expected: FAIL.
- [ ] **Step 3: Implement** `ToolTables.IsBuiltIn` from Task 9's table, `ToolsRule.Evaluate` in the order of the spec's slice (a) point 1, and the two `HookPayload` changes.
- [ ] **Step 4: Run** the whole suite. Every existing vector now also passes through `core.tools` in the whole-service check: review each changed whole-service verdict; a correct new refusal gets a `"service"` field with its reason, a wrong one is a bug in the table. List the count in the roadmap row.
- [ ] **Step 5: Mutations**: run the `mutation-tester` agent on `ToolsRule.cs` and `ToolTables.cs`; add a vector for each survivor.
- [ ] **Step 6: Commit** `feat(rules): refuse a tool no rule knows`.

### Task 12: The app table and judging by target

**Files:**
- Create: `src/Apdlc.Core/Rules/AppTargets.cs`, `tests/vectors/core/app-tools.json`
- Modify: `src/Apdlc.Core/Rules/ToolTables.cs`, `src/Apdlc.Core/Rules/ToolsRule.cs`, `tests/Apdlc.Tests/GuardVectorTests.cs`

**Interfaces:**
- Consumes: `ToolTables.App`, `ProjectConfig.AppTools`.
- Produces: the profiles of the spec's table as `public static class AppProfile { ui, sessions, sessions-out, guard-loosening, terminal, browser-pane, chrome, schedule, publish, desktop }` (string constants); `public static class AppTargets { public static IEnumerable<string> Urls(string tool, JsonElement input); public static bool IsLocal(string url); }`. `Urls` reads `url` of navigate, `preview_start`, `tabs_create`, and every `actions[*].input` of a batch, recursively. `IsLocal` parses with `Uri.TryCreate(…, UriKind.Absolute)`; scheme http or https; no `UserInfo`; host trimmed of one trailing dot, then `localhost`, ends with `.localhost` or `.test`, or `IPAddress.TryParse` and `IPAddress.IsLoopback` (after `MapToIPv4` for mapped addresses). `127.1` is parsed by `IPAddress.TryParse` as loopback.

- [ ] **Step 1: Write the vectors**: each profile in a Project with `app_tools` unset and one with `by-target`, with the verdicts of the spec's table; for the browsers: navigate to `http://LOCALHOST:5173/`, `http://localhost./`, `http://[::1]:8080/`, `http://127.1/` (allow); `http://someone@localhost/`, `file:///C:/x` (ask) (Review Focus 5); `https://example.com/` (ask); a batch with one local and one remote navigate (ask); `back` (ask); `javascript_tool` (ask); a page read (allow in both browsers); a click (allow in the pane, ask in Chrome); `preview_start` by name (allow); an unlisted tool of an app server (deny in both modes); each `guard-loosening` tool (deny in both modes).
- [ ] **Step 2: Add** `[Fact] App_tool_vectors()` and run. Expected: FAIL.
- [ ] **Step 3: Implement** the table (server and tool names from Task 9 and a live session's tool list, generic) and the browser judgement.
- [ ] **Step 4: Run** the suite. Expected: PASS.
- [ ] **Step 5: Mutations** on `AppTargets.cs` and the table lookup; a vector per survivor.
- [ ] **Step 6: Commit** `feat(rules): judge the app's own tools by profile and target`.

### Task 13: Slice (a) records, Project settings and pull request

**Files:**
- Modify: `tests/vectors/README.md` (two files, counts), `docs/security-and-autonomy.md`, `docs/usage.md`, `docs/decision-log.md` (new rows: unknown tools refused; the MCP mapping row of 2026-11-28 extended; terminal tools narrowed; the browser pane residual), `docs/implementation-roadmap.md` (Progress row with vectors, tests, mutations)

- [ ] **Step 1:** Write the docs; `design-conformance-reviewer` on the branch.
- [ ] **Step 2:** Prepare (do not write) each Project's `project.json` change from Task 9's table, including `"app_tools": "by-target"` for this repository; show the diffs to the user, who approves each write.
- [ ] **Step 3:** Suite, check-names, hygiene; **Commit** `docs: record the tool rule`; on the user's word, `/pr-flow`.

---

## Slice (b): every guard file is protected (branch `fix/guard-files`)

### Task 14: New guard paths

**Files:**
- Modify: `src/Apdlc.Core/Rules/SelfProtectionRule.cs` (new patterns beside `Settings` and `PluginHooks`), `tests/vectors/core/self-protection.json` is generated, so add `tests/vectors/core/guard-files.json`, `tests/Apdlc.Tests/GuardVectorTests.cs`

**Interfaces:**
- Produces: patterns `ClaudeRunFolders` (`.claude/(hooks|agents|skills|commands)/`, `.claude/launch.json`), `McpConfig` (`.mcp.json`, `.claude.json` in a profile), `PluginManifests` (`plugin.json`, `marketplace.json`, `known_marketplaces.json`, `installed_plugins.json`), each asked through the rule's existing write detection (Edit, Write, NotebookEdit, shell writes).

- [ ] **Step 1: Write the vectors** `gf-001…`: each path written by Edit, Write, a redirect, `Set-Content`, `cp`, `mv`, `tee`; each in every spelling of Review Focus 3; `disableAllHooks` set in `.claude/settings.json` by Edit, `jq`, `ConvertTo-Json | Set-Content`, a heredoc; a read of each (allow); `templates/.claude/...` in this repository's sample (the same treatment as `.agentic` templates: decide in the vector and state it).
- [ ] **Step 2: Add** `[Fact] Guard_file_vectors() => Run("core/guard-files.json", new SelfProtectionRule());` and run. Expected: FAIL.
- [ ] **Step 3: Implement** the patterns.
- [ ] **Step 4: Run** the suite. Expected: PASS.
- [ ] **Step 5: Mutations** on the new patterns; **Commit** `fix(rules): ask before a session changes what runs beside the guard`.

### Task 15: Git configuration that runs a program

**Files:**
- Modify: `src/Apdlc.Core/Rules/SelfProtectionRule.cs`, `src/Apdlc.Core/Shell/GitCallAnalysis.cs` (keys after `-c` and `config`), `src/Apdlc.Core/Rules/RemoteWritesRule.cs:206-210` (alias from `-c`, the environment and files refused like `git config alias.`)
- Create: `tests/vectors/core/git-config.json`

**Interfaces:**
- Produces: `internal static readonly string[] GitRunKeys` (the spec's list: `core.sshCommand`, `core.fsmonitor`, `core.editor`, `core.pager`, `include.path`, `includeIf.*`, `filter.*`, `diff.*.command`, `merge.*.driver`, `credential.helper`, `sequence.editor`); `GitRunVariables` (`GIT_CONFIG_COUNT`, `GIT_CONFIG_KEY_*`, `GIT_CONFIG_PARAMETERS`, `GIT_CONFIG_GLOBAL`, `GIT_CONFIG_SYSTEM`, `GIT_SSH_COMMAND`, `GIT_SSH`, `GIT_EXTERNAL_DIFF`, `GIT_ASKPASS`, `GIT_EDITOR`, `GIT_PAGER`); `GitConfigFiles` (`.git/config`, `.git/worktrees/*/config.worktree`, `.git/modules/*/config`, `~/.gitconfig`, `$XDG_CONFIG_HOME/git/config`) plus `static IEnumerable<string> IncludedFiles(string repoConfigPath)` reading `include.path` and `includeIf.*.path` lines when the service can read the file.

- [ ] **Step 1: Write the vectors** `gc-001…`: each key by `git config`, `git config --global`, `git -c`; each variable as `VAR=x git …`, `$env:VAR='x'; git …`, `export VAR=x`; each file by Edit and a redirect; an included file (fixture `.git/config` with `[include] path = ../inc.cfg`) written by Edit: ask; `git config --get core.sshCommand`: allow; `git -c alias.p='!git push' p`: deny.
- [ ] **Step 2: Add** the fact and run. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the suite; review whole-service changes. Expected: PASS.
- [ ] **Step 5: Mutations; Commit** `fix(rules): ask before git is told to run a program`.

### Task 16: Links onto guard paths

**Files:**
- Create: `src/Apdlc.Core/Rules/GuardPaths.cs`, `tests/Apdlc.Tests/GuardPathsTests.cs`, `tests/vectors/core/guard-links.json`
- Modify: `src/Apdlc.Core/Rules/SelfProtectionRule.cs` (Edit and Write paths through `GuardPaths.Resolve`; link creation commands)

**Interfaces:**
- Produces: `public static class GuardPaths { public static string Resolve(string localPath); public static bool IsGuardOrAbove(string path); }`. `Resolve` walks from the root: for each existing component, if `FileSystemInfo.LinkTarget` is set, replace the prefix with `ResolveLinkTarget(true).FullName`; a component it cannot read ends the walk and the rest is appended as written. `IsGuardOrAbove` is true for a guard path and for any folder that contains one (the profile's `.claude`, a Project root's `.git`).

- [ ] **Step 1: Write the unit tests** (temp folders; skipped with a reason where links need a privilege the runner lacks, Windows junctions need none): a junction `x` to a folder holding `.claude/settings.json`, then `Resolve("x/.claude/settings.json")` ends in the real path; a file not yet created under the junction resolves through it; an unreadable component leaves the rest as written; `IsGuardOrAbove` true for `~/.claude`, false for `~/Documents`.
- [ ] **Step 2: Write the vectors** `gl-001…`: `ln -s ~/.claude x`, `New-Item -ItemType Junction -Path x -Target $HOME\.claude`, `cmd /c mklink /J x C:\Users\someone\.claude`, `fsutil hardlink create x C:\Users\someone\.claude\settings.json`: ask; a link onto `~/Documents`: allow.
- [ ] **Step 3: Run** both. Expected: FAIL.
- [ ] **Step 4: Implement** `GuardPaths` and the two uses.
- [ ] **Step 5: Run** the suite. Expected: PASS.
- [ ] **Step 6: Mutations; Commit** `fix(rules): judge a write through a link as a write to its target`.

### Task 17: Slice (b) records and pull request

- [ ] **Step 1:** `tests/vectors/README.md` (three files, counts), `docs/security-and-autonomy.md`, `docs/decision-log.md` (a row for slice b), roadmap Progress row; `design-conformance-reviewer`.
- [ ] **Step 2:** Suite, check-names, hygiene; **Commit** `docs: record the guard files slice`; on the user's word, `/pr-flow`.

---

## Release

### Task 18: v0.3.0 and a short shadow read

- [ ] **Step 1:** Replay gate (`docs/development.md`): committed `master` before slice (c) against the new `master`, on each registered Project. Expected: no new false block beyond Task 9's table; p99 under 100 ms. Put the counts table (rule, server or path, calls, sessions, mapped or refused on purpose) in the release pull request and the roadmap row.
- [ ] **Step 2:** `Directory.Build.props` 0.3.0, `compose.yaml` tag, README, `CHANGELOG.md` [0.3.0] with known limits (the spec's accepted risks); release pull request on the user's word.
- [ ] **Step 3:** On the user's word: tag, release, and the user runs the elevated upgrade (it creates the nonce folder); `doctor` elevated green.
- [ ] **Step 4:** After a few days, `apdlc compare` elevated on each Project; report NewOnly by rule. Enforce is the next decision, the user's.
