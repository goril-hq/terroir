# Working in terroir

What the project is: `README.md`. Where it stands: `docs/implementation-roadmap.md` (Progress), the slice journal in `docs/progress-log.md`.
How to build, test, release: `docs/development.md`. Why things are as they are: the ADRs in
`docs/architecture-decisions/` and `docs/decision-log.md`; read the relevant ones before changing a
design, and record a new decision in the decision log rather than editing an accepted ADR.

## Rules

- **Generic content only.** No client, customer, host or person name, no machine path, no
  hardware detail. Those are parameters: `.env` (git-ignored) and each Project's `.agentic/`.
  Examples use the synthetic user `someone`, owner `someone`, repo `example`. Before every commit,
  run the private-name check against every registered Project (Git Bash):
  `MSYS_NO_PATHCONV=1 docker compose run --rm --no-deps -T terroir check-names --repo /terroir-repo --project /work/projects/<project>`
  It prints file and line only, never the name, and scans the whole tree, git-ignored files
  included; the pre-commit hook scans only what Git could commit (`--files-from`). Then
  `bash .github/scripts/hygiene.sh`.
- **No em dash** (U+2014) in text others read: a document (`.md`, `.markdown`, `.mdx`, `.txt`,
  `.rst`, `.adoc`, `.html`, `.htm`, or a file with no extension), a commit message, a pull request.
  A comma, a colon, parentheses or two sentences instead. Code and data files are free.
  `SPEC.md` is the user's normative text: edit it only on their word.
- **English**, absolute dates (`2026-11-28`), code identifiers in English.
- **Commits** only on the user's word, staged by named paths, Conventional Commits
  (`type(scope): subject`, a body saying why), no Claude signature or `Co-Authored-By`.
- **Anything that leaves the PC** (push, tag, pull request, merge, comment, a repository setting,
  a release) only on the user's word in the same turn. Hooks may require the marker
  `CLAUDE_REMOTE_WRITE_OK=1` on such a command: add it only after that word. **One word per
  pull request:** "ship it" (or `/pr-flow`) for a named change covers its commit, push, pull
  request and squash merge after full local checks and any requested CI pass, and nothing else: no tag, release, setting or
  comment, and no other change. A failing CI, a refused check or a diff that grew stops the flow
  and needs a new word.
- **Pull request flow** (local checks by convention, see `docs/development.md`):
  branch `type/subject`, pull request titled like a commit, squash merge after full local checks and any requested CI pass, then update
  local `main` and delete the branch. Never push to `main` directly, never force push it.
  The pull request and the merge go through `gh` with the marker (`gh pr create`,
  `gh pr merge --squash`), never the GitHub connector's write tools: the `github` pack refuses
  them. A merge is row R8, FORBIDDEN unless the Project's `.agentic/autonomy-policy.json` sets it
  above that (APPROVAL here, since 2026-12-09); if a merge is denied, the user merges.
  `/pr-flow` has the steps.
- **The running service is the user's.** Do not `docker compose build`, `up`, `restart` or `down`
  the `terroir` service without asking: the first Project's hooks call it, and while a shadow
  comparison runs (roadmap, I1) a rebuild would mix two versions in the measurement. The same
  holds for the native service: do not stop, restart or replace it without asking. Until the user's
  machine is migrated to v0.4.0, the running service and container are named `apdlc`: the same rule
  protects them. Until the clone's `.env` has the `TERROIR_*` names, the name check above fails closed: it
  runs nothing and names a variable that is missing.
  One-off `docker compose run --rm --no-deps` for a check is fine. Stop every process a check
  started (`dotnet build-server shutdown` after builds).
- **Worktrees** made by hand live in the user's temp folder, `%TEMP%\wt\<repo>\<name>`, never
  beside or inside the repository. The suite passes there: test sockets stay out of the
  profile's `AppData`, where a socket binds but cannot be connected to
  (`ServiceTestKit.SocketRoot`, override `TERROIR_TEST_SOCKET_ROOT`). Commit from the worktree, or
  name it literally (`cd '<path>' && git commit`, `git -C <path> commit`): the pre-commit hook
  checks that tree and refuses a path the shell expands (`"$W"`). For the manual name check in a
  worktree, give compose the main clone's `.env` (`docker compose --env-file <main clone>/.env
  run ...`). One worktree per branch, removed with
  `git worktree remove` once the branch is merged. Windows may clean that folder: push or commit
  often, keep nothing there that exists nowhere else.
- **Waiting on CI or a release:** poll the run's status in a background loop that exits when it
  completes; never a fixed sleep sized on a guess.

## Working on rules

- A rule change comes with vectors (`tests/vectors/`, format in its README) that fail before and
  pass after, and a few mutations to show the vectors catch a broken rule. Record the slice in
  `docs/progress-log.md` with its counts. The increment's row in the roadmap's Progress is
  updated once, in the release pull request, not by each slice.
- **Review path:** a task is reviewed once; a fix that only changes records or documents (the
  progress log, known gaps, a plan) needs no re-review. The review of the whole branch runs once
  per pull request.
- `dotnet test --configuration Release` runs the unit tests and every vector; warnings are errors.
  While working, run only the affected tests: `bash .github/scripts/affected-tests.sh <base>`
  prints the `--filter` (or `full`). The full suite runs once when the slice is done, and
  mutations only on the lines the change touched, once per pull request. Tests tagged
  `Category=Timing` run alone, in CI's `timing` job, never in the affected or normal runs.
  `rule-slice` has the commands.
- A command, method or tool name the rule cannot read before it runs is refused (fail closed).

## Tooling in `.claude/`

- **Hook** `hooks/pre-commit-check.sh` (PreToolUse on Bash): on `git commit`, runs hygiene and the
  private-name check and refuses the commit if either fails or cannot run. Fix the finding; never
  bypass it.
- **Skills**: `/pr-flow` ships a change through a branch and a pull request (the user's word starts
  it); `rule-slice` is the method for any rule or pack change; `/status` shows every live session,
  what it is for, what it waits on and the ship order (read-only); `/release-gate` replays the
  first Project's real calls through the released version and the new code
  (`tools/replay/gate.mjs`), before every release and before a pull request that changes shell
  reading (`src/Terroir.Core/Shell/`) merges. Its scratch data holds Project text: outside the
  repository, deleted after the gate.
- **Agents**: `mutation-tester` (do the vectors catch a broken rule?) and
  `design-conformance-reviewer` (does a change contradict an ADR or make a document stale?).
- **MCP** (`.mcp.json`): Microsoft Learn, for .NET 11, native AOT and xunit documentation. Never
  add a connector to a client Project from here: their AI policy forbids it without consent.

## Layout

`src/Terroir.Core` (rules, dispatcher, shell parsing, Project layer), `src/Terroir.Cli` (the `terroir`
program and service), `tests/` (xunit and JSON vectors), `templates/.agentic/` (per-Project
configuration), `.github/` (CI, release, Dependabot), `docs/` (design and decisions).
