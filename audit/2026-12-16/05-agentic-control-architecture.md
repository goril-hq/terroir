# Agentic Control Architecture Assessment

Part of the technical audit of 2026-12-16 (HEAD 5cf217d, v0.3.0). Index and method: [README](README.md). Drafted by the architecture reviewer and checked as stated in the README; severities are final in [04-detailed-findings.md](04-detailed-findings.md).


## 2.1 Summary

Decision and execution are separated well: rules judge, the dispatcher combines and records, the
shim only transports, and Claude Code executes. Fail-closed is applied consistently at the transport
(any shim failure exits 2), at rule errors (SEC-17 in `Dispatcher.Evaluate`), and at audit failure
when enforcing. The control authority split (tightening open to local callers, loosening only
elevated, full views behind the nonce door) is coherent with the hardening design. The weak points
are at the edges of state: a detection control whose data source did not move with the deployment
(CTRL-01), a parser recursion that can take the whole service down (CTRL-02), kill-switch state
handling with fail-open windows (CTRL-03), unvalidated control targets (CTRL-04), and an audit that
records decisions but not enough to explain them (CTRL-05).

## 2.2 Execution path, traced

1. Claude Code runs `plugins/apdlc-core/hooks/send.sh <event>` (PreToolUse, PostToolUse, SessionEnd;
   `hooks.json`, timeout 10 s).
2. The shim chooses the socket (when `APDLC_SOCKET` is set or a `service.json` exists) or loopback TCP,
   never falls back from a chosen socket to TCP, and posts with `curl --connect-timeout 1 --max-time 5`.
   Any failure exits 2 (blocks). Fact.
3. `Service.Build` (`src/Apdlc.Cli/Service.cs:212-247`): a middleware refuses browser-shaped TCP
   requests; `POST /hook/{event}` reads the body, parses `HookPayload` (400 on bad JSON, so the shim
   blocks), skips Project lookup when the cwd is inside a registered root the service cannot read,
   finds the Project (`ProjectLocator`, nearest `.agentic/project.json`, cached by file time; an
   exception is a 500 when enforcing, ignored in shadow), builds `HookContext`, calls
   `dispatcher.Answer(context, mode)`.
4. `Dispatcher.Evaluate` runs every rule registered for the event in `ServiceRules.Build` order
   (kill switch, project access, self-protection, tools, remote writes, autonomy, destructive local,
   egress, core hygiene rules, write-once, commit-forbidden, claims). A thrown rule yields deny when
   the rule is fail-closed or the call can change something, otherwise none. Deny beats ask beats
   none. Effects (claims) run only when the decision is none.
5. `Answer` appends an audit line (hashes and decisions only). In shadow mode only rules marked
   `IEnforcedInShadow` (the kill switch) act; otherwise the answer is `{}`. In enforce mode the
   Claude Code JSON (`permissionDecision` ask or deny, or `decision: block` for PostToolUse).
6. There is no in-process fallback in the CLI: every hook decision is the service's. Fact (no `hook`
   command in `Program.cs`; the managed-hooks decision of 2026-12-09 names `apdlc hook`, not built).

## 2.3 Separation of decision and execution

