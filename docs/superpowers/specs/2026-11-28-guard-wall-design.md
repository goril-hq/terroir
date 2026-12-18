# The guard and its wall: design

Date: 2026-11-28. Status: approved by the user on 2026-11-29. Aligned with spec 3.0 (2026-11-29):
part 1 implements its §6.4 and SEC-17, SEC-18; part 2 its SEC-16 and the presence per delivery
plan (§6.6).

## Intent

The guard stops the agent from doing what is irreversible or reaches beyond the PC without the
user's yes, and spends none of the user's attention on what the agent can fix by itself. It is the
foundation of the system: it must be hard-tested and hold on real traffic, not only on vectors.

The behavioural audit of 2026-11-28 showed why a better parser is not enough. On 48,804 real tool
calls of the first Project, the live PowerShell guard and the committed port both let real pushes
through (`out=$(git push ...)`, `sh -c 'git push'`), the approval marker approved any command that
carried it, and nothing protected the guard's own configuration. Parsing shell text is an arms
race the guard cannot win alone.

## Goals

1. Nothing leaves the PC and no work is destroyed without the user's explicit yes.
2. Routine work is never refused by mistake: zero new false blocks on the replay of real traffic.
3. Questions to the user stay rare: under about one per session on the replay.
4. The agent cannot switch the guard off, and cannot approve its own actions.
5. Writes that are customer-visible and hard to undo (board, pull request, check-in) are behind a
   wall the agent cannot pass even if the parser misses them.

## Non-goals

- A separate Windows account for the agent or the service: not always available on the machines
  this runs on (corporate PCs, no admin rights).
- Walling the user's own `git push` from Rider: the user's daily flow stays unchanged.
- Parsing every language a command can embed (python `subprocess`, Makefiles, npm scripts).
- Unattended runs (I7): out of scope here.

## Anti-goals (a failure even if it works)

- More than about one question per session: approval by habit follows.
- Any change to how the user works in Rider or pushes there.
- A write credential that can be used without the user physically present.
- A rule that refuses routine work, or reaches beyond the PC, without the user's word.

## Constraints

- **One machine, one Windows user.** The agent runs as the user: anything the user can read or run,
  the agent can too (files, environment variables, Credential Manager, Docker, localhost
  services, a browser). Only two things are out of its reach: physical presence (Windows Hello,
  a security key) and rules a server enforces.
- The service runs in a Linux container on Docker Desktop (ADR 0011); the user is in the Docker
  group for Rider and Aspire, so the agent can reach any Docker volume.
- Any platform (UR-08): Windows first, macOS and Linux must not be designed out.
- Machine-scope changes (managed settings, accounts, environment) are scripts the user runs, never
  done by a session.
- A client's AI policy may forbid new connectors or routes; Windows Hello and a local web page add
  none.
- Until about 2026-12-05 the running service is in a shadow comparison: no rebuild before then.
- Generic content only in this repository; Project specifics live in each Project's `.agentic/`.

## Approaches considered

**How strong the guard must be.**

| Approach | Trade-off | Decision |
|---|---|---|
| A. The parser as the wall: extend command analysis until no bypass is left | one tool; an arms race, ever stricter rules, three bypasses found in one day | rejected |
| B. A wall outside the agent's reach, the parser as early warning | the hard guarantee where it cannot be outsmarted; one-time setup outside this repository | **chosen** |
| C. Few rules, Claude Code's own prompts for everything | little code; constant prompts, approval by habit, no unattended future | rejected |

**Who executes an approved write.** The user pasting it into a terminal (a copy and paste per
write), the service with a credential only it can use (**chosen**: one gesture per write, an audit
tied to the approval, fits I2), or a credential injected per command (not a wall: the agent reads
the variable).

**What makes the wall true on one machine and one user.** A separate identity for the service
(rejected: needs another account), a Docker volume guarded by the parser (rejected: back to
parsing), the user's own writes also behind presence (rejected by the user: too much for daily
work), the agent under its own Windows account (rejected: an account is not always available),
**presence-gated writes for what is hard to undo, the guard plus server rules for `git push`**
(chosen).

## The design

### 1. The guard layer

The rule set answers by who must act (decision log, 2026-11-28):

- **Refuse** what the model can fix itself (an em dash, a commit message, a credential written
  into a file or a command, a write-once file overwritten, a mock switch committed) and what is
  irreversible and remote (pushes, board and pull request writes, check-ins, MCP writes).
- **Ask**, in Claude Code's own prompt that a session cannot answer, what only the user can judge:
  another session's claim, work nobody can get back (`reset --hard`, `clean -f`, `restore .`), a
  shell, copy or mail leaving the PC, any change to what decides the guard (a Project's
  `.agentic/`, Claude Code settings and plugins, the service and its `.env`, git hooks).
- **Pass** what git can undo (`branch -D`, a soft reset) and every read.
- The legacy approval marker asks instead of passing until action IDs replace it.
- A refused call leaves no trace (claims are effects the dispatcher runs only when nothing
  refuses).

This layer is drafted and uncommitted in the working tree (rules, about 1,050 vectors, 152 tests,
mutation tested: 22 of 24 caught). To finish it: add the two vectors for the surviving mutations
(PowerShell quote splice and backtick escape in `GitCallAnalysis.Joined`), keep the heredoc fix
made after the interim replay, and pass the release gate below.

