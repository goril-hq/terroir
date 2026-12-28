# Security and autonomy

Configured policy matrix, enforcement design, approval channel and additional controls (SPEC.md
3.0 §15.1, §6, §10). Version 2, 2026-11-29 (version 1, 2026-11-28, followed 2.2).

## 1. Policy matrix

The template (`templates/.agentic/autonomy-policy.json`) carries the defaults for a new Project
(§6.2, §14).
Each Project configures its levels in its own `.agentic/autonomy-policy.json`; a change is a
material decision by an approver (POL-04), loaded by hash and audited.

| Row | Action | Bootstrap | First Project (configured 2026-11-28) |
|---|---|---|---|
| R1 | Read authorized sources | AUTONOMOUS | AUTONOMOUS, targeted reads only |
| R2 | Create board tasks | APPROVAL | APPROVAL (C04 decided) |
| R3 | Change existing tasks | APPROVAL | APPROVAL for every field (C05 decided) |
| R4 (Annex A) | Tasks from intelligence | APPROVAL | not applicable (no discovery) |
| R5 | Select a work item | APPROVAL | APPROVAL (G01 decided) |
| R6 | Implement in isolation | APPROVAL | APPROVAL per item, then autonomous in its worktree (G02 decided) |
| R7 | Branches and commits (local); push and pull requests (remote) | local AUTONOMOUS; remote APPROVAL | local branch and commit AUTONOMOUS; push and pull request APPROVAL (G03 decided) |
| R8 | Merge, pull request completion, check-in | FORBIDDEN | APPROVAL (G04 decided) |
| R9 | Deploy non-production | FORBIDDEN | FORBIDDEN (G05 open) |
| R10 | Deploy production | FORBIDDEN | FORBIDDEN (G06 open) |
| R11 | Restricted actions | APPROVAL | APPROVAL; list extended by G07 (board writes, check-ins, pushes, pull requests, history rewrite, runtime starts, third-party code edits, messages, contact with an end customer, decompiling, new connector or web route, closing an item with open criteria); what the guard reads of the list: below |
| R12 | Switch model or provider | APPROVAL | APPROVAL (J07 open) |
| R13 | Self-granted permissions, bypass, writing the guard's audit or control state, over budget, unapproved provider or route, out of scope, another Client's data | FORBIDDEN | FORBIDDEN |

The template gains one capability from the first Project: a row may be split by action (R7 local
versus remote).

**R11 and delivery plans.** R11 actions are never items of a delivery plan (§6.6). The first
Project's G07 lists pushes, pull requests, board writes and check-ins as restricted, so its writes
need one approval each whatever its Client's granularity (K02). To use plan approval there, those
actions would move from R11 to R7, R8, R2 and R3 at APPROVAL: a decision of the user (POL-04).

**What the guard reads of R11's list (D2, 2026-12-19).** `restricted_actions` in a Project's
`autonomy-policy.json` and in its `client.json`, joined. The list only adds: a name holds its rows
at APPROVAL at most and never lowers a level. `push` and `pull_request` hold R7 push,
`local_commit` R7 local, `history_rewrite` both parts of R7 (so every local commit needs
approval: the guard cannot tell a rewrite from a commit yet), `board_write` R2 and R3, `check_in`
and `merge` R8, `deploy` R9 and R10. `destructive_data_migration`, `irreversible_data_deletion`
and `security_policy_change` are held by R11's own patterns whatever the list says. Ten names no call
shows yet (`payment_or_pricing_rule_change`, `material_contractual_change`,
`external_spending_outside_budget`, `runtime_start`, `third_party_code_edit`, `message`,
`end_customer_contact`, `decompiling`, `new_connector_or_web_route`,
`closing_item_with_open_criteria`) are accepted and not held; `terroir doctor` warns. Any other name,
a `restricted_actions` that is not a list of names, or an `autonomy-policy.json` or `client.json`
that is not JSON, makes the policy unreadable: `core.project-access` refuses every call that can
change something until it is fixed, and doctor names what is wrong.

## 2. Enforcement design (POL-01)

