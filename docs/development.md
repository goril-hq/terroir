# Development

How to build, test and publish the system (ADR 0003, 0008, 0012). Requires the .NET 11 SDK (pinned
in `global.json`). A user who only runs the system needs neither: the service install of
`docs/installation.md`. Every command and setting: `docs/usage.md`.

## Layout

| Path | Content |
|---|---|
| `Apdlc.slnx` | the solution |
| `src/Apdlc.Core` | the rules, the shell readers, the dispatcher, the Project layer and the stores (control state, claims), the shadow comparison, the platform layer and the privacy check |
| `src/Apdlc.Cli` | the `apdlc` command line and service entry point, published native AOT |
| `tests/Apdlc.Tests` | xUnit tests; synthetic data only (`synthetic` names, `Contoso` and similar) |
| `tests/vectors` | the JSON test vectors that prove the rules (format in its README) |
| `plugins/` | the `apdlc-core` plugin: hook registration and the hook script (ADR 0002) |
| `tools/replay` | the release gate's replay of real calls (its README) |
| `templates/.agentic` | the per-Project configuration a Project copies |
| `.github` | workflows, scripts, Dependabot and the ruleset file |
| `Directory.Build.props` | shared settings: `net11.0`, nullable, warnings as errors, invariant globalization |
| `Directory.Build.rsp` | `-nodeReuse:false` for every build: no MSBuild node may outlive a build |

## Commands

```
dotnet build Apdlc.slnx --disable-build-servers
dotnet test --configuration Release
dotnet publish src/Apdlc.Cli -c Release -r win-x64 -o artifacts/win-x64 --disable-build-servers
dotnet build-server shutdown
```

While working, run only the tests a change affects. The script prints the `--filter` expression, or
the word `full` when nothing narrow covers the change (the dispatcher, `ServiceRules`, the service,
the Project layer, a build file, a source file its map does not know):

```
filter=$(bash .github/scripts/affected-tests.sh origin/master 2>/dev/null)
if [ "$filter" = full ]; then dotnet test --configuration Release; else dotnet test --configuration Release --filter "$filter"; fi
```

The tests that assert elapsed time carry `[Trait("Category", "Timing")]`. The affected filter and
the `test` and `doc tests` jobs leave them out (`Category!=Timing`); CI runs them alone in job
`timing`. A local full `dotnet test` still runs them, and a loaded machine can fail them: run
`dotnet test --configuration Release --filter "Category=Timing"` on its own to judge them.

Native AOT for a Windows target needs the Visual Studio C++ build tools on the build machine; Linux
targets are built in the container image (I0, `Dockerfile`), macOS targets on a Mac.

After any build, no `dotnet`, `MSBuild` or `VBCSCompiler` process started by it may remain: check and
stop only what the build started, never the user's own (Rider owns the runtime).

## The container, the development loop

The container runs the binary built from the working tree, on TCP, with the host folders of `.env`
mounted: the loop for changing `apdlc` itself. Daily use runs the service install instead
(`docs/installation.md`, ADR 0012); run one or the other on a machine, never both (`apdlc doctor`
refuses it). The container is also the future sandbox runtime of background runs (decision log,
2026-11-29).

```
copy .env.example .env        # then set your host paths; .env is never committed
docker compose build
docker compose up -d
curl http://127.0.0.1:27613/health
docker compose exec apdlc apdlc doctor
docker compose down
```

- Port 27613 by default (7600 before 2026-11-29); `APDLC_PORT` in `.env` moves it, and the same
  value in Claude Code's settings `env` makes the hooks follow. The service refuses a browser
  request (an `Origin` header, or a `Host` other than `127.0.0.1`, `localhost` or `[::1]`).
- With no service install on the machine, the plugin's hook posts to the container over TCP. If
  a service install is present (its `service.json` exists), the hook uses its socket only.
- A native `apdlc serve` started by hand (`docs/usage.md`) is the other development form, used by
  the release gate below; it keeps its data in your own data root.

- From Git Bash, arguments that look like paths (`/backup`) are rewritten into Windows paths before
  Docker sees them: prefix the command with `MSYS_NO_PATHCONV=1`, or run it from PowerShell.
