# ADR 0001: Agent runtime is Claude Code

Status: accepted (2026-11-28, approved by the user at the end of P2). Proposed 2026-11-28.

**Requirement.** §15 boundary 2 (agent reasoning and tool execution); I01 of the first Project
(one provider, through one client, is the only approved AI); the user's goal of one setup for every
project on this machine.

**Decision.** Agents run inside Claude Code: interactive sessions the user drives, the subagents and
workflows they start, and headless runs (`claude -p`) the system starts. The system does not call a
model API itself.

**Alternatives.**
1. A custom orchestrator on the Claude Agent SDK or the Messages API, with its own tool layer.
2. A third-party agent framework (LangGraph, CrewAI and similar) over the API.
3. Several AI clients side by side (other coding agents).

**Trade-offs.**
- For: it is the client the first Project declared to its client's AI policy, so nothing new is
  added there; it already carries skills, agents, hooks, plugins, subagents, worktrees, permission
  modes and transcripts; the existing workflow (8 skills, 4 agents, 9 hooks) runs on it today.
- Against: the model calls of an interactive session cannot be gated one by one (the reason for
  spec 2.2); transcript and usage formats are not documented interfaces; Windows hooks start a
  process each time.

**Costs.** The existing Claude Team subscription; no API spend. Alternative 1 would need a metered
API key (new spend) and would be a new route under the first Project's client policy.

**Security and privacy.** Data stays in the client the user already uses and declared. Hooks give a
deterministic enforcement point outside the model (ADR 0005). Alternatives 2 and 3 would each be a
new provider or route to justify to the client.

**Migration.** None: this is today's runtime. Leaving it later means re-hosting skills and agents as
prompts for another runtime; the deterministic spine (ADR 0003, 0004) would carry over.

**Reason.** Lowest risk and cost, compatible with the first Project's constraints, and the spec's
remaining gap is closed by the 2.2 scope of ECON-01.

**Revisit when.** Unattended work grows enough to need per-call admission (then alternative 1 behind
a gateway the system controls); or a client authorises another provider.
