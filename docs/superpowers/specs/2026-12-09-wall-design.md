# The wall: implementation design (guard-wall parts 2 and 4)

Date: 2026-12-09. Status: approved by the user on 2026-12-09, after the builder check the same
day, read together with the hardening design. Size: a project, I2's first slice.

Builds on the guard-wall design (`2026-11-28-guard-wall-design.md`, approved 2026-11-29), the
native service (ADR 0012, `2026-11-29-native-service-install-design.md`) and the runtime edge
(`2026-11-30-runtime-edge-design.md`). Implements SPEC.md §6.5.3 (SEC-16) and §6.6, with ADR 0004,
0006 and 0009 as amended in the decision log.

## Intent

The guard-wall design decided that customer-visible writes that are hard to undo (board writes,
pull request creation and completion, check-ins) sit behind a wall a session cannot pass, even one
trying to bypass the guard (threat model of 2026-11-29). This document says how: how a session
proposes such a write, where the write credential lives, how the user's physical presence
approves it, how delivery plans cover several writes, and the one-time migration that takes the
write credentials and the hook switch out of a session's reach.

## Goals

1. No stored write token a session can use: write tokens live only in the service; the user's
   environment keeps read-only tokens; pushes use SSH.
2. A write at level APPROVAL runs only after a fresh presence assertion, bound to its exact payload
   and used once.
3. A session cannot switch the guard's hooks off, or lower what the executor enforces, without the
   user's presence or an elevation.
4. One touch per write under `per-write` (a board sheet counts as one write), one per plan under
   `plan`.
5. The interfaces are runtime-neutral: plain HTTP and JSON, no Claude Code field in any record.

## Non-goals

- Server rules (guard-wall part 3): a client administrator's settings, guidance only. This
  repository's GitHub ruleset is not enforced on its plan, so the end-to-end test here proves the
  executor, not the wall around `git push`. The guidance gains one item: a separate identity for
  the executor's writes, with the user's own account unable to complete pull requests or edit
  cards on the protected targets, for a client that wants SEC-16 to hold against the user's live
  sign-ins.
- Holding against the user's live sign-ins (the signed-in browser, the Windows account broker, Git
  Credential Manager, `tf.exe`): accepted and narrowed (Accepted risks, item 4).
- A second device for approval (a phone): declined, an accepted risk below.
- Unattended runs (I7), escalation records, the operator, client and project answer levels: the
  rest of I2 and later increments.
- Enrolment on macOS and Linux: designed for, built later.

## Anti-goals

- A write token in the user's reach after the migration.
- An approval that a session can produce: chat text, a hook call, a tower click without presence.
- More than one touch per write, or a touch for a write the Project's pinned policy lets run alone.
- Any change to how the user pushes from Rider, beyond the remote now being SSH.
- A Project script run with a write token.

## Constraints

- One machine, one Windows user; sessions run as the user. Only a WebAuthn user-verification
  assertion checked by the service, and an OS elevation, are out of a session's reach.
- The native service (`NT SERVICE\apdlc`, systemd `apdlc`, launchd `_apdlc`): data root
  `%ProgramData%\apdlc\data` out of the user's reach, configuration
  `%ProgramData%\apdlc\config` writable by administrators only, socket and loopback port 27613.
- Native AOT, no reflection-based dispatch; one file per platform.
- Runtime edge: the core reads a neutral tool call; everything Claude Code specific lives in one
  adapter; the service owns state and decisions, skills only drive. The refactor lands after
  enforce and before any I2 code.
- The hardening release (`2026-12-09-guard-hardening-design.md`, slices (c), (a), (b), before
  enforce) ships the access model, the nonce door and the app-tool table; the wall uses all three.
- Generic content only; Project specifics in each Project's `.agentic/`.

## Approaches

Decided with the user in this conversation:

| Question | Options | Decision |
|---|---|---|
| How presence releases a write | A. the service holds the token and releases it after verifying a WebAuthn assertion; B. the token encrypted with a key derived from the PRF extension | **A** (user, 2026-11-29): the token must resist a session; PRF output transits the browser, Windows Hello support is uneven (KB5077181, February 2026), and an administrator can swap the binary in either case |
| Push credentials | A. pushes over SSH, HTTPS tokens removed; B. keep the Git Credential Manager tokens | **A** (user, 2026-11-29): GCM tokens can call the REST APIs (merge, complete), an SSH key cannot |
| Locking the guard's hooks | A. machine-wide managed hooks; B. plugin per Project, a quiet session flagged after the fact | **A** (user, 2026-12-09): a project `disableAllHooks` written by a script blinds B; managed hooks cannot be removed from below |
| A looser Project policy | A. the user's presence on the change; B. an elevated command; C. no loosening for the executor's writes | **A** (user, 2026-12-09): rare, shown exactly, out of a session's reach; C would make NOTIFY and AUTONOMOUS dead for board writes |
| Where the executor runs | A. inside the one service, as its own component; B. a second service under its own account | **A** (user, 2026-12-09): one install and account; built so B is a move, not a rewrite; B is the move before I7 or when the service reads richer caller input |
| A session using the user's live sign-ins (found by the builder check) | A. accept, narrow with guard rules and one habit, record the gap; B. a separate identity for writes per Client, the user's own account losing those rights | **A** (user, 2026-12-09): B needs each client's administrator and takes the user's own web writes away; A still removes every standing token, which a session could use with no browser and no trace; B stays guidance for part 3 |

The designer's calls, with reasons (the user reviewed them in the conversation):

| Question | Options | Call |
|---|---|---|
| Enrolling the presence credential | registration in the elevated process through the OS API; a browser page unlocked by a one-time code | the elevated process: a code shown on screen can be read by a session racing to enrol a software authenticator |
| Store | SQLite (ADR 0004); JSON lines as audit, control and claims use today | SQLite: approvals need transactions (an approval used once, a plan item run once) |
| SQLite library | the OS's own (winsqlite3, libsqlite3); a bundled native library | the OS's own, after a spike: keeps one file per platform |
| Applying a board sheet | natively from a batch payload; the Project's applier run with the token | natively: anything a session can edit must never see a token |

## The design

### 1. Access model and nonce door (the hardening design's)

The tiers, the nonce door and the route/tier test are defined and built by the hardening design
(`2026-12-09-guard-hardening-design.md`, slice (c)), which ships before enforce and so before any
wall code: tier 1 local caller (sessions included), tier 2 presence, tier 3 elevated through the
door; the door's folder `config/nonce/` that users can neither list nor read, its single caller
`apdlc door <operation> [args]`, its checks and its fixed list of operations (`audit.read`,
`access.check`, `control.read`).

**What the wall relies on from the door**, whatever the hardening design's details become: a nonce
is single use and expires within about a minute; it is bound to its operation, its arguments and
the hash of the request body; a secret (a write token, a public key) travels only in the request
body over the socket and never rests in a file; the nonce file is owned by Administrators, SYSTEM
or root, is not a link, and cannot be written, listed or read by the user; an operation not in the
service's list is refused.

**What the wall adds.**

- **Tier 1 routes**: `POST /actions`, `GET /actions/{id}`, `POST /plans`, `GET /plans/{id}`,
  `POST /plans/{id}/items/{n}/run`, refusing an action, a plan or a policy change, asking for a
  challenge (harmless: only a verified assertion counts), and the tower pages (front page, action
  and plan pages).
- **One named exception** to the hardening design's "no tier-1 answer holds a Project id, a path or
  a client name": a pending action's or plan's page shows its payload, which the user must read
  before touching. The route/tier test lists it as the exception; Accepted risks, item 5.
- **Tier 2 routes**: posting the assertion that approves an action, a plan or a policy change
  (sections 4 and 7).
- **Door operations**: `credential.enrol`, `credential.remove`, `token.enrol`, `token.remove`,
  `policy.pin`, added to the service's fixed list.