- The container never runs Git on a Windows checkout in a hook's path: through the bind mount it is
  about 100 times slower (`docs/spikes/2026-11-28-i0-container.md`).

## Host tuning (Windows, Docker Desktop on WSL 2)

An example profile for a development laptop, applied on the first PC on 2026-11-28; size it to the
machine. Host settings are the user's: each
change is made on his word, with a backup of the file beside it, and takes effect after
`wsl --shutdown` and a restart of Docker Desktop.

| File | Setting | Why |
|---|---|---|
| `%USERPROFILE%\.wslconfig` | `memory=8GB`, `processors=6`, `swap=4GB` | with WSL 2 these, not Docker Desktop's sliders, bound the VM; the service needs little, builds peak at 2 to 3 GB, and the rest stays for the IDE and Windows builds |
| same, `[experimental]` | `autoMemoryReclaim=gradual`, `sparseVhd=true` | memory the VM no longer uses goes back to Windows; new virtual disks shrink |
| `%APPDATA%\Docker\settings-store.json` | `AutoStart: true` | the container's hook fails closed while Docker is down (development form only), so Docker must start at sign-in |
| same | `AnalyticsEnabled: false`, `EnableDockerAI: false` | no usage telemetry; no AI assistant outside a Project's declared setup |
| same | `OpenUIOnStartupDisabled: true` | tray only at sign-in, no dashboard window |
| `%USERPROFILE%\.docker\daemon.json` | `builder.gc.defaultKeepStorage: 10GB`; `log-driver: json-file`, `log-opts: max-size 10m, max-file 3` | bounded build cache and container logs on a laptop disk |
| `compose.yaml` | `mem_limit: 256m`, `cpus: 1.0`, `pids_limit: 128` | the service uses about 20 MB; caps keep a fault from weighing on the host |

`.wslconfig` applies to every WSL distro on the machine, not only Docker's. Switching Docker's update
download off (Settings, Software updates) avoids an update restart in the middle of work; it was left
as it is, the user's choice.

## Add a rule or a pack

The method is `.claude/skills/rule-slice/SKILL.md`, the same for a person and for a Claude session:
vectors first, then the rule, then mutations, then the progress-log record.

1. **Vectors first.** Write the cases in `tests/vectors/` (format and layout in its README) and
   register the file in `GuardVectorTests` (a test that runs it against the rules it needs) and in
   `VectorFileTests.ExpectedCounts` (its count). Run them: they fail.
2. **The rule.** A rule implements `IRule` (`src/Apdlc.Core/Rules/IRule.cs`: an id, its hook events,
   whether it fails closed, `Evaluate`). Rules run in the order of the list `ServiceRules.Build`
   (`src/Apdlc.Core/Rules/ServiceRules.cs`): the dispatcher runs every rule of the event in that
   order and a refusal beats a question, so add yours where its place in the list is natural.
3. **A pack** is a `RemoteWritePack` listed in `RemoteWritesRule.KnownPacks`
   (`src/Apdlc.Core/Rules/RemoteWritesRule.cs`). Its patterns live beside its definition:
   `AzureDevOpsPack` and `TfvcPack` in `RemoteWritesRule.cs`, `GitHubPack` and `GitLabPack` in
   `ForgePacks.cs`. A pack is accepted in a Project's `packs` once it is in `KnownPacks`; `dotnet`
   is there with no rule.
