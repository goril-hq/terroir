# Appendix: reviewer coverage and open questions

What each reviewer read deeply, skimmed or did not read, and the questions they left. Nothing here is complete coverage of the repository: see the README for the gaps.

## Security reviewer
### Coverage

- Deep: Dispatcher, HookPayload, ShellParser, GitCallAnalysis, RemoteWritesRule (whole), RemoteWriteAnalyzer (IsStrictlyReadOnly, RuleText, UnreadableRunReason, PosixRuns, word helpers), AutonomyRule, DestructiveLocalRule, ClaimStore, ClaimsRule, CommitForbiddenRule, AutonomyPolicy, ProjectConfig parse and locator, NonceDoor (open, sweep, parse), Service.cs routes 100-330, send.sh, hooks.json, pre-commit-check.sh, ToolsRule (Evaluate).
- Skimmed: SelfProtectionRule (head and Evaluate start), ToolTables, RepositoryScope (head), ProjectAccessRule, RegexTimeout, release.yml, ci.yml (triggers and actions), windows.ps1 (grep for ACL and service setup).
- Not read: GuardPaths, GuardShellTargets, ShellWrites, HttpCallAnalysis, GitRunConfig, R8Action, ForgePacks, CoreRules (em dash, secrets, commit message), ControlStore, ShadowComparison, DoorClient, ServiceClient, Doctor, Program.cs, linux.sh, macos.sh, SystemNonceFileFacts, tests, most docs. Self-protection bypasses were therefore not hunted.

### Declined to judge

- Nonce door OS facts implementation (SystemNonceFileFacts): not read, trust assumed from tests' existence only.
- Wall design (I2): design only, no code to judge.
- Kill switch callable by any local caller: by design (tightening only).
- Shadow vs enforce rollout timing: user's decision.
- Docs versus code consistency: not checked beyond the decision-log entries read.
- Performance budgets: tests exist, not run.
- Holding against the user's live sign-ins: an accepted risk in the wall design.


## Architecture reviewer

### Files read deeply

`src/Apdlc.Core/Hooks/Dispatcher.cs`, `Hooks/HookContext.cs`, `Hooks/HookPayload.cs`,
`Hooks/Verdict.cs`, `Rules/IRule.cs`, `Rules/ServiceRules.cs`, `Rules/KillSwitchRule.cs`,
`Rules/AutonomyRule.cs`, `Rules/MatrixRows.cs`, `Rules/ProjectRules.cs`, `Rules/ProjectAccessRule.cs`,
`Control/ControlStore.cs`, `Projects/ClaimStore.cs`, `Projects/ProjectConfig.cs`,
`Projects/AutonomyPolicy.cs`, `Platform/RegexTimeout.cs`, `Platform/DataRoot.cs`, `Platform/Backup.cs`,
`Shell/Ps.cs`, `src/Apdlc.Cli/Service.cs` (lines 1-420), `src/Apdlc.Cli/Program.cs` (lines 1-400 and
the startup and serve parts), `plugins/apdlc-core/hooks/send.sh`, `plugins/apdlc-core/hooks/hooks.json`,
`tests/Apdlc.Tests/GuardPerformanceTests.cs`, `Directory.Build.props`, `Directory.Build.rsp`,
`global.json`, both production `.csproj`, the test `.csproj`, `Apdlc.slnx`, `Dockerfile`, `compose.yaml`,
`docs/architecture.md`, ADR 0005.

### Files skimmed

`Rules/RemoteWritesRule.cs` (lines 1-140, 354-470, member list), `Shell/RemoteWriteAnalyzer.cs`
(lines 1-200, 1268-1280, member list, state fields), `Shell/GitCallAnalysis.cs` (lines 60-130),
`Shell/ShellWrites.cs` (lines 580-640), `Shell/ShellParser.cs` (recursion sites), `Rules/CoreRules.cs`
(secret rules), `Rules/RepositoryScope.cs` (lines 340-400), `Rules/ToolTables.cs` (lines 1-60),
`Rules/ToolsRule.cs` (pack selection), `Shadow/ShadowComparison.cs` (lines 1-80),
`Platform/ServiceSettings.cs` (lines 1-60), `src/Apdlc.Cli/NonceDoor.cs` (lines 1-120),
`src/Apdlc.Cli/ServiceClient.cs` (timeouts), install scripts (restart policy lines only),
`.github/workflows/ci.yml` (SDK and publish steps), `docs/implementation-roadmap.md` (Progress and the
v0.3.0 entry), `docs/decision-log.md` (last entries), `docs/development.md` (layout, release gate),
`docs/superpowers/specs/2026-11-30-runtime-edge-design.md` (first 80 lines), `tools/replay/README.md`.

### Files not read