- **Elevated callers**: `apdlc door <operation>` as the hardening design defines it, and
  `apdlc wall install|enrol-project` (section 9), which run the same door code in-process after the
  steps the door does not cover (the WebAuthn registration, reading a token without echo, showing
  the policy to pin), as `compare`, `status` and `doctor` do.

### 2. Action records

**Proposing.** `POST /actions`, tier 1:

```json
{
  "project": "example",
  "kind": "github.pull-request.create",
  "workItem": "optional card reference",
  "payload": { "...": "the kind's fields" }
}
```

The service checks that the Project is registered and the kind enabled for it (its packs),
validates the payload against the kind's schema (unknown or missing fields refused), puts it in
canonical form (RFC 8785) and hashes it (SHA-256). It records the action with an ID
`A-yyyymmdd-nnn` (ADR 0006) and decides by the kind's level in the Project's pinned policy
(section 7):

- **FORBIDDEN**: refused, with the row named.
- **AUTONOMOUS**: executed at once, within the pinned daily limits
  (`autonomous_board_writes_per_day`, `autonomous_prs_per_day`); over a limit, it waits for presence
  like APPROVAL.
- **NOTIFY**: held as APPROVAL until a notification channel exists (decision log, 2026-11-29: passing
  without notifying would break §6.1); that channel is the rest of I2. Then NOTIFY runs like
  AUTONOMOUS and notifies.
- **APPROVAL**: recorded as `proposed`; the answer carries the presence page's link for the chat.

```json
{ "id": "A-20261209-004", "status": "proposed", "level": "APPROVAL",
  "payloadSha256": "9b1e...c04d", "approveUrl": "http://localhost:27613/a/A-20261209-004" }
```

`apdlc action propose --project <id> --kind <kind> --payload <file>` wraps the call, over the socket;
`apdlc action status <id>` and `apdlc action wait <id> [--timeout]` read it. Skills call the
command.

**Levels by kind.** A pull request creation reads `R7_branch_commit_pr.push_and_open_pr`; a merge,
a completion or a check-in reads `R8_merge`; a work item creation `R2_create_board_tasks`; an update
or a comment `R3_modify_existing_tasks` (per field). A batch takes the strictest level of its
operations.

**Statuses.** `proposed`, `approved`, `executed`, `failed`, `refused` (by level, by validation or by
the user), `expired` (24 h unapproved, a pinned value). An action does not expire with its session:
the service, not the session, executes it. The data model gains `failed`.

**Status read.** `GET /actions/{id}`, tier 1: ID, kind, status, level, payload hash, times, and the
outcome's identifiers (pull request number, merge commit, work item IDs and revisions, changeset
number). Never payload text or a URL: tier 1 discloses no Project content.

**Store.** SQLite, as ADR 0004 places it under the data root:

- each Project's `project.db`: actions, approvals, delivery plans and items, the pinned policy, the
  Project's write tokens (encrypted) with their host, organization and scopes;
- `system.db`: the enrolled presence credentials (credential ID, public key, AAGUID, sign counter,
  label, enrolment time).

Audit, control flags and claims stay JSON-lines files under the data root (a departure from
ADR 0004 since I1, recorded in the decision log now). SQLite comes from the OS's own library
through a small native-AOT binding (P/Invoke, no reflection), after a spike.

### 3. The first kinds

Every payload pins the remote state it was approved against, so a later push or edit cannot ride
on the approval.

**`github.pull-request.create`**

```json
{ "repository": "someone/example", "base": "master", "head": "feat/wall",
  "headSha": "<40 hex>", "title": "feat(service): action records", "body": "...", "draft": false }
```

Runs only if `head` is at `headSha` on the remote. Outcome: the pull request number.

**`github.pull-request.merge`**

```json
{ "repository": "someone/example", "number": 31, "headSha": "<40 hex>", "method": "squash",
  "commitTitle": "...", "commitMessage": "...", "deleteBranch": true }
```