Good. Rules do not write while judging (enforced by the effects mechanism, not by the type system).
The service never executes tool calls; it answers. Remote writes by the service (the wall's executor)
are I2 and not built. Opinion: keep the effects pattern as the only write path from rules when I2
adds approval records.

## 2.4 Control authority boundaries

- Kill switch: checked first, acts in shadow too, refuses everything but proven reads, refuses a
  session's attempt to lift it or edit the control files (`KillSwitchRule.cs:48-55`). Loosening is
  only by the user's own command; on a service install it needs elevation (file permissions).
  Weak points: CTRL-03, CTRL-04.
- Autonomy policy: rows R2, R3, R7, R8, R9, R10, R11 read from `.agentic/autonomy-policy.json` with
  per-row defaults when absent or unreadable (`MatrixRows.Level`). R8 at FORBIDDEN denies with no
  route. The policy file lives in the Project, writable by the user's account; the wall design pins
  it in the service (decision log 2026-12-09), not built: expected at this stage.
- Approvals: today only the model-written marker turns a deny into an ask that the user answers in
  Claude Code's own prompt (`RemoteWritesRule.LegacyMarker`, ADR 0006 interim). Action IDs and
  presence are I2. MAINT-01 asks for an explicit exit condition for the marker.
- Nonce door: tier-3 reads (`audit.read`, `access.check`, `control.read`) require a file only an
  elevated process can write, claimed by atomic rename, checked for owner, links and permissions, used
  once (`NonceDoor.cs`, read in part). It exists only in the service install. Sound design for its
  purpose; deeper review belongs to the security auditor.

## 2.5 State ownership and persistence

| State | Where | Writer | Reader | Notes |
|---|---|---|---|---|
| Audit | `<data root>/audit/audit-YYYY-MM-DD.jsonl` | service (static lock, append) | `/audit` via door, `apdlc compare` | no version, Project or latency (CTRL-05) |
| Kill and revocations | `<data root>/control.json`, `control-log.jsonl` | service (tighten), CLI (loosen, or all on a local install) | every PreToolUse (file-time cache) | CTRL-03, CTRL-04 |
| Claims | `<data root>/claims/<project>/<resource>.json`; legacy folder in the Project read-only | service effects | ClaimsRule | CTRL-07 |
| Project config | `.agentic/project.json` in each Project | the user (and sessions, guarded) | service, cached by file time | |
| Autonomy policy | `.agentic/autonomy-policy.json` | the user | service, uncached | PERF-03 |
| Service settings | `service.json` in the install's config folder | install scripts (elevated) | service at start | registered Projects need a restart |

The departure from ADR 0004 (JSON files instead of SQLite) is recorded (decision log 2026-12-09) and
acceptable for I1. Backups zip the live folder (CTRL-10), which must change before SQLite.

## 2.6 Concurrency

Kestrel serves hook calls in parallel (one session can issue parallel tool calls; several sessions
share one service). Per-call objects (`HookContext`, the analyzer) are not shared. Shared mutable
state: the control cache (unsynchronized, CTRL-03), the claim files (check-then-act, CTRL-07), the
static single-slot caches (thread-safe by reference swap, but thrash under load, PERF-01), the audit
file (serialized by a process lock). Cross-process writers of `control.json` have no lock (CTRL-03).
There are no tests that exercise concurrent calls (grep of the test sources for `Parallel`,
`Task.WhenAll`: none); cross-area for the test auditor.

## 2.7 Failure handling

| Failure | Behaviour | Fail closed? |
|---|---|---|
| Service down, socket missing, timeout over 5 s | shim exits 2 | yes, for every call, reads included (CTRL-09) |
| Unreadable payload | HTTP 400, shim exits 2 | yes |
| Broken `project.json` | enforce: HTTP 500 (blocks); shadow: judged without Project | yes when enforcing |
| Registered Project unreadable by the service | `core.project-access` denies changes, reads pass | yes |
| A rule throws (regex timeout included) | deny for fail-closed rules and for calls that can change something | yes |
| Audit write fails | enforce: deny calls that can change something; shadow: pass | yes when enforcing |
| Effect (claim write) fails | swallowed, no trace | not a decision; unobservable (CTRL-05) |
| Control file unreadable (IOException) | last cached state, or none (kill off) | no, in a narrow window (CTRL-03) |
| Control file corrupt (JSON) | kill-switch rule throws, fail-closed: every call denied | yes |
| Stack overflow in the parser | process ends; restart by service manager | yes, but takes every session down (CTRL-02) |
| Very large or slow payload | curl gives up at 5 s (blocked); service keeps computing | yes, at a resource cost (CTRL-08) |

## 2.8 Determinism, auditability, observability

Rules are deterministic given the payload, the file system and the clock (claims TTL). The audit keeps
hashes so a call can be paired with its transcript without storing content; this is a good privacy
design. What it lacks to explain a decision: the binary version, the Project id, whether a deny came
from a rule error, and latency (CTRL-05). The service has no logging besides the door, and `/health`
exposes no counters. The replay tool (`tools/replay`) and `apdlc compare` provide offline
traceability; the roadmap shows they are used rigorously at each release.

## 2.9 Against what this stage requires

Expected now and present: fail-closed transport, shadow mode with comparison, kill switch and
revocation, audit events, Project loading, ported rules with vectors, hardening tiers. Expected now
and missing or weak: the leak detector's data source (CTRL-01, blocks retiring the old hooks), a
bound on parser recursion (CTRL-02), per-Project enforcement (CTRL-06, useful for the next step).
Target and correctly absent: SQLite stores, approval records, admission, tower, executor.

---