`Rules/SelfProtectionRule.cs`, `Rules/GitRunConfig.cs` (beyond I/O lines), `Rules/GuardPaths.cs`,
`Rules/GuardShellTargets.cs`, `Rules/ConfirmRules.cs`, `Rules/R8Action.cs`, `Rules/ForgePacks.cs`,
`Rules/AppProfile.cs`, `Rules/AppTargets.cs`, `Shell/HttpCallAnalysis.cs` (beyond one line),
`Shell/CommitAnalysis.cs`, `Shell/TextHeredocs.cs`, `Projects/ClaimsAnalysis.cs`,
`Projects/ProjectVectors.cs`, `Projects/HostPath.cs`, `Privacy/*`, `Platform/PathMap.cs`,
`Platform/InstallLayout.cs`, `Platform/NetworkPath.cs`, `src/Apdlc.Cli/Doctor.cs`, `DoorClient.cs`,
`RouteTier.cs`, `ServiceScripts.cs`, the bodies of the install scripts, `Service.cs` after line 420,
`NonceDoor.cs` after line 120, every test file but the performance one, the vectors, SPEC.md, the
ADRs other than 0005, the superpowers specs other than the runtime edge, `docs/data-model.md`,
`docs/security-and-autonomy.md` (one line), `.claude/*`.

### Outstanding questions

1. Does the native service, as installed, have any of the user's secret variables in its environment
   (CTRL-01)? A `doctor` line reporting the count would answer it without exposing values.
2. At what nesting depth does `ShellParser` overflow the thread-pool stack on each OS (CTRL-02)? A
   test with a bounded depth cap removes the question.
3. Is the WebFetch difference between `Dispatcher.ReadTools` and `KillSwitchRule.ReadTools` intended
   (ARCH-04)?
4. What caused the 82 s and 41 s stalls in the v0.3.0 gate (PERF-04)?
5. Do native AOT (ILC) warnings fail the CI publish (MAINT-04)?
6. Is enforcing machine-wide at once the intended first step, or is a per-Project switch wanted
   (CTRL-06)?

## Specification and documentation reviewer
### 5. Inventory of what was read

**Read fully**: `SPEC.md` §0, §5, §6, §10 to §16, Annex A.2 (the rest by headings); `README.md`;
`CLAUDE.md`; `docs/requirements.md`; `docs/data-model.md`; `docs/acceptance-tests.md`;
`docs/architecture.md`; `docs/security-and-autonomy.md`; `docs/usage.md`; `docs/development.md`;
`docs/architecture-decisions/README.md`; ADR 0002; `templates/.agentic/*` (all six);
`plugins/apdlc-core/hooks/hooks.json`, `send.sh`, `.claude-plugin/plugin.json`;
`src/Apdlc.Core/Hooks/Dispatcher.cs`; `src/Apdlc.Core/Rules/ServiceRules.cs`, `MatrixRows.cs`,
`src/Apdlc.Core/Projects/AutonomyPolicy.cs`.

**Read partially**: `docs/implementation-roadmap.md` (increment table, Progress table, slice entries
I1 slices 8 to 10, native service, v0.3.0, slice (a) entries, open questions; other entries by their
first line); `docs/decision-log.md` (every row by its first 140 characters; rows 22, 36, 48, 49, 95,
96, 102 fully); ADR 0004 and 0005 (decision part); ADR 0011 (port lines); `docs/installation.md` (option
table, a few lines); `docs/workflows.md`, `agent-contracts.md`, `economic-controls.md`,
`phase-0-inventory.md` (headers and grep); `CHANGELOG.md` (headings, 0.3.0 opening); every design and
plan in `docs/superpowers` (status lines, checkbox counts; runtime-edge plan header);
`src/Apdlc.Cli/Program.cs` (dispatch, control command, help); `Service.cs` (lines 195-255 and route
list); `ControlStore.cs` (lines 1-140); `ClaimStore.cs` (lines 1-60); `ProjectConfig.cs` (lines 1-90);
`KillSwitchRule.cs` (lines 1-80); `AutonomyRule.cs` (header and verdict lines); `ServiceScripts.cs`
(action lists); `ServiceScripts/windows.ps1` and `linux.sh` (parameter names only);
`tests/Apdlc.Tests/HookScriptTests.cs` (test names); `.github/workflows/ci.yml` (grep);
`tests/vectors/**/*.json` (counted, one header read).

**Not read**: ADR 0001, 0003, 0006 to 0010, 0012 bodies; `docs/spec-history/*` bodies;
`docs/spikes/*` bodies; design bodies (guard-wall, native-service-install, spec-3-consolidation,
runtime-edge, guard-hardening, wall); plan bodies; `tests/vectors/README.md`; `tools/replay/README.md`;
`.claude/skills/*`, `.claude/agents/*`; `docs/workflows.md`, `agent-contracts.md`,
`economic-controls.md` bodies; `src/Apdlc.Cli/Doctor.cs`, `NonceDoor.cs`, `DoorClient.cs`,
`ServiceClient.cs`; the shell analysis (`src/Apdlc.Core/Shell/*`), `RemoteWritesRule.cs`,
`SelfProtectionRule.cs`, `ToolsRule.cs`, `ToolTables.cs`, `RepositoryScope.cs`, `R8Action.cs`,
`GitRunConfig.cs`, `GuardPaths.cs`; `release.yml`, `hygiene.sh`; the macOS script.