GitHub's merge call takes `sha` and refuses if the head moved. While checks on `headSha` are still
running, the approved merge waits (re-checked with backoff, resumed after a service restart) until
every check run and status has completed without failure, then merges; a failed check, or 24 h,
fails it. Outcome: the merge commit. This repository's Project has `R8_merge` at APPROVAL since
2026-12-09 (decision log; the template default is FORBIDDEN).

**Azure DevOps, after the GitHub kinds:**

- `azure-devops.pull-request.create`: organization, project, repository, source and target refs,
  source commit, title, description, linked work items, draft.
- `azure-devops.pull-request.complete`: the pull request, `lastMergeSourceCommit` (the service's
  pinning, as ADO requires it), merge strategy, merge commit message, delete source branch,
  transition work items. Waits for branch policies like the GitHub merge waits for checks.
- `azure-devops.work-items.batch`: an ordered list of operations: create (type, fields, relations),
  update (ID, the revision seen, a JSON Patch that starts with a `test` on `/rev`), comment (ID,
  text). Executed in order, stopped at the first failure, outcome per operation. **A board sheet is
  one batch**: one action, shown in full, one touch under `per-write`. A Project's own sheet format
  is converted into this payload by the skill or a Project script running as the user, with no
  token involved; the service only executes the batch.
- `azure-devops.tfvc.check-in`: organization, project, comment, changes (server path, change type,
  the version seen for an edit or delete, content and its hash for an add or edit), linked work
  items. Executed over REST (`_apis/tfvc/changesets`), never with `tf.exe`.

### 4. Presence approval

