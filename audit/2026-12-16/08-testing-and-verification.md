# Testing and Verification Assessment

Part of the technical audit of 2026-12-16 (HEAD 5cf217d, v0.3.0). Index and method: [README](README.md). Drafted by the testing reviewer and checked as stated in the README; severities are final in [04-detailed-findings.md](04-detailed-findings.md).


Scope: the apdlc repository at HEAD 5cf217d (master, v0.3.0), assessed on 2026-12-16 by reading the
tests, the vectors, the rules and the workflows, and the CI logs of the v0.3.0 merge. No test was
run locally. Findings are in [04-detailed-findings.md](04-detailed-findings.md) (TEST-01 to TEST-15).

## 1. Summary

The project has an unusually disciplined rule-testing method for its size: 3,356 JSON vectors in
42 files, pinned by count, replayed through the dispatcher; deliberate deviations listed with
reasons; survivors of targeted mutation runs turned into vectors; fail-closed paths tested; the
native install exercised for real on Windows and Linux in CI. The weak points sit around that core:

1. **The shipped artifact is barely tested.** All vectors run in-process under the JIT; the native
   AOT binary is only proven to start and to allow one `Read` (TEST-01, High).
2. **Nothing is tested concurrently** although the service judges parallel calls with shared
   caches, a claims store with check-then-act semantics and an in-process audit lock (TEST-02, High).
3. **Signal quality**: about 950 remote-write vectors never pass through the whole rule set
   (TEST-03), security tests that never run in CI and tests that pass by returning early (TEST-05),
   timing assertions that can flake (TEST-06), mutation results kept as prose (TEST-04), no
   coverage figure (TEST-10).
4. **Release**: macOS and arm64 binaries ship without tests; the release workflow does not tie the
   tag to a green commit or test the bytes it publishes (TEST-07, TEST-08).

None of these is Critical today because the service runs in shadow mode; TEST-01, TEST-02 and
TEST-05 should be closed before enforce mode.

## 2. Inventory

### 2.1 CI evidence (run of 2026-12-16, v0.3.0 merge on master, green)

| Job | Result |
|---|---|
| test (ubuntu-latest) | 1074 total, 1063 passed, 11 skipped, 1 m 8 s; AOT publish; `version` and `help` |
| test (windows-latest) | 1074 total, 1067 passed, 7 skipped, 1 m 44 s; AOT publish; `version` and `help` |
| service install (Linux) | Root category: 1 passed, 0 skipped (gated); install, socket, door, grant, revoke, upgrade, rollback, uninstall |
| service install (Windows) | same flow under elevated runner |
| image | amd64 build, `version`, `serve`, `health`, `doctor` |
| hygiene | em dash, home folder, e-mail patterns |
| release (tag v0.3.0) | image amd64 and arm64 with provenance and SBOM; native binaries; SHA256SUMS; no test job |

Skipped on both OS: `An_unelevated_client_cannot_create_an_administrators_nonce_file`,
`Windows_facts_do_not_trust_a_file_the_user_owns` (never run in CI). The xunit count of 1074
understates the checks: each vector file is one test.

### 2.2 Test files (tests/Apdlc.Tests)

