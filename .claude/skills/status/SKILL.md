---
name: status
description: One view of where the work stands - every live Claude session on this project, what it is for, what it waits on, its pull request, and the order things ship in. Use when the user asks for the status or progress of the sessions, or which session does what.
disable-model-invocation: true
---

# Status of the work

Read-only: this skill changes nothing (no rename, archive, message or push). If the user then asks
to reorganize, that is a new request.

## Gather

1. **Sessions.** `list_sessions` (the app's session tools) with `linked: true`, then without it, for
   the sessions of this project: title, state (working, needs input, idle), branch, folder, who
   started whom (`startedBy`, `nestedUnder`). Leave out sessions of other folders.
2. **Pull requests.** `gh pr list --repo <owner>/<repo> --state open --json number,title,headRefName,statusCheckRollup`
   and the last few merged ones (`--state merged --limit 5`). Match each to a session by branch.
   A session row's pull request number can point to another repository's pull request that shares
   its worktree: trust the branch, not the number.
3. **Order.** The ship order comes from the last rows of `docs/decision-log.md` and the
   roadmap's Progress (`docs/implementation-roadmap.md`): what ships next, what waits on what.
4. **What each waits on.** For a session in needs input or idle, read its last report
   (`get_session` or its latest events): the user's word, another branch, CI, or nothing.

## Report

- A table: one row per live session, numbered in ship order: title (linked), why it exists in one
  line, state, branch and pull request, what it waits on.
- The links between them in a few lines or a small text diagram: who started whom, which branch
  must land before which.
- What needs the user now, first, in one short list.
- Absolute dates, no em dash.