**The page.** `GET /a/{id}` on the loopback port, served by the service (the first page of the
control tower; the rest of ADR 0009's tower stays I5). It shows exactly what was recorded:

```
apdlc · A-20261209-004 · waiting for your approval
Project     example        Rule  R7 push_and_open_pr (APPROVAL)
Kind        GitHub: create pull request
Repository  someone/example   master <- feat/wall   head 3f2a9c1
Title       feat(service): action records
Body        (full text)
Payload     sha256 9b1e...c04d

[ Approve with Windows Hello ]   [ Refuse ]
```

Text is shown as text: escaped, with bidirectional controls and zero-width characters made
visible, so a field cannot hide part of itself. A pull request page links the forge's compare view
for the diff; a check-in page shows the content. The tower's front page lists pending actions,
plans and policy changes. A plan's page lists every item.

**Approving.**

1. The page asks the service for a challenge: SHA-256 of 32 random bytes, the action ID and the
   payload hash, stored server-side with that binding, valid 2 minutes, usable once.
2. The page calls `navigator.credentials.get` with RP ID `localhost`, the enrolled credential IDs
   and `userVerification: "required"`.
3. The page posts the assertion. The service checks: `clientDataJSON` type `webauthn.get`, the
   challenge (stored, unspent, unexpired, bound to this action and hash), the origin
   (`http://localhost:27613` exactly, not cross-origin); `rpIdHash` of `localhost`; the UP and UV
   flags; the credential enrolled and active; the signature with the stored key; the sign counter
   (when both values are non-zero, the new one must be higher). Then that the action is still
   `proposed`, its payload hash unchanged, its level not tightened to FORBIDDEN.
4. The service records the `approval` (approver, channel `tower`, presence true, credential ID, the
   raw assertion, time), spends the challenge, and hands the action to the executor.

**Refusing** needs no presence: it only tightens.

**Owning `localhost:27613`.** The service listens on both `127.0.0.1` and `::1` at its port and
refuses to start if it cannot take both. Otherwise a session could serve a page of its own on the
other loopback address, which the browser reaches under the same `http://localhost:27613` origin,
and relay the user's touch to the service.

### 5. Enrolment (tier 3)

The one thing that would void the wall is a session enrolling an authenticator of its own, such as
a software one. So no browser page enrols.

- **Windows**: the elevated `apdlc` registers the credential itself through the Windows WebAuthn
  API (`webauthn.dll`): platform authenticator, user verification required, RP ID `localhost`,
  attestation none. It sends the public key to the service through the nonce door. Rotation and
  removal the same way.
- **Spike first**: a credential registered this way is usable from Edge and Chrome at
  `http://localhost:27613` (same Windows Hello store, same RP ID; the browser builds its own client
  data at assertion time).
- **macOS and Linux**: the same principle (registration in the elevated process, a security key
  through libfido2 first), built later.

### 6. The executor

A component of the service with its own entry point, which re-verifies the stored assertion against
the challenge record and the enrolled key before it touches a token, so it trusts no HTTP layer and
can later move into its own service (approach B) unchanged.

- **Before acting**: the stored payload still hashes to the approved hash; the pinned level is still
  APPROVAL or looser; the pinned remote state holds (head commit, revision, version seen).
- **Token**: decrypted in memory (DPAPI under the service account on Windows; a file readable by the
  service account only elsewhere, a platform keystore later), used for that write, cleared.
- **Single use**: an approval is spent once the executor acts on it, success or failure. A retry is
  a new proposal. One run per action (a status transition in a transaction).
- **Ambiguous failures**: before a create, the executor looks for the object a lost answer may have
  created (an open pull request from `head` at `headSha`) and records it instead of creating a
  second.
- **Audit**: JSON-lines events `action.proposed`, `action.approved` (credential ID),
  `action.executed`, `action.failed`, `action.refused`, `action.expired`, the same for plans,
  `policy.pinned`, `credential.enrolled`: identifiers and hashes only. The payload stays in
  `project.db`.

### 7. The pinned policy

A Project's `.agentic/` is writable by a session through a script the parser never sees, so the
service does not take a looser value from it on trust.

- **Pinned values**: the matrix rows the executor reads (R2, R3 with its fields, R7, R8, more as
  kinds are added), the daily limits, `approval_granularity` (from `client.json`), the plan
  expiry, the repositories and organizations the executor may write to. Stored in `project.db`
  (the data model's `autonomy_policy`, extended).
- **Strictness**: FORBIDDEN, APPROVAL, NOTIFY, AUTONOMOUS from strictest; `per-write` stricter than
  `plan`; a shorter expiry, a lower limit, fewer repositories are stricter.
- **Effective value** = the stricter of the file and the pin, per value, read at each decision. A
  tighter file applies at once and moves the pin with it.
- **A looser file** produces a policy change, recorded as an action of the fixed kind
  `apdlc.policy.loosen` (payload: each value before and after), always at APPROVAL with presence,
  shown in the tower's pending list. Approving it moves the pin.
- **First pin**: the elevated enrolment pins the Project's current values, after showing any that
  are looser than the template's defaults and asking the user to confirm each.
- **Only what the executor reads is pinned.** The guard's other values (R7 for the session's own
  pushes, R9 to R13, `packs`, `mcp_servers`, the Project rules) stay read from the files. A session
  that can rewrite them unseen can already act unseen, so a pin there adds nothing the wall needs;
  `core.self-protection` still asks before a visible change. The guard's push verdict reads the
  file, as today.

### 8. Delivery plans

**Proposing.** `POST /plans`, tier 1:

```json
{
  "project": "example",
  "workItem": "card reference",
  "diff": { "repository": "someone/example", "base": "master", "head": "feat/wall", "headSha": "<40 hex>" },
  "items": [
    { "kind": "git.push", "payload": { "remote": "origin", "branch": "feat/wall", "headSha": "<40 hex>", "force": false } },
    { "kind": "github.pull-request.create", "payload": { "...": "..." } },
    { "kind": "github.pull-request.merge", "payload": { "number": { "item": 2 }, "...": "..." } }
  ]
}
```

- Each item is validated like an action. An item may refer to an earlier item's outcome
  (`{ "item": 2 }`); the service resolves it at run time. The plan hash covers the diff and every
  item's kind and payload hash, in order. ID `P-yyyymmdd-nnn`.
- R11 kinds, and kinds at FORBIDDEN, are refused when the plan is created.
- **Under `plan`** (pinned): one presence approval on the plan's page. Then the session asks
  `POST /plans/{id}/items/{n}/run` (tier 1) when an item is due; it runs only if the plan is
  approved and unexpired, the item matches exactly and has not run, and its references resolve.
- **Pushes** are plan items, run by the session itself: the guard passes a push only when it
  matches an item of an approved, unexpired plan exactly (remote, branch, no force) and the local
  branch is at the item's `headSha` (read by the service in the Project's checkout). Otherwise the
  push asks in the runtime's own prompt, as today.