| File | Lines | What it verifies | Read |
|---|---|---|---|
| GuardVectorTests | 219 | 30 `call` vector files through own rules and through `ServiceRules.Build` | deep |
| RemoteWritesVectorTests | 210 | 9 remote-write vector files against `RemoteWritesRule` alone; pack wiring; deviations | deep |
| VectorRuleTests | 209 | secret-leak (`Find`), em dash and commit-message vectors | partial |
| VectorFileTests | 140 | schema, ids, per-file counts, file list, no literal em dash | deep |
| DispatcherFailClosedTests | 122 | SEC-17 rule failure, audit failure in shadow and enforce, shared audit file | deep |
| GuardPerformanceTests | 264 | 1 MB shapes under 2 s, backtracking shapes under 50 ms, linear git-word reading | deep |
| RefusalAuditTests | 50 | AT-10: deny plus audit by hash only | deep |
| KillSwitchTests | 208 | kill, revoke per pack, acts in shadow, logged | skimmed (names) |
| ProjectRulesTests | 344 | project lookup, write-once, claims, app_tools and mcp_servers config, tools reasons | skimmed (names) |
| ProjectAccessTests | 319 | unreadable registered Project denies changes, grant hint, service config save | skimmed (names) |
| LegacyClaimsTests | 215 | claim migration with a legacy folder | skimmed (names) |
| GuardPathsTests | 727 | links, 8.3 names, streams, unreadable components, timing | partial |
| HookScriptTests | 539 | `send.sh` under real bash against an in-process service: socket, TCP, exit 2 paths | partial |
| ServiceTests, ServeServiceTests, ServiceTransportTests | 146, 289, 400 | health, shadow vs enforce answers, malformed payload, settings, socket and TCP rules | skimmed (names) |
| ServiceClientTests | 1277 | CLI against fake and real services, nonce files, POSIX and Windows ownership | skimmed (attributes, skips) |
| NonceDoorTests | 948 | door protocol, nonce file facts per OS | skimmed (skips) |
| ServiceScriptsTests | 1426 | generated install scripts (content) | not read |
| DoctorTests, RouteTierTests, CliTests, others | | doctor probes, route tiers, CLI usage, path maps, data root, regex timeout, private names, shadow comparison | names only |

### 2.3 Vectors (tests/vectors)

42 files, 3,356 vectors (core 2,608; packs 748), counts pinned in `VectorFileTests`. Kinds: `shell`,
`mcp`, `call`, `stage`, `e2e`, `guard-failure`, `legacy-marker`. Origin: 430 extracted from a first
Project's PowerShell guards (replayed 551 of 551 against the originals on 2026-11-28), the rest
written per slice. `call` vectors run through the whole service rule set; `shell` and `mcp` do not.

## 3. Coverage map