### 6. Outstanding questions

1. Is v0.3.0 installed on the user's machine? The roadmap Progress says "Not installed" (I1 row and
   v0.3.0 entry); unverified, and the roadmap may lag.
2. Was the `design-conformance-reviewer` agent run on the wall design pull request (#43) and on the
   2026-12-09 decisions? Its role is to catch DOC-01; the outcome is unknown.
3. Is the G07 list of the first Project meant to be enforced as R11 (per SPEC §6.2), or deliberately
   mapped onto R2, R3, R7 and R8 (security-and-autonomy.md:32-35 suggests the latter as a future
   user decision)? The answer decides whether SPEC-01 is a code gap or a documentation gap.
4. Is the `.claude/worktrees/` worktree created by the Claude app rather than by hand? CLAUDE.md's
   worktree rule addresses hand-made worktrees only.
5. Should the kill switch block interactive sessions' non-read calls (as built) or only
   system-started runs (target text)? The spec says "stops all workflows"; both readings exist.
6. Which configuration changes does SPEC §0.3 cover (Project files only, or also `service.json` and
   Claude Code settings)?

## Testing reviewer
### 8. Files read

- **Deeply:** `.github/workflows/ci.yml`, `.github/workflows/hygiene.yml`, `.github/workflows/release.yml`,
  `Directory.Build.props`, `tests/Apdlc.Tests/Apdlc.Tests.csproj`, `src/Apdlc.Cli/Apdlc.Cli.csproj`,
  `src/Apdlc.Core/Apdlc.Core.csproj`, `tests/vectors/README.md` (lines 1 to about 560),
  `src/Apdlc.Core/Hooks/Dispatcher.cs`, `tests/Apdlc.Tests/DispatcherFailClosedTests.cs`,
  `GuardVectorTests.cs`, `VectorFileTests.cs`, `GuardPerformanceTests.cs`, `RemoteWritesVectorTests.cs`,
  `HostFixture.cs`, `FakeHost.cs`, `RefusalAuditTests.cs`, `src/Apdlc.Core/Rules/ServiceRules.cs`,
  `ProjectAccessRule.cs`, `src/Apdlc.Core/Projects/ClaimStore.cs`, `src/Apdlc.Core/Platform/Backup.cs`,
  `.github/rulesets/master.json`, `docs/acceptance-tests.md`.
- **Skimmed (parts):** `tests/Apdlc.Tests/VectorRuleTests.cs`, `HookScriptTests.cs`, `GuardPathsTests.cs`
  (timing cases), `NonceDoorTests.cs` and `ServiceClientTests.cs` (skips and fact attributes),
  `RouteTierTests.cs`, `ServeServiceTests.cs`, `UsageDocTests.cs`, `ShadowComparisonTests.cs`,
  test method names of `ProjectRulesTests.cs`, `ProjectAccessTests.cs`, `KillSwitchTests.cs`,
  `LegacyClaimsTests.cs`, `ServiceTests.cs`, `ServeServiceTests.cs`, `ServiceTransportTests.cs`;
  `src/Apdlc.Core/Rules/ProjectRules.cs` (ClaimsRule), `CoreRules.cs` (SecretLeakRule),
  `src/Apdlc.Core/Hooks/HookContext.cs` (secret sources), `src/Apdlc.Core/Shell/GitCallAnalysis.cs` and
  `ShellWrites.cs` (caches), `src/Apdlc.Core/Projects/ProjectVectors.cs` (head), `src/Apdlc.Cli/Program.cs`
  (verb table), `Dockerfile` (build stage), `docs/development.md` (CI, releases, protected master),
  `docs/implementation-roadmap.md` (mutation lines only), `.claude/agents/mutation-tester.md`,
  `.github/scripts/spec-id-mapping.sh` (head), CI log of run 49777261543.
- **Not read:** `SPEC.md`, the ADRs and decision log, `docs/implementation-roadmap.md` beyond the
  mutation lines, `tests/Apdlc.Tests/ServiceScriptsTests.cs`, `DoctorTests.cs`, `CliTests.cs` (beyond
  one grep), `PrivateNamesTests.cs` and the remaining small test classes, the vector JSON files
  themselves, all rule source files other than those listed, `src/Apdlc.Cli/Service.cs`,
  `NonceDoor.cs`, `DoorClient.cs`, `Doctor.cs`, the service script templates, `.github/scripts/hygiene.sh`,
  `.claude/skills/rule-slice/SKILL.md`.