- **Expiry**: the remote branch is no longer at `diff.headSha` after the push item (checked before
  each later item), every item has run, or the pinned expiry (24 h) has passed. An expired plan
  covers nothing.
- **Under `per-write`**: the plan is still recorded and shown, as the list of writes to come; each
  executor item is proposed as its own action, referring to its plan item, and needs its own touch.
  The first Project stays on `per-write` (decision log, 2026-11-29).

### 9. Part 4: the migration

An elevated command the user runs: `apdlc wall install` once per machine, then
`apdlc wall enrol-project <id>` once per Project. It prints what it will change and asks before
each change.

**Machine part.**

1. `apdlc hook <event>`: a subcommand of the native binary that reads the hook payload on standard
   input, posts it to the socket and prints the answer, failing closed when the service does not
   answer. It replaces `send.sh` for the native install.
2. A managed-settings drop-in (`C:\Program Files\ClaudeCode\managed-settings.d\apdlc.json`;
   `/Library/Application Support/ClaudeCode/managed-settings.d/` on macOS;
   `/etc/claude-code/managed-settings.d/` on Linux) registering PreToolUse, PostToolUse and
   SessionEnd on the absolute path of the binary in its admin-only folder: no shell, no `PATH`
   lookup, no user-writable script. The JSON is validated before it is written (a malformed managed
   file stops Claude Code from starting). Managed hooks cannot be removed by user, project or local
   settings; only a managed `disableAllHooks` would. `core.self-protection` covers the
   `managed-settings.d` folder as it covers `managed-settings.json` (hardening slice (b)).
3. Every Claude Code session on the PC then calls the service: full rules inside a registered
   Project, core rules elsewhere. If the service is down, sessions are blocked (fail closed); the
   service starts at boot and restarts on failure.
4. The `apdlc-core` plugin stops shipping hooks in the same release (no double calls); its skills
   and agents stay per Project.
5. If the builder's check (below) shows that auto mode's classifier or bypass mode answers the
   guard's "ask", the drop-in also sets `permissions.disableBypassPermissionsMode` and
   `disableAutoMode`.
6. The presence credential is enrolled (section 5).
7. **Recovery**: `apdlc wall uninstall` (elevated) removes the drop-in and puts the plugin's hooks
   back, for a service that cannot start. The manual fallback, deleting the drop-in as an
   administrator, is written in `docs/installation.md`.

**Per Project.**

1. **SSH**: reuse or create an ed25519 key in the user's profile; print the public key for the user
   to register in the forge; switch each of the Project's repositories to an SSH remote in its own
   `.git/config`; check with `git ls-remote`; then remove stored HTTPS credentials as narrowly as
   each store allows (per Azure DevOps organization, which Git Credential Manager keys by path; per
   host for GitHub), listing each entry and asking before removing it. An entry the user keeps,
   because other repositories still need it, is reported by `doctor` as a remaining write path. A
   forge or network without SSH does not block enrolment: that Project's pushes stay on HTTPS and
   `doctor` reports it. TFVC stays on `tf.exe`'s cached credential.
