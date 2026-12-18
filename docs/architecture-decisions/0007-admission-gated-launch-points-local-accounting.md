# ADR 0007: Admission at the system's launch points, usage by local accounting

Status: accepted (2026-11-28, approved by the user at the end of P2). Proposed 2026-11-28.

**Requirement.** §13 (ECON-01 to ECON-14) as scoped in spec 2.2; FR-023 to FR-027; AT-15 to AT-27;
J01 of the first Project (Team subscription, Max 5x tier, extra usage on, unattended runs not
confirmed).

**Decision.**
- **Launch points the system controls**, each admitted by `apdlc admit` before it starts and
  released with its actual usage after:
  1. the `Agent` (subagent) and `Workflow` tools, gated by the PreToolUse dispatcher;
  2. headless runs, started only through `apdlc run`, inside the container with only their job's
     mounts (ADR 0011; the system has no other way to start one);
  3. scheduled work, which does not exist until the user confirms J01 and the controller passes
     its acceptance tests (§1.1).
- **Usage source**: the pinned `ccusage` binary in the image (`--offline`, telemetry off) reads
  Claude Code's local transcripts, mounted read-only into the container (ADR 0011); `apdlc` imports its JSON output into `UsageRecord`s, attributed to the job and
  run IDs the system put in each launch. Interactive sessions are imported the same way and count
  against the budget states (spec 2.2), unattributed or attributed to the job of their worktree.
- **Resources** (ECON-04): the 5-hour window, the weekly window, money (overage), and local compute
  (writer sessions, builds, free disk). Unknown limits stay `unknown` with a conservative
  configured limit, or the resource is `Exhausted` for unattended work (ECON-05).
- **Reservation**: the agent contract's budget per invocation plus 50 % (ECON-07), in one SQLite
  transaction across every resource the operation uses (ECON-08).

**Alternatives.**
1. A gateway holding an API key in front of every call (the spec's original reading): needs a
   metered key and cannot see interactive use of the subscription.
2. No controller, warnings only.
3. Parse transcripts directly instead of ccusage.

**Trade-offs.**
- For: everything the system starts is gated; interactive use is visible and tightens the budget
  states; no new spend or provider.
- Against: quota limits of the plan are not published, so capacity is conservative local
  accounting; ccusage follows an undocumented format (as would alternative 3, without a community
  maintaining it).

**Costs.** None. Overage stays at zero without the user's word (J04 proposal of the first Project).

**Security and privacy.** Usage records keep counts, model, times and IDs, never prompt content
(§13.9). ccusage runs offline with telemetry off.

**Migration.** Increment I3. The admit call starts in "record only" mode for one week to calibrate
estimates, then enforces.

**Reason.** The strongest control available on a subscription client, honest about what it cannot
see.

**Revisit when.** The plan publishes usage and limits through an endpoint, or the system moves to
a metered API (then alternative 1).