4. **Mutations.** Break the lines the change touched in a few plausible ways, one at a time, run
   the affected tests (`.github/scripts/affected-tests.sh <base>` prints the `--filter`: the vectors and the changed files' test classes, or `full`), and
   check that a vector fails each time (the `mutation-tester` agent does it, once per pull
   request). A mutation no vector catches is a missing vector. While working, run the affected
   tests only; the full suite runs once when the slice is done, and in CI.
5. **Record.** The slice and its counts go in `docs/progress-log.md`; the increment's row in the roadmap's Progress is updated.

Pattern helpers: `Ps.Match` (`src/Apdlc.Core/Shell/Ps.cs`) ignores case, as PowerShell does;
`Ps.CMatch` is case-sensitive, as POSIX shells and most tools are. Use the one that matches the
shell the rule reads, since a case-folding match can let through, or refuse, what the other would
not.

## Checks before a commit

- `dotnet test` green, warnings as errors.
- `bash .github/scripts/hygiene.sh` clean (the pre-commit hook runs it): 1 no em dash in a document, 2 no real
  home folder, 3 no personal e-mail, 4 Markdown tables well formed, 5 a status line on every plan, 6 every workflow action
  pinned by commit SHA.
- No private name in the repository (UR-06): run, for every registered Project,
  `apdlc check-names --repo <this repository> --project <project root>`. It reads the names from
  the Project's own `.agentic/project.json` and reports only file and line, never the name. With
  `--files-from -` it scans only the paths given on stdin; fed by `git ls-files -co
  --exclude-standard` (as the pre-commit hook does), it leaves out git-ignored local files such
  as `.env` or `.agentic/`, which can never be committed. Without it, it scans the whole tree.
  The hook refuses a commit when no Project is registered; `APDLC_PRECOMMIT_NO_PROJECT_OK=1` accepts
  that, but the hook reads it from the environment of the Claude Code process, so start Claude Code
  with it set, or commit from your own terminal (a prefix on the command does not reach the hook).
- No em dash in a document written for this repository (`.md`, `.markdown`, `.mdx`, `.txt`, `.rst`,
  `.adoc`, `.html`, `.htm`, or no extension) or in a commit message. Code and data files are free.
- Commit messages follow Conventional Commits: `type(scope): subject` (feat, fix, docs, test, chore,
  refactor, build, ci, perf), the body saying why.

## Release gate: replay of real calls

Before a release, and before a pull request that changes PowerShell or shell reading
(`src/Apdlc.Core/Shell/`) merges, the change is replayed on what a registered Project really did
(`tools/replay/`, its README). Vectors prove the cases someone thought of; the replay proves the
ones nobody did. The procedure is the `/release-gate` skill (`.claude/skills/release-gate/SKILL.md`):
when to run it, the steps, how to classify a failure. Outputs hold the Project's text: they go to
a scratch folder outside this repository, never into a commit.

1. Build the new code into a folder outside the repository:
   `dotnet build src/Apdlc.Cli -c Release -o <scratch>/bin-new --disable-build-servers`. The
   released version is its published binary: given `--base-version` and no `--base`, the driver
   downloads it with `gh` (`--base-repo <owner/repo>`, default this clone's origin) and checks it
   against the release's `SHA256SUMS`. Only when no binary is published, build the released commit
   (`git archive <released commit> | tar -x -C <scratch>/base-src`, the same build into
   `<scratch>/bin-base`) and give `--base`.
2. `node tools/replay/gate.mjs --transcripts <transcript folder of the Project> --base-version <X.Y.Z> --new <scratch>/bin-new --packs <packs>`
   extracts the calls, serves each build natively (enforce mode, its own data root, the Project's
   packs, no path map, ports 7611 and 7612), replays the new code alone first and then the released
   version, compares, writes the summary, stops both services and deletes their state. The running
   `apdlc` container and the installed native service are not touched; a port already in use is
   refused. Later in the same release cycle,
   `node tools/replay/gate.mjs --calls latest --base-version <X.Y.Z> --new <scratch>/bin-new --packs <packs>`
   reuses the kept extraction and the released version's stored verdicts (keyed by its version, the
   calls, the packs and the Project configuration), and replays only the new code.
3. The gate: zero calls the new code refuses and the released version let through; questions to
   the user no more per session than the released version asks, or at most one per session (the
   goal; on its own not a gate); p99 latency
   under 100 ms. Every new refusal is classified, a real catch or a false block, and a false block
   becomes a vector before it is fixed in the intent layer. A deadline refusal the driver's retry
   does not repeat is a standby gap (the machine slept), not a verdict.
4. Delete the run folder once the refusals are classified, and the scratch folder
   (`gate.mjs --forget`) after the release.

## Continuous integration

Each push to `master` and each pull request runs every workflow below; what a change cannot break is skipped inside the jobs:

- **hygiene** (`.github/workflows/hygiene.yml`, always): no em dash, no real user's home folder, no
  personal e-mail in a tracked file, every Markdown table row as wide as its header, every plan with
  a status line under its title, every action pinned by commit SHA (`.github/scripts/hygiene.sh`).
  The private-name check stays local: its name lists never leave the PC. Job **doc tests** runs the test classes that read documents
  (`UsageDocTests`, `SkipHonestyTests`, `CiScriptTests`, `AffectedTestsScriptTests`, `DocTestsJobTests`, `HereStringWriteTests`), since a change made
  only of documents skips the steps of `ci`; `DocTestsJobTests` fails when a class that reads a document is
  missing from the job's filter.
- **ci** (`.github/workflows/ci.yml`). Its first job, **changes**, lists the changed files and asks
  `.github/scripts/code-changed.sh` whether any needs ci. When the change holds only documents
  (`*.md` at the root, `docs/`, the templates' `.md`), GitHub settings (Dependabot, release
  categories, rulesets) or the Claude Code tooling (`.claude/`, `.mcp.json`), the jobs below
  still start but skip every step and pass: a job skipped as a whole, or a workflow skipped by a
  path filter, never reports its check, and a required check that never reports blocks the merge.
  A manual run, or a base commit the checkout does not hold, runs everything.
  - **test** on Windows and Linux: the full suite without the `Category=Timing` tests, then the native AOT build and a smoke run of
    the binary. On Linux the path-based tests see Windows host paths through a path map, as the
    container does (`tests/Apdlc.Tests/HostFixture.cs`). Skipped tests are pinned per job in
    `tests/expected-skips/<rid>.txt` and checked by `.github/scripts/expected-skips.sh` after the
    Tests step. A test that starts or stops skipping on a runner goes into or out of that file under
    a `#` reason line, with the names taken from the `test-results-<rid>` artifact (uploaded on
    every run). Both lists are confirmed by CI run 49875463796 (2026-12-16). The three
    `Category=WindowsUnelevated` tests skip on the elevated Windows runner and run in every local
    `dotnet test` on the development PC (decision log 2026-12-16).
  - **timing** on Windows and Linux: the tests tagged `Category=Timing` (they assert elapsed time:
    median-of-five budgets, deadlines), alone, with test collections run one at a time and a runner
    of their own, so a loaded machine does not fail them. Thresholds are unchanged. A run that ran
    none fails. Its check names are `timing (windows-latest)` and `timing (ubuntu-latest)`; both
    join the `master` ruleset's required list (`.github/rulesets/master.json`) after five green runs
    in a row on `master` (decision log 2026-12-19). Both systems stay: CI is free on this public
    repository, and Windows is where the guard runs and reads PowerShell.
  - **image**: the amd64 image built and smoke-tested. The arm64 image runs on demand (Actions, run
    workflow, arm64), since emulation is slow.

Why: Actions minutes are counted double on Windows and ten times on macOS, and the free plan
gives 2,000 a month; one busy day of full runs used about 480 (2026-11-28).

## Dependency updates

`.github/dependabot.yml` opens pull requests every Monday for the NuGet packages, the .NET SDK in
`global.json` and the workflow actions. Minor and patch versions come grouped, one pull request per
ecosystem; a major version comes alone. They go through CI like any other change. Every workflow
action is pinned by the commit SHA of a release, written `owner/repo@<40 hex> # vX.Y.Z` (a tag can
move, a commit cannot); hygiene check 6 refuses an unpinned one. The `github-actions` entry of
`dependabot.yml` updates the SHA and its version comment together. The base images
are pinned in the `Dockerfile` by the digest of their multi-platform index, and Dependabot proposes
the new digests the same way (decision log, 2026-11-28).

## Releases

`.github/workflows/release.yml` runs on a tag `vX.Y.Z`, which must equal `<Version>` in
`Directory.Build.props`:

- the image `ghcr.io/<owner>/apdlc` for `linux/amd64` and `linux/arm64` (arm64 under emulation),
  tagged `X.Y.Z`, `X.Y` and `latest`, with build provenance and an SBOM;
- a GitHub release with the native binaries the service install uses (ADR 0012): `linux-x64` and `linux-arm64`
  taken from the image build itself, `win-x64` and `win-arm64` built on their runners, and
  `SHA256SUMS`. Each binary is smoke-tested where the runner can run it. The release waits for
  those only: `osx-arm64` and `osx-x64` (macOS is untested) are built on GitHub's macOS runners and
  attached with their sums once both have built, so a release stays without them when those runners
  never start (decision log, 2026-12-10).

The release notes are the version's section of `CHANGELOG.md` (highlights, install or upgrade,
known limits), followed by the artifacts and the list of merged pull requests, grouped by
`.github/release.yml`. The workflow stops if the section is missing.

