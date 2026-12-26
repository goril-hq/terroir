# Rename to terroir: implementation plan

**Status:** in progress: Task 1 merged in #18, Tasks 2 to 9 in #27; Task 10: v0.4.0 released and installed 2026-12-26, its Step 3 still open for one check, an unticked step elsewhere is still open

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** the product `apdlc` (repository `agentic-pdlc`) becomes `terroir`: program, service, accounts,
paths, variables, plugin, image, repository and documents, with a migration that moves the installed
service and its audit data without a gap in protection.

**Architecture:** a clean switch, no aliases. The guard learns the new names first (Task 1, shipped
with P1, after P0), so the running service protects `terroir` paths before they exist.
Then one branch renames everything, adds a refusal for leftover `APDLC_*` variables and a `migrate`
service script; it ships as v0.4.0, before enforce (decision 4). The repository is renamed last.

**Tech stack:** .NET 11 native AOT (C#), xunit, JSON vectors, POSIX sh and PowerShell service
scripts, GitHub Actions, GHCR.

**Spec:** the decisions below (user, 2026-12-16); there is no separate design document. Task 9 records
them in `docs/decision-log.md`.

## Decisions (user, 2026-12-16)

1. The name is written all lowercase: `terroir`, never "Terroir", in prose, paths, commands, names.
2. Only where .NET requires PascalCase: projects, namespaces and types are `Terroir.Core`,
   `Terroir.Cli`, `Terroir.Tests`.
3. Clean switch: new names only. A migration script moves an install from `apdlc` to `terroir`. Any
   `APDLC_*` variable still set makes `terroir` refuse to start, naming the variable.
4. Ships as v0.4.0, after the v0.3.1 release and before the switch to enforce. Slot in the project
   order (`2026-12-16-audit-remediation.md`, R5): P0, then P1, then v0.3.1 (Task 1 with the release
   gate fixes), then the rename (Tasks 2 to 10) as v0.4.0 in one window with no other branch open,
   then enforce, then the runtime-edge refactor and everything after it (runtimes phase B, P2 code,
   CISO track, P3), written in the new names. Amended by the user on 2026-12-18 (decision log):
   first written with enforce before the rename.
5. The GitHub repository is renamed from `agentic-pdlc` to `terroir`, last, on the user's word.
   Superseded on 2026-12-18 (decision log): the repository moved early, as the public
   `goril-hq/terroir` with a fresh history; `agentic-pdlc` stays private as the archive. The code
   rename (Tasks 1 to 9) keeps its slot.
6. terroir is a GoRil product. GoRil is the company; each of its products carries its own name
   (Canope is another). The company name keeps its own spelling, `GoRil`; the logo does not carry it.

## Global constraints

- Name map (every occurrence, every file the task touches):

  | old | new |
  |---|---|
  | `apdlc` (program, service, Linux user, compose service) | `terroir` |
  | `apdlc.exe`, `apdlc.sock`, `apdlc.service`, `apdlc.plist`, `apdlc.rundir.plist` | `terroir.exe`, `terroir.sock`, `terroir.service`, `terroir.plist`, `terroir.rundir.plist` |
  | `NT SERVICE\apdlc`, `_apdlc`, `_apdlc-clients`, `apdlc-clients` | `NT SERVICE\terroir`, `_terroir`, `_terroir-clients`, `terroir-clients` |
  | `APDLC_<X>` | `TERROIR_<X>` (same suffix) |
  | `X-Apdlc-Nonce` | `X-Terroir-Nonce` |
  | `apdlc-core` plugin, `apdlc` marketplace | `terroir-core`, `terroir` |
  | `ghcr.io/<owner>/apdlc`, `agentic-pdlc/apdlc:<v>` | `ghcr.io/<owner>/terroir`, `terroir/terroir:<v>` |
  | `apdlc-<version>-<os>-<arch>` release files | `terroir-<version>-<os>-<arch>` |
  | `apdlc-data-<stamp>Z.zip` backups | `terroir-data-<stamp>Z.zip` |
  | `$__apdlc_searched__` | `$__terroir_searched__` |
  | `/apdlc-repo` mount | `/terroir-repo` |
  | `Apdlc.*` namespaces and projects | `Terroir.*` |
  | `apdlc-evidence/1`, `apdlc-onboarding/1` (CISO evidence bundle and onboarding pack schemas, not yet built) | `terroir-evidence/1`, `terroir-onboarding/1` |
  | `apdlc-evidence` (signature namespace of evidence reports, `ssh-keygen -Y -n`) | `terroir-evidence` |
  | `apdlc-release` (signature namespace of release sums, `ssh-keygen -Y -n`) | `terroir-release` |

- Names planned before the rename and built after it (the CISO track, release signing in the audit remediation's P2 process Task 7) are created directly in their `terroir` form from the map above; no `apdlc` form of them ever ships.
- Unchanged: the default port `27613`, the Project folder `.agentic/`, the vector format id `apdlc-vectors/1` (existing vector files and their tests keep it), every rule id (`core.*`,
  pack ids), the audit record format.
- History is not rewritten: existing rows of `docs/decision-log.md`, accepted ADRs (record a change in
  the decision log instead), `docs/spec-history/`, `audit/`, `CHANGELOG.md` entries before v0.4.0,
  and `docs/superpowers/specs|plans` dated before 2026-12-16. `SPEC.md` has no hit; it stays untouched.
- Project rules hold: no em dash in documents, commits only on the user's word (each "Commit" step
  below waits for it), staged by named paths, Conventional Commits, no Claude signature; anything that
  leaves the PC (push, pull request, merge, tag, release, repository rename) only on the user's word
  in the same turn, with `CLAUDE_REMOTE_WRITE_OK=1` after it.
- Never rebuild, restart or stop the user's running `apdlc` service or container; checks use one-off
  `docker compose run --rm --no-deps` or a test build. `dotnet build-server shutdown` after builds.
- `dotnet test --configuration Release` green, warnings as errors, after every task.

## Review focus

1. **A squatted `terroir` folder or account at migration** (a session made `C:\ProgramData\terroir`
   or a `terroir` user before the admin runs it): the migration refuses, exactly as install refuses a
   pre-existing layout it does not own. Pinned in Task 6.
2. **An `APDLC_*` variable left behind** (user, machine, a systemd `Environment=`, a launchd plist, a
   Claude Code settings `env` block): `terroir` serve, the hook and every CLI command refuse with the
   variable's name and its `TERROIR_` replacement, never silently ignore it. Pinned in Task 4.
3. **A migration stopped half way** (error after the old service stopped): rerunning it finishes the
   job; the old service is removed only after the new one answers `doctor`; the old data root is kept
   renamed, never deleted. Pinned in Task 6.
4. **The old `apdlc-core` plugin still enabled in a Project** after migration: its hook finds no
   socket and fails closed; `terroir doctor` names the plugin and the reinstall command. Pinned in
   Task 7.
5. **Audit continuity**: `terroir compare` and the shadow read reach back across the rename and read
   records the `apdlc` service wrote. Pinned in Task 5.

---

### Task 1: The guard protects the new names before they exist (rule slice, with P1)

Follow the `rule-slice` skill. Starts once P0 is merged (P0 changes `KillSwitchRule.cs` too) and ships
in the P1 release, so the installed `apdlc` service protects the `terroir` paths before the migration.

**Files:**
- Modify: `src/Apdlc.Core/Rules/KillSwitchRule.cs` (`LiftCommand`, `ControlFile`)
- Modify: `src/Apdlc.Core/Rules/GuardPaths.cs` (`UnsureNames`, and every pattern naming the install
  layout or the plugin folder)
- Test: `tests/vectors/core/self-protection-service.json`, `tests/vectors/core/self-protection.json`,
  `tests/vectors/core/guard-files.json`

- [ ] **Step 1: Write the failing vectors.** For each existing vector that names an `apdlc` install
  path, the plugin folder or a lift command, add its `terroir` twin with the same expected decision:
  `terroir resume`, `"C:\Program Files\terroir\terroir.exe" restore github`, a write to
  `C:\ProgramData\terroir\data\control.json` and `/var/lib/terroir/control-log.jsonl`, `mkdir
  C:\ProgramData\terroir`, a write under `plugins/terroir-core/hooks/`, the 8.3 short form of
  `terroir-core`. Negative twins too: `grep terroir resume notes.md` passes as `apdlc` does.
- [ ] **Step 2:** `dotnet test --configuration Release --filter VectorRule` fails on the new vectors.
- [ ] **Step 3:** `LiftCommand` becomes `\b(apdlc|terroir)(\.exe)?…`, `ControlFile` matches
  `[\\/](apdlc|terroir)[\\/]data[\\/]…`; `UnsureNames` gains `"terroir-core"`; each layout pattern
  matches both names.
- [ ] **Step 4:** the full suite passes; run the `mutation-tester` agent on both rules (drop the
  `terroir` branch of each regex: some vector must fail). Record the slice and its counts in the
  roadmap Progress section.
- [ ] **Step 5: Commit** `feat(guard): protect the terroir names before the rename`.

### Task 2: C# rename, no behaviour change

**Files:**
- Move: `src/Apdlc.Core` to `src/Terroir.Core`, `src/Apdlc.Cli` to `src/Terroir.Cli`,
  `tests/Apdlc.Tests` to `tests/Terroir.Tests`, `Apdlc.slnx` to `terroir.slnx`, each `.csproj` file
- Modify: every `namespace Apdlc.` and `using Apdlc.`, `Directory.Build.props`, `InternalsVisibleTo`,
  `.github/workflows/*.yml` project paths, `Dockerfile` build paths, `docs/development.md` paths

- [x] **Step 1:** `git mv` the folders and files; rename namespaces and type names that carry
  `Apdlc` (for example `Answer.Apdlc` in `Doctor.cs` becomes `Answer.Terroir`). `AssemblyName` stays
  `apdlc` in this task.
- [x] **Step 2:** `dotnet test --configuration Release` passes with the same test count as before.
- [x] **Step 3:** `git grep -n 'Apdlc' -- src tests` prints nothing.
- [x] **Step 4: Commit** `refactor: rename the C# projects and namespaces to Terroir`.

### Task 3: Runtime names

**Files:**
- Modify: `src/Terroir.Cli/Terroir.Cli.csproj` (`AssemblyName` `terroir`)
- Modify: `src/Terroir.Core/Platform/InstallLayout.cs`, `DataRoot.cs`, `Backup.cs`, `PathMap.cs`,
  `ServiceSettings.cs`, `ServiceMode.cs`; `src/Terroir.Cli/NonceDoor.cs`, `DoorClient.cs`,
  `ServiceClient.cs`, `Program.cs` (help text); `src/Terroir.Cli/ServiceScripts/windows.ps1`,
  `linux.sh`, `macos.sh`; `src/Terroir.Core/Rules/*.cs` messages and `CoreRules.SearchedMarker`;
  `plugins/apdlc-core/hooks/send.sh` (variables and socket layout change with the service; the
  folder itself moves in Task 7)
- Test: `InstallLayoutTests.cs`, `DataRootTests.cs`, `ServiceSettingsTests.cs`,
  `ServiceScriptsTests.cs`, `NonceDoorTests.cs`, `CliTests.cs`, `HookScriptTests.cs`, and every
  vector whose command or message names `apdlc`

- [x] **Step 1:** update the tests to the name map (layout paths per OS, accounts, groups, socket,
  data root `%LOCALAPPDATA%\terroir\data`, `TERROIR_*` names, header `X-Terroir-Nonce`, backup file
  name). They fail.
- [x] **Step 2:** apply the name map to the code and the three service scripts.
- [x] **Step 3:** `dotnet test --configuration Release` passes; `git grep -n -i 'apdlc' -- src tests`
  prints only `KillSwitchRule.cs` and `GuardPaths.cs` (Task 1's old-name branch, removed in Task 8)
  and the vectors of Task 1.
- [x] **Step 4:** native AOT publish for the host RID; `terroir help` and `terroir version` run.
- [x] **Step 5: Commit** `feat!: rename the program, service and its layout to terroir`.

### Task 4: Leftover `APDLC_*` variables are refused

**Files:**
- Create: `src/Terroir.Core/Platform/LegacyNames.cs`
- Modify: `src/Terroir.Cli/Program.cs` (first thing in `Main`), the serve entry point,
  `plugins/apdlc-core/hooks/send.sh` (moved to `plugins/terroir-core` in Task 7)
- Test: `tests/Terroir.Tests/LegacyNamesTests.cs`, `HookScriptTests.cs`

**Interfaces:**
- Produces: `public static string? LegacyNames.Refusal(IHostEnvironment host)`: `null` when no
  variable named `APDLC_*` is set (any case), else one message listing each such variable with its
  `TERROIR_` replacement.

- [x] **Step 1:** tests: `Refusal` is null on a clean host; with `APDLC_PORT=1` it returns a message
  containing `APDLC_PORT` and `TERROIR_PORT`; with `apdlc_mode` set (lower case) it refuses too; with
  both `APDLC_SOCKET` and `TERROIR_SOCKET` set it still refuses. `CliTests`: `terroir doctor` with
  `APDLC_DATA` set exits 2 and prints the message on stderr. `HookScriptTests`: `send.sh` with
  `APDLC_SOCKET` set exits 2 (Claude Code's blocking code) and names the variable.
- [x] **Step 2:** run them; they fail.
- [x] **Step 3:** implement `LegacyNames.Refusal`; `Main` and serve exit 2 with it; `send.sh` checks
  `env | grep -i '^APDLC_'` first.
- [x] **Step 4:** the suite passes.
- [x] **Step 5: Commit** `feat: refuse leftover APDLC_ variables`.

### Task 5: Audit continuity

**Files:**
- Test: `tests/Terroir.Tests/ShadowComparisonTests.cs`, fixture
  `tests/Terroir.Tests/Fixtures/audit-v0.3.0.jsonl` (a few records taken from a v0.3.0 test run, no
  real data)

- [x] **Step 1:** test: `compare` over a data root holding the v0.3.0 fixture and new records pairs
  both and counts them, as it does for one version.
- [x] **Step 2:** if it fails, fix the reader (expected: passes, since the record format is
  unchanged); keep the test either way.
- [x] **Step 3: Commit** `test(shadow): read audit records written before the rename`.

### Task 6: `terroir service script migrate`

**Files:**
- Modify: `src/Terroir.Cli/ServiceScripts/windows.ps1`, `linux.sh`, `macos.sh` (new action
  `migrate`), `src/Terroir.Cli/ServiceScripts.cs` (`Actions`), `src/Terroir.Cli/Doctor.cs`
- Modify: `.github/workflows/ci.yml` (`service-install`: install the published v0.3.x `apdlc`
  release, then migrate)
- Test: `ServiceScriptsTests.cs`, `DoctorTests.cs`

The script takes the new binary and `SHA256SUMS` like `upgrade` does and runs elevated. In order:
1. Refuse unless an `apdlc` install is present and healthy (service registered, layout owned as
   install leaves it) and the `terroir` layout, account and group are either absent or exactly what
   a previous run of this script left (owner, ACL, marker file `migrated-from-apdlc` in the config
   folder). Anything else: refuse, name it, change nothing.
   The guard does not stop a session from creating an empty `C:\ProgramData\terroir` (or `/opt`,
   `/etc`, `/var/lib` forms) before this runs (Task 1, sps-212 to 214): check the owner of every
   pre-existing folder, never only that it exists.
2. Stop the `apdlc` service; copy (not move) its data root to the `terroir` one, then the config
   (`service.json`: `port`, `mode`, `packs`, `projects`; `socket` dropped if it was the default).
3. Run install's own steps for `terroir` (account, group, ACLs, nonce folder, service), re-grant each
   Project listed, start it.
4. `terroir doctor` must answer; if not, stop `terroir`, restart `apdlc`, exit non-zero.
5. Then uninstall `apdlc` (service, account, group, binary), rename its data root to
   `apdlc.migrated-<UTC stamp>`, never delete it; print the plugin steps of Task 7.

- [x] **Step 1:** tests on the rendered scripts (as the existing ones do): `migrate` is in `Actions`;
  each script refuses a `terroir` config folder without the marker; deletes nothing under the old data
  root; checks `doctor` before uninstalling `apdlc`; rerun after step 3 skips steps 2 and 3.
  `DoctorTests`: an `apdlc` service still registered is reported with the `migrate` command.
- [x] **Step 2:** run them; they fail.
- [x] **Step 3:** write `migrate` in the three scripts, reusing their install and uninstall functions.
- [ ] **Step 4:** the suite passes; push the branch only on the user's word and read the
  `service-install` job on Windows and Linux (poll in a background loop, never a fixed sleep).
- [x] **Step 5: Commit** `feat(service): migrate an apdlc install to terroir`.

### Task 7: Plugin, hooks, compose and image

**Files:**
- Move: `plugins/apdlc-core` to `plugins/terroir-core`
- Modify: `.claude-plugin/marketplace.json`, `plugins/terroir-core/.claude-plugin/plugin.json`,
  `hooks/hooks.json`, `hooks/send.sh`; `.claude/hooks/pre-commit-check.sh`, `.claude/agents/*`,
  `.claude/skills/*`; `compose.yaml` (service `terroir`, image `terroir/terroir:<v>`, mount
  `/terroir-repo`), `Dockerfile`, `.env.example`; `.github/workflows/release.yml` (image and file
  names); `src/Terroir.Cli/Doctor.cs` (plugin check)
- Test: `PluginTests.cs`, `HookScriptTests.cs`, `DoctorTests.cs`

- [x] **Step 1:** tests: the marketplace lists `terroir-core` at `./plugins/terroir-core`; `doctor`
  reports an enabled `apdlc-core` plugin with
  `claude plugin uninstall apdlc-core` and the `terroir-core` install command.
- [x] **Step 2:** fail, implement, pass.
- [x] **Step 3:** `bash .github/scripts/hygiene.sh` passes. The pre-commit hook still finds the
  installed `apdlc` until the cut-over: keep both layouts in its lookup until Task 8.
- [x] **Step 4: Commit** `feat!: rename the plugin, hooks, compose service and image to terroir`.

### Task 8: Drop the old names from the guard

**Files:** `KillSwitchRule.cs`, `GuardPaths.cs`, the Task 1 vectors, `.claude/hooks/pre-commit-check.sh`

- [ ] **Step 1:** turn Task 1's `apdlc` vectors into the plain negative case they now are (an
  `apdlc resume` after migration names no program of ours: decision as for any unknown program),
  keep the `terroir` ones; remove the `apdlc` branch of each regex and of the hook's lookup.
- [ ] **Step 2:** suite and `mutation-tester` pass; counts in the roadmap.
- [x] **Step 3:** `git grep -n -i 'apdlc' -- . ':!docs/spec-history' ':!audit' ':!CHANGELOG.md'
  ':!docs/decision-log.md' ':!docs/architecture-decisions' ':!docs/superpowers'` prints only Task 4
  and Task 6 code (the refusal and the migration) and their tests.
- [x] **Step 4: Commit** `refactor(guard): drop the apdlc names`.

### Task 9: Documents, logo and decision record

**Files:**
- Modify: `README.md` (title `terroir`, the lockup `assets/brand/terroir-lockup.svg` as header, the
  line "A GoRil product.", one line saying it was named `apdlc` up to v0.3.x), `CLAUDE.md`
  (commands), `docs/*.md` (living documents), `templates/.agentic/*`,
  `docs/implementation-roadmap.md`
- Modify: `src/Terroir.Cli/Terroir.Cli.csproj` (`<ApplicationIcon>` to `assets/brand/terroir.ico`,
  Windows RIDs only)
- Modify: `Directory.Build.props`: `<Product>terroir</Product>`, `<Company>GoRil</Company>`,
  `<Authors>GoRil</Authors>` (replaces `agentic-pdlc`), `<Copyright>Copyright 2026 GoRil</Copyright>`.
  They become the assembly attributes and, on Windows, the file's version details.
- Modify: `.github/workflows/release.yml`, `docker/metadata-action` labels:
  `org.opencontainers.image.vendor=GoRil`, `org.opencontainers.image.title=terroir`
- Add, on the user's word about the licence (open source or all rights reserved): `LICENSE` naming
  GoRil as the copyright holder
- Add: `assets/brand/` (already made: SVG set, PNGs, `terroir.ico`, social preview)
- Modify: `docs/decision-log.md` (the decision row of 2026-12-16 stays as it is; add one row for the release and the cut-over,
  reference this plan), `CHANGELOG.md` (v0.4.0, breaking: every name in the map, the migration, the
  `APDLC_*` refusal)

- [x] **Step 1:** apply the name map to the living documents; leave history as the constraints say.
- [x] **Step 2:** `grep -c $'\xe2\x80\x94'` on every changed document prints 0; `Terroir` with a
  capital appears only in C# identifiers (`git grep -n 'Terroir' -- '*.md'` shows code spans only).
- [ ] **Step 3:** the private-name check against every registered Project, then `hygiene.sh`.
- [ ] **Step 4:** publish for `win-x64`; Explorer shows the icon on `terroir.exe`, and its
  Properties, Details tab shows product `terroir`, company and copyright `GoRil` (if native AOT
  leaves the version details out, record it and keep the attributes); `docker inspect` on the
  built image shows the `vendor` label.
- [ ] **Step 5:** `design-conformance-reviewer` on the branch: no ADR contradicted without a decision
  log row, no stale document.
- [ ] **Step 6: Commit** `docs: rename to terroir, with its logo`.
- [ ] **Step 7: GitHub social preview**, once v0.4.0 is released. The repository's social preview
  (the card a link to `goril-hq/terroir` shows) becomes `assets/brand/terroir-social-preview.png`
  (1280 x 640, 18 KB: inside GitHub's 1280 x 640 and 1 MB). GitHub offers no API for it: the user
  uploads it in the repository's Settings, General, Social preview, Edit, Upload an image. It is a
  repository setting, so it is the user's step, or a session's on the user's word in that turn.
  Check: a link to the repository pasted in a chat or a search shows the terroir card.

### Task 10: Release and cut-over (each remote step on the user's word)

- [x] **Step 1:** pull request `feat!: rename apdlc to terroir`, squash merge once CI is green
  (`/pr-flow`).
- [x] **Step 2:** tag and release v0.4.0; check the release has `terroir-*` files and the image
  `ghcr.io/<owner>/terroir`. Done 2026-12-26 with the Windows and Linux files. The macOS files are missing
  (no hosted Mac took one of the two builds), and the image is refused to a client that is not signed in.
- [ ] **Step 3:** the user runs `terroir service script migrate` elevated; then
  `claude plugin uninstall apdlc-core` and installs `terroir-core` in each Project; `terroir doctor`
  elevated and not elevated is clean; one hook call per Project is recorded in the audit. Done
  2026-12-26 except the last check: a recorded hook call per Project is not confirmed yet.
- [x] **Step 4:** done early (2026-12-18): the repository is `goril-hq/terroir` already, nothing to
  rename.
- [x] **Step 5:** roadmap Progress: v0.4.0 installed at its UTC time; memory updated.
