# ADR 0005: Policy enforcement through one dispatcher, reached once per hook event

Status: accepted (2026-11-28, approved by the user at the end of P2). Proposed 2026-11-28. Revised the same day with ADR 0003 (C#, any platform) and ADR 0011
(container-first: the dispatcher answers over loopback HTTP).

**Requirement.** POL-01 (deterministic enforcement outside model reasoning, on every tool call and
external write), FR-013, SEC-02, AT-10, AT-28; UR-08 (any platform); the inventory finding that four
to six PowerShell processes start around every shell command or edit.

**Decision.** The core plugin registers one command per hook event (`PreToolUse`, `PostToolUse`,
`UserPromptSubmit`, `Stop`, `SessionStart`, `SessionEnd`, `SubagentStop`): the `curl` shim of
ADR 0011, which posts the payload to the dispatcher inside the container (or to the native fallback
on a machine without Docker). The dispatcher is part of the long-running `apdlc` service, so a
request costs no process start. Each request:
1. reads the payload as UTF-8 (BOM tolerated; the two decoding bugs of 2026-11-28 cannot recur);
2. finds the Project by walking up from the working directory to its `.agentic/`, and loads its
   policy and the packs it enables;
3. checks the kill switch and the revoked integrations first;
4. runs every rule of that event in-process, in a fixed order: forbidden (R13), approval-gated
   actions (R11 and the APPROVAL rows), hygiene (em dash, commit messages, board files),
   coordination (claims, runtime);
5. reads the state it needs (approvals, reservations, claims) directly from the databases;
6. returns one decision (deny with every reason, ask, or allow) and appends an audit event.

A Project without `.agentic/` gets the core's hygiene rules only.

**The shell a command is written for** is read from the tool (Bash, PowerShell) and the platform;
the command analysis has one parser per shell family (POSIX shells, PowerShell, cmd), each with its
own vectors.

**Transport and failure.** The shim needs nothing but `curl`, present on every supported OS. Host
paths in the payload are mapped to container paths (ADR 0011). If the dispatcher does not answer
within the timeout, the hook **fails closed** for tool calls that can change something and tells the
user to start the container. How Claude Code runs a hook command differs by OS (the shell used, how a
non-zero exit is read); an I0 spike confirms the exact command form on Windows and Linux, and on
macOS when a Mac or a runner is available.

**Alternatives.**
1. Keep one PowerShell hook per rule (today).
2. A PowerShell dispatcher loading rule modules (the first version of this ADR).
3. A native binary started per event on the host (this ADR's second version): fast, but an install
   on the metal (UR-09).

**Trade-offs.**
- For: one loopback request per event, no process start on the host; one place for input, Project
  discovery and audit; explicit rule order; runs the same on every platform.
- Against: a rule error must not silently allow, so each rule runs isolated and an error fails closed
  for R13 and R11 and is reported; everything depends on the container running, so the shim fails
  closed and `doctor` and the SessionStart hook check it.

**Costs.** None.

**Security and privacy.** Only the dispatcher decides; agent text cannot change its result. Audit
events hold references and decisions, never secrets (the leak detector is a PostToolUse rule).

**Migration.** I1: rules ported by parity (ADR 0003); on the first Project the old hooks stay
registered next to the dispatcher in shadow mode (the dispatcher logs its verdicts without enforcing)
until both agree on a week of real commands, then the old hooks are removed.

**Reason.** Same enforcement, a fraction of the cost, any platform.

**Revisit when.** A rule needs a capability the hook payload does not carry, or Claude Code offers an
in-process extension point.