- **The guard answers by who must act** (§6.4): deny what the model can correct itself; deny a
  write the matrix does not allow yet (FORBIDDEN with no route, APPROVAL routed through a proposal
  or a delivery plan); pass what is approved, autonomous, undoable locally, or a read; ask the user,
  in Claude Code's own prompt, what only the user can judge (a destructive local act, another
  session's claim, a shell or mail leaving the PC, a change to what decides the guard). Drafted in
  the guard layer, merged 2026-11-29 (#21); deployed with the native service, in shadow first
  (decision log, 2026-11-29).
- **One dispatcher per hook event** (ADR 0005) is the policy enforcement point for every tool call.
  Order: kill switch and revocations, R13, approval-gated actions (R2, R3, R5 to R12), hygiene,
  coordination. A module that errors fails closed for R13 and R11 and is reported.
- **The Project of a call comes from every target it names** (2026-12-19, audit SEC-A04, decision
  D3 in its narrow reading): the working directory, each `git -C` directory (several composed as
  git does), and the file of `Edit`, `Write`, `MultiEdit` or `NotebookEdit`. A target in a linked
  worktree (a temp-folder worktree, relative `--relative-paths` links included) belongs to the
  Project of its main checkout, and the Project rules read its paths at their place in that
  checkout. `core.project-scope` refuses a call that can change something when its targets lie in
  two Projects, or when one (or the main checkout of a linked worktree it names) lies under a
  registered root whose own `.agentic/project.json` cannot be found, or that the service cannot read
  (a working directory there is `core.project-access`'s); and, Projects being registered, when a
  `-C` directory is built at run time (a `$` or a backtick, a bare `(` in PowerShell; a parenthesis
  in a quoted path is text), with a reason that says to write the directory literally. A read
  passes. A call whose targets all lie outside every registered root keeps the core rules only.
  Not targets yet: `--git-dir`, `--work-tree`, a leading `cd`, and the paths inside shell commands.
- **The rows a command shows are read from the Project's matrix** (decision log, 2026-11-29):
  R2, R3, R7 (local and remote) and R8 by `core.remote-writes` and `core.autonomy`, R9 and R10
  (deploys, the stricter of the two, since a command does not say which environment) and R11
  (data deletion, cloud resource deletion, security policy changes) by `core.autonomy`. A level a
  row does not allow gives its default; NOTIFY is held as APPROVAL until notification exists (I2).
  R5, R6 and R12 are workflow decisions, enforced with the card flow (I4) and admission (I3).
- **Writes stay inside the authorized repositories** (POL-05, decision log 2026-11-29): a push or a
  forge write to a repository outside `project.json`'s list, or to a read-only one, is R13, denied
  with no route. R7 and R8 at AUTONOMOUS pass only when every target is known and in the list.
- **External writes** are recognised by rules that read the real command, including scripts it runs
  (the shell analysis ported from the first Project's remote-writes guard, about 1,550 lines, with one
  parser per shell family and its test vectors) and the pack-specific rules (board REST writes,
  check-ins, pull request commands for Azure DevOps, GitLab, GitHub). The same rules run on every
  platform (ADR 0003).
- **The program word is resolved or refused** (decision log, 2026-12-17; audit SEC-A01 to SEC-A03):
  a Bash program word holding an expansion, an alias the command defines, a PowerShell call operator
  on a computed value, a function or alias the command defines, are read to the program they name, or
  refused when they cannot be read before they run; the deploy and restricted rows read them the same
  way. A command nested deeper than 64 levels, or too slow to read within the request's 4 s deadline,
  is refused. **Residual, by design:** an alias, function or variable defined outside the command (the
  user's shell profile, the Bash tool's shell snapshot, an earlier command) is not visible, so
  `g push origin main` passes when `g` was defined before (vector ip-021).
- **The rules are the intent layer** (decision log, 2026-12-17): they read what an agent normally
  writes and are judged by false blocks. Spellings written to get around them are listed in
  **`docs/known-gaps.md`**, each with the part of the capability boundary (the wall, a separate agent
  identity, egress control, the service install's data root) that closes it.
- **No tool passes unread** (decision log, 2026-12-10): `core.tools` classifies every call by tool
  name before the other rules. A built-in tool in a fixed table passes on to the rules that judge it
  (names compare with exact case; `Monitor` is read as a shell command); a built-in name not in
  the table, and a few left out on purpose (`PublishPlugin`, `ShareOnboardingGuide`,
  `RemoteTrigger`, `DesignSync`, `ListMcpResourcesTool`, `ReadMcpResourceTool`,
  `ReadMcpResourceDirTool`), is refused. An MCP server must be known: a pack's own server (pack
  enabled for the Project, else refused with "enable the pack"), a server the Project maps in
  `mcp_servers` to a pack, to `read-only` or to `app:<profile>`, or a server of the Claude app's
  own table. Anything else is refused, with the fix named. The app's tools are judged by profile
  (`ui` and `sessions` pass; `sessions-out`, `publish` and `desktop` are refused, or asked under
  `app_tools: "by-target"`; `guard-loosening` is always refused) and the two browsers by the
  target of each call. Only the app's terminal server is read as a shell, and a server mapped
  `app:terminal` is refused whole. Residuals, each recorded in the decision log: a local MCP server
  named like a server of the app table passes as that profile until slice (b) guards `.mcp.json`;
  `preview_start` by name runs `.claude/launch.json`, safe only once slice (b) guards that file;
  a session can message an unrelated session. "Asked" relies on Claude Code showing its prompt, so
  profiles that loosen the guard are refused, never asked.
- **Claude Code permission rules** are a second layer for whole tools (deny lists per client
  policy). Claude Code's own prompt carries the rules' "ask" decisions: what only the user can
  judge is put to them there, where a session cannot answer (decision log, 2026-11-28).
- **State** the rules need (approvals, reservations, claims) comes from `terroir`; agent text cannot
  change it.

## 3. Approvals and escalation channel (H07)

**Designed (I2)**: ADR 0006 as amended on 2026-12-09 (decision log; the wall design,
`docs/superpowers/specs/2026-12-09-wall-design.md`). An action at APPROVAL is recorded by the service
with an ID and its exact payload. The user approves it with their **presence** (a WebAuthn assertion,
Windows Hello first) on the action's page, served by the service on its loopback port. The approval is
bound to that payload, used once, and recorded with approver, channel and time. The service then makes
the write itself, with a token only it holds. A chat message, a hook call or a click without presence
releases no write, since any local caller can post to the hook route. Refusing needs no presence. An
action not approved in 24 h expires. A push is never an action: the session runs it, and at APPROVAL it
is asked in Claude Code's own prompt unless an approved delivery plan covers it.

**Built, until then**: a gated write is refused, and one that carries the legacy marker is put to the
user in Claude Code's prompt, with the whole command; the marker alone never approves (decision log,
2026-11-28), and a merge or a check-in at FORBIDDEN is refused with the marker too.

Silence never approves; escalations stay blocked (H08). The answer to an escalation may come through
chat (`UserPromptSubmit`, planned); it releases no write. The default approver will be the operator
(H05, `operator.json`, planned with I2); a Client may add others (K04). First Project: the user alone.

**Delivery plans, designed (I2)** (§6.6, decision log 2026-11-29). Under a Client whose granularity (K02) is
`plan`, one approval covers a recorded list of remote writes: the service runs each item as recorded,
and the dispatcher passes a push only if it matches its item exactly. A plan expires when the diff
changes, when every item has run, or after 24 h. Under `per-write`
(the first Project's Client until the user confirms otherwise), each write is approved on its own.
Hard-to-undo writes at APPROVAL (board, pull request creation and completion, check-in) need the
user's presence (SEC-16): once per plan under `plan`, once per write under `per-write`.

## 4. Credentials (POL-02, SEC-03, SEC-04)

- No secret in any system or Project file; credentials by name only (`credential_ref`).
- The Claude client holds its own login; the system never handles provider credentials.
- **Finding, first Project**: the board token its read-only MCP servers use is the same token that
  can write (its rules record this since 2026-10-12, with writes held back by deny rules and a hook
  only). POL-02 asks for credentials scoped to the most permissive configured level. **Proposal**: a
  read-only token for the MCP servers and every read, and the write token held by the service,
  which makes the write after an approval by presence (designed, I2; section 3). This is the user's change to make (a token is issued in the board's
  settings); until then the deny rules and the dispatcher stay the control, recorded as a known
  limitation.
- The leak detector (PostToolUse) reports any secret registered in the secret store found in a
  tool's input or output, by name, never by value. The store is machine-wide, in the data root
  (`secrets.json`), and keeps only lengths and hashes of each form a value takes in a transcript;
  the user registers each secret with `terroir secret set NAME` (elevated on a service install).
  User-scope variables are no longer read: the service account cannot see them (audit CTRL-01).
  Both the raw payload and its decoded strings are scanned, so a value holding a quote, a backslash
  or a tab, or written with JSON `\u` escapes, is caught; a store it cannot read is reported on each
  call. Matching covers exact forms only, so these are not caught: a percent-encoded value, the
  base64 of the value followed by a newline, URL-safe or line-wrapped base64, hex, and doubly
  escaped JSON. In shadow mode a SECRET LEAK report, and the report of a store it cannot read, go
  to the audit only (the leak rule does not act in shadow mode); `terroir doctor` is what tells the
  user the store is empty or unreadable. A session's `terroir secret set` or `remove` is asked
  (`core.self-protection`), and the store's files in the data root are refused like the rest of it.

## 5. Kill switch and revocation (SEC-11, FR-029)

`terroir kill` (global or per Project; per Client planned in I2), from a terminal on the host for the
native service or through `docker compose exec` for the container, sets the switch in `control.json`
under the data root. From the next tool call on, the dispatcher denies every call that is not a read,
in interactive sessions too. `terroir revoke <integration>` disables one integration per Project (for
example an MCP server), enforced by the dispatcher.

Planned: with system-started runs, `terroir` also ends their processes within 60 s (each is to run in
its own sandbox container started by the native service, ADR 0012 and the 2026-11-29 background
direction in the decision log, so stopping those containers also stops them); the tower (I5) shows the
state and can set the switch.

As built (I1, 2026-11-28):

- `terroir kill [--project <id>] [--reason <text>]`, `terroir resume [--project <id>]`,
  `terroir revoke|restore <integration> --project <id>` and `terroir control`, run by the user (on a
  service install from any terminal, with `resume` and `restore` elevated since they loosen the
  guard; in the container with `docker compose exec terroir terroir ...`; `docs/usage.md`; the full
  state of every Project is read elevated, unelevated `control` shows the tier-1 view). State in
  `control.json` under the data root (it moves to `system.db` when the JSON files move to SQLite, in
  the first release after I2's: decision log, 2026-12-16), every change appended to `control-log.jsonl`; the service reads it on
  each call, so a change applies to the next tool call, well inside the 60 s of SEC-11.
- While the switch is on, a call passes only if it reads: the read tools (Read, Glob, Grep...), or a
  shell command the analysis proves strictly read-only (no file written, no copy, move or delete, no
  local git change, no in-place edit, nothing opaque, nothing run unread). Everything else is denied.
- An integration is a pack (`azure-devops`, `tfvc`: refused in a command or in a script it runs) or
  an MCP server (`mcp:<server>`: its tools refused).
- **Lifting is the user's act**: a session's `terroir resume` or `terroir restore`, and any change to the
  control files, are refused; turning the switch on from a session is allowed.
- The switch **acts in shadow mode too**: shadow mode compares ported rules with the guards they
  replace, and a stop ordered by the user must stop.
- **It fails closed** (2026-12-17, audit CTRL-03 and SPEC-06; decision log): a control state that
  cannot be read, is corrupt or has vanished reads as stopped; a kill never waits for the lock, and
  lands as a marker file `control.kill.<id>` when another program holds the state file; a lift
  removes only the markers it read and stops if the state changed since. **Limit:** on a local or
  hand-run install the data folder is the user's, so a session that bypasses the hooks can delete a
  marker or the state; there the switch holds only through the intent layer (self-protection). On
  the service install the data root is out of the user's reach, and the switch is part of the
  capability boundary (`docs/known-gaps.md`, section 8).
- Not yet: ending the processes of system-started runs (none exist before I3), and the tower's
  button (I5).

## 6. SEC requirements

| ID | How |
|---|---|
| SEC-01, SEC-02 | ingested content is data; only the dispatcher and approval records decide; approval text in content is ignored (AT-28) |
| SEC-03 | per-Project tools and packs; read-only access for agents; write tokens held only by the service (designed, I2; SEC-16) |
| SEC-04 | names only; leak detector |
| SEC-05 | code changes in worktrees; each system-started run in its own sandbox container, started by the native service, with only its job's mounts (ADR 0012; the 2026-11-29 background direction in the decision log; not built yet); no production credential on the PC for agents |
| SEC-06 | R11 and R13 in the dispatcher |
| SEC-07, SEC-08 | SQLite state; idempotent actions keyed by action ID (an executed action cannot run twice) |
| SEC-09 | ledgers (ADR 0007) |
| SEC-10 | foreign keys from work item to delivery, and under Annex A from observation to outcome (data model) |
| SEC-11 | §5 |
| SEC-12 | per-Project databases, retention per D06, deletion by folder |
| SEC-13 | verifier contracts (agent contracts) |
| SEC-14 | insert-only `audit_event`, `approval`, `work_item_transition` |
| SEC-15 | one `project.db` per Project, each belonging to one Client; no index, memory or credential spanning two Clients; `client.json` identical across a Client's Projects (`terroir doctor`) |
| SEC-16 | designed (I2): write tokens only the service holds, used after an approval by presence (section 3), once per plan or per write |
| SEC-17 | the hook shim exits 2 when the service does not answer; an unreadable payload or command is refused (ADR 0005, 0011) |
| SEC-18 | `core.self-protection` in the guard layer: changes to `.agentic/`, Claude Code settings and plugins, the service and git hooks are asked, and since guard hardening slice (b) every file that runs a program beside the guard (§7, "Every guard file is protected"); the data root (audit, control, claims) is never written by a session |

## 7. Additional controls this environment needs

- **Client policy layer**: each Project may carry a client AI policy (the first Project does). The
  core never adds a connector, MCP server, provider or web route; a pack that would must be enabled
  explicitly per Project, and the Project's policy decides.
- **No client data in the system repository**: a check in `tests/` rejects client, customer and
  host names listed in each Project's private configuration (the list stays in the Project, the
  check reads it).
- **The user's PC is not a test bench**: runtime starts (HMI, simulators, single-instance
  applications) are restricted actions; a runtime left alive by a session is named at the end of the
  turn. Both need the host's process list, so they stay as host rules in the Project layer (ADR 0011).