To release: in one pull request, raise `<Version>` and turn `[Unreleased]` in `CHANGELOG.md` into
`[X.Y.Z] - <date>`; then tag the merge commit (`git tag -a vX.Y.Z <commit>`,
`git push origin vX.Y.Z`). The release waits for a green `ci` run on the tagged commit (job `gate`,
`.github/scripts/require-green-ci.sh`: it waits up to 90 minutes for a run in progress, fails after
five minutes with the command to start one when there is none, and fails after five minutes of
listing errors with the last error). Every commit to `master` gets a `ci` run, documents only
included; when one has none (a run cancelled or lost), start one on the tag
(`gh workflow run ci.yml --ref vX.Y.Z`) and re-run the release. A pull
request that changes the `Dockerfile` runs it as a dry run that
builds the image only; one that changes the workflow builds everything. Neither publishes.

The repository is public, and so is the package once its first release under this repository is
out (check its visibility in the package settings after that release). To run the published image
instead of a local build, point `image:` in `compose.yaml` at `ghcr.io/<owner>/apdlc@<digest>` (the
digest is in the release notes). The releases up to v0.3.x stay in the earlier private repository
(decision log, 2026-12-18).

## Pull requests into a protected master

`master` changes only through a pull request whose seven required checks passed (`hygiene`,
`doc tests`, `test (windows-latest)`, `test (ubuntu-latest)`, `image`,
`service install (windows-latest)`, `service install (ubuntu-latest)`) on a branch up to date
with `master`. No force push, no deletion, linear history
(squash merges only), conversations resolved. No approval is required while there is one
maintainer. The rule set is kept in `.github/rulesets/master.json` and **enforced by GitHub since
2026-12-18** (decision log). A change to it is made in the file first, then applied in the
repository settings (Rules, Rulesets, `master`, or Import a ruleset).