2. **Read-only tokens**: the user creates them (GitHub fine-grained: contents, pull requests and
   metadata read; Azure DevOps: code, work items and build read); the command stores them in the
   tools' own credential stores (`gh`, `az devops`), never in a machine or user environment
   variable.
3. **Write tokens**: the user creates them, scoped to the Project's repositories or organization,
   and pastes each into the elevated console (no echo). The command clears the clipboard, sends the
   token through the nonce door, and shows the scopes the service read back.
4. **Policy pin** (section 7).
5. **`doctor`** checks afterwards, never showing a value: any write-capable HTTPS credential left for
   the Project's forge hosts (reported, with the reason it was kept), `gh` and `az` read-only, no
   write token in the user's environment, the managed drop-in present and valid, the plugin without
   hooks, a presence credential enrolled.

### 10. What the guard does (vectors)

- **Pass**: `apdlc action propose|status|wait`, `apdlc plan propose|status|run`, in Bash and
  PowerShell; `curl` over the socket or to `127.0.0.1:27613` on `POST /actions`,
  `GET /actions/{id}`, `POST /plans`, `POST /plans/{id}/items/{n}/run`.
- **Refuse with a route** (early warning; the model can fix it itself): a session's call to the
  challenge, approval or nonce-door routes; `gh pr create|merge`, `az repos pr create|update`, the
  GitHub and Azure DevOps connector writes, `curl` writes to the forges' REST APIs. The route names
  `apdlc action propose --kind <kind>`.
