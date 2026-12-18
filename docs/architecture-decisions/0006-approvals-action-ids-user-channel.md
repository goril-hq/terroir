# ADR 0006: Approvals are action IDs approved through a channel only the user can write to

Status: accepted (2026-11-28, approved by the user at the end of P2). Proposed 2026-11-28.

**Requirement.** §6.4.3 (an approval refers to the action by its ID, comes from an authorised
approver through the configured channel, and is recorded as an `Approval` entity), SEC-02 and AT-28
(approval text inside ingested content is never valid), H05 and H07 of the first Project.

**Decision.**
1. Every action at level APPROVAL gets an ID when the system proposes it, for example
   `A-20261128-007`, recorded with its exact payload (the command, the sheet, the pull request).
2. Two approval channels, both written only by the user:
   - **chat**: a `UserPromptSubmit` hook records a user message that contains `approve A-...`
     (or `refuse A-...`). Only the user's own prompt reaches that hook, never tool output, files or
     web content;
   - **control tower**: an Approve button on the action, on the local page, protected by a
     per-session token so another web page cannot click it.
3. The dispatcher lets the gated command through only if a valid, unused `Approval` exists for that
   action ID and the command matches the recorded payload. An approval is single use and expires
   with the session.
4. The existing marker `CLAUDE_REMOTE_WRITE_OK=1` stays accepted during the migration, recorded as a
   legacy approval, and is removed once this works.

**Alternatives.**
1. Keep the marker on the command (today): it proves nothing, since the model adds it.
2. Approvals as board comments or mails: slower, and outside the first Project's channel (H07).
3. Claude Code's own permission prompt as the approval.

**Trade-offs.**
- For: machine-verifiable; immune to injected approval text; one approval per exact action.
- Against: the user types or clicks an ID instead of saying "yes". The tower and the wrap-up
  buttons of the desktop app make that one click.
- Alternative 3 is user-only too, but leaves no record tied to an action ID and is easily
  approved by habit.

**Costs.** None.

**Security and privacy.** Approvals are stored in the Project database with the approver, channel,
time and action ID. Silence never approves (H08).

**Migration.** Increment I2; the marker path is retired after the first Project has used the new
path for one sprint without a false block.

**Reason.** It turns the user's existing rule ("nothing leaves this PC without my word") into
something the system can prove.

**Revisit when.** A second approver is added (H05), or the desktop app offers a native approval
record.
