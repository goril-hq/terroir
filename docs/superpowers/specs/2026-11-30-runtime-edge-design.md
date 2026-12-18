# One runtime edge: design

Date: 2026-11-30. Status: approved by the user on 2026-11-30. Size: a small change (one refactor
slice and a decision-log entry).

## Intent

The tools must not be locked to one AI provider, even while only one is used. Claude Code only runs
Claude models, so a second provider in practice means a second agent runtime. The cost of adding
one later should be one new adapter, not a rewrite of the rules.

## Goals

1. The core rules read a neutral description of a tool call, never a runtime's tool names or
   payload fields.
2. Everything specific to Claude Code (the hook payload, the answer format, the tool names, the
   transcripts) lives in one adapter.
3. New interfaces (I2 actions and plans, I4 jobs) are runtime-neutral from their first version.
4. No verdict changes: the slice is a refactor.

## Non-goals

- A second runtime adapter, or choosing which runtime would come next.
- Moving skills and agents off the Claude Code plugin format.
- Model or provider switching (row R12, I3).
- Changing the test vector format.

## Anti-goals

- Any verdict that differs from the committed code on the vectors or the replay.
- A slower hook.
- A neutral model shaped for an imagined runtime: it carries only what today's rules read.

## Constraints

- No rebuild of the running service before the shadow week ends (about 2026-12-06).
- The hardening slices touch the same rule files (`SelfProtectionRule`, `RemoteWritesRule`).
- Native AOT: no reflection-based dispatch.
- Fail closed: a payload the adapter cannot map is refused, as an unreadable payload is today.

## Approaches

| Approach | Trade-off | Decision |
|---|---|---|
| A. A written rule only | no code change; nothing checks it, today's coupling stays | rejected |
| B. The rule, and today's coupling moved to one edge | one refactor slice; the vectors prove the line between core and edge | **chosen by the user, 2026-11-30** |
| C. A second runtime adapter now | proves portability; work for a runtime nobody uses, whose hooks may not allow a guard | rejected |

## The design

**Where the coupling is today.** About 70 reads of Claude Code tool names, input fields and event
names in 12 files of `src/Apdlc.Core`: `HookPayload` (Claude Code's `tool_name`, `tool_input`, the
`mcp__` names of terminal tools), `Dispatcher` (the `hookSpecificOutput.permissionDecision` answer,
the audit's key fields), rules that test `ToolName == "PowerShell"` or `"Write"`, `"Edit"`,
`"MultiEdit"`, `"NotebookEdit"` and read `command`, `file_path`, `content`, `old_string`,
`new_string`, the kill switch's `mcp__<server>__` prefix, every rule's event names, and
`ShadowComparison`, which reads Claude Code transcripts.

Found while planning: the rules do not treat the edit tools alike (the kill switch ignores notebook
edits, the em dash and credential rules read no notebook text, the credential rule ignores the
replaced text of a multi-edit). The slice keeps each behaviour exactly and records them as known
gaps for a later rule slice.

**The neutral call.** The core gets one description of a tool call, with only what rules read today:

- its kind: a shell command (with the shell: POSIX or PowerShell), a file write or edit (path and
  new text), a file read, a tool of an integration (server name, tool name, input), or another tool
  (its name);
- the session, the working folder, the hook event, and the raw payload text (the leak detector keeps
  searching all of it).

The verdict is already neutral (`Verdict`: pass, ask or deny with reasons).

**The Claude Code adapter.** It maps the hook payload to the neutral call (a terminal MCP tool stays
a shell command, as today), writes the verdict back in Claude Code's answer format, names the
events it registers (PreToolUse, PostToolUse, SessionEnd), and reads Claude Code transcripts for
`apdlc compare` and the replay. The service's `/hook/{event}` route stays as it is and is served by
this adapter; another runtime would get its own route.

**Rules.** Every test on a Claude Code tool name becomes a test on the neutral kind. The audit
records which runtime the call came from.

**Skills and agents.** They stay Claude Code plugins. The principle that keeps them cheap to move:
the service owns state and decisions (rules, approvals, plans, jobs), skills only drive, so moving
runtime means rewriting prompts, not logic (ADR 0001, Migration).

**Decision log.** Recorded on 2026-11-30: the tools are not locked to one provider; runtime
specifics live at one edge. ADR 0001 stays accepted: it already names this migration path.

## Proof

- Every unit test and all 1,439 vectors pass with no vector edited.
- Mutations of the adapter (an edit tool left unmapped, PowerShell read as POSIX, a terminal MCP
  tool not seen as a shell) are each caught by an existing vector, or a vector is added.
- The replay of the first Project's real calls through the committed and the new code changes no
  verdict.
- The hook's measured latency does not grow.
- The private-name check and hygiene are clean.

## Timing (the designer's call)

The rule applies now: the I2 design under way takes it as a constraint (its action and plan
interfaces are plain HTTP and JSON, naming no runtime). The refactor slice comes after enforce, so
it does not mix with the enforce measurement, and before any I2 code, so I2 builds on the neutral
call.

## Left to the builder

The type names; whether the kinds are a small class hierarchy or one record with a discriminator
(both AOT-safe); where the transcript reader lives; whether the audit's runtime field is a new
column or part of the event name.