| Rule or module | Exercised by | Assessment |
|---|---|---|
| `Hooks/Dispatcher.cs` (combination, effects, audit, shadow) | DispatcherFailClosedTests, RefusalAuditTests, KillSwitchTests (shadow), every vector runner | Fail-closed strong. Precedence and effect gating only indirect; whole-service pass accepts ask for deny (TEST-12) |
| `Rules/RemoteWritesRule.cs` + `Shell/RemoteWriteAnalyzer.cs` (3,096 lines) | ~950 shell/mcp vectors (own rule only), ~400 call vectors (r8, hardening, unreadable scripts, scope, autonomy, network paths) | Very dense examples; rule-interaction blind spot for shell vectors (TEST-03); branch coverage unknown (TEST-10) |
| `Rules/ForgePacks.cs`, `R8Action.cs`, `MatrixRows.cs` | packs/github, gitlab, azure-devops, tfvc; core/r8-calls, forbidden-r8 | Good, pack-by-pack; no direct unit tests |
| `Rules/RepositoryScope.cs`, `GitRunConfig.cs` | core/repository-scope (37), packs/azure-devops/repository-scope (24), core/git-config (330) | Good |
| `Rules/SelfProtectionRule.cs`, `GuardPaths.cs`, `GuardShellTargets.cs` | self-protection (60), self-protection-service (116), guard-files (425), guard-links (195), spliced-programs (22); GuardPathsTests | Strong; file-system cases skipped where the runner lacks 8.3 names or link privilege |
| `Rules/ToolsRule.cs`, `ToolTables.cs`, `AppTargets.cs`, `AppProfile.cs` | core/tools (111), core/app-tools (383), AppTargetsTests, ProjectRulesTests | Strong; every table row pinned |
| `Rules/AutonomyRule.cs`, `Projects/AutonomyPolicy.cs` | deploy (67), restricted (40), autonomy-levels (44), RefusalAuditTests | Good |
| `Rules/ConfirmRules.cs` (destructive-local, egress) | destructive-local (30), egress (26), egress-local-socket (17) | Adequate; smallest families |
| `Rules/CoreRules.cs` CommitMessage, EmDash | commit-message (25), written-text (15), em-dash-text (39), shell-writes (51) | Good |
| `Rules/CoreRules.cs` SecretWrite | secret-write (10) | Thin for a credential-format rule |
| `Rules/CoreRules.cs` SecretLeak | secret-leak (9) through `Find` only | Thin; `Evaluate` and PostToolUse untested; secret source untested (TEST-11) |
| `Rules/ProjectRules.cs` WriteOnce, CommitForbidden | shell-writes, commit-forbidden (9), ProjectRulesTests | Adequate |
| `Rules/ProjectRules.cs` Claims, `Projects/ClaimStore.cs`, `ClaimsAnalysis.cs` | ProjectRulesTests, LegacyClaimsTests | Sequential only; no race test (TEST-02) |
| `Rules/KillSwitchRule.cs`, `Control/ControlStore.cs` | KillSwitchTests, RouteTierTests, ServiceClientTests | Good in-process; not proven on the native service in CI (TEST-14) |
| `Rules/ProjectAccessRule.cs` | ProjectAccessTests | Good |
| `Shell/ShellParser.cs`, `ShellWrites.cs`, `GitCallAnalysis.cs`, `HttpCallAnalysis.cs`, `TextHeredocs.cs`, `CommitAnalysis.cs`, `Ps.cs` | Through vectors; GuardPerformanceTests for complexity | No direct unit tests, no fuzzing or differential oracle (TEST-13); static caches untested under concurrency (TEST-02) |
| `Projects/ProjectConfig.cs`, `ProjectVectors.cs` | ProjectRulesTests (load errors), CliTests (`vectors` usage) | Config validation good; `ProjectVectors.Run` not verified in this read (unverified) |
| `Shadow/ShadowComparison.cs` | ShadowComparisonTests, ServiceClientTests (`compare`) | Adequate |
| `Platform/*` (PathMap, DataRoot, InstallLayout, NetworkPath, RegexTimeout, ServiceSettings) | matching test classes | Good |
| `Platform/Backup.cs` | none | Untested (TEST-11) |
| `Privacy/*` | PrivateNamesTests | Adequate (not read deeply) |
| `Cli/Service.cs` (HTTP routes) | ServiceTests, ServeServiceTests, ServiceTransportTests, HookScriptTests | Good in-process; AOT service only via `health` and one allowed call (TEST-01) |
| `Cli/NonceDoor.cs`, `DoorClient.cs` | NonceDoorTests, ServiceClientTests, Linux CI door step | Good on Linux and elevated Windows; unelevated Windows never in CI (TEST-05) |
| `Cli/ServiceScripts.cs` + scripts | ServiceScriptsTests (generation), service-install jobs (execution on Windows and Linux) | Strong on two OS; macOS never run (TEST-07) |
| `Cli/Doctor.cs` | DoctorTests (27 cases, fakes), doctor runs in CI jobs | Adequate |
| `plugins/apdlc-core/hooks/send.sh` | HookScriptTests (real bash), CI service-install (one call) | Good for transport and exit codes; verdict content via the script only for an allow (TEST-01) |

## 4. Quality of the tests

- **Requirements, not internals.** Vectors are stated as observable verdicts (allow, ask, deny) on
  realistic calls, many tied to SPEC IDs (SEC-17, AT-10, R8, R11, POL-05). This is the right level.
  A few tests reach into internals for complexity checks (`GitCallAnalysis.Calls`,
  `ShellWrites.Targets`), which is justified for performance.
- **Mocking.** `FakeHost` (an `IHostEnvironment` with a fixed OS, home and variables) and
  `HostFixture` (a temp folder seen as a Windows host path, through a path map on Linux) are thin and
  mirror production wiring (the path map is what the container uses). Not over-mocked. `FixedSecretSource`
  replaces the real environment source everywhere (TEST-11). Doctor and client tests use fake HTTP
  services, balanced by real install runs in CI.
- **In-process vs real.** The service is tested in-process with real Kestrel, real sockets and real
  bash for the hook; the native AOT service is installed for real in CI but asked almost nothing.
- **Assertions.** Vector runners collect all failures with ids and names, which makes failures easy
  to read. Weak points: whole-service pass treats ask and deny as equivalent (TEST-12); per-file
  granularity hides individual vectors from the TRX.