### 2. Presence-gated writes

For board writes, pull request creation and completion, and TFVC check-ins:

- The write token is stored only encrypted, with a key that only the user's physical presence
  releases. The user's environment keeps a read-only token.
- The agent proposes an action; the system records it with an ID and its exact payload (I2,
  ADR 0006). The control tower shows that exact action; the user approves it with Windows Hello
  (fingerprint, face or PIN on the secure prompt). The presence check releases the key, the token
  is decrypted in memory, used for that one write, and dropped.
- The approval is single use and tied to the payload: a changed payload needs a new approval.
- Under a Client whose approval granularity is `plan` (spec 3.0 §6.6, K02), one presence approval
  covers a delivery plan: it releases the token for exactly the plan's items, each matched to its
  recorded payload, until the plan expires (its diff changes, its items are executed, or 24 h).
  Under `per-write`, the default and the first Project's Client until the user confirms otherwise,
  each write gets its own presence approval (decision log, 2026-11-29).
- The chat message names the action ID so the user can open it; the chat text itself approves
  nothing.
- The audit records the action, its payload hash, the approval and the outcome.

### 3. Server rules (the wall for `git push`)

On each client's protected branches: no direct push, completion only through a pull request, so
completion goes through the presence-gated path above. A pushed feature branch stays possible
(visible and deletable): accepted risk. These policies are a client administrator's to set; this
repository provides the guidance, not code.

### 4. Credentials and settings migration

Per Project, a script the user runs: replace the write token in the user's environment by a
read-only one, enrol the write token into the presence-gated store, and set Claude Code managed
settings so hooks cannot be disabled from a session.

### Accepted risks (the user's decision, 2026-11-28: "risk ok")

On one machine and one Windows user, the agent can reach Docker, so it could alter the service
itself and, in the moment after the user's touch, execute a write other than the one shown. A full
fix needs a second screen the agent cannot touch (approval on a phone); declined for now. The
risk is narrowed and recorded instead:

- altering the service needs `docker exec`, `docker cp`, a rebuild or a restart of the service,
  which `core.self-protection` puts to the user;
- the executor writes into the audit exactly what it executed (action, payload hash, outcome), so
  the user can check after the fact;
- the same accepted risk covers what the user's own cached credentials allow: a `tf.exe` check-in,
  a push of a feature branch the parser misses. The server rules (part 3) bound the push case.

Revisit when a second device is acceptable, or when a separate Windows account becomes available
on the machines this runs on.

### Answers to the builder check (my calls unless marked)

- **Hooks locked where admin rights are missing:** managed settings are installed where the user has
  admin rights. Elsewhere goal 4 is best effort and stated as such: `core.self-protection` asks
  before any change to settings, and the service flags a session that stops calling its hooks
  (a session seen at SessionStart whose tool calls never reach the service).
- **ADR 0006 and pushes:** presence gates only the walled writes (board, pull request, check-in). An
  agent `git push` stays guarded as now: it asks the user, with the whole command, in Claude Code's
  prompt. A pull request is then created and completed through the executor. ADR 0006's chat
  channel stays for the other approvals; the change is recorded in the decision log, not by editing
  the ADR.
- **TFVC check-ins:** executed over REST from the payload (the first Project's own check-in tool
  already uses the REST changesets endpoint), not with `tf.exe`; the Linux container needs no host
  helper for it.
- **How the agent proposes an action and learns the result:** a call to the local service (the
  system's own loopback API, ADR 0011), not a new connector or MCP server; the guard passes calls
  to the service's action endpoints and the vectors prove it.
- **Timing:** the guard layer (part 1) may be merged once approved, but is deployed only after the
  shadow comparison ends (about 2026-12-05); nothing rebuilds the running service before then.

### Release gate (every piece)

All tests and vectors green; mutations of each new rule caught; the replay of the first Project's
real calls through the committed and the new code shows zero new false blocks and under about one
question per session; the adversarial battery does not regress; the private-name check and hygiene
are clean. Measured, not estimated.

## Decided in the conversation

- Approach B; the service executes approved writes; a true wall rather than a guarded volume; no
  separate Windows account; the user's own `git push` unchanged; presence gating for what is hard
  to undo (the user's words: "true wall", "too much" for gating their own pushes, "we could not
  always have another user account").
- The order: the guard layer first (it closes holes open in production today), then presence-gated
  writes, server rules, the migration.

## The builder's calls (marked as such)

- **How presence releases the key** (my proposal, the builder may revise with a reason): WebAuthn
  with the PRF extension in the control tower page, which works with Windows Hello, Touch ID and
  security keys (UR-08), and needs no Windows-only helper next to a Linux container. The
  alternative is a small host helper using the Windows Hello key APIs.
- **How a board sheet is applied by the executor**: natively in the `azure-devops` pack from the
  sheet, or by running the Project's applier with the token handed to that one process. A
  Project-specific script may be Windows PowerShell, which the Linux container cannot run.
- Where the encrypted token lives (the data root is fine: it is useless without presence), the
  tower's local authentication, the payload formats per action type, and the questions budget's
  exact threshold.
- Rules left open on purpose, with reasons recorded: PowerShell `& $variable` (would refuse real
  build tooling), HTTP writes to arbitrary hosts, other languages' process APIs.