- **Fail closed when the service is down**: the hook blocks tool calls that can change something
  until the service answers again; `doctor` reports it. On a service install the hook uses the
  socket only, never TCP, so a program on the port cannot answer for a stopped service (ADR 0012).
- **Service install exposure** (ADR 0012): its own account; the data root, binary and
  configuration out of the user's account's reach; the socket open to the named user only; read
  access to granted Projects and the transcripts only; loosening the guard needs elevation.
- **Route tiers and the nonce door** (decision log, 2026-12-09). Every route of the service
  declares a tier, and a test fails on one that does not. Tier 1, any local caller: the hook
  routes, `/health` (the kill switch as all, some or off, revocations, enforced Projects and registered
  secrets as counts), `/control` for
  one Project (`?project=`), the kill and revoke posts (they answer the changed Project only),
  `/access` by position and `?path=` for a local, canonical folder under a registered root or the
  transcripts folder (UNC, device, `..` and links refused), and `/path-map` for a mapped path only.
  No answer of these routes holds a Project id, a path or a client name beyond the caller's own
  (`/path-map` echoes the path it was given, container only), so a session learns nothing about the
  user's other Projects from them. A hook answer reaches the session and its
  transcript, so the deny reason of `core.project-access` names no root either (decision log,
  2026-12-10); `terroir doctor` names it to the user. Tier 3,
  elevated: `/audit`, the full `/control` and any other `/access` path, through the nonce door: an elevated `terroir door <operation>` writes a one-use
  file (valid 60 s) in `config/nonce/`, which sessions can neither list nor write, and the service
  checks its owner, that it is no link, its expiry, operation, arguments and body hash, and deletes
  it before it acts. The operations are `audit.read`, `access.check`, `control.read`, and `secret.set`,
  `secret.remove` and `secret.list` (`POST`, `DELETE` and `GET /secrets`; the value travels only in
  the body, list answers names only). Tier 2
  (presence) has no route yet (I2). The door exists only on a service install; the container and a
  hand-run `serve` have no tier-3 routes, and there `terroir compare` reads the audit files directly.
  Every pattern the process builds has a 200 ms match timeout, so a crafted command cannot hold a
  thread; a timeout is a rule error and a fail-closed rule refuses the call.
