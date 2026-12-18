# Performance and Maintainability Assessment

Part of the technical audit of 2026-12-16 (HEAD 5cf217d, v0.3.0). Index and method: [README](README.md). Drafted by the architecture reviewer and checked as stated in the README; severities are final in [04-detailed-findings.md](04-detailed-findings.md).


## 3.1 Performance: what is measured

The project measures well for its stage: a replay gate over tens of thousands of real calls per
release with p99 between 12 and 44 ms (roadmap entries), and unit budgets for 1 MB command shapes
(2 s for the rules, 50 to 300 ms for specific shapes) that caught real quadratic paths. The per-match
regex timeout (200 ms) turns catastrophic backtracking into a fail-closed deny.

## 3.2 Confirmed problems (by reading)

- PERF-01: per-rule re-materialization of the command string defeats the identity-keyed caches; the
  git-call reading and quote maps can run once per rule rather than once per call.
- PERF-02: unbounded regex cache fed by patterns built from command text.
- PERF-03: the autonomy policy file is read and parsed per row lookup.
- CTRL-08: no body limit and no server-side deadline.

## 3.3 Potential bottlenecks (to measure)

- The audit sink's process-wide lock plus open, append and close per call, on Windows with an
  antivirus scanner in the path.
- Static single-slot caches thrashing when several sessions call at once.
- Per-call file system probes: Project lookup walks every ancestor folder (`File.Exists` per level),
  project-access enumerates registered roots twice, repository scope reads `.git` and its config,
  git configuration includes are followed, claims and the legacy claims folder are read per resource.
  Each is small; their sum per call is unknown.
- Regex interpretation of long constant patterns (PERF-05, only if measurement points there).

## 3.4 Areas needing measurement

The two stalls of 82 s and 41 s in the v0.3.0 gate are the most important unexplained data point: in
production either would be a refused call. The service records nothing that would explain them.
Proposed metrics (PERF-04): latency p50, p95, p99 and max per event and tool; per-rule share of time;
counts of regex timeouts, rule exceptions and effect failures; request body size distribution;
in-flight requests; working set and regex cache size; time to first answer after a restart. Recorded
in the audit line (elapsed) and exposed as counters on `/health`, so the replay and the live shadow
read can both use them.

## 3.5 Maintainability and technical debt

- Size and shape: `RemoteWriteAnalyzer` (3,096 lines, one class), `RemoteWritesRule.cs` (eight types),
  `GitRunConfig` (820), `ShellWrites` (791), `Program.cs` (1,049), `Service.cs` (984). Pure moves would
  help review without behaviour risk (ARCH-02, ARCH-06, MAINT-02).
- Port-by-parity idiom: `Ps.Match` and friends mirror PowerShell operators (case rules included).
  Deliberate and documented in `Ps.cs`; it raises the onboarding cost for a C# reader (MAINT-03).
- Transitional mechanisms that are now load-bearing: the approval marker, the legacy claims folder,
  `APDLC_PACKS` as default, JSON stores, with exit conditions scattered (MAINT-01).
- Hidden dependencies: the analyzer's state order (ARCH-02); pack knowledge outside the pack record
  (ARCH-03); three tool tables (ARCH-04).
- Ease of adding a rule: one class implementing `IRule`, one line in `ServiceRules.Build`, vectors.
  Good. Adding a pack: more places than it should be (ARCH-03).
- Upgrade risk: .NET 11 SDK roll-forward and unlocked packages (MAINT-04); native AOT constraints are
  respected (hand parsing, source-generated JSON contexts, `LibraryImport`).
- Install scripts: three parallel implementations, covered by a CI install job (MAINT-05, skimmed).

## 3.6 Recommended order (opinion)

1. Before retiring the old hooks: CTRL-01 (secret source), CTRL-02 (recursion bound), CTRL-03
   (kill-switch read), CTRL-04 (validate targets). All small.
2. Before or with enforce: CTRL-05 (audit fields and counters), CTRL-06 (per-Project mode), PERF-01
   and PERF-02 (small, measurable).
3. With the runtime-edge refactor: ARCH-04, PERF-01's second half, the start of ARCH-01 (differential
   test).
4. Before I2 code: ARCH-06 and MAINT-02 (moves), CTRL-10 (backup through SQLite), MAINT-01 (sunset
   table).

None of these is a rewrite; each is a slice with vectors or a pure move.

---