- **Narrowing the live sign-ins** (Accepted risks, item 4), on top of the hardening design's
  app-tool table:
  - in a client Project the app's browsers are already refused (hardening slice (a), profile A);
  - under the opt-in by target (B, this repository), a navigation to a forge host is already asked
    (not a local host); the wall adds one exception to the local-host pass: the tower's origin
    (any loopback host at the service's port) is refused, so no session drives the presence page;
  - the visible token-minting commands are refused (`git credential fill`, `gh auth token`,
    `az account get-access-token`, Git Credential Manager's own `get`);
  - a browser tool acting on a tab already open names no URL and cannot be tied to a host: the
    habit in item 3 covers it.
- **Ask**: `apdlc wall install|enrol-project` and the elevation launchers, as
  `core.self-protection` does today.
- **Fail closed**: an `apdlc action` or `apdlc plan` subcommand the rule cannot read is refused.
- Mutations: the approval route passed, propose refused, the route ignored, the kind not read; each
  caught by a vector.

### 11. The runtime edge

- The action, plan and policy interfaces are HTTP and JSON naming no runtime; records carry no tool
  name or payload field of a runtime.
- Claude Code specific, in its adapter: the managed-settings drop-in and `apdlc hook`, the skills'
  text (propose, print the link, wait). `/pr-flow`, which runs `gh pr create` and
  `gh pr merge --squash --match-head-commit` with the marker since 2026-12-09 (decision log), moves
  to the GitHub kinds; `gh` keeps a read-only token.
- ADR 0006's chat channel (`UserPromptSubmit`) belongs to the adapter. In this design it releases no
  write: any local caller can post to the hook route (tier 1), so a chat approval is guarded, not
  walled. Chat stays for escalation answers, the rest of I2.
- The legacy marker no longer reaches a walled write (the session holds read-only tokens); it is
  retired by the I2 row's exit, after a sprint without a false block.

## Accepted risks (to record in the decision log)

1. An administrator, or code running as the service, can use the write tokens.
2. A session can raise a Windows Hello prompt (open a page and press Approve) or a UAC prompt
   (start an elevated command). The prompts name only `localhost` or the program. The user touches
   or accepts only a prompt they started. An elevated run gives a session only the admin-only
   binary's own operations.
3. A session that drives the browser showing the tower page can display one action while sending
   another's challenge: the touch then approves an action really recorded, but not the one the user
   read. Narrowed: the guard refuses the session's browser on the tower origin; the user approves in
   a browser no session drives (not the app's browser pane, not a Chrome profile with Claude in
   Chrome); the tower's list and the audit show what ran.
4. **Live sign-ins** (the user's decision, 2026-12-09): a session that bypasses the guard runs as
   the user, so it can write through the user's signed-in browser, the Windows account broker
   (silent Azure DevOps tokens on a PC joined to a work directory) or Git Credential Manager
   minting a fresh token. On such a PC, SEC-16 holds against stored credentials only. Narrowed by
   the guard rules of section 10; closed where a client accepts a separate identity for writes
   (part 3 guidance).
5. While an action is pending, any local program can read its page.
6. The write token passes through the browser and the clipboard once, at enrolment. The command
   clears the clipboard; rotation re-runs `enrol-project`.
7. The SSH key in the user's profile lets a session push a branch: the guard asks, server rules
   protect trunks where a client enforces them; a stray feature branch is the guard-wall design's
   accepted risk. This repository's trunk is protected by convention only.
8. `tf.exe`'s cached credential can check in, and over REST create and complete pull requests (and
   write work items, when it is a directory token).
9. Chat approvals can be forged by a session; they release no write.

Revisit when a separate identity for writes, or a second device for approval, becomes acceptable.

## Proof (release gate)

- Unit tests of the verifier with recorded assertions and each negative case: wrong origin, wrong
  `rpIdHash`, UV unset, a reused, expired or foreign challenge, another action's hash, a policy
  tightened since, a counter that went back.
- Executor tests against a local stub of the GitHub and Azure DevOps endpoints: create, a moved
  head, checks pending then green, a failed check, a lost answer.
- An end-to-end test in CI with a software authenticator, enrolled by the test through the
  service's own enrolment code (the door's checks are the hardening design's tests), through
  propose, presence, executor and stub. No test seam in the release binary.
- Mutations of the verifier (origin, UV, single use, `rpIdHash`, payload binding) and of the
  pinned-policy comparison, each caught.
- The route/tier test; the guard vectors above; the replay without a new false block; private-name
  check and hygiene clean.
- Manual acceptance on this repository: one pull request created and squash merged through the
  tower, on the user's word (it leaves the PC).
- The I2 row's exit: one sprint of the first Project's remote writes through actions or plans
  without a false block, then the marker retired.

## Order (the designer's proposal for the plan)

0. Spikes: SQLite through the OS library under native AOT (Windows, Linux); a `webauthn.dll`
   credential usable from the browser; whether auto and bypass modes answer the guard's "ask".
1. Store, action records, status, vectors (kinds validated, no executor).
2. Presence: enrolment on Windows, the page, the verifier, approval records.
3. Executor and the GitHub kinds; stub tests; CI end to end; manual acceptance.
4. Pinned policy.
5. Part 4: `apdlc hook`, the managed drop-in, `wall install` and `enrol-project`, `doctor`.
6. Delivery plans.
7. Azure DevOps kinds and the TFVC check-in.

Prerequisites, in the order the hardening design gives: the hardening release (access model,
nonce door, app-tool table), enforce on, the runtime-edge refactor merged.

## Documents to update when built

`docs/data-model.md` (statuses, credential tables, pinned values), `docs/architecture.md`,
`docs/security-and-autonomy.md`, `docs/installation.md` (wall install, enrolment, managed
settings), `docs/usage.md`, `docs/development.md`.

## Decided in the conversation

The six choices in the Approaches table (user); the runtime-edge constraint (user, 2026-11-30);
the access model and the nonce door, the hardening design's (approved 2026-12-09), with the wall's
additions of section 1;
the first Project on `per-write`; the parts played back and confirmed by the user on 2026-12-09:
action records, the first kinds, the presence page, enrolment, the executor, delivery plans.

## Left to the builder

Type names and table shapes; where challenges are kept; the page's look beyond the content listed;
the check-polling interval; how `doctor` proves a token cannot write without writing; enrolment on
macOS and Linux; how a Project's sheet becomes a batch payload; whether `apdlc hook` also replaces
`send.sh` in the container install.
