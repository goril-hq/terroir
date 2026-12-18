# Repository and Architecture Assessment

Part of the technical audit of 2026-12-16 (HEAD 5cf217d, v0.3.0). Index and method: [README](README.md). Drafted by the architecture reviewer and checked as stated in the README; severities are final in [04-detailed-findings.md](04-detailed-findings.md).


## 1 Summary

The repository is small in project count and well bounded: two production projects
(`Apdlc.Core`, `Apdlc.Cli`), one test project, shared strict build settings. Dependency direction
is clean. The weight sits in the shell analysis: about 7,000 lines across `Shell/*` and the
remote-writes, self-protection and git-configuration rules, ported by parity from PowerShell guards.
That code is the main architectural risk, through size and through several independent readers of
shell text (ARCH-01, ARCH-02). The rule abstraction fits the problem. Configuration and the CLI host
are serviceable but will strain under I2 (ARCH-05, ARCH-06).

## 2 Structure and dependency direction

- `Apdlc.Core` references only the BCL; no source file references `Apdlc.Cli` (grep over `.cs`
  sources; only build outputs matched). `Apdlc.Cli` references Core, ASP.NET Core (minimal APIs,
  slim builder) and the two hosting packages for systemd and the Windows service manager. Fact.
- Core is organised by concern: `Hooks` (payload, context, dispatcher, verdict, audit sink),
  `Rules` (one file per rule or rule family, plus pack definitions), `Shell` (parser and analyzers),
  `Projects` (configuration, claims, autonomy policy), `Control`, `Shadow`, `Platform`, `Privacy`.
  This matches `docs/architecture.md` sections 2 and 4 at the level that is built. The target
  components (spine API, `system.db`, `project.db`, tower) do not exist yet, as the roadmap says.
- Service-specific concerns that are not rules (the nonce door, routes, transport, install scripts)
  live in `Apdlc.Cli`, which is the right side of the line.
- Process-global state in Core (opinion: acceptable, but worth knowing): the regex cache
  (`Ps.Cache`, unbounded, PERF-02), single-slot "last text" caches in `GitCallAnalysis` and
  `ShellWrites` (PERF-01), process-static locks in `ControlStore`, `FileClaimStore` and
  `JsonLinesAuditSink` (shared by every instance), `RemoteWritePolicy.ByList`, and the regex default
  timeout set through `AppContext` by a module initializer (`Platform/RegexTimeout.cs`).

## 3 Abstraction fit

- `IRule` (id, events, fail-closed flag, `Evaluate`) with `RuleVerdict` (decision, reason, deferred
  effects) and `Dispatcher` (fixed order, error isolation, strongest decision wins, effects only when
  nothing refuses) is a good fit for ADR 0005. The "effects" mechanism cleanly separates judging from
  recording. Fact (read in `Hooks/Dispatcher.cs`, `Hooks/Verdict.cs`, `Rules/IRule.cs`).
- `HookContext.Memo` (`Dictionary<string, object>`) is a stringly typed side channel between rules;
  together with the analyzer instance cache and the static caches it makes three caching layers with
  different keys (ARCH-02, PERF-01). Opinion: one typed per-call cache in the context would be
  simpler; the runtime-edge refactor is the moment.
- Rules read the file system directly (`File.*`, `Directory.*` in 12 rule and analysis files) through
  the path resolver; there is no file-system abstraction. Acceptable: tests use real temporary trees
  (`HostFixture`), and an abstraction would add little.
- Claude Code specifics leak into Core (tool names, `mcp__` names, the hook answer format). This is
  known and addressed by the approved runtime-edge design (2026-11-30); ARCH-04 lists one concrete
  symptom (three disagreeing tool tables).

## 4 Cohesion and duplication

- Six independent shell readers (ARCH-01). The project compensates with the "every reading" rule and
  a large vector corpus, but nothing checks that the readers agree.
- Pack knowledge is split between `RemoteWritePack` and `KillSwitchRule.PackIntegrations` (ARCH-03),
  which creates a silent fail-open on revocation when a pack is added without both.
- `RemoteWritesRule.cs` holds eight types (MAINT-02); `RemoteWriteAnalyzer.cs` is one class of 90
  methods with mutable shared state (ARCH-02).

## 5 Configuration management

Three layers, each with its own parser: `service.json` (`ServiceSettings`, strict, unknown fields
refused), environment variables (`APDLC_*`, override the file), and each Project's `.agentic/*.json`
(hand-parsed with `JsonDocument`, comments allowed, fail-closed validation of `mcp_servers` and
`app_tools`). The service turns its settings back into environment variables before building
(ARCH-05). Project configuration is cached by file time (`ProjectLocator`); the autonomy policy is
not (PERF-03). Hand parsing is a deliberate AOT choice (no reflection serializer for project files);
`ServiceSettings` uses a source-generated context. Both are AOT-safe.

## 6 Build tooling

`Directory.Build.props`: `net11.0`, nullable, `TreatWarningsAsErrors`, invariant globalization,
deterministic, `IsAotCompatible` on both projects (analyzer warnings become errors), `PublishAot` on
the CLI. `Directory.Build.rsp`: `-nodeReuse:false`. The Dockerfile pins base images by digest and
publishes AOT per architecture. Gaps: SDK roll-forward to later feature bands, no lock files, ILC
warning policy not verified (MAINT-04).

## 7 Structure versus `docs/architecture.md`

Consistent where built. Drift worth recording (cross-area, for the documentation auditor):
`architecture.md` section 4 says the kill switch is set "in `system.db`" (it is `control.json`, a
departure recorded on 2026-12-09); ADR 0005 says a Project without `.agentic/` gets hygiene rules
only (the service runs the full set everywhere, consistent with the later decision of 2026-12-09);
ADR 0005 says the shim fails closed for calls that can change something (it refuses every call,
CTRL-09); `HookContext`'s comment on secrets in the container does not match `compose.yaml` (CTRL-01);
`docs/development.md` Layout calls the rules "later" (MAINT-03).

---