- **Every guard file is protected** (guard hardening slice (b), decision log 2026-12-11). Besides
  `.agentic/`, Claude Code's settings and plugins folders, `managed-settings.json`, git hooks and
  the service install, `core.self-protection` asks before a session writes, copies over, moves,
  removes or links onto:
  - `.claude/hooks/`, `.claude/agents/`, `.claude/skills/`, `.claude/commands/` and
    `.claude/launch.json`, under any `.claude` folder (a Project's, the profile's; they run programs
    the guard never sees as a tool call); `.mcp.json`, `.claude.json`, `managed-mcp.json` and the plugin manifests
    (`plugin.json`, `marketplace.json`, `known_marketplaces.json`, `installed_plugins.json`) in
    any folder; no exemption under `templates/`;
  - git configuration that runs a program on a later git call: the keys (`core.sshCommand`,
    `core.fsmonitor`, `core.editor`, `core.pager`, `include.path`, `includeIf.*`, `filter.*`,
    `diff.*.command`, `merge.*.driver`, `credential.helper` and the others the decision log lists)
    set by `git config`, `git -c`, `--config-env` or `git clone -c`; the variables (`GIT_SSH_COMMAND`,
    `GIT_CONFIG_*`, `GIT_EDITOR`, `GIT_PAGER` and the others listed there; `HOME`, `HOMEDRIVE`,
    `HOMEPATH`, `USERPROFILE` and `XDG_CONFIG_HOME` before a git call or set for good; `GIT_ALLOW_PROTOCOL` allowing `ext`);
    the files (`.git/config`, a worktree's or a submodule's, `.gitconfig` and any `git/config`,
    the system file), the files the repository's configuration includes, and a file named `.git`
    (it points git at another repository). An empty value, and
    `cat`, `true` or `:` for an editor or a pager, pass. A git alias is refused, not asked, in
    every spelling (`git config`, `-c`, `--config-env`, `clone -c`, the environment, an Edit or a
    Write of a configuration file), by `core.remote-writes`; a shell write of an `[alias]` section
    is asked.

  Writes in the data root are refused, not asked. So are writes in a data root that a migration or its
  undo set aside next to it (`apdlc.migrated-<stamp>`, `terroir.rolled-back-<stamp>`): it holds an audit
  too.

  A path is judged as written and as spelled: separators, case, `.` and `..`, NTFS stream
  suffixes (`::$DATA`), trailing dots and spaces, the profile's spellings, and 8.3 short names
  (expanded by the file system; one that cannot be expanded is read as each guard name it could
  be). In a shell command, every word of a copy or move verb, and of a PowerShell write cmdlet
  (`Set-Content`, `Add-Content`, `Out-File`, `New-Item`, `Tee-Object`), at command position is a
  possible destination, `&>` and `>&file` are redirects, a relative write follows the folder a
  `cd` moved to (`popd` and `cd -` back to one the command placed; one the reader cannot place
  asks), and the command is read the way each shell could read it (escapes, comments,
  here-strings, a heredoc body kept as text only after an opener both shells read as one, for the
  write readers, the git variable checks and the service command checks alike). Links and drives
  (`subst`, `New-PSDrive`) are judged by their target: creating one onto a guard path or a folder
  above it (the profile, a drive root, a Project root, a folder holding `.claude`) is asked, and an Edit, a Write or a shell
  write is resolved component by component through the service's path resolver, so a junction on a
  parent folder counts. A network or device path is never opened: a write to one is asked. A
  command that writes more than 256 paths, or links onto more than 64 targets, is asked: the guard
  does not follow them all. Known
  limits: a component the service cannot read is left as written (accepted risk 3); a hard link
  made before the guard is not resolved; writes made by programs the guard does not read (`node
  -e`, `python -c`, `ssh host '...'`, `[IO.File]` calls, `curl -o`, `tar -C`), PowerShell's
  typographic quotes, quote concatenation in a `cd` word, ANSI-C `$'...'` and `iex` text are not
  seen; a write target held in a variable or written as a glob (`$d/settings.json`,
  `.mcp.jso?`) is kept as written and matches no guard name. Some shell readers can be pushed past the 200 ms pattern limit by a crafted command of
  hundreds of kilobytes; that refuses the call (fail closed) and costs the service CPU.
- **Container exposure** (development): ports bound to `127.0.0.1` only, browser requests refused
  (HTTP 403 on an `Origin` header or a foreign `Host`); transcripts and this repository mounted
  read-only; no secret in the image or compose file; base images pinned by digest; Docker Desktop's
  telemetry switched off.
- **Parallel sessions**: one writer per checkout through claims; at most two writer sessions per PC.
- **Hygiene of what leaves the PC**: no em dash, no Claude attribution, a work item reference in
  commits where the Project requires it.
- **Backups**: `terroir backup --to <folder>` archives the data root, and only that, run on the user's
  word (elevated on a service install). Adding the Projects' repositories without a remote is planned.
