# ADR 0002: Packaging as Claude Code plugins from a local marketplace, in three layers

Status: accepted (2026-11-28, approved by the user at the end of P2). Proposed 2026-11-28.

**Requirement.** FR-020 (several Projects); the user's goals of one setup for every project and a
reinstall in one step; §18.3 (product-specific data never in this repository).

**Decision.** Three layers.
1. **Core plugin** `apdlc-core`: the hook dispatcher registration, the generic skills (`/task`,
   `/investigate`, `/implement`, `/debug`, `/found`, `/review`, `/release`, `/apdlc`), the generic
   agents (independent verifiers, investigator, memory curator), the rule modules true everywhere.
2. **Packs**, one plugin per technology, switched on per Project: `apdlc-azure-devops`,
   `apdlc-tfvc`, `apdlc-gitlab`, `apdlc-dotnet`. Each brings its rule modules, tools and agents.
3. **Project layer** in each project root: `.agentic/` (answers, policy, economics, project config)
   and the project's own `.claude/` (cards, line rules, client policy, project agents).

This repository is the marketplace (`.claude-plugin/marketplace.json`), added once to the user
scope by the install script the user runs.

**Alternatives.**
1. User-scope files (`~/.claude/skills`, `agents`, `settings.json` hooks) copied by a script.
2. A full copy of `.claude/` per project (today's situation).
3. A single plugin with everything, configured per project.

**Trade-offs.**
- For: plugins are Claude Code's own versioned unit for skills, agents and hooks; hooks find their
  files through the plugin root, so no absolute path; packs keep GitLab clients free of Azure DevOps
  rules and the reverse.
- Against: plugin hooks merge with project hooks, so ordering must be explicit; a plugin update
  needs a reload; one more concept for the user.
- Alternative 1 has no versioning or per-project switch; 2 is the drift the user wants to leave;
  3 loads every technology's rules everywhere.

**Costs.** None beyond maintenance.

**Security and privacy.** The repository holds generic content only; each client's policy lives in
its project layer and is enforced by the core (ADR 0005). A pack that is not enabled for a Project
cannot act there.

**Migration.** The first Project keeps its `.claude/` working while each piece moves; its harnesses
must pass unchanged from the plugin before its local copy of a piece is removed (roadmap I1).

**Reason.** Native, versioned, per-project, reinstallable.

**Revisit when.** Claude Code changes the plugin model, or plugin hooks prove unable to express an
ordering the policy needs.
