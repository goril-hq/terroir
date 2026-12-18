# Inventory of the origin setup (input to P0 Discovery)

Date: 2026-11-28. Status: done, read-only. Nothing was moved or changed in the origin project.

Written first under the working name "claude-factory" and moved here the same day: the user decided
on 2026-11-28 that the factory is the first, Claude Code native implementation of this
specification, built in this repository. It is evidence for P0 Discovery (SPEC.md §1.1: inspect the
environment, identify reusable capabilities), not a P2 deliverable. "Factory" below means this
system.

This repository holds generic code and documentation only. The origin project is named here only
by its role: "the origin project", with two product lines, "line HMI" (C# net48, WPF, xUnit suite)
and "line PP" (VB.NET plus C#, no tests). Client, customer and host names are left out on purpose.

## 1. Why this inventory

The goal is one Claude Code setup used on every project of this machine, for years, installed from
a sandboxed toolchain and reinstallable in one step. The working setup that exists today lives in
one client project and mixes three kinds of content: rules true everywhere, conventions of a
technology, and facts about one client. They have to be separated before anything moves.

Target layers:

| Layer | Holds | Delivered as |
|---|---|---|
| **core** | rules and tools true on every project | the `factory-core` plugin, user scope |
| **pack** | what one technology needs (Azure DevOps, TFVC, GitLab, .NET) | one small plugin per technology, switched on per project |
| **project** | facts about one project and its client: cards, line rules, conventions, policy | that project's `.claude/` plus a per-project config file |

## 2. The landscape on this machine

| Kind | Count | Source hosts | Existing Claude setup |
|---|---|---|---|
| origin project | 1 | Azure DevOps, two organisations | full: 8 skills, 4 agents, 9 hooks, 12 tools, 14 rule files |
| other client roots | 3 | self-hosted GitLab (2 different instances), none (1) | 2 of 3 have a `.claude/` and a `CLAUDE.md` |
| lab and training folders | 7 | none | 1 has a `.claude/` |

So the core must serve **Azure DevOps and GitLab** from day one, and every client keeps its own
policy. Isolation between clients is a hard requirement, not a nicety.

Claude memory folders: 15, one per working directory Claude was opened in. **Fragmentation**: the
origin project has two (its root, 51 notes, and its `repos/` folder, 16 notes), and one other client
also has two. Same client, two memories, because sessions were opened from different folders.

User scope today (`~/.claude`): `CLAUDE.md` with 7 rules true everywhere, `settings.json`
(attribution off, the IDE plugin marketplace), no user skills, agents or hooks.

## 3. Piece by piece

`L` = lines. "Ties" = what the piece hard-codes today.

### Hooks (2,785 L, plus 1,618 L of harness, about 550 cases)

| Piece | L | What it does | Target | Ties to remove |
|---|---|---|---|---|
| `guard-remote-writes` | 1,749 | refuses a remote write unless the user said yes in the turn (marker) | **core engine** (about 1,550 L of shell analysis: which command really runs which script, read-only detection, taint through files and variables) + **rules per pack** | 6 rules inline: `git push` and history rewrite (core), TFVC check-in (pack tfvc), Azure DevOps PATCH/POST and the sheet applier (pack azure-devops). The self-gating script names are a list in code. **No GitLab or GitHub rule** (`glab mr`, `gh pr`, their APIs): other clients are unprotected today |
| `guard-parallel` | 301 | claims a checkout per session, one writer each; launch and test gates; docs commits | **core** (claims, docs-commit rule) + **project** (resources, launches) | resource names map the origin layout (`repos/HMI*`, `repos/pp/<id>/src`, `tfs/`, `legacy-tfs/`, `docs/<p>/STATUS.md`); the line HMI application and simulator process names; suite script name |
| `guard-written-text` | 110 | no Write over an existing board file; no added em dash | **core** (em dash) + **pack azure-devops / project** (protected file patterns) | `docs/<project>/ado/` patterns |
| `guard-mock-switches` | 191 | no mock switch committed on; commit message hygiene | **core** (em dash, attribution, card reference) + **project** (mock switches) | card-reference repos (`HMI*`, `ProcessPower`, `pp`), the line HMI mock-switch files |
| `guard-ado-mcp` | 51 | refuses write tools of the ADO MCP servers | **pack azure-devops** | server names |
| `post-secret-leak` | 76 | reports a User-scope token found in tool input or output | **core**, as is | none |
| `stop-leftover-runtime` | 101 | names a runtime this session launched and left running | **core** | process list per claim (to config) |
| `session-start` / `session-end` | 63 | claims report, stale worktrees, claims release | **core** | worktree layout of line HMI |

### Tools (2,216 L)

| Piece | What it does | Target | Ties |
|---|---|---|---|
| `session-common` | shared library: claims, paths, git wrapper | **core lib** | the origin root path is a constant; resource mapping |
| `claims` | list or release claims | **core** | none |
| `create-items` (+ the sheet applier, in the docs repository) | cards from a JSON payload; sheet dry run and apply | **pack azure-devops** | the client's card conventions (fields, prefixes, language checks) move to project config |
| `ado-mcp` | starts the ADO MCP server with one token | **pack azure-devops** | token names per organisation |
| `tfvc`, `tfvc-checkin` | TFVC reads and REST check-in | **pack tfvc** | organisation URL |
| `wt` | one worktree per card, line HMI | **project** (layout with sibling repositories) | could become a core "worktree with layout hook" later |
| `suite` | test suite with short output and reuse | **project** now, **pack dotnet** later | suite and solution names |
| `pp`, `pp-check` | line PP worktrees, builds, single-instance run | **project** | everything |
| `kb` | the client's knowledge base repositories | **project** | everything |

### Skills (8), agents (4), rules (14 files)

| Piece | Target | Note |
|---|---|---|
| the "step 0" pattern: resolve the project, read its card, its line rules, the shared rules | **core convention** | the most reusable idea of the setup |
| `/task`, `/investigate`, `/implement`, `/debug`, `/found`, `/review`, `/release` | **core skeletons** + **project** commands | the workflow shape is generic; today the concrete commands are line HMI's |
| `/work-item` | **pack azure-devops** + **project** | board conventions are the client's |
| `architecture-reviewer`, `evidence-reviewer`, `business-context-reviewer` | **core** | they already defer to the project card for specifics |
| `board-text-reviewer` | **project** | the client's language and card conventions; a generic "text for the client" shell could be core |
| `business-evidence` (evidence hierarchy, confidence levels) | **core** | sources come from the project card |
| `autonomy`, `parallel-sessions` | **core** | board lines go to the pack, paths to config |
| `work-items` | **pack azure-devops** (mechanics) + **project** (the client's board rules) | |
| the client's AI charter | **project (client policy)** | deny list, no web, no connector: a policy layer the core must honour, not part of it |
| line HMI and line PP rules (9 files), project cards (2) | **project** | |

### Settings and configuration

| Piece | Target |
|---|---|
| hook registration (absolute paths to the origin root) | plugin `hooks.json`, paths from the plugin root |
| permission deny list (connectors, web) | client policy, per project |
| `cleanupPeriodDays`, `DISABLE_FEEDBACK_COMMAND`, `MCP_TIMEOUT` | user scope or client policy, decided per setting |
| attribution off | user scope (already there) |
| `.mcp.json` (ADO servers, docs server) | per client |

## 4. Cross-cutting findings

1. **Absolute paths.** The origin root is a constant in the library and in every hook command.
   The core needs project discovery (walk up to the project config) and plugin-relative paths.
2. **Two PowerShells.** Hooks run on Windows PowerShell 5.1, some tools require PowerShell 7. Two
   stdin decoding bugs (OEM code page, BOM) were found and fixed on 2026-11-28. The toolchain
   should pin PowerShell 7 and run every hook on it, through one shared input helper.
3. **Process cost.** Each hook is a process start, about half a second: four before every shell
   command today, one after it, one before every edit. A **single dispatcher per event** (one
   process that runs every check of that event) would cut this by three to four times.
4. **No GitLab or GitHub rules.** See the remote-writes row. Two clients use GitLab.
5. **Memory fragmentation** by working directory. Fix: one memory per client, whatever folder the
   session opens in (phase 6).
6. **Five separate harnesses.** One test runner for the whole factory (`tests/run-all.ps1`) is
   needed before any refactor, so nothing is lost when pieces move.
7. **Client data in tools.** Customer names appear in tool synopses of the origin project. The
   extraction must leave every such string in the project layer.

## 5. Relation to the existing `agentic-pdlc` specification

This repository held a specification (v2.1, 2026-10-14, 1,172 lines, implementation not
started) for an autonomous product development system. It already defines several pieces designed
here, under its own names:

| Factory piece | Spec section |
|---|---|
| gates, approval, "the user's word" | §6 Autonomy, policy and governance (levels, policy matrix, escalation) |
| card lifecycle, verification gate | §7 Work items (lifecycle, deduplication, verification gate) |
| memory consolidation, staleness | §10 Knowledge management (§10.6 staleness, §10.7 epistemic status) |
| governor, cost per card, plan usage | §13 Economic control (admission and reservation, budget states, cost attribution, exhaustion) |
| per-project config file | §18.3 per-project configuration (`.agentic/`) |
| runtime data partitioned by project | README, "Where the data lives" |

Decided by the user on 2026-11-28: the factory implements this specification, in this repository,
with its vocabulary (`.agentic/` per Project, ledgers, budget states, requirement identifiers).

## 6. Candidate layout (input to the P2 architecture, not decided)

Superseded by `docs/architecture.md` and ADR 0008 and 0011 (container-first, 2026-11-28): there is
no host toolchain folder. Kept as written, as P0 evidence.

The spec fixes `docs/` deliverables (§18.1) and `templates/.agentic/` (§18.3). The rest is a
candidate for the architecture and its ADRs (§15):

```
agentic-pdlc/                         git, generic only
  SPEC.md, docs/, templates/.agentic/ as the spec requires
  .claude-plugin/marketplace.json     a local marketplace: the plugins below
  plugins/
    factory-core/                     hooks (one dispatcher per event), skills, agents, lib
    pack-azure-devops/
    pack-tfvc/
    pack-gitlab/
    pack-dotnet/                      later
  toolchain/                          install.ps1, doctor.ps1, uninstall.ps1, versions.json
  tests/run-all.ps1                   every harness, one command
```

Runtime, outside git: pinned tools in a wipeable folder, and the system datastore (ledgers,
reservations, audit records, workflow state, knowledge index), partitioned by Project as the
README requires, in a separate folder that a reinstall never touches.

## 7. Next

The spec's own phases replace the numbering used earlier in the conversation (phases 0 to 6):
P0 Discovery per Project (`<project>/.agentic/questionnaire-answers.md`), P1 Clarification in
batches of at most five questions, P2 Design approved by the user, then P3 increments. The
sandboxed toolchain, the core plugin, the governor (admission controller), the control tower and
memory consolidation become P3 increments in the P2 roadmap, policy enforcement and admission
first (§1.1).