Every required check reports on every pull request: `ci` has no path filter and skips the steps,
not the jobs, of a change made only of documents (Continuous integration). A new job that must be
required follows the same pattern, or a documents-only pull request waits forever.

The flow: a branch named `type/subject` (for example `ci/dependabot`), commits in Conventional
Commits, a pushed branch, a pull request titled like a commit (a squash merge makes the title the
commit subject), merged once CI is green.

**The route from a Claude Code session** (`/pr-flow`, decision log 2026-12-09): the GitHub CLI.
`gh pr create` opens the pull request, `gh pr checks <n> --watch` waits for CI, and
`gh pr merge <n> --squash --match-head-commit <sha>` merges it; the two writes carry the approval
marker and the user confirms each in Claude Code's own prompt. The GitHub connector's write tools
are not used: the `github` pack refuses them once the service enforces. `gh` must be installed and
signed in (`gh auth login`, in the user's own terminal). A merge is row R8 of the autonomy matrix,
FORBIDDEN by default, marker included: it goes through `gh` only where the Project's
`.agentic/autonomy-policy.json` sets R8 above FORBIDDEN (this repository's Project sets APPROVAL,
since 2026-12-09), otherwise the user merges. The marker is transitional (ADR 0006): the route is
revised when action IDs replace it (I2).

## Measured

- 2026-11-28, I0 skeleton, win-x64 native AOT: 1.9 MB binary, about 42 ms per start (Windows
  PowerShell 5.1 on the same PC: about 370 ms).