- **Flaky risk.** Wall-clock checks (TEST-06); `HookScriptTests` uses a 100 ms delay in its counting
  TCP service and a 50 ms polling loop (`HookScriptTests.cs:385-395`, `:431-432`), low risk;
  socket paths are kept out of `%TEMP%` for a known Windows issue. Temp folders are cleaned
  best-effort.
- **Platform.** Windows and Linux on every code PR; macOS never; arm64 only built. Skips are mostly
  explicit with reasons, but about a dozen tests "skip" by returning and count as passed (TEST-05).

## 5. Verification capabilities

| Capability | State |
|---|---|
| Fail closed | Rule error and audit failure tested in-process; hook exit 2 on service down, dead socket, HTTP error tested with real bash; one-off manual test on 2026-11-28 with the container stopped |
| Concurrency | None (TEST-02) |
| Failure and recovery | Upgrade, rollback, uninstall in CI; stale socket replacement; no test of service restart mid-session or of the data root after a crash |
| Performance budgets | In-process JIT budgets with adversarial shapes; no end-to-end latency on the AOT service against the 5 s hook timeout (TEST-06) |
| End-to-end through AOT | Start, `help`, `health`, `doctor`, one allowed call (TEST-01) |
| Acceptance tests | 6 of the listed AT simulated or partly real; all I2 to I8 AT planned, as the roadmap says (TEST-14) |
| Mutation testing | Manual, targeted, by an agent or by hand; counts recorded in roadmap prose; not in CI (TEST-04) |
| Coverage | Not measured (TEST-10) |
| Real-world replay | Transcript replays (48,804 and 36,404 calls) used as release gates, out of the repository and not reproducible in CI (by design: they hold private data) |

## 6. CI and release gates

- Gates on a pull request: `hygiene`, `test (windows-latest)`, `test (ubuntu-latest)`, `image` by
  convention (`.github/rulesets/master.json` not enforced on the plan). `service install` runs but is
  not in the required list. Docs-only changes skip `ci` though `UsageDocTests` reads docs (TEST-09).
- Warnings are errors (`Directory.Build.props`), AOT and trim analyzers on (`IsAotCompatible`), so AOT
  incompatibility in code is a build failure; behaviour under AOT is not tested (TEST-01).
- Release: tag must match `<Version>` and the changelog has a section; image built for two
  architectures with provenance and SBOM; binaries with SHA256SUMS; no signing, no SBOM per binary,
  no test of the tagged commit, Linux binaries taken from the Docker build rather than the CI-tested
  build (TEST-08).

## 7. Recommended strategy, proportionate to maturity

The project is pre-1.0, single maintainer, in shadow mode, heading to enforce. Effort should go
where a defect would turn into a silent allow or a mass false deny once enforcing.

**Before enforce mode (must):**
1. TEST-01: vector replay through the AOT binary and `send.sh`, on Windows and Linux, in CI (a
   subset of a few hundred vectors covering every file and every verdict).
2. TEST-02: parallel differential replay plus a claims race test.
3. TEST-05: run the unelevated Windows door tests in CI; turn early returns into real skips; pin the
   skip list.
4. TEST-03: whole-service pass for the shell and mcp vector families.
5. TEST-14: native-service AT-36, AT-30 and AT-10 steps in the service-install job.

**Next (should):**
6. TEST-10 coverage report, then TEST-04 scheduled mutation runs on `Rules/` and `Shell/`, scores
   recorded per file.
7. TEST-08 release gate on a green `ci` run for the tagged commit, vector replay on each runnable
   binary, `service install` added to the required checks.
8. TEST-06 timing tests consolidated; an end-to-end latency probe reported, not gated.

**Later (could):**
9. TEST-13 fuzzing of the shell readers with invariants, then a differential oracle against the
   PowerShell AST.
10. TEST-07 macOS and arm64 test jobs at release time, or ship those binaries as experimental.
11. TEST-11, TEST-12 small unit tests (backup round trip, secret source, dispatcher precedence).

Keep: the vector format and count pinning, the "fail before, pass after" rule for each slice, the
deliberate-deviation lists, the real install runs in CI. These are the backbone and should not be
traded for generic coverage targets.

