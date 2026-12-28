<img src="assets/brand/terroir-lockup.svg" alt="terroir" width="360">

# terroir

**A [GoRil](https://github.com/goril-hq) product.**

*Dream beyond. Go real.*

A guard and, later, an operator for AI coding sessions on my own machine.

It was named `apdlc` up to v0.3.x; v0.4.0 is the first version named terroir. To move an installed
`apdlc`: [the migration](docs/installation.md#move-from-apdlc-to-terroir).

Today (v0.4.0) it is a **policy check on every tool call a Claude Code session makes**: before a
command runs or a file is written, a hook sends the call to a small local service, `terroir`, which
decides from rules whether it may go ahead. It stops a session from pushing, merging, writing to a
board or leaking a secret without my word, and keeps an audit of every verdict. It runs as a
background OS service under its own account, reached over a local socket; a Docker container stays
as the development form.

The goal, built increment by increment, is a **delivery operator** for my client work (`SPEC.md`
3.0): I pick a card, it specifies, implements and verifies it on its own, and one approval at a
delivery screen delivers it, within each client's constraints and hard limits on authority and
budget. Finding work by itself (telemetry, market watch, prioritisation) is an optional annex.

## What works today, what comes next

| Step | What it brings | State |
|---|---|---|
| I0 Foundations | the `terroir` program, the container, test vectors from the old PowerShell guards | done |
| I1 Policy enforcement | the hook dispatcher and its rules, shadow and enforce modes, audit, kill switch | built; in **shadow** on a real Project; a new one-week shadow comparison on the native service, then enforce |
| [I1.5 Evidence and verification](docs/evidence-verification.md) | independently compare policy decisions, adapter behavior and actual effects in synthetic cases | planned after I1 exit |
| I2 Approvals and delivery plans | approval of one recorded action (`A-20261128-007`), or of a whole delivery plan where the client allows it, by my presence (Windows Hello) on a local page; the service then makes the write itself, with a token no session holds. It replaces a marker the AI could add itself | after I1.5 and wall prerequisites |
| I3 Budgets | admission and ledgers: AI work the system starts runs only within the subscription's windows, with no overage | planned |
| [I4 A card's flow](docs/card-coordination.md) | one recoverable path per card with bounded retries and expiring claims, from pick to delivery, with a verification gate and one delivery screen | planned |
| I5 Control tower | a local web page: decisions to take, work in flight, the delivery screen, resources; approvals stay by presence | planned |
| I6 Knowledge | references index and memory consolidation, isolated per client | planned |
| I7 Background mode | runs the system starts itself, several cards at once, paused when budget runs out | planned, per client, only after the subscription terms and the client allow it |
| I8, I9 | Annex A, for Projects that enable it: investigation and selection of work; outcome measurement | planned |

Details and exit criteria: `docs/implementation-roadmap.md`.

## How it works

```mermaid
flowchart LR
    S["Claude Code session"] -- "tool call (JSON)" --> H["hook: send.sh (curl)"]
    H -- "POST /hook/PreToolUse<br/>over the socket" --> D["terroir service<br/>dispatcher + rules"]
    D -- "allow, ask or deny" --> H
    H -- "exit 2 if the service is down" --> S
    D --> A[("audit, data root<br/>the service's own")]
```

- **Rules answer by who must act.** A rule **refuses** what the model can fix itself (an em dash,
  a commit message, a secret written into a file, a write-once file overwritten) and what is
  irreversible and remote (a push, a board or pull request write, a check-in, an MCP write). It
  **asks me**, in Claude Code's own prompt that a session cannot answer, what only I can judge:
  another session's claim on a checkout, work nobody can get back (`reset --hard`, `clean -f`), a
  shell or mail leaving the PC, any change to what decides the guard itself (a Project's
  `.agentic/`, Claude Code settings, the service, git hooks). What git can undo passes.
- **Packs** add the rules of a tool a Project uses: `azure-devops` (REST, sheets, `az`, its MCP
  server judged by action), `tfvc`, `github`, `gitlab`. A Project maps each MCP server it runs (to
  a pack, `read-only` or an app profile), or the server is refused. Each rule is proved on
  JSON test vectors (counted in `docs/progress-log.md`), replayed in CI, and the rule set is replayed on the
  real calls of a working Project before each release.
- **Projects.** A Project is a folder I work in, with its own `.agentic/project.json`: which packs
  apply, and its own rules as configuration. The service finds the Project from what a
  call targets: its working directory, a `git -C` directory, the file of an edit, a worktree's main
  checkout.
- **Shadow and enforce.** In shadow mode the service records what it would decide and answers
  nothing, so a new rule can be compared with reality first (`terroir compare` matches the audit with
  what the old hooks did). In enforce mode it refuses.
- **Runtimes.** Claude Code today; Codex and Junie are planned behind one adapter each, judged by
  the same rules, each with a stated support level, and used on a Project only if it approves them
  (ADR 0013).
- **Fail closed.** If the service is down, the hook exits 2 and Claude Code refuses the call.
- **Kill switch.** `terroir kill` lets only read-only calls through, for one Project or all; only I
  lift it.
- **Approvals.** Until I2, a gated command that carries `CLAUDE_REMOTE_WRITE_OK=1`, added after my
  yes, is put to me in Claude Code's prompt with the whole command; the marker alone never passes.
  From I2, a session proposes the write, I approve that exact action with my presence (Windows Hello)
  on a page of the service, and the service runs it. A chat message, or a click without presence,
  releases nothing. A push stays with the session, asked in that same prompt unless a delivery plan I
  approved covers it.
- **Privacy.** This repository holds generic code only: no client name, path or data. Each
  Project's configuration stays in that Project; runtime data stays in the data root on the host.
  The audit keeps hashes of commands, never their text.

## Install it

Two installs, one per machine. On Windows, hooks run in Git Bash.

- **The service, for daily use** (Windows, Linux; macOS untested). Download the release binary and
  `SHA256SUMS`, print the install script with the binary itself
  (`terroir service script install`), read it, run it elevated, then grant each Project with the
  grant script and run `terroir doctor`. No Docker needed.
- **The container, for developing `terroir`**: copy `.env.example` to `.env`, set the host paths,
  `docker compose up -d --build`, then `docker compose exec terroir terroir doctor`. It listens on
  `127.0.0.1:27613`.

Then, for either: add this repository as a plugin marketplace once per machine
(`claude plugin marketplace add ./` from the repository root), give each Project a `.agentic/`
folder copied from `templates/.agentic/`, and turn the core plugin on for that Project only
(`claude plugin install terroir-core@terroir --scope project`, from the Project root).

Step by step, with upgrade, rollback and uninstall: **`docs/installation.md`**. Every command, the
settings, where the data lives and what to do when a hook blocks: **`docs/usage.md`**. How to
build, test and release: `docs/development.md`. What changed in each version: `CHANGELOG.md`.

## Where to read more

| To understand | Read |
|---|---|
| what the system must do, in full | `SPEC.md` (normative) and `docs/requirements.md` |
| how it is built, and why | `docs/architecture.md`, `docs/architecture-decisions/` (ADR 0001 to 0013) |
| how to install it, and use it | `docs/installation.md`, `docs/usage.md` |
| what it may do on its own, and the kill switch | `docs/security-and-autonomy.md` |
| the shell spellings the guard does not catch, and what closes them | `docs/known-gaps.md` |
| budgets and admission | `docs/economic-controls.md` |
| the order of work and where it stands | `docs/implementation-roadmap.md` |
| decisions taken along the way | `docs/decision-log.md` |
| the test vectors | `tests/vectors/README.md` |

## Layout

| Path | Content |
|---|---|
| `src/` | `Terroir.Core` (rules, dispatcher, shell parsing) and `Terroir.Cli` (the `terroir` program and service) |
| `tests/` | unit tests and the JSON test vectors |
| `docs/` | design documents, decisions, roadmap, development guide |
| `templates/.agentic/` | the per-Project configuration to copy into a Project |
| `.claude-plugin/`, `plugins/` | the plugin marketplace and the core plugin that registers the hooks |
| `tools/replay/` | the release gate: a Project's real tool calls replayed through two versions |
| `docs/superpowers/` | designs and implementation plans |
| `Dockerfile`, `compose.yaml` | the image and how the container runs on the host, for development |
| `assets/brand/` | the logo and the icon of the Windows binary |
| `.github/` | CI, release, Dependabot |
| `CLAUDE.md`, `.claude/`, `.mcp.json` | the working rules, hook, skills and agents for an AI session in this repository |
