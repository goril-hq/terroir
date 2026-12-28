# Progress log

The journal of the work, one entry per slice, grouped by increment (`docs/implementation-roadmap.md`
says what the increments are and holds one status row for each). Entries are appended newest last,
in date order within an increment. Counts are the totals after the slice.

## I0 Foundations

- **Program and vectors** (2026-11-28): .NET 11 solution, `apdlc version`, `doctor` (skeleton),
  `check-names`; native AOT win-x64 (1.9 MB, about 42 ms per start). 551 test vectors extracted
  from the old guards (430 here, anonymised; 121 kept in the first Project), **replayed against the
  old guards: 551 of 551 match**.
- **Container** (2026-11-28): `apdlc serve` (health, hook endpoint skeleton, path-map probe),
  `health`, `backup`, `uninstall-hint`, the path map; `Dockerfile` and `compose.yaml` (loopback
  port, read-only root, no capabilities, non-root user); the image built and run healthy. 52
  tests.
- **Spikes** (`docs/spikes/2026-11-28-i0-container.md`): the curl hook fails closed in POSIX
  shells and `cmd` (PowerShell 7 needs its own form); the path map works for every host spelling;
  Git on Windows bind mounts is about 100 times slower, so rules never use it; Docker Desktop costs
  about 2.4 GB and did not start at sign-in.
- **Exit criterion met** (2026-11-28): the container started on the user's word, healthy, `apdlc
  doctor` green inside it, `/health` answering on the host's 127.0.0.1:7600; left running as the
  service I1 calls. `ccusage` moved to I3. Docker Desktop needs no paid licence; host tuned
  (`docs/development.md`). The arm64 image was built since, in the release workflow.

## I1 Policy enforcement point

- **Slice 1, dispatcher** (2026-11-28): hook payload model; the dispatcher (fixed rule order, rule
  errors isolated, fail closed where the rule says so, deny over ask over none); shadow and enforce
  modes (`APDLC_MODE`, shadow by default); the audit as daily JSON lines under the data root (input
  kept as SHA-256 and length only). Core rules commit message, em dash and secret leak ported:
  **their 49 vectors match**, plus one deliberate deviation (an unreadable payload now fails
  closed, ADR 0011). The service answers `/hook/{event}`; an unreadable payload is a 400 whose body
  gives the reason, never the payload. End to end on the host: the real curl hook against the
  container, shadow answers `{}` with exit 0 and the audit records the verdict. 56 tests.
- **Slice 2, remote writes** (2026-11-28): the remote-writes rule (shell parser, taint of written
  files, unreadable runs, per-call POST analysis, gated dry runs), core plus the `azure-devops` and
  `tfvc` packs (`tfvc` needs `azure-devops`); **381 vectors match** (core 68, packs 287 and 26);
  five mutations each caught. The legacy approval marker is accepted (ADR 0006, until I2; asked since slice 7); a rule
  error refuses the call. End to end in the container: a push and a board script run with `-Apply`
  recorded as denies, the same script's dry run and a `git status` pass. 62 tests.
- **Slice 3, Project layer** (2026-11-28): the Project layer moved to JSON (decision log); the
  first Project's rules ported as Project configuration through generic core rules
  (`core.write-once`, card reference by repository, `core.claims`); the Project is found from each
  call's working directory and its pack list wins over `APDLC_PACKS`. `apdlc vectors` replays a
  Project's own vectors: **108 of 108 match** on the first Project (its 13 leftover-runtime vectors
  are a host rule and stay on the host, ADR 0011); five mutations each caught. 73 tests.
- **Slice 4, kill switch** (2026-11-28): `apdlc kill|resume|revoke|restore|control`, checked first
  by the dispatcher; only strictly read-only calls pass while it is on; revoked packs and MCP
  servers refused; lifting refused to sessions; acts in shadow mode too; four mutations each
  caught. End to end in the container: the switch on denied an edit, a build and a session's
  resume while `git status` passed, and `/health` shows its state. Ending system-started processes
  waits for I3. 88 tests.
- **Registered on the first Project** (2026-11-28, on the user's word): three `curl` hooks
  (PreToolUse, PostToolUse, SessionEnd) in that Project's own `.claude/settings.json`, next to its
  PowerShell guards, shadow mode. Hooks run in Git Bash on Windows, so `|| exit 2` is the
  fail-closed form. **Latency**: 77 ms median for the service (p90 88 ms, 30 calls); about 620 ms
  for the whole hook command, close to one PowerShell guard's start. **Fail-closed path tested with
  the container really stopped**: the three hook commands exited 2, and exited 0 again 1 s after
  `docker compose start`.
- **`apdlc compare`** (2026-11-28): joins the shadow audit with what the old hooks really did,
  read from the transcripts, and lists false blocks (new only) and gaps (old only); the audit keeps
  a hash of each call's key field to confirm the join, never its text. First run, 97 real calls:
  all allowed by both sides, no disagreement.
- **Slice 5, `github` pack** (2026-11-28): `gh` writes, `gh api` with a write method or fields,
  HTTP writes to the GitHub API hosts, the GitHub MCP server's tools other than reads; MCP tool
  calls judged generically for any pack that names its servers, and a revoked pack covers them.
  **171 new vectors match** (552 remote-writes vectors in all); seven mutations each caught. 95
  tests.

- **Slice 6, `gitlab` pack, POSIX shells, core plugin** (2026-11-28): the `gitlab` pack (`glab`,
  `glab api`, HTTP to a GitLab API, the GitLab MCP servers) sharing one CLI reader with `github`;
  **149 vectors match**. The core push check rewritten to read git calls word by word: POSIX
  vectors had shown 26 pushes passing the ported regex (`sh -c 'git push'`, `\git`, `git -c k=v
  push`, `git subtree push`, `.sh` scripts...); programs, `eval` text and script paths in
  variables refused unless the command assigns them. **83 POSIX vectors and 17 replay
  regressions match**; 19 mutations, 13 caught at first, the 6 survivors killed by added vectors.
  **Replay of 48,804 real calls** of the first Project (2026-09-08 to 2026-11-28) through the
  committed and the new code: 3 verdicts change, all refusals (a real `git push
  --force-with-lease` loop inside `$(...)`, also passed by the old guard today, and a git wrapper
  the command writes and runs); the false blocks the replay first showed (markdown code spans in
  heredocs and perl or python strings, PowerShell output strings) are fixed and kept as vectors.
  The first Project's own vectors: 108 of 108. The core plugin `apdlc-core` (ADR 0002): a local
  marketplace in this repository, enabled per Project. 118 tests.
- **Slice 7, rules by who must act** (2026-11-28 to 2026-11-29; design
  `docs/superpowers/specs/2026-11-28-guard-wall-design.md`, part 1; plan
  `docs/superpowers/plans/2026-11-28-guard-layer.md`): a behavioural audit (adversarial battery of
  75 cases, 21 met by the committed code) led to rules that refuse what the model can fix itself
  or what is irreversible and remote, and ask the user, in Claude Code's own prompt, what only they
  can judge. New: `core.self-protection` (49 vectors), `core.destructive-local` (30), `core.egress`
  (15), `core.secret-write` (10), `core.commit-forbidden` (9, the first Project's mock-switch check
  as configuration); the approval marker asks instead of passing (9); claims ask and are taken only
  when nothing refuses; write-once and the em dash also judge shell writes (18); Azure DevOps MCP
  servers judged by action (31), `az` writes, abbreviated `-Method`, `WebClient.Upload*` (14), TFVC
  server verbs (12); word-reader hardening (36); R8 at FORBIDDEN denied with no route (11, spec 3.0 §6.4 item 2). **1,121 vectors** in 22 files, 170 tests (SEC-17: a failing rule refuses every change) (one times every rule on five 1 MB command shapes, under 2 s: the ported rule text first took 26.8 s on one of them). The
  battery: 63 of 75 met (the 12 left are configuration or recorded choices). **Mutations**: 24 on
  the new rules, 22 caught, the 2 survivors killed by added vectors; 7 more on the fixes made at the
  gate, all caught. **Release gate on 48,804 real calls**, 204 sessions: every new refusal
  classified a real catch (destructive acts, em dashes and sheet overwrites through the shell,
  settings edits, a TFVC shelve, two private key blocks written); the false blocks it found (reads
  of protected files, edits of sheets, reads of `core.hooksPath`) fixed with vectors first;
  unsolicited questions 0.42 per session (budget: under 1); 800 confirmations of writes the user
  had approved in chat, the cost accepted until part 2; p99 latency 26 ms. A fresh whole-branch review found a push through quotes spliced into the program name (`"g"it push`), whole `.claude` and `.agentic` folders removed unasked, uploads leaving the PC and false questions from quoted text; all fixed with vectors first and the gate rerun (0.42 unsolicited questions per session). Claims are left to the
  shadow week's `apdlc compare` (the replay compresses time). The replay harness is in
  `tools/replay/`. Deployed only after the shadow week.
- **Slice 8, the matrix rows a command shows** (2026-11-29, AT-10): a check of the code against
  spec 3.0 found deploys (R9, R10) and restricted actions (R11) passing, and only R8 read from the
  Project's matrix. New rule `core.autonomy`: deploys (67 vectors, the stricter of R9 and R10, dry
  runs pass), restricted actions (40: SQL deletes and grants, cloud resource deletion, security
  policy changes); `core.remote-writes` passes the calls of R2, R3, R7 and R8 when a Project sets
  them to AUTONOMOUS, NOTIFY held as APPROVAL, a disallowed level gives the row's default, R7 local
  at APPROVAL gates commits (44). **1,272 vectors** in 25 files, 179 tests. **Mutations**: 11, all
  caught. **Release gate**: 48,804 calls of the first Project and 2,950 of this repository, 0
  verdicts changed, p99 35 ms.
- **Slice 9, the authorized repositories** (2026-11-29, POL-05, R13): a push or forge write outside
  `project.json`'s repositories, or to a read-only one, is denied with no route; R7 and R8 at
  AUTONOMOUS pass only inside the list, every target known (remote from the checkout's own config,
  worktrees, `pushurl`, Azure DevOps URL forms). 37 vectors; `RefusalAuditTests` prove AT-10's
  audit; `docs/acceptance-tests.md` brought up to date for I1. **1,309 vectors** in 26 files, 186
  tests. **Mutations**: 17, all caught (one needed a new vector, a check-in with no list).
  **Release gate**: the first run changed 16 approved calls to refusals (this repository lists
  itself with no URL, and a test-harness string read as a remote); both fixed with vectors first,
  then 0 verdicts changed on 51,754 calls, p99 44 ms.
- **Long commands in linear time** (2026-11-29): the first CI run of this branch failed the timing
  test. Two shapes of distinct stages showed super-linear paths: the rule text's per-stage replace
  (a 1 MB command of distinct stages, 24 s) and the taint pass's writer-by-stage loop (64 KB of
  `echo >>` lines, 10 s; over a minute at 1 MB). Both fixed (one pass for many replacements, an
  index of the stages that use each name), with tests of the one-pass replace; the timing test
  gains both shapes, warms the rules up and takes the best of three runs, alone. Best of five on
  the developer PC: 238 to 537 ms per 1 MB shape; CI green on Linux and Windows.
- **Slice 10, the native service install guarded** (2026-11-29; design
  `docs/superpowers/specs/2026-11-29-native-service-install-design.md`, sections 1, 2a, 7 and the
  builder's answer 3): `core.self-protection` refuses writes in the service's data root on every OS
  (`/var/lib/apdlc` added) and asks on writes to its binary, configuration and socket folders, on
  service management of `apdlc` (`sc`, `net`, the `*-Service` cmdlets, `spsv`, `Stop()`, `systemctl`, `launchctl`,
  `service`; a name in a variable or a piped cmdlet counts), on elevation launchers (`sudo`,
  `gsudo`, `runas`, `doas`, `-Verb RunAs`), on `apdlc resume`, `restore` and `service config`, on
  a service script run from apdlc's output, and on the plugin's hook script; reads, `doctor`,
  `kill`, `revoke` and a health call over the socket pass (113 vectors). `core.egress` judges
  uploads per call and passes a call over a local Unix socket, unless `--next` adds a transfer (17). `core.project-access` treats
  any `IOException` (a registered path that is a file, too long, an offline share) as unreadable,
  so enforce mode answers the deny with the grant hint, never an HTTP 500 (19 new tests: drive
  letter and folder case on Windows, case on POSIX, `..` in the working directory, a trailing
  separator, the Git Bash form). **1,402 vectors** in 27 files (core 709, azure-devops 332, tfvc
  38, github 173, gitlab 150), 280 tests. **Mutations**: self-protection 28 (26 caught, the 2
  survivors killed by added vectors), egress 10 (9 caught, 1 killed by an added vector),
  project-access 6 (all caught). **Release gate**: the first Project's 4,354 calls (23 sessions):
  0 verdicts changed, 0.87 questions per session as before, p99 42 ms; every transcript folder,
  68,287 calls (315 sessions): 6 verdicts changed, 4 new questions (three real elevations
  through `Start-Process -Verb RunAs` and one write of the plugin's hooks file, all by design) and 2
  local-socket uploads now passed; the false questions the gate first showed (three notes written
  by heredoc that mention `sudo`, an `apdlc.exe` path named as an argument, four uploads to a
  loopback URL held in a variable) fixed with vectors first; p99 35 ms. The 1 MB performance test
  sits near its 2 s bound under a loaded full run, at the committed code as well (5 of 8 runs over).
- **The native service install** (2026-11-29; ADR 0012, design
  `docs/superpowers/specs/2026-11-29-native-service-install-design.md`, built on branch
  `feat/native-service`, not merged before the shadow comparison ends): the per-OS install layout
  and `service.json`; the service on a Unix socket on every OS (TCP on loopback only, for the
  container, which alone may bind every interface), port 27613, browser requests refused;
  `serve --service` under the Windows Service Control Manager and systemd; registered Projects
  that fail closed when unreadable (`core.project-access`); the plugin's hook on the socket, else
  TCP, failing closed (also without ProgramData on Windows); the CLI and `doctor` on the socket.
  **Scripts**: `apdlc service script install|grant|revoke|upgrade|rollback|uninstall` prints one
  of three templates (`windows.ps1`, `linux.sh`, `macos.sh`; macOS generated and unit-tested, never
  run); grant and revoke take the Project root the grant hint names; the Windows tree check refuses
  a foreign owner on any item, a junction or link, and a file with more than one hard link.
  **542 tests** (xunit cases, the 1,402 vectors unchanged), with new classes `DoctorTests`,
  `HookScriptTests`, `InstallLayoutTests`, `ProjectAccessTests`, `ServeServiceTests`,
  `ServiceClientTests`, `ServiceScriptsTests`, `ServiceSettingsTests`, `ServiceTransportTests`
  and `UsageDocTests`; the 1 MB performance test runs alone, warmed up, best of 3 against the same
  2 s. **CI**: a new job `service-install` (Windows and Linux) installs the native service from
  the generated scripts, checks health, a hook and `doctor` over the socket, grants and revokes
  the checkout, upgrades, rolls back and uninstalls it; the image job's smoke
  test now starts the image's service and runs `doctor` inside it once `health` answers.
- **Slices 9 and 10 together** (2026-11-29): the native service branch, cut before slice 9 was
  merged, carries both. The counts above for slice 10 and the native service install were taken
  without slice 9; with both, **1,439 vectors** in 28 files and **568 tests**, all green.
- **Switch to the native service, v0.2.0** (2026-11-29, released as tag `v0.2.0`): installed
  from the release binary (hash checked) in shadow mode, the container's audit, claims and
  control state imported (5,280 audit lines of the day carried over); both registered roots
  granted (the first Project registered without the inheritance walk: its root already inherits
  read for `Users`, and `doctor`'s access check as the service confirms it); both Projects moved
  from hand-written `curl` hooks to the core plugin (the first Project keeps its old PowerShell
  guards for the comparison); `doctor` all green; the container stopped at **19:04 UTC**, every
  later call recorded by the service. The second shadow comparison runs from there for one week.
- **Shadow mode never blocks** (2026-11-29, after an audit of the running service): two bugs made
  shadow mode refuse calls. (1) The kill switch's lift check, which acts in shadow mode, matched any
  text naming `apdlc resume` or `restore`, so a `grep` or an `echo` was denied (seen live in the
  audit); it now judges only a lift that runs (outside quotes and text heredocs), still refused. (2)
  `apdlc compare` and `GET /audit` read the audit with `File.ReadLines`, which on Windows locks
  writers out, so a hook's audit append during a comparison threw and the service answered HTTP 500
  (the hook exits 2, reads included); readers and the writer now share the file, the transcript
  reader too, and a failed audit write blocks nothing in shadow mode and, enforcing, refuses only a
  call that can change something. The vectors hid the first bug because each file ran its own rule
  only: `GuardVectorTests` now also runs every guard vector through the service's whole rule list
  (`ServiceRules`, shared with the service), and a vector states a differing whole-service verdict
  in `service` (one, rx-037). **1,439 vectors** in 28 files, **594 tests**. **Mutations**: 8, 7
  caught, 1 equivalent (the writer's share mode: readers only need it to allow reading). Not yet
  deployed: the running v0.2.0 keeps both bugs until the next release the user decides.
- **Row R8 read from the verb** (2026-12-09): a marked `gh pr create` whose title or body held the
  word `merge` or `completed` was denied as a merge where R8 is FORBIDDEN (the default of a new
  Project), instead of asked as the pull request creation it is (row R7), because R8 was matched by
  one regex over the whole command, quoted text included. `RemoteWritesRule` now asks `R8Action`
  (new): it reads each call of `gh`, `glab`, `az` and `tf` word by word (the group, the verb after
  `-R`, `--status`), so only the verb decides; the text of a call it could read, outside any string
  and with no substitution, is taken out before the REST forms (a PUT on `/pulls/N/merge`, a PATCH
  to `completed`) are matched as text. A group, verb or status that cannot be read before it runs
  (held in a variable, from a substitution) counts as a merge at FORBIDDEN: denied with no route,
  where a marked one was asked. Three forms that passed as asked are now denied too: `--status=completed`,
  a spliced program (`g""h pr merge`) and a quoted verb (`gh pr 'merge'`). New
  `core/r8-calls.json` (62 vectors, kind `call`, one Project at R8 FORBIDDEN, one at APPROVAL, one
  with no policy file); 24 failed before the rule (the 15 false denies, 9 forms that passed as
  asked). **1,501 vectors** in 29 files (core 808, azure-devops 332, tfvc 38, github 173, gitlab
  150), **597 tests**; every vector passes. **Mutations**: 7, all caught (the gh merge verb 18
  vectors, `-R` taking a value 4, an unreadable word 7, call text not taken out 8, a substitution
  not seen 2, a call inside a string taken out 1, the az status 3). Known limits, by choice: a call
  written as text in a heredoc body, a `git commit -m` message or an `echo` is still read as a
  call; a body built by a substitution (`$(cat <<'EOF' ...)`) is read as text for the REST forms;
  `az repos pr update --auto-complete` is not read as a completion (it was not before). Found on
  the way and left for their own slices: the `github` pack does not see `gh pr "mer"ge 4` or
  `gh pr {merge,close} 4` as writes at all (words are unquoted, not joined, and braces are not
  expanded), so they pass. Not yet deployed: the running service keeps the old reading until the
  next release the user decides.
- **The pull request route through `gh`** (2026-12-09): `/pr-flow` opened and merged pull requests
  with the GitHub connector's `create_pull_request` and `merge_pull_request`, the only two calls the
  `github` pack would refuse under enforce in the shadow week read on 2026-12-09. It now runs
  `gh pr create` and `gh pr merge --squash --match-head-commit` with the marker, reads CI with
  `gh pr checks --watch`, and the token-based poll script is retired (decision log, 2026-12-09). No
  rule changed: 12 vectors (`packs/github/pr-flow.json`, kind `call`, two Projects) pin the commands
  in the skill's own form and pass before and after (pf-012 is the case the entry above fixed).
  **1,513 vectors** in 30 files, **600 tests**, counted after master's R8 slice was merged in; 26
  tests fail only on this worktree's long path (unix-socket paths of 109 characters against a limit
  of 108), none of them a vector or a rule test. **Mutations**, made before that merge: 7, all caught (R8 default moved to APPROVAL, R8 never read as forbidden, `pr create`
  and `pr merge` dropped from the write verbs, `pr checks`, `run view` and `list`, and `auth status`
  taken as writes). A marked merge is denied with no route in a Project with no R8 row (the default)
  and asked at APPROVAL, which this repository's Project sets since 2026-12-09. The review of this
  slice found that row R8 was read from the raw text of the command; the entry above fixed it. The
  skill's steps have not run end to end yet: its first real use does that.
- **The Azure CLI across several organizations** (2026-12-09), so a Project can use `az` instead
  of one Azure DevOps MCP server per organization. Two gaps closed. (1) Revoking the
  `azure-devops` pack matched the host name only, so `az boards ...` (which names none) passed a
  revoke; it now also matches an `az` call with a DevOps group, an `az` call whose group is in a
  variable or a substitution, and a token asked for the Azure DevOps resource, in the command or a
  `.ps1` script it runs (`AzureDevOpsPack.AzCall`). (2) An `az repos` write's repository was
  matched by its name alone, in any organization; `RepositoryScope` now reads the call word by
  word (`--org`/`--organization`, `--project`/`-p`, `--repository`/`-r`, `--detect`) and
  takes what is missing from the checkout's one Azure DevOps remote, as az detects it. A name whose
  organization or project cannot be told is a partial target: provable outside B01, never inside,
  so AUTONOMOUS no longer passes it. New `packs/azure-devops/repository-scope.json` (24 vectors,
  kind `call`, organizations `someone`, `other`, `third`; 13 failed before the rule) and 15
  `KillSwitchTests` cases (12 failed before). **1,537 vectors** in 31 files (core 808, azure-devops
  356, tfvc 38, github 185, gitlab 150), **618 tests**, counted after the pull request route was merged in; every vector passes. **Mutations**: 15
  tried, one did not compile and was narrowed; of the 15 valid ones 13 were caught at first, and
  the 2 that passed (`-p` not read, `--project` ignored with no `--repository`) gave ars-023 and
  ars-024, which catch them. Known limits, by choice: a revocation per organization does not exist
  for the CLI (`mcp:<server>` gave one); `.sh` and other non-PowerShell scripts are not scanned
  for a revoked pack, as for every pack; `python -m azure.cli` is not read as `az`; a call that
  only names a DevOps group as text (`echo az boards`) is refused while the pack is revoked. Not
  yet deployed: the running service keeps the old reading until the next release the user decides.

- **Unreadable scripts refused, the folder walk** (2026-12-09): the one real miss of the second
  shadow week. A script under the user's profile, which the service account cannot read, passed:
  the rule took a script it could not read as empty, and it held a force push. `RemoteWritesRule`
  now reads every script a command runs before it runs (`RemoteWriteAnalyzer.ScriptRuns`, new): a
  script that is not there, that the service may not read, or whose path cannot be known before it
  runs is refused, and asked with the approval marker. A relative script is found from the folder
  the command moved to: a structural walk over the command's top-level lists follows a `cd` that
  is a command of its own there (outside a compound command or a block; inside a subshell, until
  it closes), reads a script that may run from more than one folder after `&&` or `||` from each,
  and leaves a relative script unknown once the text holds a `cd` it did not follow. The parser
  records the operator that ends each pipeline (`ShellPipeline.End`). What the command fixes is put
  in: a variable set once at its top level to a literal, a `cygpath`, `$(pwd)` with no `cd`. So
  that the everyday case stays readable, `apdlc service script read` gives the service read on the
  folders where sessions keep their scripts, without making them Projects (Windows, Linux, macOS;
  `docs/installation.md`). New `core/unreadable-scripts.json` (93 vectors, kind `call`); 50 failed
  on master: 38 scripts that passed unread (37 now denied, 1 asked with the marker), and 12 false
  blocks, a script after a `cd` read from the call's folder, where a pushing script of the same
  name stood. Two older vectors are refused now, a script that is not there (rr-001) and a path
  known only when the command runs (h-011); three guard vectors run a script that is not among
  their file's fixtures and are kept as recorded deviations (rw-105, rw-335, rw-106).
  **1,630 vectors** in 32 files (core 901, azure-devops 356, tfvc 38, github 185, gitlab 150),
  **638 tests**; every vector passes. **Mutations**: 27,
  all caught (vectors failing in parentheses): an unreadable script passes (21), a variable set
  twice still known (2), `env -C` and `-WorkingDirectory` ignored (2), `-File -` taken as a file
  (1), bash keywords not stripped (2), `-c` anywhere taken as text (1), `$(pwd)` known after a
  `cd` (1), a judged script read again by the older PowerShell or POSIX scan (3, 9), the chain
  ignored (12), a `cd` after `&&` taken as run (3), a background list moving the folder (3), `cd`
  words the walk did not follow ignored (4), PowerShell `&` read as `;` (1), the parser reading
  `&&` or `&` as `;` (4, 3), compound commands ignored (3), blocks ignored (1), a keyword on the
  `cd` stage accepted (1), braces in quoted text or a heredoc body counted (2, 1), a folder
  skipped where the script is in no other (1) or where it is the only one (1), a subshell's `cd`
  kept after it closes (4), not followed inside it (2), the outermost subshell restored (1), a
  `case` pattern closing a subshell (1). Five mutations of earlier drafts first went uncaught and
  each got its vector (us-066, us-070, us-081, us-085 to us-088).
  **Replay gate**: both Projects' recorded calls through master and this code side by side
  (enforce, packs on, the service under the user's account, so with read on the scratch folders):
  the first Project 66,444 calls in 251 sessions, the second 5,923 in 20. The rule changed 238
  verdicts of the first and 66 of the second, each classified, none against the design:
  - written inside the script (97, first Project): 90 marked calls asked instead of allowed, and 7
    denied: 4 writes that passed before (two PATCH linking a branch, a PATCH of a pull request
    description, a POST opening pull requests), 2 debug copies of the self-gating script (its
    `-Apply` is judged under its own name only), 1 run of an old guard script whose patterns hold
    `git push`;
  - a path known only when it runs (81 and 8): 57 through a variable under the temporary folder
    (the model writes the path out), 28 other run-time values (a loop variable, another command's
    output, a function or job parameter, a variable set twice, `$PWD` after a `cd`), 3 a `cd` in
    a PowerShell `else` block or a script the same command extracts from a zip, 1 an expression;
  - not there (60 and 58): replay artefacts (worktrees removed since, scratch folders cleaned,
    scripts deleted), `/tmp` scripts (a Windows shell's `/tmp` is not the service's), and one path
    that never existed.

  Questions per session: 11.18 to 11.57 (+0.38) on the first Project, 7.65 unchanged on the
  second. p99 latency, side by side one fix before the last: 31 to 32 ms and 48
  to 46 ms. No other rule changed but 4 claims timed by
  the wall clock. Each replay of a draft found a shape the walk refused and that became a vector:
  a loop word or `&` anywhere in the text (322 calls), braces in quoted text or a heredoc body
  (15), a folder a failed command would leave (4), a `cd` inside a subshell (4), a `case` pattern
  taken for the end of a subshell (1). Not yet deployed: the running service keeps passing
  unreadable scripts until the next release the user decides; with it, give the service read on
  the scratch folders first (`docs/installation.md`), or a script there is refused as unreadable.

- **`apdlc compare` pairs parallel calls by their input** (2026-12-09): calls sent together reach
  the service out of order, so an audit line was paired with the transcript call nearest in time,
  which could be another call of the same tool. The comparison then showed a miss on one call and
  a new block on the other, where both sides agreed. An audit line is now paired, within its
  two-minute window, with the call whose key hash it holds, and with the nearest only when none
  does (an audit line written before the key hash, an input the transcript re-encodes). Two tests
  in `ShadowComparisonTests`: two parallel calls paired by input (it failed before the fix), and
  the fallback to the nearest call. **640 tests**. The second comparison's counts are to be read
  again with this fix.

- **Claims released in the Project's own folder** (2026-12-09): the largest false block of the
  second shadow week. A Project can release a claim with its own script that deletes the file in
  `rules.claims.legacy_claims_dir`. The service keeps its own claim store and never saw that call,
  so it held the claim until its TTL (120 minutes for a single-writer file, 60 for a runtime) and
  would have refused the next session's commit, edit or start under enforce. On the first Project
  that was 28 denies where the old guard allowed (24 on a status-file commit, 4 on a runtime start,
  all four of those 37 s to 3 min after an explicit release) and 69 asks on an edit of a held file.
  The rule itself was right: two sessions did commit the same status file within a minute on
  2026-12-03. Now the folder is the authority for a release, per claim (decision log, 2026-12-09):
  when the service records a claim it notes whether the folder held the same session's claim too
  (`in_legacy` in its claim file, `Claim.InLegacy`), and such a claim lapses when the folder no
  longer holds it or holds another session's. A claim the folder never held counts until its TTL as
  before, which keeps the rule alive once the older hooks are retired and the setting stays. Fail
  closed: a folder that is missing, a claim file that cannot be read (cut short, not an object) and
  one that names no session are not a release. `FileClaimStore.Lookup` tells a missing file from an
  unreadable one. New `LegacyClaimsTests`, 10 tests (as vectors: the claims rule has no JSON vector
  kind, as before): a status file committed and edited, and a runtime started, after the folder's
  release, each with the older hook writing its claim before and after the service's check; a claim
  still held; a release frees only the resource it names; a claim the folder never held; a claim
  taken over in the folder; an approved takeover; a folder or file the service cannot read. 6 failed
  on master (every release case). **1,630 vectors** unchanged, **650 tests**. **Mutations**: 11, all
  caught (tests failing in parentheses): the folder authoritative for every claim (2), the holder's
  session not compared (1), an unreadable file taken as a release (1), a missing folder trusted (1),
  `in_legacy` never recorded (6), recorded for any holder (1), never read back (6), never written (6),
  the old rule with no release check (6), a file naming no session taken as held (1), an absent file
  taken as unreadable (5). Known window: while the older hooks run, a claim they take after the
  service's own check is noted at the end of the call (`PostToolUse`), so a release in between is
  seen only then. Not yet deployed: the running service keeps holding released claims until the next
  release the user decides.

- **A PowerShell `Source` key is not bash's `source`** (2026-12-09): the release gate of v0.2.2
  (v0.2.1 against master, 68,815 calls of the first Project and 6,704 of this repository) found one
  false block of "Unreadable scripts refused", in a call made after that slice's own replay:
  `[pscustomobject]@{ Title = $pr.title; Source = $pr.sourceRefName }` was refused as running a
  script named `=`. The parser splits a block at `;`, and `source` was read as running its
  argument in both shells. It now runs a script in bash only. Two vectors (us-094, which failed
  before the fix, and us-095, a script run after the key still judged). **1,632 vectors** in 32
  files (core 903), **650 tests**. **Mutations**: 3, all caught (`source` read in both shells,
  never read, read in PowerShell only). Of the gate's 21 PowerShell calls with a `Source` stage, the
  fix changes that one only.

- **Guard parity** (2026-12-09): the first Project's old guard was fixed after the port of
  2026-11-28 (its commit of 2026-12-08 and its working tree of 2026-12-09), and the shadow week of
  v0.2.1 showed the port refusing what it allows (15 `core.remote-writes` denies that were false
  blocks). Five readings changed (decision log, 2026-12-09). A bash reserved word at the head of a
  command is looked through by default (`ShellParser` drops `if then elif else while until do !`
  from the stage; the folder walk and the POSIX runs keep them, through `ParseVerbatim`). A bash
  command that is only `pwsh -Command '<body>'` is judged by its body as PowerShell
  (`RemoteWritesRule`). An awk `print` redirect is read by position (`AwkPrintRedirect`), not by a
  `>` anywhere in the statement. A redirect target with a backslash or a variable is a target
  (`ShellPatterns.RedirectTarget`), and one below a variable is followed by its path
  (`UnderVarTarget`, `Writer.Under`); the backslash form was a hole, a script made there and then
  run passed. In the POSIX runs an assignment behind a reserved word is no longer a value the walk
  trusts, and the program behind one is read, which closes `P=ls; if c; then P=git; fi; $P push`
  (it passed). New `core/guard-parity.json` (102 vectors, kind `shell`) and
  `packs/azure-devops/guard-parity.json` (19). Against the old guard itself, 13 of the 102 and 2 of
  the 19 disagree, each where the service is stricter on purpose or the old guard misses the write
  (a script that is not there, a program in a variable, a push inside a substitution with a
  suffix). On the master build 24 of the 102 core vectors and 4 of the 19 pack vectors fail. Of
  gp-091 to gp-102 only gp-095 and gp-102 fail there; the other 10 are guards found while
  replaying: an assignment behind `then` or `do` (`do hits="$hits $f"`) and a substitution with a
  suffix (`v=$(...)${s:1}`) were refused by a first draft, and the replay showed it. **1,753 vectors** in 34 files (core 1,005, azure-devops
  375, tfvc 38, github 185, gitlab 150), **656 tests**; every vector passes, and 2 tests of the
  service transport and the hook scripts fail only on the socket path length of this worktree's
  folder (they assert the test folder leaves room for a socket path), unrelated to the rules.
  **Mutations**: 12. Caught (vectors failing in parentheses): reserved words never looked through
  (5), a `pwsh -Command` body not judged (6), an awk comparison in parentheses counted as a write
  (2), a quoted target with a variable not a target (10), a target below a variable not followed
  (3), an assignment behind a reserved word read as a value (3), the program behind a reserved
  word not read (1), a substitution with a suffix not an assignment (1), the literal-target clause
  of the taint chain dropped (15, a control on the clause below). Two went uncaught first and got
  vectors: an awk print redirect never seen (gp-056 to gp-060, which targeted a script that was
  not there and were refused for that, so they now target a script that is) and `!` not a reserved
  word (gp-102). One stays uncaught: the below-a-variable clause of the same taint chain. A writer
  below a variable also registers its file name, so a user that names the file is already counted;
  three probes of users naming only the folder (a copy of it, a glob, a loop) found no verdict that
  depends on the clause, so it is kept as written, not as a proven equivalent.
  **Replay**: 36,404 Bash and PowerShell calls recorded for the first Project, through master and
  this code side by side. 38 verdicts changed. 34 were refused and are allowed: 29 a file made,
  then run, 5 push or board-write text read as a command; the old guard allows all 34. 4 were
  allowed and are refused: a file the command made, then run or passed to a script (the old guard
  refuses all 4). Two earlier drafts refused calls more: 2 for an assignment behind `do` or `then`
  (fixed) and 9 for every variable set by a substitution, which would have asked on build tools
  and scratch scripts (reverted, see "Found" below). Of 15 shadow commands extracted from the
  transcripts, 8 pass (7 on master) and 7 stay refused on purpose: 3 run a script through a
  variable under `$TEMP`, 4 run the old guard's own script, whose text holds `git push`. Not yet
  deployed: the running service keeps the old readings until the next release the user decides.
  **Found, not fixed** (hardening): a program held in a variable that a substitution sets
  (`P=$(echo git); $P push --force origin main`) passes, on master and in the old guard (9 of the
  36,404 calls would be asked if refused); a benign script overwritten by a redirect, `tee` or awk
  in the same command and then run by `bash` passes (`echo "git push" > s.sh; bash s.sh`, the
  script most likely read as it stood before the write; PowerShell and `cp` are refused); a file
  written in the command and piped to `sh` (`cat doc | sh`) passes. The old guard passes the first
  and the last too; a repository script of the same name must exist for the first to pass.
- **Guard hardening, slice (c): service tiers and the nonce door** (2026-12-09, branch
  `fix/service-tiers`; design `docs/superpowers/specs/2026-12-09-guard-hardening-design.md`). Every
  route declares a tier. Tier 1 answers carry no Project id, path or client name (`/health` says
  the kill switch as all, some or off and a revoked count; `/control?project=`; `/access` by
  position; `?path=` only for a local, canonical folder under a registered root or the transcripts
  folder; `/path-map` refuses unmapped and dot paths). `/audit`, the full `/control` and the
  path-bearing `/access` go through an elevated nonce door (`audit.read`, `control.read`,
  `access.check`), called by `apdlc door` and, in process, by `compare`, `status` and `doctor`;
  the grant scripts use it too. The elevated door client takes the socket and the nonce folder from
  the install layout only (never `APDLC_SOCKET` or `APDLC_SERVICE_CONFIG`, which a session could
  set for an elevated terminal to inherit) and checks the socket and its folder before it writes a
  nonce. Install and upgrade build the nonce folder (administrators only on Windows, with the
  service's Modify entry; the service user at 0700 on POSIX), the systemd unit lets the service
  write it (upgrade rewrites the unit and reloads systemd), and `doctor` checks it by the door's
  rules. Every pattern has a 200 ms match timeout (`doctor` `pattern`), and one reader validates
  `APDLC_MODE` in every install. No rule changed, so no mutation run: the slice is covered by unit,
  route and script tests (new files `RouteTierTests`, `NonceDoorTests`, `RegexTimeoutTests`, and
  additions to the doctor, client, script and settings tests) and by CI's real install, which on
  Linux calls the door and `doctor` elevated and requires the grant to find the checkout readable
  through the door. **1,753 vectors** (none added by this slice), **808 tests** (4 skipped off Linux or unelevated). Left: the hook-route network-path
  fix (UNC and WebDAV paths reach the hook route's rules, and `core.project-access`'s deny reason
  names a registered root), its own rule slice before slice (b); slices (a) (no tool passes unread)
  and (b) (every guard file protected); then the v0.3.0 release with the pre-release counts of the
  design and the 200 ms limit measured in the replay gate (zero `RegexMatchTimeoutException`), a
  short shadow read of it, and enforce on the first Project. Not yet deployed: the running service
  keeps the open routes until that release; after it, `apdlc compare` and the full `apdlc status`
  need an elevated shell and `apdlc doctor` should be run elevated once.
- **Nonce door, the review's minor points** (2026-12-10, branch `fix/nonce-door-minor`). The kill
  switch (`kill`, `revoke`), the control view (`status`, `control`, `--project` included) and an
  elevated `doctor` talk to the layout's install on its own socket, never to one `APDLC_SOCKET`
  names, and a note says when it was ignored; on that install `APDLC_SERVICE_CONFIG` no longer
  stops them. A refused nonce is logged at Debug when any local caller could cause it (a header
  with no file to claim) and at Warning only for a file the door claimed. The POSIX door shuts
  (no tier-3 route, one Warning at start) when the service runs as neither root nor the service
  account. The client deletes the nonce file and refuses when `fchown` cannot bind. Tests: log
  levels by check, the identity rule, the file half of the door's checks on the file an elevated
  Windows client creates, the chown failure (any OS, and through the client on POSIX), and the
  kill switch, the control view and doctor against a decoy socket; a root-only test (a file
  handed to an unused uid is not trusted) runs in the Linux service-install CI job. No rule
  changed: **817 tests** (6 skipped on an unelevated Windows run).

- **Network paths are never opened** (2026-12-10; guard hardening, before slice (b)): on a Windows
  native service a hook call could make the service (`NT SERVICE\apdlc`, which authenticates on the
  network as the machine account) open a UNC or WebDAV share. The resolver passed rooted paths
  through as they came, so `//host/share/x` became `\\host\share\x`, and the device and extended
  forms (`\\?\`, `\\.\`, `\\?\UNC\`, `\??\`) went through too. Reachable: the em dash rule reading
  the file a Write replaces, a script a command runs (bash and PowerShell), `git commit -F`, and a
  worktree's `commondir` (read with `Path.Combine`, no resolver). Now `NetworkPath` names every path
  that starts with two separators (either kind) or with `\??\`, and the resolver answers null for one
  on a Windows host, after joining a relative path to its folder, so a working directory or a `-C`
  folder on a share counts too. A worktree's `gitdir` and `commondir` are file content: a network
  path in either leaves the remotes unknown, and both now go through the resolver (an absolute
  `commondir` is mapped like any host path, as it never was). A commit whose `-F` file is on such a
  path is denied, on every OS, since the rule cannot check the message. `core.project-access`'s deny
  reason no longer names the registered root: it names the command with a placeholder, and
  `apdlc doctor` names the Project to the user. `core/network-paths.json` (38 vectors, kind `call`;
  24 failed before the fix: every form that reaches a readable local file through a device or
  extended prefix, a working directory or `-C` folder on one, and every `-F` on a share). Unit tests
  for the resolver (28). **1,791 vectors** in 35 files (core 1,043), **839 tests** (4 skipped off Linux or unelevated). **Mutations**: 10,
  8 caught (the resolver check removed: 14 vectors; `//` not taken, backslashes only: 11; the `\??\`
  prefix dropped: 2; the commit refusal dropped: 6; the check made before the join: 1 vector and 4
  unit tests; the old `Path.Combine` for `commondir`: 2; a relative `-F` judged without its folder:
  2; quotes not trimmed: 2 unit tests). Two survive, both equivalent: the explicit check of the
  `gitdir` and `commondir` text, because `HostPath.Normalise` already folds a leading `//` into a
  local path; the check makes that case "unknown" instead of reading an unrelated local file. Known
  limits: a drive letter mapped to a share for the service's own logon session, and a symbolic link
  in a Project pointing to a share, are not seen (both need rights the session does not have by
  default). The suite's socket tests need a short checkout path (a Unix socket path is limited).

- **Made, then printed or parsed** (2026-12-10): the release gate of v0.2.3 (76,527 calls of both
  Projects through v0.2.1, v0.2.2's code and master) found two false blocks of "Guard parity" in
  the first Project's calls. A PowerShell string naming a downloaded file was read as running it,
  and so was `node --check` on a generated file, which only parses it. In the made-then-run check,
  a quoted string is now printed when it is a top-level statement of its own whose text is no
  stage anywhere else (`&` or `.` still runs it; piped on, or in a block or a substitution, it
  stays a run), and the exact `node -c <file>` form is a parse. Bash still runs a quoted command
  word. A first, wider version (any quoted string) let `"a.ps1" | ForEach-Object { & $_ }` pass;
  probing the replay's lifted calls found it. Replay of master against the fix: the first Project
  lifts 8 refusals (the two false blocks and 6 that v0.2.1 already refused: status lines and
  hashtable entries naming a written file) and refuses none for its verdict; one call refused by
  the 200 ms pattern limit while the test suite shared the CPU is allowed in about 330 ms when
  idle, on both builds. The repository: no change. 26 vectors in `core/replay-regressions.json`
  (rr-018 to rr-043, 6 failing before the fix). **1,817 vectors** in 35 files (core 1,069), 842
  tests (6 skipped). **Mutations**: 10, all caught (the quoted-string test in no shell or in every shell,
  without the `&` check, for any top-level pipeline, for nested ones, without the check that its
  text is no stage elsewhere, or on the stage alone; `node -c` at any position, with any word
  count, or for any runner), four only after new vectors (rr-033 to rr-035, rr-042 and rr-043).

- **No tool passes unread, the tool table** (2026-12-10; guard hardening, slice (a) point 1): a
  new rule, `core.tools` (fail closed, PreToolUse, before `core.remote-writes`), classifies every
  call. A built-in tool in `ToolTables` passes on to the other rules; any other built-in name is
  refused, the tools left out on purpose included (`PublishPlugin`, `ShareOnboardingGuide`,
  `RemoteTrigger`, `DesignSync` and the three MCP resource readers). An MCP server a pack covers
  (by a known pack's own server names, exactly, or the Project's `mcp_servers`) passes when the pack
  is enabled and is refused with "enable the pack" when not (before, it passed); a server mapped
  `read-only` passes; the app's terminal server passes and its commands are judged as shell
  commands; a server mapped `app:terminal` is refused, every tool of it (its commands are not judged
  yet); a terminal-server command that is not a string is refused; anything else is refused with
  the server named and the fix (a line in `mcp_servers`). `Monitor` is a shell tool (read as bash),
  and an MCP tool named like a terminal is a shell tool only on the table's terminal server. Until
  the app table landed (next entry), every other app server and `app:<profile>` mapping was
  refused. `core/tools.json` (111 vectors, kind `call`, one per built-in name and per name left
  out; 23 failed before the rule, 5 more before the first fix round); a `project.json` that fails
  to load is judged in the vector harness as the enforcing service answers it (deny). Whole-service
  verdicts of the existing vectors: 1 changed (m-031, an unmapped server, now refused by
  `core.tools`), and h-009 (an IDE terminal tool on an unmapped server) is refused by `core.tools`
  instead of `core.remote-writes`. **1,902 vectors** in 36 files (core 1,154), **863 tests** (4
  skipped off Linux or unelevated). Mutations: run after review (they were); the survivors (a
  built-in name dropped, the old terminal name pattern, the terminal server ignored) are caught by
  the fix round's vectors.

- **No tool passes unread, the app's tools and the browsers** (2026-12-10; guard hardening, slice (a)
  point 2, branch `fix/tools-unread`, built): the app table in `ToolTables` lists every tool of the
  Claude app's own servers by profile (`ui`, `sessions`, `sessions-out`, `guard-loosening`,
  `terminal`, `browser-pane`, `chrome`, `schedule`, `publish`, `desktop`); a tool the table does
  not list is refused, the table wins over a Project mapping, and `app_tools` (`refuse` by default,
  `by-target`) decides whether the profiles that act outside are refused or asked. The two browsers
  are judged by every target a call carries (`AppTargets`): local is `localhost`, `*.localhost`,
  `*.test` or a loopback IP over http or https, and a URL with `@`, a backslash, whitespace or a
  control character is never local; `start_session` naming a place is `sessions-out`. Records:
  decision log (nine rows, 2026-12-10), `docs/usage.md` (how to map an MCP server),
  `docs/security-and-autonomy.md`, the changelog's known limits. `core/app-tools.json` (348
  vectors, kind `call`; 199 of the first 307 failed before the rule, the fix round added 41 that
  pin what the mutations found unpinned). **2,250 vectors** in 37 files (core 1,502, packs 748),
  **898 tests** (4 skipped off Linux or unelevated). Mutations: Task 11, 12 targeted, 10 caught,
  the two survivors and the one caught only by another file pinned by vectors; Task 12, 47 hand
  mutations, 42 caught (3 equivalent, 2 real survivors pinned: the batch merge took the last
  verdict instead of the strictest, and `environment` missing from the `start_session` place keys),
  and a sweep of 120 table entries, 79 caught (7 equivalent: a loosening of a row that is denied
  anyway; 34 pinned: rows that pass or ask).

- **No tool passes unread, the final review's fixes** (2026-12-10; guard hardening, slice (a),
  branch `fix/tools-unread`, built): an `Agent` or `Task` whose `isolation` is not absent, null or
  `worktree`, or whose input is not an object, is `sessions-out` (a remote agent's calls never
  reach the hooks); `run_in_terminal` and `open_terminal_tab` are refused when any key `cwd` (in
  any case) is not a string or names another folder than the session's, by the host's path rules
  (on a Windows drive path, separators and case folded, the root's separator kept, a bare `X:`
  refused; a POSIX path compared as it is, apart from one trailing `/`); `start_session` is judged
  by an allow-list of keys, any other key is `sessions-out`; a schedule list refused under
  `refuse` says it lists; `app_tools` ignores case; every name quoted in a reason is capped.
  Records: decision log (six more rows, 2026-12-10, and the bad `project.json` wording corrected:
  HTTP 500 and every call refused in enforce, judged without its Project in shadow), the
  changelog, `docs/usage.md`, `tests/vectors/README.md`. `core/app-tools.json` grew by 35 vectors
  to 383 (24 failed before their change: 20 of the first 30, 4 of the 5 of the second round).
  **2,285 vectors** in 37 files (core 1,537, packs 748), **923 tests** (4 skipped off Linux or
  unelevated); with master merged (#44), 2,311 vectors (core 1,563) and 932 tests (6 skipped).
  Mutations, first round: 11 by hand on the two important fixes, all caught after one
  test was added (isolation: any string passing, 8 vectors; the key compared with exact case, 1;
  `Task` dropped, 2; `worktree` ignoring case, 1; terminal `cwd`: a non-string passing, 3; no
  trailing-separator trim, 2; `run_in_terminal` only, 4; a prefix match, 2; separators not
  normalised, 1; case never ignored, 1 vector and 1 test; case ignored on every path, survived the
  vectors and is caught by the unit test added for it). Second round, 8: backslashes folded on a
  POSIX path, 2 unit cases; a bare `X:` taken as a drive path, 1; the `cwd` key with exact case, 2
  vectors; only the first matching key read, 1 vector and 1 unit case; a non-object agent input
  passing, 2 vectors; no POSIX trailing-slash trim, 2 unit cases; case ignored on a POSIX path, 1;
  one equivalent (the drive root trimmed to `X:`: both sides trim alike, and a bare `X:` input is
  already refused). Known limits, recorded in the changelog and the decision log: the Monitor `ws`
  source passes unread and `run_in_terminal` is read as bash (PowerShell on Windows), **both fixes
  needed before enforce**; a local MCP server named like a server of the app table passes as that
  profile until slice (b) guards `.mcp.json`; `preview_start` by name passes and needs slice (b) to
  guard `.claude/launch.json` before v0.3.0 and before enforce; a server mapped `app:terminal` is
  refused; the `sessions` profile can read and stop other sessions, across Projects (FR-020);
  `Workflow` passes though its agents may run remote; the built-in `Artifact` tools are refused; a
  Windows folder marked case-sensitive is compared ignoring case. Left: each Project's
  `mcp_servers` and `app_tools` lines (the user writes them; until then a Project's MCP servers are
  refused in enforce), then slice (b).

- **Guard hardening, slice (b): every guard file is protected** (2026-12-11, branch
  `fix/guard-files`; design `docs/superpowers/specs/2026-12-09-guard-hardening-design.md`;
  decision log 2026-12-11). `core.self-protection` now asks before a session writes, copies over,
  moves, removes or links onto `.claude/hooks/`, `agents/`, `skills/`, `commands/`,
  `launch.json`, `.mcp.json`, `.claude.json` and the plugin manifests, in every spelling (NTFS
  streams, trailing dots and spaces, 8.3 short names expanded with `GetLongPathNameW`, the
  profile's spellings), through every copy or move word and after a `cd`; git configuration that
  runs a program (keys, variables, files and includes) is asked and an alias refused in every
  spelling; a link is judged by its target, and Edit, Write and shell write targets are resolved
  component by component through the path resolver (a network target never opened, asked). The
  shell readers read each command every way a shell could (both shells' escapes, comments,
  here-strings, heredoc openers trusted only after a plain prefix, a heredoc body ending at its
  first delimiter line). Built in four tasks: new guard paths (five review rounds), git
  configuration (three), links with the 8.3 and shell-reading fixes (five), and the records task
  with two heredoc fixes (three openers bash or pwsh read otherwise; an empty body that hid the
  lines after it). GitCallAnalysis
  reads a PowerShell backtick inside the program name and refuses a text of more than 4096 git
  words (its reading was quadratic: 37 GB on one crafted command). New vector files:
  `core/guard-files.json` (367), `core/git-config.json` (302), `core/guard-links.json` (180),
  `core/spliced-programs.json` (22); `core/shell-writes.json` 20 to 46; sp-032 now asks; np-010 asks
  through the whole service. Unit tests `GuardPathsTests` (junctions, unreadable components, short
  names, the readings), timing theories in `GuardPerformanceTests`. **2,688 vectors** in 39 files
  (core 1,940), **973 tests** (6 skipped: off Linux, unelevated, or where the runner makes no
  symbolic link or 8.3 name). **Mutations** (by hand, each file restored byte for byte): guard
  paths 41 (3 survived first and got vectors), git configuration 21 (3 survived first and got
  vectors), links and readings 40 (one equivalent, its duplicate code removed; 2 survived first and
  got a test and a vector), the heredoc fixes of the records task 5; none survives. Accepted false asks: copying
  from a guard folder, a recursive copy naming `.`, `git config core.fsmonitor false`, `HOME=$HOME git ...`, a new file
  whose 8.3 shape starts like a guard name, a heredoc after a non-plain opener whose body names a
  guard write. Known limits (`tests/vectors/README.md`, Guard files; `CHANGELOG.md`): PowerShell
  typographic quotes, quote concatenation, `$'...'`, `iex` text, programs not read (`node -e`,
  `python -c`, `ssh`), hard links already in place, writes outside the shell readers, and shell
  readers a crafted command of hundreds of kilobytes pushes past the pattern limit (refused, at a
  CPU cost). Left: the design-conformance review, the pull request on the user's word, the
  pre-release counts from the shadow audit (design, Tests and measurement) with slice (a), then
  v0.3.0. Not yet deployed.

- **Guard hardening, slice (b): the final review's fixes** (2026-12-11, branch `fix/guard-files`;
  decision log 2026-12-11, last four rows). The git variable and alias checks and the service
  command checks read the command as written too when a heredoc opener may not be one (a fake
  `echo '<<EOF'` hid a `GIT_CONFIG_KEY` alias that pushed, run by real bash); every word of a
  PowerShell write cmdlet is a possible guard target, `&>` and `>&file` are redirects, and a shell
  named by its quoted path runs its quoted text; `popd`, `Pop-Location` and `cd -` return to a
  folder the command placed (the daily `pushd src; ...; popd` no longer asks); `link`, `subst` and
  `New-PSDrive` are judged as links; bash `read` and an echoed `NAME=value` no longer ask; the
  repository's includes are read once per call; a dead PowerShell reading removed. The re-review
  found three regressions of this wave, fixed: `cd -` and `popd` trusted `OLDPWD`, `DIRSTACK` and a
  `-StackName` the command could rewrite, and the echo exemption missed a lone carriage return
  that ends a PowerShell statement; `cmd /c "del ..."` is read too. After the merges of master
  (v0.2.3 with the replay regressions rr-018 to rr-043, then slice (a), #46): **3,315
  vectors** in 41 files (core 2,567: `core/guard-files.json` 425, `core/git-config.json` 330,
  `core/guard-links.json` 195, `core/shell-writes.json` 49, `core/self-protection-service.json`
  116), **978 tests** before those merges (6 skipped). The mutation-tester agent ran 48 mutations on the slice: 36
  killed, 12 survived, 3 equivalent, the 9 others now covered by vectors or `GuardPathsTests`.
  **Mutations** of this wave's code (by hand, each file restored byte for byte): 22, 19 killed, 2
  survived first and got vectors (New-Item `-Name` joined to its folder, `popd` moving back), 1
  equivalent; for the residuals 5 more, 3 killed, 2 equivalent (the `-StackName` check and the
  bare-form restriction are covered by the folder argument and the carriage-return cut). Known
  limits added: a write target in a variable or a glob. Left: as above.
  CI on the pull request (2026-12-12): the 1 MB block-comment shape of
  `Masked_readings_are_built_in_linear_time` took 2.36 s on Linux, over its 2 s budget (this
  slice's readings run the write patterns on four texts). `ShellWrites` now skips a pattern whose
  keyword an ASCII text does not hold (one lower-case fold per text; a text with any other
  character runs every pattern), runs the shell-name pattern before a quote only when the text
  there holds a shell name, and drops the regex that left out `/dev/null`: about 1.8 s to 0.55 s
  locally on that shape, answers unchanged. Mutations of the keyword prechecks: 4; dropping `sed`
  killed (7 tests), dropping `remove` equivalent (`move` covers it), dropping `ln` and an
  upper-case `-Destination` survived and got vectors (sw-050, sw-051, 2026-12-12): **3,317
  vectors** in 41 files (core 2,569).

- **An em dash that is only searched** (2026-12-16, branch `fix/em-dash-written-text`; decision log
  2026-12-16). The v0.3.0 release gate (87,099 recorded calls: first Project 77,677 in 304
  sessions, this repository 9,422 in 31; v0.2.3 against master 2152bd5) found 7 false blocks of
  `core.em-dash` in 6 sessions of the first Project: a command wrote a file and checked it held no
  em dash with `grep -c` or `Select-String`, and the rule denied any write in a command holding an
  em dash, which #48's wider `ShellWrites` now saw (`sed -i`, words of a heredoc). The deny is now
  lifted only when every em dash sits in a stage whose program is a search named plainly (`grep`,
  `egrep`, `fgrep`, `rg`, `git grep`, `findstr`, `Select-String`, `sls`), in a top-level pipeline
  that writes nothing, outside substitutions, groupings and heredoc bodies (a PowerShell grouping
  holding one such search pipeline is judged alone, the statement around it writing nothing), read
  in the tool's own shell. Replay of the fix against master: the first Project lifts 55 em dash
  denies, all checks (7 new in master, 48 that v0.2.3 made too), and refuses nothing for its own
  verdict; the claims rule then asks 393 more times and denies 7, a replay artefact (claims taken
  by the lifted calls keep their TTL on the replay's clock, so they meet sessions recorded weeks
  later; a second master run gives master's numbers again); this repository: no change. p99 21 ms
  and 12 ms. `core/em-dash-text.json` (39 vectors; the 12 that pass failed before the fix).
  **3,356 vectors** in 42 files (core 2,608), **1,066 tests** (8 skipped). **Mutations** (by
  hand, on a copy, the file unchanged): 13. Caught: the pipeline write check dropped (3 vectors),
  any program taken for a search (2), a path before the program (1 after et-032), Any for All (1
  after et-030), an opaque pipeline trusted (1 after et-034), the PowerShell grouping pass dropped
  (1), the grouping's statement allowed to write (2), the grouping's own verdict ignored (1), a
  grouping of two statements (1 after et-039). The em dash count and the substitution check
  each survive alone and are caught together (3 vectors): two guards over the same hole. Two are
  equivalent: PowerShell read as bash (the write check already reads both shells) and the grouping
  pattern taking any program (each stage is still checked for a search). Known gap: the same check
  inside a bash `$( )` substitution still denies when the command writes elsewhere. Left: the
  v0.3.0 release.

- **v0.3.0** (2026-12-16, branch `chore/release-v0.3.0`): the guard hardening release, slices (a)
  #46 and (b) #48, the #50 vectors and the em dash fix #55. Gate: 87,099 recorded calls (first
  Project 77,677 in 304 sessions, this repository 9,422 in 31) through v0.2.3 and master with #55;
  zero false blocks left, p99 21 ms and 12 ms, no pattern timeout (two calls at 82 s and 41 s
  during the first run were stalls: sent again, 99 to 332 ms on both builds). Questions per
  session: first Project 9.90 to 13.51 (claims asks inflated by the replay clock, #55 entry above),
  this repository 8.61 to 15.16. Pre-release counts (design,
  Tests and measurement), first Project, against v0.2.3:

  | Rule | Server, tool or path | Calls | Sessions | Mapped or refused on purpose |
  |---|---|---|---|---|
  | `core.tools` deny | built-in `Artifact` (not in the table) | 70 | 6 | refused on purpose until the table reads it |
  | `core.tools` deny | `Claude_Browser` and `claude-in-chrome` | 59 | 8 | refused while the Project has no `app_tools` line |
  | `core.tools` deny | `rider` (unmapped MCP server) | 46 | 4 | to map |
  | `core.tools` deny | two app connectors with opaque names (mail, wiki) | 34 | 4 | to map (`app:<profile>`) |
  | `core.tools` deny | `ccd_session`, `ccd_host`, `ccd_directory`, `ccd_session_mgmt`, `terminal`, `mcp-registry` | 31 | 18 | refused on purpose (old tool names, work elsewhere, desktop, loosening) |
  | `core.tools` deny | a pack server called outside the Project root | 2 | 2 | judged without its Project |
  | `core.self-protection` ask | `GIT_CONFIG_COUNT` setting `http.extraheader` | 253 | 66 | a false question, accepted for now |
  | `core.self-protection` ask | edits of the Project's `.claude/hooks`, `skills`, `agents`, `.mcp.json` | 371 | 39 | by design |
  | `core.self-protection` ask | a `cd` the guard cannot place, then a relative write | 61 | 28 | accepted false question |
  | `core.self-protection` ask | links read in text, short names it cannot expand, others | 51 | 28 | accepted false questions |

  This repository: guard-file edits asked (by design), 81 relative writes after an unplaceable
  `cd`, 7 `core.tools` denies (`ccd_directory`, old `ccd_turn` tool names) and 12 browser asks
  under `by-target`. Changelog corrected: the `Artifact` tools were seen. Not installed: installing
  and the short shadow read are the user's.

- **v0.3.0 installed, the first Project's configuration** (2026-12-16, the user's decisions; the
  Projects' `.agentic/` and hooks are not in this repository). Installed 11:01:38 UTC with the
  upgrade script printed by the new binary (hash checked against `SHA256SUMS`, 0.2.3 kept as
  `apdlc.previous.exe`); `apdlc doctor` clean elevated and unelevated; mode shadow. The pre-release
  table above, settled: `rider` mapped `read-only` (every tool passes unchecked, build and run
  included), the two app connectors left unmapped (refused, the client's AI policy), `app_tools`
  left at `refuse`. The mock-switch entry of `commit_forbidden` matched nothing: the Project's
  product had moved its switches from constants in the code to a git-ignored local file on
  2026-10-26. It now refuses a commit while a switch defaults to true in the class that reads that
  file, or is set to true in the tracked template copied into it; a force-added local file is not
  seen (the rule reads the working tree, not the index). Probe through a scratch service on the
  release code: 4 switched-on cases refused (a worktree, other case and spacing), clean files, other
  values and the real checkouts allowed. The old PowerShell hook lost its dead mock half; its commit
  message half (em dash, attribution, card number) stays the Project's only live message guard until
  enforce, its 33 cases passing. Shadow read, first pass the same day (`apdlc compare --since` the
  install, elevated): no first-Project call yet; this repository 178 calls, 167 allowed by both, 9
  `core.self-protection` asks on guard-file edits (by design), 1 `core.tools` deny of `rider`,
  mapped `read-only` here too since.

- **The em dash rule covers only documents** (2026-12-16, the user's word, branch
  `feat/em-dash-documents-only`; decision log 2026-12-16). UR-07 narrowed to text others read:
  `core.em-dash` judges a Write, Edit or MultiEdit only on a document (`.md`, `.markdown`, `.mdx`,
  `.txt`, `.rst`, `.adoc`, `.html`, `.htm`, or no extension) and a shell command only by the
  documents it writes; a target it cannot read (variable, wildcard, substitution, stream, empty)
  still denies. Code and data files are free; `core.commit-message` is unchanged; `hygiene.sh`
  checks tracked documents only; both CLAUDE.md files say so. `core/em-dash-documents.json` (36
  vectors; the 12 that pass failed before), wt-012 flipped to allow on purpose. **3,392 vectors**
  in 43 files (core 2,644), **1,069 tests** (8 skipped). The first Project's own vectors: 108 of
  108 match. **Mutations** (by hand, the file restored byte for byte): 9, all caught. `.md` dropped
  from the list (45 vectors), no extension not a document (3), the unreadable characters dropped
  (3), the trailing-dot trim dropped (1, ed-025; the trailing space is equivalent, the path is
  trimmed first), every shell target judged (6), only the first target judged (2), the whole path
  instead of its file name (7), a case-sensitive extension (1), the test negated (36). Left: the
  next release.
- **Audit sync of the decision log, plans and roadmap** (2026-12-16, branch `docs/audit-sync`;
  Tasks 11 to 13 of the audit P2 process-docs plan): hygiene gains check 4 (`md-tables.sh`: every
  table row as wide as its header, no table row outside a table; one awk pass, hygiene about 5 s)
  and check 5 (every plan has a `**Status:**` line). The decision log keeps merge order (P2-c),
  its broken row is fixed, and the hook events as built are recorded (SPEC-08, P2-e). The README
  figures that age are replaced, the glossary defines Pack, and the layout and how to add a rule
  are current. The slice journal moved here from the roadmap (P2-d), and the roadmap now states a
  transitional-mechanisms table and the read-scope gap (FR-033). Proof: unescaped pipes planted on
  `docs/decision-log.md` line 23 were caught by check 4; a removed status line in the audit-p3
  plan was caught by check 5; both restored. Counts: `dotnet test --configuration Release`
  1084 tests (7 new `CiScriptTests`), 8 skipped; the last full run had two timing budgets of
  `GuardPerformanceTests` over their limit while the machine was loaded, and that class passed
  alone (43 of 43), the flakiness TEST-06 addresses; vector counts unchanged. A full
  run needs a short socket path: from an app worktree under `.claude/worktrees/` use
  `--artifacts-path artifacts`.
- **Honest skips, pinned skip lists and timing medians** (2026-12-16, branch `test/honest-skips`;
  Tasks 1 to 3 of the audit P2 process-docs plan): a test that cannot run on an OS is now
  reported skipped through attributes (`WindowsFact`, `PosixTheory`, `NotInContainerFact`,
  `ScriptFact`), never an early return, and `SkipHonestyTests` refuses an early return. CI pins
  the skipped tests per job (`tests/expected-skips/*.txt`, checked by
  `.github/scripts/expected-skips.sh` after the Tests step); both lists were written by analysis
  and are confirmed by CI run 49875463796 (2026-12-16). The three Windows unelevated door tests
  stay on the development PC: the runner refused a scheduled task as a standard user (task result
  267011), so the plan's fallback applies (decision log 2026-12-16). Timing
  budgets are judged on the median of five runs in one non-parallel collection, and the heredoc
  shape's budget moved from 100 ms to 150 ms (decision log 2026-12-16). Proof: on a local TRX with
  11 skipped tests, a list built from it passes and the same list minus one name fails (`skipped
  now, not expected`); the timing guard failed on `GuardPathsTests.cs` before the move. Counts:
  `dotnet test --configuration Release` 1085 tests, 1074 passed, 11 skipped, 0 failed on the
  development PC (a skipped theory counts as one case, so the total fell by 8 when the POSIX
  theory became a real skip); vector counts unchanged. The test results upload on every run.
- **Several runtimes and task-fitted usage recorded** (2026-12-16, branch `docs/runtimes-records`;
  Task 1 of `docs/superpowers/plans/2026-12-16-runtimes.md`, phase A, documents only). The design
  merged in #61 (`docs/superpowers/specs/2026-12-16-runtimes-and-task-fitted-usage-design.md`) is
  recorded: ADR 0013 (Claude Code, Codex and Junie behind adapters on the neutral call; levels
  `full`, `guarded`, `refused`; each Project approves its runtimes and providers; unattended jobs
  only on `full`), amending ADR 0001's decision, whose index row points to it; seven decision-log
  rows; the roadmap's I3, I4 and I5 content gains part B (usage per runtime, execution profiles and
  the per-card record, the profile report), I1's next steps the runtime layer and the two adapters;
  `docs/economic-controls.md` gains a resource row per runtime's quota and the execution-profile
  defaults. No code, no vector: counts unchanged. Left: phase B, after the runtime-edge refactor and
  the wall's `apdlc hook <event>`; each adapter after its account and spike.
- **Doc tests job** (2026-12-16, branch `ci/doc-tests`; Task 4 of the audit P2 process-docs plan):
  a change made only of documents skips `ci`, so the tests that read documents (`UsageDocTests`,
  `SkipHonestyTests`, `CiScriptTests`, `DocTestsJobTests`) now also run in the `hygiene` workflow,
  job `doc tests`, on every push and pull request. `DocTestsJobTests` finds every class that reads
  a document (a string literal starting with `docs/`, `.github/`, `tests/Apdlc.Tests`, `README.md`,
  `CHANGELOG.md` or `SPEC.md`, next to the repository-root lookup) and fails when the job does not
  run it; the detector is broader than the plan's literal rule, which missed two classes. Proof:
  with `UsageDocTests` removed from the job's filter, the guard failed with `does not run:
  UsageDocTests`; restored. The `doc tests` check on a pull request is proven only once the branch
  is pushed. Counts: `dotnet test --configuration Release` 1087 tests, 1076 passed, 11 skipped,
  0 failed (2 new `DocTestsJobTests`); vector counts unchanged.
  ci now also runs when `hygiene.yml` changes, so the guard's own workflow cannot be changed unchecked.
- **Pinned actions and release gate** (2026-12-16, branch `ci/release-gate`; Tasks 5 and 6 of the
  audit P2 process-docs plan): every action in the workflows is pinned by commit SHA with its
  version as a comment (nine actions; Dependabot keeps the SHA and the comment current), and
  hygiene check 6 refuses an unpinned one. A release now publishes only a commit whose `ci` run is
  green: the release job `gate` (`.github/scripts/require-green-ci.sh`) waits up to 90 minutes for
  a running ci, fails after five minutes when there is none (with the command to start one on the
  tag), and rides out API errors until its timeout. The jobs `image`, `native` and `native-macos`
  need the gate, so a cancelled release run publishes nothing. `master.json` also requires
  `service install (windows-latest)`, `service install (ubuntu-latest)` and `doc tests` (the file
  only; the ruleset is not enforced on this plan). Proof: an unpinned checkout planted in `ci.yml`
  was refused by check 6, then restored; the gate's eight script tests cover green, cancelled then
  green, failed only, none with guidance, still running, `pull_request` runs not counted, a failed
  listing, and the guidance naming the tag. Unproven until pushed: the release dry run on the pull
  request showing `gate` skipped, and the real API call. Task 7 (signed sums and SBOM) is skipped:
  it needs the operator's public key, not yet given; it runs after the rename to terroir with the
  namespace `terroir-release`. Task 8 waits for P1's end-to-end job. Counts: `dotnet test
  --configuration Release` 1095 tests, 1084 passed, 11 skipped, 0 failed; vector counts unchanged.
- **Guard P0: the audit's bypasses, the parser crash and the kill switch** (2026-12-17, branch
  `fix/guard-p0`; `docs/superpowers/plans/2026-12-16-guard-p0.md`, audit findings SEC-A01, SEC-A02,
  SEC-A03, SEC-A08, SEC-A13, CTRL-02, CTRL-03, CTRL-08, SPEC-06; decision log, the eight rows of
  2026-12-17 after the two-layer row). The program word is resolved or refused in both shells (Bash:
  expansions, aliases the command defines, `eval` and `trap` texts, wrappers, a program variable set
  from a substitution; PowerShell: aliases, `Get-Command <literal>`, literal concatenations, then the
  call-site check, rulings D-a to D-d, and search-path writes as definition signals); the deploy and
  restricted rows read the same way, on the raw and a normalised text, with a dry-run exemption only
  when confirmed; a nesting bound of 64 and an 8 MiB hook body; a 4 s per-request deadline (500 ms of
  grace for the rules enforced in shadow) and analyzer catches that never answer "nothing found"; the
  kill switch fails closed (unreadable is stopped, lock-free kill markers, a version counter, marker
  caps); a PowerShell here-string written to a data file is data in a plain command.
  **Scale.** The plan's seven tasks grew by nine (2b, 2c, 3b, 4b, 4c, 4f, 5a, 5b, 5c); Tasks 2, 3, 4
  and 5c reached the five-round review cap, and each review round found new spellings. That is why
  the user stopped P0 after Task 4c and reframed the guard (decision log, 2026-12-17; Tasks 5, 5b,
  5c and 6 still ran, as the plan had them after 4c): the text rules
  are the intent layer, judged by false blocks, and the capability boundary (the wall, a separate
  agent identity, egress control, the service install's data root) holds against a bypassing
  session. Tasks 4d (`cmd /c` carets, GNU parallel, BSD `xargs -J`) and 4e (a script written and run
  or sourced in the same command) were not done; they and every later bypass spelling are in the new
  `docs/known-gaps.md` (eight families, each probe re-run at `ea33d59` through every service rule).
  The shared command reader (ARCH-01) and fuzzing (P3) stay planned, with the changed goal of fewer
  false blocks and one reading per call.
  **Verdicts that loosened, against master `1bfea1c`.** No vector of an earlier file loosened; two
  tightened (h-028, a vswhere output called through `& $msbuild`, allow to deny by D1; spp-013, allow to
  deny). Of the new files, 17 here-string vectors are allowed where master denied them (hs-008,
  hs-012, hs-014, hs-015, hs-017, hs-062, hs-071, hs-073, hs-076, hs-114, hs-115, hs-117, hs-123,
  hs-131, hs-152, hs-165, hs-166: a document or code file written with a here-string whose body names
  a guarded command, alone or with plain reads); against the branch's state before Task 5c the count
  is 39, since 22 of them were allowed or asked on master and refused by the branch in between.
  Guard-file writes through a here-string (`.claude/settings.json`, `.git/hooks/pre-commit`, `.agentic/`) are
  asked as the Write tool asks them: hs-039, hs-041 and hs-047 were asked on master too, and hs-080,
  hs-081, hs-083 (target in a variable) move from allow to ask. Verdicts moved inside the branch
  before it ends (none looser than master): ip-013 deny to ask, ip-247, ip-256, ip-297 deny to allow
  and ip-236, ip-270 deny to ask (Task 3, round 4, the call site), c-015 and c-016 repinned (Task 3,
  round 5); Task 4f lifted the false blocks Task 4c had added (plain reflection reads, a loop over
  a glob into `-f`, `kubectl -n $(cat ns.txt) get pods`, PowerShell `kubectl -n $env:NS get pods`),
  all allowed on master too.
  **New false blocks, against master** (each refused with a reason, checked through every service
  rule at both commits; the open regressions the user fixes or waives): `trap "rm -f $tmp" EXIT`
  (ip-167 pins it); `f() { "$@"; }; f ls`; `timeout $t git status`;
  `(grep -rn alias --include=*.sh .); git status` and the function-plus-alias read; `eval 'alias'`;
  `diff -O` and `--output-indicator-*`; PowerShell `& (Join-Path $PSScriptRoot 'build.ps1')`,
  `mytool $x`, `ffmpeg -i $in $out`, `Set-Content $o`, the Where/ForEach form,
  `Import-Module ./tools.psm1; Write-Host $v`, `$cfg.Methods[0]`, `.psobject.Methods`, Start after
  ForEach-Object; a `PATH` prepend or `setx` followed by a bare program (ip-397 pins it);
  `psql -c "$SQL"` and `pg_dump src | psql dst` without the marker (row R11 since the final review
  fix wave: ask, then the marker); `: ${NS:=default}; kubectl -n $NS get pods`; a real dry run after
  an option the guard does not know, with a dry-run word inside its heredoc body (dp-343), or after
  a heredoc written to a file in the same command (`cat <<'EOF' > x.yaml` ...
  `kubectl apply --dry-run=server -f x.yaml`); PowerShell `kubectl -n $ns get pods` when the command
  holds more than the call or sets `$ns` from something the guard cannot read; and the D1 cost, `& $msbuild` on a locator's output. The
  final review fix wave lifted `eval "$(ssh-agent -s)"`, PowerShell `kubectl -n $ns get pods`, a
  real dry run fed a heredoc or after a kubectl, oc or helm boolean, and a marked
  `gh pr create --title="..."` naming a deploy (below).
  Kept from master: a here-string document write plus any other statement (`git add`), a here-string
  assigned to a variable then written, a script-type target.
  **Incident (Task 4c probe).** In a Git Bash probe a `PATH` entry with a drive letter split at its
  colon, so the real `kubectl`, `az` and `dotnet-ef` ran instead of fakes: `kubectl` timed out
  reaching its configured cluster, `az` stopped at its sign-in, `dotnet-ef` found no project.
  Nothing reached a cluster or a cloud and nothing changed. Every later real-shell probe used two
  barriers: a closed `PATH` (fake programs and system folders only) with a check that each probed
  name resolves to a fake before it runs, and probe-only isolation (an empty `KUBECONFIG`, empty
  cloud and tool configuration folders, a temporary home, no global git config, no credential
  prompts, an unreachable proxy), set for the probe process only.
  **Open for the final review** (both closed by the final review fix wave, below):
  `GuardShellTargets.IsLinkType` built a regex from command text (a constraint breach found in Task
  5c); the "member reads" case of
  `GuardPerformanceTests.A_command_too_slow_to_read_is_refused_at_the_deadline_and_its_work_stops`
  failed now and then under load.
  **Mutations** (rule-slice step 4, each run alone through the whole suite and restored byte for
  byte, `git status` clean after each): (1) the Bash `Dynamic` test back to `StartsWith('$')`: 22
  vectors fail (indirect 16, deploy 4, restricted 2); (2) Bash aliases never recorded: 46 vectors
  (indirect 44, deploy 2); (3) `StaticString` ignoring `+`: 7 vectors and 14 unit cases; (4)
  `Aliases` ignoring `New-Alias`: one unit test, no vector, since a call through an alias left
  unresolved is still judged at the call site as each guarded program; (5) `Normalised` keeping line
  comments: caught by nothing, so dp-312 and dp-313 were added (a comment holding an apostrophe
  before a quoted program name), and both fail under it; dp-314, added with them, pins a bypass on
  master that the same reading closes (a lone double quote in a comment before a quoted verb), not
  a catcher of this mutation; (6) `ShellNesting.Exceeds`
  always false: 19 tests (the nesting cases and the kill switch in shadow past the bound), and the
  host did not crash; (7) `ControlStore.Read` returning Empty on an IOException: 3 kill-switch
  tests; (8) the call-site judgement off: 164 vectors (indirect 128, deploy 28, restricted 6,
  spliced 2), 59 unit cases and 2 performance cases; (9) the here-string whole-command check off: 78
  here-string vectors and one unit test; (10) the deadline check off in `Ps.Rx`: the run hangs in
  `KillSwitchTests.The_switch_acts_in_shadow_mode_on_a_command_past_the_deadline` (stopped after 15
  minutes; a second run with `--blame-hang` named it), counted as caught; (11) a kill marker read as
  nothing: 7 kill-switch tests; (12) the dry-run exemption granted on the flag pattern alone,
  without confirmation: 84 vectors (deploy 78, restricted 6) and 4 reason tests; (13) the
  search-path write detection off: 80 vectors (indirect 76, here-strings 4) and 63 unit cases. Two
  performance tests also failed during mutations 2 and 12 (the judged-twice 1 MB budget and the
  "member reads" deadline case), counted as load, not as catches. Three `ServiceScriptsTests` cases
  failed in every mutation run and in no other: the harness started `dotnet test` from PowerShell 7,
  whose `PSModulePath` broke the Windows PowerShell children those tests start.
  **Counts:** `dotnet test --configuration Release --artifacts-path artifacts` from the worktree
  root (the short artifacts path keeps the test Unix socket under its 108-byte limit, so the six
  socket tests that fail from a long default output path pass): 1553 tests, 1542 passed, 11
  skipped, 0 failed (master `1bfea1c`: 1095 tests on the development PC). Vectors 4301 (master
  3392): core 3549 (`deploy.json` 67 to 314, `restricted.json` 40 to 103, `egress.json` 26 to 29,
  `indirect-programs.json` 423 and `here-strings.json` 169 new), packs `azure-devops` 379
  (`cli.json` 14 to 18), `github` 185, `gitlab` 150, `tfvc` 38. Hygiene passes, and the
  private-name check is clean on every file Git could commit, for both registered Projects.
  **Final review fix wave** (2026-12-17, base `9dda662`). The whole-branch review found no
  fail-open and listed regressions against master; each fix has vectors that fail at `9dda662` and
  pass after (56 core vectors: `deploy.json` 314 to 353, `autonomy-levels.json` 44 to 51,
  `indirect-programs.json` 423 to 430, `restricted.json` 103 to 106), and master's verdict was read
  from a throwaway build of `1bfea1c` through every service rule. Lifted to master's verdict: a
  kubectl, oc or helm boolean right before a dry-run flag (R4; the switches keyed on the program, an
  option the guard does not know still cancels the flag); a marked `gh pr create --title="..."`
  naming a deploy (N2; only a text option keeps its quotes, so `script --command="..."` and
  `env --split-string="..."`, which passed on master, stay refused); a real dry run fed its manifest
  as a heredoc or here-string (F1; the flag is read on the command line only); `eval "$(ssh-agent -s)"`
  as the first stage (3a); PowerShell `kubectl -n $ns get pods` alone (3c: the autonomy row programs
  are known at the call site, and a simple variable in a one-call command reads like a bash
  environment value). Closed on the way: a value that may vanish (`kubectl -n $ns get apply -f
  x.yaml`, `$ns` unset) hands the option the next word, refused in both shells (Bash passed it on
  master). Routed, not lifted: an unread database statement (`psql -c "$SQL"`, `pg_dump | psql`) is
  now row R11 (ask, then the marker), no longer a deploy with no route; without the marker it stays
  denied, as `restricted.json` pins. Left with their reason: `trap "rm -f $tmp" EXIT` (ip-167) and a
  PowerShell `PATH` prepend before a bare program (ip-397). Also: a dry-run refusal names its cause
  (a body, a comment, a backtick) before the word-order advice; `ControlStore` reads valid JSON of
  the wrong shape as corrupt (a kill rewrites it, `/health` no longer answers 500); the link-type
  and glob checks use a wildcard matcher instead of a regex built from command text; the deadline
  tests take the burst test's margin (measured alone, the member reads end 2 to 15 ms after the
  4 s budget). **Mutations** (each run through `GuardVectorTests` and the reason tests, the file
  restored byte for byte, SHA-256 compared): (1) the switches not keyed on the program: dp-333;
  (2) any `--option` taken as a switch: dp-333 (the text scan still holds dp-334 and dp-335); (3)
  every `--option="..."` keeping its quotes: al-050, al-051; (4) no option keeping its quotes:
  al-045 to al-048; (5) a dry-run word allowed in a body: dp-343; (6) a body fed to any program:
  caught by nothing, so dp-352 was added and fails under it; (7) an unquoted body allowed to
  expand: caught by nothing, so dp-353 was added and fails under it. The probe of mutation 6 also
  showed `bash <<'EOF'` with a call built from a variable passes on master and here (a new row in
  `docs/known-gaps.md`, section 6). **Counts:** 1593 tests, 1582 passed, 11 skipped, 0 failed;
  vectors 4357 (core 3605). Hygiene and the private-name check pass. **Follow-up round:** the
  re-review found the vanish check quadratic (each value that may vanish scanned every option after
  it, with no deadline check): Bash `kubectl` then `-n $v --quiet ` repeated, then `get pods`, took
  2.0 s at 112 KB, 5.1 s at 224 KB (core.deadline) and 18 s at 448 KB through every rule. One
  backward pass per call now answers every start, with a deadline check in it and in the word loop:
  0.71 s, 1.08 s and 1.59 s, every verdict unchanged (deny). A performance case pins the shape in
  both shells (red at `73e908a`: median 4.5 s); 1595 tests, 1584 passed, 11 skipped, 0 failed.
- **Pre-commit hook for Bash and PowerShell** (2026-12-18, branch `chore/pre-commit-hook`; Task 10 of
  the audit P1 plan, finding SEC-A09): the repository's own Claude Code hook
  `.claude/hooks/pre-commit-check.sh` ran for Bash only, so a PowerShell `git commit` skipped the
  hygiene and private-name checks. `.claude/settings.json` now matches `Bash|PowerShell` (it applies
  from the next session), and the hook triggers on the usual `git ... commit` spellings, in any case: `git.exe`, a quoted
  or path-ending `git`, `-C` and `-c` options, and a JSON-escaped newline, carriage return or tab
  between the lines of a multi-line command. The trigger is plain text matching on purpose, not the
  product's git reader: the hook must work with an older installed binary and with no service, and
  over-triggering only runs the checks (`git log --grep commit` runs them, pinned by a test). With
  no registered Project the hook now refuses (exit 2) instead of passing, since a name check that
  scans nothing is no check; `APDLC_PRECOMMIT_NO_PROJECT_OK=1` accepts such a machine (set in the environment of the Claude Code
  process, not on the command). Test-only
  variables: `APDLC_PRECOMMIT_DRY_RUN=1` (prints `check` or `pass` after the trigger test) and
  `APDLC_PRECOMMIT_SERVICE_JSON` (reads the Projects from a given `service.json`, no binary or Docker
  needed). `tests/Apdlc.Tests/PreCommitHookTests.cs` is new (3 bash tests). No rule or vector
  changed, so no mutation list applies to this slice. **Counts:** 1598 tests, 1587 passed, 11
  skipped, 0 failed (1595 before); vectors unchanged. The full suite took 24 min on a loaded
  machine, with no flake this run. Hygiene passes, and the private-name check is clean on every
  file Git could commit for both registered Projects (run with the installed native binary, as the
  hook does, because Docker Desktop was not running).

- **The v0.3.1 release gate's false blocks** (2026-12-18, branch `claude/gate-false-blocks-19bffb`;
  decision log, 2026-12-18; `tests/vectors/core/gate-false-blocks.json`). The release gate replayed
  81,804 real calls of the first Project (310 sessions) through v0.3.0 and master `e225359` and
  failed: 2,133 calls v0.3.0 let through were refused, every one a false block on review. The
  P0 call-site reading was narrowed in the intent layer (the 2026-12-17 two-layer row): a program
  the command does not define, with no signal before it, is read for its literal words and judged
  as each guarded native program, not as each cmdlet; a guarded program given an expression is
  judged as itself; a function or script block the command writes that passes nothing on is judged
  in its body; weak signals (a file cmdlet or a location move on variable paths) leave later calls
  read for their literal words and are no search-path write; no signal from a quoted literal member,
  a computed member only read, Add-Type of C# source, New-Item with no value, cmdlet aliases in
  quoted text or as hashtable keys; a program located in a folder known only when it runs is read
  by name (D1 narrowed, to confirm by the user); a binary is no script; an arithmetic expansion is no
  program built at run time; quotes inside a subexpression of a double-quoted string are masked; an
  attached rooted path is read as that path; az ends its command path at an option.
  **Fresh replay** (both native, enforce, packs `azure-devops,tfvc`, own data roots, ports 7611 and
  7612, the new code replayed alone first): v0.3.0 allow 74,935, deny 2,954, ask 3,915; the branch
  allow 75,027, deny 2,864, ask 3,913. New refusals 103 (from 2,133). Questions 3,913 (12.62 per
  session, v0.3.0 12.63): 8 asks are new, 10 are gone (0.03 new per session). p50 4 ms, p90 14,
  p99 30, max 382; no `core.deadline` refusal. **The gate does not pass yet:** the 103 are false
  blocks (one also a replay artefact, a scratch folder gone), in these classes: code built at run
  time (`Invoke-Expression` or `[scriptblock]::Create` of a script's text, `.Invoke()` on a UI
  automation pattern; about 20, each refused by a P0 decision, so they need the user's ruling);
  a function that forwards `$args` to a cmdlet (about 6); git given a splat of a literal array or
  a loop over literal argument lists (about 14); file cmdlets on nested computed paths read as
  search-path writes (about 7); definitions from a body the guard cannot read where the path is a
  loop variable (about 5); a process started through a `ProcessStartInfo` or from a located
  program the reader misses (about 10); a computed member named by a double-quoted string; Bash: a
  locator output in a variable (`MSB=$(vswhere ... -find ...)`, `$(ls .../MSBuild.exe | head -1)`), a
  loop variable over program names, `bash -c` with a variable set to a literal, backticks in a
  `powershell -Command` text inside Bash double quotes (bash runs them; the guard reads that right).
  **Mutations** (each through the vector and reader tests, the file restored from the commit): (1)
  unread values kept as verbs for a program defined outside the command: gf-001 to gf-003, gf-030,
  ip-323 and 2 unit cases; (2) such a program judged as each cmdlet again: caught by nothing, so
  gf-033 was added and fails under it; (3) every item write weak: gd-008, ip-358 to ip-361 and 6 unit
  cases; (4) no located program: gf-014 to gf-017, gf-031, h-028 and a unit case; (5) a binary read
  as a script: gf-020; (6) the arithmetic rewrite off: gf-022; (7) a cmdlet alias in quoted text
  read as a call: gf-007; (8) a forwarding script block taken as plain: gd-007 and a unit case.
  **Counts:** `dotnet test --configuration Release --artifacts-path artifacts`: 1607 tests, 1596
  passed, 11 skipped, 0 failed; vectors 4405 (core 3653, `gate-false-blocks.json` 48 new; ip-323 and
  h-028 flipped on purpose), packs `azure-devops` 379, `github` 185, `gitlab` 150, `tfvc` 38. New
  gaps in `docs/known-gaps.md` (sections 1, 3 and 6). Hygiene passes; the private-name check finds
  only the worktree's own `.git` file (the app made this worktree inside the repository).

**2026-12-18, the v0.3.1 gate, round 2: the remaining refusals read** (branch
`fix/gate-round2`, ported from the archived agentic-pdlc branch). The fresh replay after
`961bc8a` refused 103 calls v0.3.0 let through. Each was traced to its reader, fixed in the reader,
and pinned with a generic vector: gf-034 to gf-069 (34 of the 36 refused or asked at `961bc8a`;
gf-048 and gf-053 do not reproduce there and stay as guards, gf-068 and gf-069 were added for a
mutation and a last case) and gd-017 to gd-039, the refusals next to them. Reader bugs: comments,
backtick escapes and assignments inside quoted text, splats inside quoted text or a mail address,
a folder named `gv`, a hashtable key `Start`, `[IO.FileMode]::Create`, `-RegistryKey`,
redirections, a punctuation git verb, Join-String and Get-Counter unknown, and in the bash reading
of a PowerShell command an unclosed backtick that shifted every quote after it. Readings added:
splats of literal arrays and loops over them, paths under a drive letter or a known folder of the
environment, copies to them, filtered listings, a replaced literal path, located programs in Bash
and listed ones in PowerShell, loops over plain program names, `bash -c` with literal variables,
arithmetic `for` headers, a guarded program after a weak signal, ProcessStartInfo, `[scriptblock]`
parameters, forwarding functions, UI Automation invoke patterns, a literal method of a library type,
and, on the user's ruling, code cut from a script file read as the whole file (`Add-Type -Path`
stays strong, the user's second ruling). The remote-writes rule now judges what a command starts as
a process: `[Diagnostics.Process]::Start('git', 'push origin')`, allowed before, is refused (gd-027).
ip-208 asks, as the direct call does. Decision log, 2026-12-18 (round 2); three gaps in
`docs/known-gaps.md` (sections 3, 5 and 6), one of them found on the way and present on `e225359`.
**Fresh replay** (both native, enforce, packs `azure-devops,tfvc`, own data roots, ports 7611 and
7612, the new code replayed alone first): v0.3.0 allow 74,935, deny 2,954, ask 3,915; the branch
allow 75,127, deny 2,764, ask 3,913. **New refusals 8** (from 103): 33149 and 33150 build the code
they run with `-replace` and 52133 loads a library with `Add-Type -Path`, both kept refused by the
user's rulings; 62390 is a real catch (Bash runs the backticks of a `powershell -Command` text in
double quotes); 30961, 30963 and 36862 are replay artefacts (the script or the folder they use is
gone); 69988 imports a `.reg` file, read since P0 (fix round 2, N3) as a possible write of the
user's PATH, and the file is gone in the replay. Questions 3,913 (12.62 per session, v0.3.0
12.63); one new ask (36862, an artefact). p50 4 ms, p90 12, p99 25, max 369; no `core.deadline`
refusal. **Mutations** (each through the vector, reader and here-string tests, the file restored
from the commit): comment masking off: gf-068; splats counted in quoted text: gf-037; splat
expansion off: gf-038, gf-039 and 2 unit cases; an array changed in place taken as literal: gd-017
and a unit case; the text-making check off: gd-039; any `.Invoke()` read: gd-037; a changed start
information read: gd-026; started processes not judged: gd-025, gd-027; loop names not resolved:
gd-032; the call position in a shell text ignored: gd-038; forwarders read as another program: a
unit case; an unclosed backtick opening a substitution: gf-069. The extra copy of a `bash -c`
literal survived its mutation (the inner reading already reports the call), so it was removed.
**Counts:** `dotnet test --configuration Release` on terroir `be38983` with this branch: 1698 tests,
1687 passed, 11 skipped, 0 failed (the socket tests run from a short `D:` copy, the hook test that needs
a repository from the worktree: Unix sockets under `%TEMP%` do not work on this PC); vectors 4464 (core 3712, `gate-false-blocks.json` 107), packs
`azure-devops` 379, `github` 185, `gitlab` 150, `tfvc` 38. The performance tests failed once on a
loaded machine (the round-1 code failed 17 of them in the same hour) and passed on the
final run. Hygiene passes; the private-name check finds only the worktree's own `.git` file.

- **The guard protects the terroir names before the rename** (2026-12-18, branch
  `feat/guard-terroir-names`; Task 1 of the rename plan). The product becomes `terroir` in a later
  release; the installed service must refuse a session that uses the new names before they exist (a
  `terroir resume`, a write under `C:\ProgramData\terroir` or `/var/lib/terroir`, a squatted plugin
  hook script). Every pattern that names the product now matches both names, and nothing is
  renamed: in `SelfProtectionRule` the data roots, the service install folders, the plugin's hook
  folder, the service targets of `sc`, `net`, the service cmdlets, `systemctl`, `launchctl` and
  `service`, the loosening commands, the service script run from its output, the service's compose
  file and container name; in `KillSwitchRule` the lift command and the control files;
  `GuardPaths.UnsureNames` gains `terroir-core` (a short name starting `TE` the guard cannot expand
  is now read as a guard name, as `AP` already was); `PsCallSite` knows `terroir` as it knows `apdlc`
  (a known program, a guarded program whose verb is read, a program self-protection keys on).
  **Vectors:** every vector naming `apdlc` in `self-protection-service.json`, `self-protection.json`
  and `here-strings.json` has a `terroir` twin with the same verdict (a second service folder,
  `svc-terroir`, for the compose cases), plus hand cases: the control log, the quoted program path,
  a PowerShell verb in a variable, a splat of values read at run time, a forwarding function and an
  alias, the short name `TERROI~1` of the plugin folder (`guard-files.json`), `terroir push origin
  main` read as a known program (`indirect-programs.json`), and plain commands under a path holding
  the word `terroir`, which pass (sp-079 to 081). **What the twins pin as `apdlc` does today,
  recorded, not changed:** creating the service folders (`mkdir C:\ProgramData\terroir`, the `/opt`,
  `/etc`, `/var/lib` forms) passes, since a folder made empty is no write the guard judges, so the
  migration must check the owner of a folder that exists (a pointer in the rename plan, Task 6);
  `grep terroir resume notes.md`, unquoted, is asked by self-protection and refused by the kill
  switch rule, as the `apdlc` form is, a false deny pinned in `KillSwitchTests` and listed in
  `docs/known-gaps.md` (follow-ups; the quoted form passes); a verb built at run time lifts the kill
  switch past both rules, `apdlc ('res'+'ume')` and `terroir ('res'+'ume')`, and since the gate's
  round 2 a splat of a literal array, `$a = @('resume'); apdlc @a` (known gaps, section 10, closed
  by the data root); the service check reads the product's name anywhere in the command text, so a
  Docker stop, down or exec, or a shell write of a `.env`, whose text holds the word `terroir`
  (a stack named `terroir-docs`, a `cd` into a `terroir` checkout first) is asked, as with `apdlc`
  (pinned as known costs, sp-082, sp-083), and the Write tool asks for the `.env` beside any compose
  file holding the word `terroir` (`IsServiceFolder`). **Final review fixes:** the lift pattern read a
  path ending in the name as the program, so `git -C D:/x/terroir restore --staged f` (quoted, and with
  backslashes) was a kill switch deny, also in shadow mode, on the repository's own path. A first
  fix (`ca5942a`) counted a path ending in the name only in a few program positions; the re-review
  showed that it weakened the `apdlc` form, which no vector had pinned: `cmd /c`, `powershell -c`,
  `sh -c`, `bash -lc`, `eval`, `iex`, an environment prefix, `env`, `xargs`, `nice`,
  `timeout`, `stdbuf`, `watch`, `strace`, `setsid` and `docker compose exec` before a path to the
  program let a lift through the whole service, and `sudo -u`, `sudo -E`, `doas -u`, `gsudo`,
  `runas`, `docker exec`, `Invoke-Expression` and `ssh` were only asked. A second fix (`e41a803`)
  kept the earlier reading with one exclusion, a path given as the value of git's `-C`,
  `--work-tree` or `--git-dir`; the re-review showed that its value classes accepted a command,
  process or PowerShell substitution (`git -C $(/opt/apdlc/apdlc resume) status` and its variants,
  `echo git -C $(...)`, `git log -C ...`, `git -c ...` read as `-C`, and the `service config`
  form), all allowed by the whole service, and that its script-run pattern had become quadratic
  (100 KB after `iex` took 10.3 s, past the 200 ms regex timeout). On the user's decision
  (2026-12-19) the exclusion is removed: the lift, loosening and script-run patterns are again
  exactly those of `a8fa66e`, the name with or without `.exe` by any path before the verb, for
  both names, and the script-run pattern reads forward in linear time again (a timing test: 100 KB
  after `iex`). `git -C D:/x/terroir restore` and the other spellings of a folder named after the
  product before a verb stay false denies (sps-231 to 235 and 7 kill switch cases, pinned as known
  false denies; `docs/known-gaps.md`), to be read safely with the rename in v0.4.0. The 24
  substitution and flag forms, measured at `a8fa66e` (all asked by self-protection; refused by the
  kill switch, the two `service config` forms asked), are pinned for both names (sps-315 to 338,
  22 kill switch cases). Every wrapper and launcher form
  above was measured at `a8fa66e` (all asked by self-protection and refused by the kill switch;
  the two `service config` forms asked) and is pinned for both names at that verdict (sps-247 to 312,
  62 kill switch cases). The `terroir` data root reads only under a data root's parents
  (`%LOCALAPPDATA%`, `$XDG_DATA_HOME` (sps-313, 314) or `~/.local/share`,
  Application Support, ProgramData; `/var/lib` as before), so a Project's own `terroir/data` folder
  is no data root (sps-243 to 245, hs-171 and hs-172 now allow; denied: sps-239 to 242 and the
  twins); the `apdlc` form keeps its generic pattern (sps-246). The false denies that remain are in
  `docs/known-gaps.md` (follow-ups). **Mutations** (the controller's
  mutation-tester, 21 mutations): 20 caught. The survivor is `terroir` in the self-protection
  program list of `PsCallSite`, equivalent in practice: `terroir` is a known program (the
  `KnownPrograms` twin), so a bare `terroir` call is never read at the call site. My own reversion
  checks agree, each twin line put back to its `apdlc` form (data roots: sps-117 to 122, sp-061 to
  065, hs-171; install folders: sps-123 to 136, sps-189, sps-215; plugin hooks: sps-164, 165;
  service targets: sps-137 to 155, sps-184 to 187, sps-192, sps-199 to 206; loosening and script
  run: sps-157 to 163, sps-188, sps-190 to 193, sps-210, sps-216, sps-218, sps-220; service name
  and compose file: sp-067, 068, 070, 071; lift and control files: the kill switch tests;
  `UnsureNames`: gf-427 to 429; known program: ip-432; guarded verb program: sps-228). **Counts:**
  `dotnet test --configuration Release --artifacts-path artifacts` on `f3ee932` with this branch:
  1844 tests, 1832 passed, 11 skipped, 1 failed (1698 tests on `f3ee932`; 114 new kill switch cases,
  a timing test for the script-run pattern: 100 KB after `iex`, median 28.6 ms). The failure was a
  performance test under load (the heredoc shape of the repeated git words, 152 ms, no product name
  in it); earlier runs failed on others (the PowerShell call-site case after a signal, the 1 MB
  here-string with a push); run alone, every test that failed in any run of this slice
  passes, and a different one failed in each full run. The run of `ca5942a` was clean. Vectors 4721
  (core 3969, 257 new: `self-protection-service.json` 222, `self-protection.json` 23,
  `guard-files.json` 6, `here-strings.json` 4, `indirect-programs.json` 2), packs unchanged
  (`azure-devops` 379, `github` 185, `gitlab` 150, `tfvc` 38). Before the rebase, on the rule code
  before the change, 83 of the new vectors and 8 of the new kill switch cases failed; before the
  final review fixes, 9 of their vectors and 7 of their kill switch cases failed; with the exclusion
  first written wrong (two blanks required before `-C`), 4 vectors and 7 kill switch cases failed; on `e41a803`, the 24 substitution and flag forms were
  allowed by the whole service, and 30 of the 30 new or flipped tests failed.

- **v0.3.1** (2026-12-19, branch `chore/release-v0.3.1`): the first release from `goril-hq/terroir`.
  It holds the false-block rounds #6 and #8, the secret store and the kill or revoke target checks
  #5, the guard's terroir names #18, the tooling #12 to #16 and the repository and CI changes since
  v0.3.0. Gate (`tools/replay/gate.mjs`, the published v0.3.0 binary checked against its SHA256SUMS,
  a fresh extraction): 81,844 calls in 311 sessions from 2026-09-08 to 2026-12-19. New refusals 8,
  the eight the user ruled on (decision D1 and its extensions, #7 and #9), so none left to
  classify. Questions 12.59 per session (v0.3.0 12.60). The first run's p99 was 108 ms with other
  builds running (p90 54 ms); the new code replayed alone on a quiet machine gave p50 8 ms, p90 21,
  p99 45, no deadline refusal, 1 standby gap retried.

- **Audit P1 Task 1B, the leak detector reads the secret store** (2026-12-19, branch
  `fix/silent-controls-rules`; audit CTRL-01, TEST-11 secret part, decision D4): `ISecretSource`
  became a find and count contract (names, never a value); `SecretStore` implements it and the
  service passes the store of its data root to every hook call (service, hand-run and container
  installs alike). `EnvironmentSecretSource` and the User-scope variables it read are gone: the
  service account never saw them, so on a service install the detector watched nothing. The rule's
  base64 forms now use UTF-8, as the store does (a non-ASCII value was missed). `apdlc secret set`
  and `remove`, by both names, bare, by path, as `.exe`, wrapped in `sh -c` or `cmd /c`, and the
  door's `secret.set` and `secret.remove`, join the loosening commands `core.self-protection` asks;
  `secret list` and a quoted mention still pass; writes to `secrets.json` and `secrets.lock` in
  both names' data roots are refused (already covered, now proven). End to end through
  `ServiceRules.Build` and the dispatcher with a `SecretStore`: every leak vector as a PostToolUse
  output, and each form of an ASCII and a non-ASCII secret in a Bash output and in a Write's
  content, are blocked by name; neither the answer nor the audit holds a value in any form.
  Out of scope, documented by vectors expecting nothing: a percent-encoded value and JSON `\u`
  escapes. **Counts:** vectors 4762 (core 4010, 41 new: `secret-leak.json` 9, now 18,
  `self-protection-service.json` 32, now 370), packs unchanged (`azure-devops` 379, `github` 185,
  `gitlab` 150, `tfvc` 38). `dotnet test --configuration Release --artifacts-path artifacts`: 1867
  tests, 1856 passed, 11 skipped. Before the rule change, 3 leak vectors (the UTF-8 base64 forms)
  and 20 self-protection vectors (the set and remove asks, both names) failed, and the new tests did
  not compile. Mutations: run by the controller once per pull request.

- **Audit P1 Task 1B, review fixes** (2026-12-19, same branch): the leak rule scanned only the raw
  payload, which is JSON, so a value holding a quote, a backslash or a tab (written `\"`, `\\`,
  `\t` there) was never caught. It now also scans `HookPayload.DecodedText`: every string of the
  payload decoded, each followed by `\0` so a match cannot span two strings, built once per call in
  one pass, through the same `ISecretSource.Find`. No stored form was added, so stores set on v0.3.1
  need no migration. **Improvement:** the JSON `\u` forms (sl-013, sl-018), first kept as known
  gaps, are now caught and flipped on purpose; only a percent-encoded value stays out of scope.
  A store the rule cannot read (corrupt, unreadable) now answers a block naming no path and no
  value ("run apdlc doctor") instead of passing in silence, and a corrupt file is parsed once per
  file stamp, not on every call. The false ask of `grep apdlc secret remove notes.md` is pinned for
  both names (sps-371, 372, `docs/known-gaps.md`). Cost: parsing, decoding and scanning a 1 MiB
  payload takes about 40 ms a call (new timing test, budget 500 ms unchanged; the raw scan alone
  about 22 ms). **Counts:** vectors 4773 (core 4021, 11 new: `secret-leak.json` 27,
  `self-protection-service.json` 372), packs unchanged. `dotnet test --configuration Release
  --artifacts-path artifacts`: 1876 tests, 1865 passed, 11 skipped. With the decoded scan and the
  store catch disabled, 8 leak vectors (and the same 8 through the dispatcher), the two escaped-value
  dispatcher cases, the unreadable-store test, the store parity test and the new timing test failed.

- **Audit P1 Task 1B, review fixes round 2** (2026-12-19, same branch): the decoded view built with
  `JsonElement.GetString` threw on a lone surrogate escape (`\ud800`, which the parser accepts), and
  it was evaluated before the raw scan, so one such escape (truncated output, or added on purpose)
  turned the whole detector off. The raw scan now runs first and on its own; the decoded view is
  read from the raw text by its own decoder, which never throws, turns a lone surrogate into U+FFFD
  and keeps the rest of the string; a failure to build it leaves the raw result standing. No other
  new path calls `GetString` or `GetRawText`. **Counts:** vectors 4776 (core 4024, 3 new:
  `secret-leak.json` 30), packs unchanged. `dotnet test --configuration Release --artifacts-path
  artifacts`: 1883 tests, 1872 passed, 11 skipped. On 809a88c the 3 new vectors (in both leak runners and the store parity test)
  and 4 of the 6 new lone-surrogate dispatcher cases failed; the 2 cases with no value passed
  there only because the failure was swallowed. Cost unchanged: about 40 ms to parse, decode and
  scan 1 MiB (budget 500 ms).

- **Audit P1 Task 1B, final review fixes** (2026-12-19, same branch): the leak rule reads the store
  once per call (`ISecretSource.Current()`, the store's frozen snapshot), returns at once when
  nothing is watched (every upgraded install until `apdlc secret set`), and builds the decoded view
  only when the raw scan did not already find every secret; the raw-first order and the
  unreadable-store catch stay, and a file turning corrupt between two reads of one call is gone.
  The unreadable-store block now says the call ran and to tell the user once; in shadow mode it,
  like any SECRET LEAK report, reaches the audit only, and `apdlc doctor` tells the user. The
  security doc lists the forms exact matching misses (base64 with a newline, URL-safe or wrapped
  base64, hex, doubly escaped JSON); known gaps gain the secret verb and the door operation in a
  variable (pinned as passes, sps-375 to 378). **Mutations:** the pull request's run (46 mutations,
  31 caught, 15 survived) left M01, M05, M10, M11, M13, M23, M24, M32, M36, M38, M40 and M43 alive;
  each now has a test or vector that fails with it applied (a numeric value only the raw scan sees,
  sl-031; the names' order; a store failing with IOException and with UnauthorizedAccessException;
  the decision asserted; bad and cut escapes through `Decode`; a same-length rewrite read by its
  write time; `FixedSecretSource.Count`; a secret registered in the data root caught through
  `Service.Build`'s hook route; `door secret.set` asked, sps-373, 374). M08, M33 and M35 are
  equivalent and left. **Counts:** vectors 4783 (core 4031, 7 new: `secret-leak.json` 31,
  `self-protection-service.json` 378), packs unchanged. `dotnet test --configuration Release
  --artifacts-path artifacts`: 1893 tests, 1882 passed, 11 skipped.

- **Audit P1 Task 2, the Project of a call from every target** (2026-12-19, branch
  `fix/project-scope`, SEC-A04, D3 narrow reading): `ProjectResolver` finds the Project from the
  cwd, each `git -C` directory (`GitCall.Directory`, several composed as git does, read from the word
  as the shell passes it; `GitCall.DirectoryUnreadable` for a `$`, a backtick or `(`) and the file of
  an edit tool; a target in a linked worktree takes its main checkout's Project. The worktree reader
  is one helper (`WorktreeLink`) for the resolver, `RepositoryScope` and `GitRunConfig`. New rule
  `core.project-scope`, after `core.project-access`: a changing call that touches two Projects, or a
  target under a registered root without its configuration, is refused; reads pass. The write-once,
  commit-forbidden and card-reference rules read a worktree path at its place in the main checkout.
  `Service.ReadProjectIds` no longer gives a registered root the id of a Project above it.
  **Counts:** vectors 4802 (core 4050, 19 new: `project-scope.json`), packs unchanged.
  `dotnet test --configuration Release`: 1932 tests, 1921 passed, 11 skipped. **Review fix:** a
  `-C` directory built at run time gets its own reason (write the directory literally), not the
  missing-configuration one, and a parenthesis in a quoted path is read as text (ps-020); vectors
  4803 (core 4051).

- **Audit P1 Task 3, R11 reads `restricted_actions`** (2026-12-19, branch `fix/project-scope`,
  SPEC-01, SPEC-03, D2): `RestrictedActions` joins the lists of `autonomy-policy.json` and
  `client.json` (cached by file stamp); `MatrixRows.Level` holds a listed row at APPROVAL at most,
  never lower. An unknown name or a list that cannot be read makes the policy unreadable and
  `core.project-access` refuses changing calls (ruling R-PF6). `apdlc doctor` reports unknown names,
  names no call shows (one WARN per Project) and differing `client.json` copies of one client. Every
  template key is read or marked `// reserved: I<n>` (`TemplateKeysTests`). **Counts:** vectors
  4847 (core 4095, 44 new: `restricted-extensions.json`), packs unchanged. `dotnet test
  --configuration Release`: 1956 tests, 1945 passed, 11 skipped, 0 failed. **Mutations:** run at
  pull request level, recorded later.

- **Audit P1, final review fixes of the project-scope branch** (2026-12-19, branch
  `fix/project-scope`): the empty value of a git global option that takes one (`git -C "" push`,
  `git -C '' commit`, also `-c`, `--git-dir`, `--work-tree`) is that option's, never the verb; the
  guard took `origin` or `x` for the verb, so the push and the commit passed, on master too.
  `ProjectResolver.ProjectRelative` tries the linked worktree first, so a worktree inside the
  Project root (`repos/example/.worktrees/x`) is read at its place in the main checkout. The
  resolver applies the unreadable-root and root's-own-Project checks to a worktree's main checkout
  as well. The `core.project-access` reason names both files and every cause; doctor's line on
  differing `client.json` copies no longer names the client. **Counts:** vectors 4862 (core 4110,
  15 new: `hardening.json` 38, `autonomy-levels.json` 53, `project-scope.json` 25,
  `restricted-extensions.json` 50), packs unchanged. `dotnet test --configuration Release`: 1972
  tests, 1961 passed, 11 skipped, 0 failed. **Mutations, pull request level** (base `6fcc9b6`,
  `dotnet test --filter "Category!=Timing"` each): the branch's first run, 26 run, 21 caught, 5
  survived; this wave kills M8 and M9 (ps-022, ps-023, the dedupe key of the nested-quote re-read),
  M12 (ps-024, a `$` in single quotes) and M26 (a locked `autonomy-policy.json` is read again on the
  next call); M22 is equivalent (every caller passes a part for R7). On the lines this wave
  changed, 12 run (F1 to F9, and M8, M9, M12 again), 12 caught: F2 (the option prefix never ends)
  and F6 (a worktree's main checkout read only when its folder has no Project) survived the first
  pass and are caught by two tests added for them.
  **Gate** (`tools/replay/gate.mjs`, the published v0.3.1 binary checked against its
  SHA256SUMS, against this branch): replay of 81,844 calls (311 sessions, packs
  `azure-devops,tfvc`, enforce): v0.3.1 allow 75163, deny 2765, ask 3916; this branch allow 75129,
  deny 2765, ask 3950. New refusals 34, questions 12.70 per session (v0.3.1 12.59), p99 34 ms; no
  `core.deadline` refusal. The criteria fail on the 34 asks. All 34 are `core.claims` asks in one
  session: a resumed copy of an earlier session (new session id, its working folder outside every
  Project) writing files of a Project checkout that its predecessor had claimed. v0.3.1 judged
  those calls by the core rules only, because the working folder lay outside every Project; the
  Project is now found from the file targets (SEC-A04), so the claim asks as it already does for a
  resumed session working inside the Project. Classified as the expected effect of this change,
  not a false block; no fix.

- **The rename to terroir** (2026-12-26, branch `feat/rename-terroir`, plan
  `docs/superpowers/plans/2026-12-16-rename-terroir.md`, Tasks 2 to 9; Task 1 shipped in v0.3.1):
  - **Task 2:** the projects and namespaces are `Terroir.*`. **Task 3:** the program, service,
    accounts, folders, socket, `TERROIR_*` variables and messages. No vector changed.
  - **Task 4:** a leftover `APDLC_*` variable makes the program and the hook refuse, naming it and
    its replacement; `kill` and `revoke` on an installed service warn and go on. **Task 5:** the
    shadow comparison reads records the old service wrote.
  - **Task 6:** `terroir service script migrate` moves an install and its data on the three systems,
    goes back on a failure, and keeps the old data root as `apdlc.migrated-<stamp>`. **Task 7:** the
    plugin, compose service and image; `doctor` names an old plugin or service still there. With it,
    two fixes of the service scripts (quoting of printed commands, exit code of a failed revoke).
  - **Task 8, the guard drops the old name:** a command, service, install folder, plugin or container
    called `apdlc` is decided as any unknown one. Kept: writes in an `apdlc` data root and on its
    control files stay refused, since the old audit is there and a container may still use it. New: a
    data root a migration or an undo sets aside (`apdlc.migrated-*`, `terroir.rolled-back-*`, beside
    the service's data root) is refused as a data root is. Before this change such a folder could be
    removed without a question.
  - **Task 9:** the living documents and templates, the README header with the logo, the icon and
    version details of the Windows binary, the image labels, the decision rows and the changelog. The
    code of the rules did not change.
  - **Counts:** vectors 4862 before Task 8, 4753 after (core 4001, packs 752 unchanged): 36 added
    (sps-379 to sps-414), 145 removed, each with a `terroir` twin of the same input and verdict, 25
    kept as negatives with their new verdict, and one that keeps its own (sps-047). `dotnet test
    --configuration Release --filter "Category!=Timing"`: 1857 passed after Task 2, 1865 after
    Task 3, 1917 after Task 5, 2019 after Task 6, 2043 after Task 7, 1988 after Task 8 (60 test cases
    naming `apdlc` removed, 5 added), 11 skipped each time, 0 failed; 104 timing tests passed.
  - **Mutations, Task 8:** 31 run by hand on the changed lines, 29 caught. The two that survived (the
    escaped space of `Application\ Support`, and `apdlc` back in `PsCallSite.VerbPrograms`) are
    caught by sps-412 and sps-413, added for them.
  - **Mutations, separate run** on the rule lines the rename changed (2026-12-26): 36 run, 32 caught, 1
    equivalent, 3 closed by new vectors (sps-415 to sps-417), each shown to fail under its mutation and
    to pass without it. **Counts now:** 4756 vectors (core 4004, packs 752); 1992 tests passed, 11 skipped,
    0 failed (`Category!=Timing`).
  - **Final reviews** (whole branch and design conformance, 2026-12-26): the upgrade steps put in an order
    that works (the clone updated only once the old plugin is gone, `marketplace add ./`, the variables
    cleared for the first check), the scope in the plugin commands the scripts and `uninstall-hint` print,
    and `doctor`'s `projects` lines, which now say which Project they are about: its place in the list, its
    path only when elevated.
  - **Release gate:** Replay of 81,844 calls (311 sessions, packs `azure-devops,tfvc`, enforce) against the
    published v0.3.1: allow 75129, deny 2765, ask 3950 (v0.3.1: 75163, 2765, 3916); 34 new asks, all
    `core.claims`, the same as in the gate of the project-scope slice, so the rename changes no verdict;
    12.70 questions per session against 12.59; p99 31 ms. Formally a fail on two criteria.
  - **Hosted CI, first run (2026-12-26, on `a9fc835`):** the migration of a real v0.3.1 service passed on
    Windows and Linux (carried over, killed half-way and run again, refused before the stop, gone back after
    a failure), and so did the image build (amd64). Red on four tests, none a fault of the product. Three
    depended on the machine and are fixed: a made-up stranger with the uid of the runner's own user, a
    warning wrapped at another column, the built-in Administrator written `LA` in an access list. The
    fourth, a timing test on Linux, met the 200 ms limit of one pattern once; the same test passes on the
    development PC at 100 ms, with the same margin before the rename and before the project-scope slice.
    The second run (on `e1149d3`) was green on every job. **Not run yet:** the macOS script on a Mac.

- **v0.4.0** (2026-12-26, branch `chore/release-v0.4.0`): the first version named terroir. It holds the
  leak detector on the secret store #21, the Project of a call found from every target and
  `restricted_actions` #25, the rename with its migration #27, and the repository and CI changes since
  v0.3.1. Gate (`tools/replay/gate.mjs`, the published v0.3.1 binary checked against its SHA256SUMS, a
  fresh extraction of the first Project's main folder): 74,628 calls in 286 sessions from 2026-09-14 to
  2026-12-17. New refusals 17, all `core.claims` asks in one session, a resumed copy of an earlier one: the
  Project of a call is now found from its files, so a claim asks as it does inside the Project (#25). None
  is new with the rename. Questions 13.47 per session (v0.3.1 13.41), p50 4 ms, p90 11, p99 28, max 235, no
  deadline refusal. Formally a fail on two criteria, accepted with #25. Every session of this extraction is
  in the larger one of 2026-12-19 (81,844 calls, 311 sessions) that the rename was replayed on; the rules
  have not changed since.

- **v0.4.0 installed, the hook's `apdlc` fallback removed** (2026-12-26, branch
  `chore/drop-apdlc-hook-fallback`): the user's install was migrated by the migrate script at 20:36:55
  UTC and the plugin replaced in both registered Projects; the service answers as terroir 0.4.0, in
  shadow. The repository's pre-commit hook now looks for a whole `terroir` install only, else the
  container, as decided on 2026-12-26 (decision log). The hook's tests say so: an `apdlc` install left on
  the machine is never used. They failed on the old hook and pass on the new one. The wording for a machine
  not migrated yet is gone from `CLAUDE.md` and the skills.

- **Audit P1, Task 5: a claim is a compare-and-set reservation** (2026-12-26, branch
  `fix/concurrent-state`; SEC-A05, CTRL-07). `core.claims` read a claim while judging and wrote it later,
  so two sessions racing for one checkout both passed: the new race test failed in its first round.
  - **Built:** a verdict can carry reservations, which the dispatcher runs before it answers and only when
    no rule refuses or asks. `FileClaimStore.Take` reads the claim again and writes it under `claims.lock`;
    the first reservation lost makes the call an ask and skips the later ones and every effect. One that
    throws is an ask too. The lock is waited for 2 seconds, or what is left of the request when less
    (`Deadline.Left`). The write after the call and the release at session end take the same lock; claim
    files are replaced whole; reads take no lock. A start is still recorded only once it has run.
  - **After its review:** `terroir backup` archives file by file. A held `claims.lock` or a temp file that
    vanished made it fail (3 to 14 of 100 in the reviewer's probe) and left an archive that opened as valid
    with files missing. Lock and temp files are left out, an unreadable data file fails the backup by name,
    a failed one leaves no archive, and a link in the data root is refused: the framework's method followed
    it. So are a fifo, a socket and a device, before the open, which would wait for ever on a fifo. A folder
    that cannot be read is named too, and an unfinished archive that cannot be deleted is named beside the
    first error. The skips of the new tests are pinned in `tests/expected-skips/`. A claims mapping whose
    name cannot be a file name asks with a reason that says so.
  - **After the review of the whole change:** on Linux and macOS a file is archived with its own mode; one of
    0600 came out as 0644, readable by all once extracted. The two tests that rely on access lists run
    unelevated only: an elevated runner is not stopped by such a list. Mutations of the whole change: 35 run,
    30 caught, 1 equivalent, 3 now have a test, 1 timing-only and deferred.
  - **Not covered:** the Project's own claims folder, written by another tool, and a call that was asked or
    is already running, which holds no reservation (known gaps, section 11).
  - **Tests:** 15 of the 21 cases first written failed on the old behaviour; two more came from the
    mutations. 16 mutations run by hand, 14 caught at once; the other two (an unreadable claim file taken
    over, a lapsed claim that still blocks) are caught by those two tests. No vector: a vector is one call,
    and this is about two. The backup tests: 5 of the first 7 failed on the old method, and two
    mutations of the new one (the folder test of the `.lock` and `.tmp` rule, the vanished file) are caught.
    The POSIX cases skip on Windows, where this was written: CI runs them on Linux for the first time.
    **Counts now:** with those of Task 6, below.

- **Audit P1, Task 6: parallel calls against one service** (2026-12-26, branch `fix/concurrent-state`;
  TEST-02). Until now no test compared parallel verdicts with sequential ones, or sent parallel calls to a
  running service. Tests only: no production code changed.
  - **Built:** `ConcurrencyTests`, in a collection that runs alone. The replay judges the 3734 vectors of the
    call-level files one by one, then again from 16 workers, each in an order of its own, and wants the same
    verdict from the same rules. One pass, not the three planned: three took nearly 4 minutes in a job CI
    requires. The cache test has 16 workers read six short commands 20,000 times each through the git reader
    and the quote, lower case and nested quote maps. The hook test sends 3200 calls from 16 clients in four
    sessions to one enforcing service while the kill switch is turned on and off through a second
    `ControlStore` on the same data root: every answer is `{}`, a kill-switch refusal or a claims question, no
    rule fails, no read is stopped, one session only is ever let write in each checkout, and at the end a kill
    and a resume are each seen by the next call. The audit test writes 5,000 events through two sinks from 16
    threads. `VectorCorpus` now holds the vector loading, the packs and the registered roots, shared with
    `GuardVectorTests`.
  - **On a loaded machine:** a call that meets a time limit is refused by design, so a verdict that differs
    for that reason is set aside, counted, and judged again alone, where it must match. The hook test does
    the same for a pattern's limit only: any other rule that fails still fails the test, with the reason in
    full. A worker that hangs fails the test after 20 minutes instead of holding the job.
  - **Shown to catch:** on the code before Task 5 the hook test fails in every run (8 of 8): three or four
    sessions let write in one checkout. With any one of the four caches split into two fields written one
    right after the other, the cache test fails (2 runs of 2 each, 155 to 3,166 wrong answers of 320,000 for
    the reader it belongs to); the replay alone missed that gap. With limits forced on the replay, 1,248 calls
    are set aside and match, and fail when they are not recognised.
  - **Not covered:** two sinks in one process share a static lock, so the audit test proves the in-process
    case only, not two processes on one audit folder. The control changes come about every 40 ms, not every
    5 ms as planned: one change takes that long under this load. The sessions compete for a free checkout only
    at the start of a run; the race itself is tested by `ProjectRulesTests`.
  - **Durations here:** on 14 processors the replay takes 79 to 94 seconds, the cache test 2, the hook test 9
    to 11, the audit test 5 to 6. Held to 2 processors: 96, 3, 14 and 6 seconds, with 2 reads of the cache
    test set aside and no call of the replay.
    **Counts now:** 4756 vectors (unchanged); 2044 tests passed, 14 skipped, 0 failed
    (`Category!=Timing`); 104 timing tests passed.

- **Audit P1, Task 7: every remote-write vector through the whole service, verdicts exact** (2026-12-27,
  branch `test/end-to-end`; TEST-03, TEST-12). The `shell` vectors called one rule directly, no
  remote-write vector met the other rules, and the whole-service pass took a `deny` for an `ask`. No rule changed.
  - **Built:** `RemoteWritesVectorTests` sends every vector through the dispatcher, then through every rule
    the service runs, except the injected `guard-failure`. Both vector classes want the exact verdict
    unless the vector's `service` field states the service's own. `VectorCorpus` holds the packs and the comparison.
  - **Found:** no vector changed under its own rule. 19 more of the 4756 differ through the service: 4 tools of a server no
    enabled pack covers, 8 kill-switch lifts, the known false deny sps-218, 5 calls that cannot be read before
    they run, and gf-414. Each now states its `service` verdict and its reason in its name: 82 in all, 63 before.
  - **A false deny recorded, not fixed:** in Bash, an array element or `+=` assignment holding a variable
    (`files+=("$f")`) is refused as a program held in a variable (`docs/known-gaps.md`, follow-ups).
  - **Renamed:** vector kind `e2e` is `dispatch` (8 vectors); it runs in process. `terroir vectors` reads both
    names in a Project's own files, with a test for each.
  - **Shown to catch:** three expectations flipped by hand (a push expected `ask`, a lift stated as `ask`, an
    asked write stated as `deny`) each failed, then were restored.
    **Counts now:** 4756 vectors (unchanged); 2046 tests passed, 14 skipped, 0 failed (`Category!=Timing`).
    The timing tests were not run for this task.

- **Audit P1, Task 8: allow, ask, deny and block through the published binary, in CI** (2026-12-27, branch
  `test/end-to-end`; TEST-01, TEST-07). CI ran the native binary for `version` and `help`, and one hook call
  whose answer nobody checked. No rule changed.
  - **Built:** `.github/scripts/e2e-verdicts.sh` and `tests/e2e/` (6 payloads, 8 expected files). Four cases are
    compared byte for byte in each mode: a read (allow), `ssh` (ask), an em dash in a document (deny), a
    registered secret in an output (block); shadow answers `{}` to all four. Then a payload that is not
    JSON exits 2, and the kill switch refuses a write in both modes until it is lifted.
  - **Where it runs:** job `test` (enforce), job `service-install` (the installed service, shadow then enforce),
    the release (`linux-arm64`, emulated), and the new weekly workflow `e2e-macos`.
  - **Never the installed service by default:** the script refuses a machine that has one, and an environment
    that names another (`TERROIR_SOCKET`, `TERROIR_LISTEN`, `TERROIR_SERVICE_CONFIG`); it then waits for `/health` to show the expected
    install, mode and version, and the kill switch off, before any case.
  - **Kept true:** `EndToEndExpectationTests` compares the same files with the service in process, and tests
    what the script refuses.
  - **Renamed:** the release's `win-arm64` and `osx-x64` binaries end in `-experimental`; the release gate's
    `assetName` follows, for versions after 0.4.0.
  - **Shown to catch:** an expected `ask` changed to `deny` fails with a diff and exit 1; a data root that is
    not the service's fails the kill-switch case. Both by hand on Windows, against the native binary.
  - **After the reviews:** the script had stray lines above its shebang; a test now wants one first in every
    script. The release pushes the image after the checks of its binaries, no longer before. A `service`
    value that is empty or not a verdict fails its vector (it matched anything), and three vectors pin the
    rule that answers. The affected tests always include `RemoteWritesVectorTests` and `EndToEndExpectationTests`.
  - **Found by the first CI run:** the verdicts passed on both systems, installed and not. The uninstall after
    them was refused on Windows: an elevated `resume` leaves `control.json` owned by the runner's built-in
    Administrator account. The step gives the file back to Administrators; the fault is older than this
    task and recorded in the known gaps.
  - **Not run yet:** the emulated `linux-arm64` run and macOS. The suite has never
    run on a Mac.
    **Counts now:** 4756 vectors (unchanged); 2081 tests passed, 14 skipped, 0 failed (`Category!=Timing`).
    The timing tests were not run for this task.

- **The files of an elevated lift belong to Administrators on Windows** (2026-12-27, branch
  `fix/control-owner`; found by the end-to-end run of audit P1, Task 8). No rule changed.
  - **Fault:** `resume` and `restore` on a service install write `control.json` themselves, and create
    `control.lock` and `control-log.jsonl` when they are missing. From the built-in Administrator account the
    files stayed that account's, which the uninstall with `-RemoveData`, an install over kept data and the
    migration refuse. The upgrade and the rollback do not look at the data root: the known gap was wrong there.
  - **Built:** `ControlOwner` sets the owner, and only the owner, so the service keeps the access it inherits.
    `ControlStore` applies it to all three files before it replaces the state: a failure stops the lift, names
    the file and leaves the state as it was. `kill` and `revoke` never reach it. The scripts' check is unchanged.
  - **Only the installed service's own data root on Windows** gets it. Linux and macOS stay as they were.
  - **CI:** the end-to-end step no longer gives the file back by hand, so the uninstall after it is the proof.
  - **Recorded, not fixed:** a lift under a strict umask on Linux and macOS.
  - **After the review:** the four conditional tests are in the expected-skips lists, and the repair for data kept
    after an uninstall is the `icacls` line (a lift does not reach it). 13 mutations of the changed lines, all caught.
  - **Not run here:** the elevated test and the uninstall after a lift; both run in CI.
    **Counts now:** 4756 vectors (unchanged); 2094 tests passed, 15 skipped, 0 failed (`Category!=Timing`; two Linux
    script tests timed out in the loaded full run and passed when run again). 104 timing tests
    passed.
- **Audit P1, Task 9: shadow or enforce per registered Project** (2026-12-27, branch `feat/project-mode`;
  CTRL-06, D5). One switch moved every Project at once. No rule changed.
  - **Built:** `projectModes` in `service.json`, `ProjectModes` (the mode of a call), four flags of
    `terroir service config` (`--enforce-project`, `--shadow-project`, `--default-project`, `--mode`), the call's
    own mode in the audit, and a count of enforced Projects in `/health` and `terroir doctor`.
  - **The mode of a call:** the strictest among the registered roots its targets lie under, read once by
    `ProjectResolver` before any Project is looked up. An edit from a shadow Project into an enforced one is
    enforced, also when a broken `project.json` makes the lookup throw (HTTP 500, the hook refuses).
  - **`service.json` keeps its access:** `Save` gives the new file the owner and access list, or the mode
    bits, of the old one before it replaces it, and writes nothing when it cannot.
  - **Recorded, not closed:** a call that reaches an enforced Project without naming it keeps the mode of
    its working directory (`docs/known-gaps.md`, section 12). Its probes were run against the native binary.
  - **Shown to fail first:** 39 of the new test cases failed with the signatures in place and no behaviour.
  - **Not run here:** the owner test needs an elevated Windows run and the mode bits test a POSIX one: both
    run in CI only.
  - **After the reviews:** an enforced root reached through a link, a short name or a trailing dot was judged in
    shadow; the real places now count too. A mode on a root that is not a full path, and a root named twice in
    `projectModes`, are refused; `service config` and doctor say the global mode; the documents say what closes section 12.
  - **After the second review:** the real places only tighten (a link into a Project in shadow had loosened a global
    enforce), and those of the roots are looked up once, at the start, no longer at each call. `projectModes` written
    twice is refused.
  - **Mutations:** 26, 21 caught. Three survivors got a test each, shown to catch them (an inner root registered
    before its outer one, one folder registered under two spellings, access given before the content is written);
    one is equivalent; one (the owner of `service.json`) is for the elevated test, which only CI runs.
    **Counts now:** 4756 vectors (unchanged); 2141 tests passed, 16 skipped, 0 failed (`Category!=Timing`, in three
    parts), and 104 timing tests passed, run alone. In an earlier full run, and then in this pull request's
    first CI run (Windows), `BackupTests.A_file_held_for_a_moment_is_waited_for` failed once: it freed a file from
    a 100 ms timer against a 1 s wait, and a timer waits for the thread pool, which other tests can keep busy
    (likely, not proved: with the pool kept busy it took about 900 ms, but did not fail). It now frees the file
    from its own thread; the backup tests then passed three times out of three.
- **The files of a lift belong to the service account on Linux and macOS** (2026-12-28, branch
  `fix/control-lift-umask`; the gap recorded on 2026-12-27). No rule changed.
  - **Fault:** `resume` and `restore` run as root on a service install, and the service does not. Under a umask of
    077 it could not read the new `control.json`, which acts as the kill switch on: a lift that did not lift.
  - **Built:** `ControlStore` creates each missing file itself, never through a link, and passes its open handle;
    `ControlOwner` sets 0600 and the service account on it. A file that was there is not touched. A file that
    cannot be given is removed, the lift stops and the state stays. On Windows the owner is set as before.
  - **CI:** the Linux install step lifts under `umask 077` with no lock nor log there, checks the three files, and
    asks the restarted service whether the switch is off.
  - **Shown to fail first:** 5 test cases, with the signatures in place and no behaviour.
  - **After the review:** an unelevated lift on Windows was told an owner could not be set, not to run elevated,
    when the lock was there; a file that was there is now opened first, with a test that failed before. The
    changelog's repair no longer lifts other kills. That root writes through links is recorded, not fixed.
  - **Not run here:** the mode test needs POSIX and the real change of owner needs root: both run in CI only
    (Linux). macOS runs neither.
  - **Mutations:** 15, 14 caught; the survivor removed a flush that did nothing, which is gone.
    **Counts now:** 2158 tests passed, 18 skipped, 0 failed (`Category!=Timing`, in five parts at once).

- **Audit P1, Task 11: architecture.md version 1.3** (2026-12-28, branch `docs/architecture-1-3`; DOC-01).
  The document still described the design of 2026-11-29. No code changed and no test was run.
  - **Each section says its state:** `built` (checked against `src/`), `designed` or `planned`, and so does
    each flow of section 4.
  - **Brought in:** the runtime adapter (2026-11-30); managed hooks, the pinned policy, the executor, the
    presence page, route tiers and the nonce door (2026-12-09); the secret store, the Project and the mode of a
    call as built.
  - **Replaced:** an approved write is no longer a command the dispatcher lets through; the service runs it
    after an approval by presence (designed).
  - **Corrected:** state is JSON files today, not SQLite; the audit is one file per day for every Project; a
    backup holds the data root only.
  - **After the reviews:** the document says what the kill switch, the tiers and the approvals do not cover.
    Recorded, not closed: in shadow, a Project's own kill is missed when the Project of a call cannot be told
    (`docs/known-gaps.md`, section 13).
- **Bash array assignments are no longer read as a program** (2026-12-27, branch `fix/array-assignments`; the
  false deny recorded by audit P1, Task 7). `files+=("$f")`, `a[1]=$PWD`, `a[$i]=x` and `m[key]=$HOME` were
  refused by `core.remote-writes` and `core.autonomy` as "a program held in a variable".
  - **Cause, proved:** the pattern for a stage that only assigns (`AssignmentsOnly`, `RemoteWriteAnalyzer`) knew
    `name=value` only. `GitCallAnalysis`, suspected in the known gaps, plays no part.
  - **Built:** `PosixArrayAssignments.cs` reads `a[i]=v`, `a+=v` and lists as assignments. A program after them,
    a substitution in them and a word that does not close are judged as before.
  - **Closed on the way:** element 0 is the variable itself, so `p=ls; p[0]=git; $p push` and `p=gi; p+=t; $p push`
    are now refused, in loops too, and `GIT_SSH_COMMAND+=` is asked as `=` is.
  - **An index is evaluated by bash:** in a call that also holds a quoted substitution, an index that is not a
    number is refused when the assignment holds a variable.
  - **After the reviews:** two adversarial rounds found bypasses of that check, each now a vector: an index inside a
    list, a text that comes through `$1`, `read` or `$_`, a bit shift read as a heredoc, an index inside an
    `eval`, `bash -c` or `trap` text. What stays open is in `docs/known-gaps.md`.
  - **Shown to catch:** each mutation of the final lines fails at least one vector; the survivors of the first
    rounds each gave a vector or removed a redundant part.
  - **Release gate:** a first run found 1 new refusal (a `[ ]` checkbox in a quoted value read as an index), fixed
    and pinned by gf-070 and gf-071. Final run: replay of 82,170 calls (311 sessions, packs `azure-devops,tfvc`,
    enforce): v0.4.0 and the new code both allow 75409, deny 2785, ask 3976; no verdict changed. Questions 12.78 per
    session, as v0.4.0. p50 8 ms, p90 22, p99 32, max 244; no `core.deadline` refusal. Gate: pass.
    **Counts now:** 4860 vectors (4756 before), 81 with a `service` verdict; 2154 tests passed, 17 skipped, 0 failed
    (`Category!=Timing`), and 104 timing tests passed.
- **A lift run as root stops at a symbolic link** (2026-12-28, branch `fix/control-lift-links`; the gap recorded
  by the slice before). No rule changed.
  - **Fault:** on Linux and macOS root opened `control.lock` and `control-log.jsonl` by path in a folder of the
    service account. A link there made it write to, or create, the file it named.
  - **Built:** `NoFollow` opens a file that is there, never through a symbolic link, and never waits on a pipe. The
    log is opened before the state is replaced and kept open until its line is added. Windows, a hand-run service
    and `kill` or `revoke` open their files as before.
  - **CI:** on the installed Linux service, a lift meets a link at each of the two files, to a file and to nothing:
    it must stop, and the target stays as it was.
  - **Not run here:** the link and pipe tests need POSIX, so they were not seen to fail first; they run in CI (Linux
    x64). The constants for macOS run in the weekly `e2e-macos` job only; those for Linux arm64 run nowhere. The new
    lines run on no Windows machine, so no mutation of them was tried.
  - **After the review:** a log that was there was no longer passed on to get its owner on POSIX (three tests would
    have failed there), the pipe test could hang, and a pipe with a reader stopped the lift after the state was
    replaced. That a lift can be made to wait on what it reads is recorded, not fixed.
  - **After the first CI run:** two Linux tests failed, one new and one older: the lift wrote its line over the start
    of a log that was there. .NET takes a file opened with the no-wait flag for an asynchronous one and, on Unix,
    ignores the stream's position when it writes. The file is now opened with the system's append flag. The step on
    the installed service had passed: it did not look at the older lines, and now does.
    **Counts now:** 2160 tests passed, 20 skipped, 0 failed (`Category!=Timing`), and 104 timing tests passed, run
    alone (Windows).
- **The assignments a PowerShell command makes are shared safely between calls** (2026-12-28, branch
  `fix/shared-assignments-race`). `Parallel_replay_matches_the_sequential_verdicts` failed on a loaded machine,
  on other vectors each time.
  - **Cause, proved:** `PsIndirection` keeps the assignments of the last command it read, for every call of the
    process. It kept regex `Match` objects, which fill in their groups when first read: a second call reading
    the same command met them empty, the rule failed (`NullReferenceException`), and the call was refused.
    Present since the cache was added; it can only refuse (or ask, with the approval
    marker), never let through: `core.remote-writes` and `core.self-protection` fail closed, reads included, and
    `core.autonomy` treats a failed reading as a call it cannot read.
  - **Built:** the cache keeps plain values (place, length, name, operator). No verdict changes.
  - **A second cause, in the test:** `core.autonomy` goes on after "a pattern ran past its time limit", without
    its full stop, and the replay looked for the sentence with it. Such a refusal, given by design on a loaded
    machine, counted as a difference. The replay now knows it, and prints the reasons of a real difference.
  - **Shown to catch:** the new test (16 workers read one new command at once, 1,000 times) failed in 3 runs of
    3 before the fix, and passed in 3 of 3 after. Four mutations of the values kept: three failed a test; reading
    `+=` as `=` failed none, and would have let `$p += 'ls'; & $p` pass: now ip-530, with ip-531 beside it.
  - **Release gate:** replay of 82,170 calls (311 sessions, packs `azure-devops,tfvc`, enforce): v0.4.0 and the
    new code both allow 75409, deny 2785, ask 3976; new refusals 0, no new or gone question. Questions 12.78 per
    session, as v0.4.0. p50 10 ms, p90 26, p99 57, max 401; no `core.deadline` refusal. Gate: pass.
    **Counts now:** 4862 vectors (4860 before), 81 with a `service` verdict; 2158 tests passed, 17 skipped, 0 failed
    (`Category!=Timing`), and 104 timing tests passed.
- **A Project's own kill acts when the Project cannot be told** (2026-12-28, branch `fix/shadow-project-kill`; the
  gap recorded by audit P1, Task 11, `docs/known-gaps.md`, section 13).
  - **Proved first:** each row was run against a scratch service in shadow: 10 cases of 10 went through, and the
    same calls in a Project that can be told were refused.
  - **Built:** `ProjectScope.cs` holds every Project a call may belong to, `ProjectResolver.Look` fills it without
    throwing, and the kill switch rule judges them all (decision log, 2026-12-28). The other rules' verdicts and the
    HTTP 500 of a broken configuration in enforce are unchanged.
  - **Closed on the way:** a nested root that lost its configuration was read as the outer Project; a worktree in
    one Project's folder whose checkout is in another was read as the first alone; a `project.json` with no id.
  - **After the review:** three misses in the cases called closed, each now a test: a worktree whose checkout is
    in a root the service cannot read, a readable Project dropped when its worktree's checkout cannot be listed,
    and a git call that cannot be read. What stays open is in `docs/known-gaps.md`.
  - **Shown to catch:** 28 mutations of the changed lines, then 7 of the lines the review changed, each caught
    by at least one test. Four survivors of the first round each gave a test; one condition of the second did nothing
    and was removed.
    **Counts now:** 4860 vectors (unchanged); 2200 tests passed, 18 skipped, 0 failed (`Category!=Timing`, in parts),
    and 104 timing tests passed, run alone.
- **Lines after a Bash bit shift or a partly quoted heredoc are judged again** (2026-12-28, branch
  `fix/heredoc-reading`; the last row of section 3 of the known gaps). After `b[1<<k]=1` or `cat <<E'O'F` ... `EOF`,
  the lines `p=git` and `$p push` passed.
  - **Causes, proved on `main`:** `Split` and `NestedQuoteMap` knew no arithmetic, so a `<<k` opened a heredoc and the
    rest of the text was its body; `Split` also took only the first name of a delimiter (`E` of `E'O'F`), so no line
    closed it. Wider than recorded: `$[1<<k]`, `${x:1<<k}`, `for ((...))`, `<<E.x` and `<<END-OF` had the same faults.
  - **Built:** `BitShifts.cs` finds the shifts for the three readers (join, quote map, split); the delimiter is the
    whole word, quotes removed, in all three. `ArithmeticAsCommand` blanks a shift, which its `$(:` turned back into a
    heredoc. The workaround of the array slice (`BitShift`) is gone.
  - **After the review:** it found three false refusals in the first version, each now a vector: `grep "<<EOF"` beside
    an array index, a `$((` written in a heredoc's text, a `${` or `[` left open in a comment or a pattern. A quoted
    here-string beside an index (`<<<"$x"`), refused before the slice, passes. The commit message rule's own heredoc
    pattern has the same two faults; recorded in the known gaps, not fixed here.
  - **Left on purpose:** `<<\EOF`, `<<'E x'` and `<<'END-OF'` still have their body read as commands: taking it as data
    would let `bash <<\EOF` through with a program held in a variable (`docs/known-gaps.md`).
  - **Mutations:** 36 of the first 51 were caught. The survivors gave seven vectors, two direct tests or the removal of
    a redundant part; the changed lines were then mutated again, and every mutation of what remains is caught.
  - **Release gate:** replay of 82,170 calls (311 sessions, packs `azure-devops,tfvc`, enforce): v0.4.0 and the new
    code both allow 75409, deny 2785, ask 3976; no verdict changed. Questions 12.78 per session, as v0.4.0. A first
    run failed on latency alone (p99 124 ms) while other test suites loaded the machine; the rerun with nothing
    beside it: p50 8 ms, p90 23, p99 33, max 344. Gate: pass.
    **Counts now:** 4939 vectors (4862 before); 2208 tests passed, 18 skipped, 0 failed (`Category!=Timing`), and 104
    timing tests passed.
- **The commit message, commit content and claims rules read heredocs as the parser does** (2026-12-28, branch
  `fix/commit-message-heredoc`; the follow-up recorded by the heredoc slice). After `n=$((1 << bits))` or
  `cat <<END-OF` ... `END-OF`, a `git commit` on the next line was taken for text and its message not checked.
  - **Cause, proved:** the rules kept two copies of a pattern that took any `<<name` for an opener and only the first
    name of a delimiter. Wider than recorded: a here-string (`<<<word`), an opener quoted on its own line
    (`grep "<<EOF" f`) and a conflict marker (`sed '/^<<<<<<< HEAD$/d'`) did the same. Three clean commits were
    refused for it, a message that names `<<EOF` among them.
  - **Built:** `CarriedHeredocs.cs`, one reader for the three rules, on the parser's shifts, quotes and delimiters.
  - **After the review:** the first version no longer took `bash -c 'cat > f <<'EOF'` for a heredoc (a false refusal and
    a missed message), and was slow on one long line of openers. Both fixed, the first pinned by cm-059 to cm-062.
  - **Old and new reading compared** on the 38,230 distinct commands of the gate's calls: the same commits and the same
    messages everywhere; the claims rule's text differs in 11, each a conflict marker, each now read whole.
  - **Mutations:** 16 of the first 23 were caught; the survivors gave three direct tests, two vectors and a simpler
    test of the quotes. Second round, on the final lines: 25 of 25.
  - **Release gate:** replay of 83,115 calls (316 sessions, packs `azure-devops,tfvc`, enforce): v0.4.0 and the new
    code both allow 76209, deny 2878, ask 4028; no verdict changed. Questions 12.75 per session, as v0.4.0. p50 8 ms,
    p90 23, p99 35, max 257; no `core.deadline` refusal. Gate: pass.
  - **For the next run by hand:** started from PowerShell 7 through Bash, 20 tests of the install scripts fail
    (`Get-FileHash` is not found: Windows PowerShell inherits the module path of PowerShell 7). Started from Bash, they
    pass.
    **Counts now:** 4977 vectors (4939 before); 2225 tests passed, 20 skipped, 0 failed (`Category!=Timing`), and 104
    timing tests passed.
- **A lift run as root does not wait on a pipe or an endless file it reads** (2026-12-28, branch `fix/control-lift-reads`; the gap
  recorded by the slice on symbolic links, #42). No rule changed.
  - **Fault:** on Linux and macOS root read `control.json` and the kill markers with a plain open in a folder of the
    service account. A pipe there held the lift for ever, a link to an endless device or a huge file filled its
    memory.
  - **Built:** `NoFollow.OpenRead`, used for both by a lift on the service's data root only, and a limit of 16 MB on
    the state. Windows, the service, a hand-run service and `kill` or `revoke` read as before.
  - **CI:** on the installed Linux service, under a time limit: a pipe, then a link to `/dev/zero`, as `control.json`
    stop the lift; as kill markers they are removed by `resume`.
  - **Not run here:** the new tests need POSIX, so they were not seen to fail first. The macOS constants run in the
    weekly `e2e-macos` job only, those for Linux arm64 nowhere. No mutation of the new lines was tried: they do not
    run on Windows.
  - **Found, not fixed:** a Project's own `project.json` can hold a lift or a kill the same way (known gaps).
  - **After the review:** the pipe tests let a waiting lift go, so that a regression fails and does not hang the job;
    two messages say what is wrong and what to do; a lift still reads every marker, however many (known gaps).
  - **Counts now:** 2226 tests passed, 22 skipped, 0 failed (`Category!=Timing`), and 104 timing tests passed, run
    alone (Windows).
- **A Project's own files cannot hold the service** (2026-12-28, branch `fix/project-file-reads`; the gap recorded by
  the slice before). No rule changed.
  - **Fault:** `project.json` and the policies beside it were read with a plain open, on every call in the Project, by
    a lift and before a `kill`. On Linux and macOS a pipe there kept a thread of the service each time.
  - **Built:** `PlainFile.ReadText`, for the three `.agentic` files: links followed, no wait on a pipe, 16 MB at most
    on every system. `kill` and `resume` of everything no longer read a Project's file.
  - **CI:** on the installed Linux service, a pipe as a registered Project's `project.json`: three calls there, a `kill`
    and a `resume` of everything all answer in time.
  - **Not run here:** the pipe and link tests need POSIX, so they were not seen to fail first. That a kill of everything
    reads no Project's file has no test of its own: with the reader fixed, the answer is the same either way.
  - **After the review:** an unreadable `autonomy-policy.json` gave a local commit its default, AUTONOMOUS, when the
    restricted list had been read before it changed behind a link: it now gives the strictest level of each row.
    `terroir doctor` and `check-names` read these files the same way, and doctor reports one it cannot read.
  - **After the first CI run:** on Linux and macOS a .NET read takes a shared lock, and fails while a program holds the
    file for itself. The new reader took none and could read a half-written policy; a test that was there caught it.
    It now takes the same lock.
  - **Found, not fixed:** the rules read other files the same way (known gaps).
  - **Counts now:** 2232 tests passed, 26 skipped, 0 failed (`Category!=Timing`), and 104 timing tests passed, run
    alone (Windows).
- **A file the rules cannot read is refused, and never waited for** (2026-12-28, branch `fix/rule-file-reads`; the
  gap recorded by the slice before). Rules changed: remote writes, kill switch, commit message, commit forbidden.
  - **Fault:** the rules read the files they check with a plain open. On Linux and macOS a pipe kept a thread of the
    service on each call; on every system, a held message file, or a held script the command only names, passed.
  - **Built:** every read of the rules, of a worktree link and of a claim goes through `PlainFile`. What must be
    checked and cannot be is refused; what only adds detail stays unknown (decision log).
  - **Tests:** `RuleFileReadsTests`. A vector can hold neither a pipe nor 16 MB, so there is none. The
    pipe and device tests need POSIX and were not seen to fail first.
  - **After the review:** two new false refusals found before the gate, a held or big log whose content the command
    uses, and the `-F` of another command (`tail -F`) taken for the commit's; a message file under `/dev/shm` passed;
    a script with no right to read passed inside `bash -c`. All four have a test. The limit went from 16 to 256 MB.
  - **Mutations:** 14 on the changed lines that run on Windows; 12 caught, and two tests added for the other two (a held
    script, a data file over the limit). The lines for Linux and macOS were not mutated.
  - **Release gate:** replay of 83,115 calls (316 sessions, packs `azure-devops,tfvc`, enforce): v0.4.0 and the new
    code both allow 76209, deny 2878, ask 4028. No new refusal, no new question (12.75 per session, as v0.4.0), p99
    33 ms. Gate: pass.
  - **After the first CI run:** the `/dev/shm` test failed on Linux, by its own fault: it ran with a container's path
    map, which shows no `/dev`, so the rule opened nothing. It now runs as a native install does. No code changed.
  - **Counts now:** 2254 tests passed, 30 skipped, 0 failed (`Category!=Timing`), and 104 timing tests passed, run
    alone (Windows).
- **`terroir doctor` does not wait on a settings file** (2026-12-28, branch `fix/doctor-settings-reads`; the gap left
  by the slice before). No rule changed.
  - **Fault:** the check for the plugin of the old name read `.claude/settings*.json`, the user's and each registered
    Project's, with a plain open.
  - **Built:** the read goes through `PlainFile`. A file it will not read is "not checked", as invalid JSON already was.
  - **Tests:** three in `DoctorTests`. The length test failed before the change; the pipe, device and link tests need
    POSIX and were not seen to fail first.
  - **Counts now:** 2256 tests passed, 32 skipped, 0 failed (`Category!=Timing`), and 104 timing tests passed, run
    alone (Windows).
- **`check-names` and `vectors` do not wait on a file** (2026-12-28, branch `fix/command-file-reads`; the gap left by the
  slice before). No rule changed.
  - **Fault:** both read the files of a repository or a Project with a plain open: a pipe held the command, and a file
    held by another program ended it with a stack trace.
  - **Built:** both open through `PlainFile`. A file not read is named and fails the command, since it may hold a
    private name; the others are still checked. `check-names` still reads a text of any length, a line at a time.
  - **Left as it was:** `--files-from` waits on a pipe. It is the caller's own argument, and may be one on purpose.
  - **Tests:** seven in `CommandFileReadsTests`. The held file and length tests failed before the change; the pipe and
    device tests need POSIX and were not seen to fail first.
  - **After the first CI run:** on Linux `check-names` missed any name in the first 8 KB of a text, seen by six tests.
    It read them to tell a binary file, then set the stream back to the start, which does nothing on a file opened not
    to wait. The file is now opened again for its lines.
  - **Counts now:** 2261 tests passed, 34 skipped, 0 failed (`Category!=Timing`), and 104 timing tests passed, run
    alone (Windows).
- **The suite on a Mac** (2026-12-28, branch `fix/macos-suite`; its first two runs there, 16 failures each). No rule
  changed.
  - **Test folders (15 failures):** the temp folder of macOS is under `/var`, a link to `/private/var`. The product
    follows links, and answers for no folder reached through one; the tests compared with the path as written. The
    test folders are now named by their real path (`TestTemp`).
  - **Socket path (1 failure):** a connect to a plain file fails with ENOTSOCK on macOS, not ECONNREFUSED as the code
    said, so a stray file at the socket path stopped the service. It is now stale there too, and removed.
  - **Seen to fail first:** on Windows, with the test folders behind a junction, 12 of the 15 failed on the old code
    and none on the new. The other three and the socket on a real Mac: only a macOS run can tell.
  - **Counts now:** 2262 tests passed, 35 skipped, 0 failed (`Category!=Timing`), and 104 timing tests passed, run
    alone (Windows).
- **A command that holds no deploy keeps the autonomy rule away from the 200 ms limit** (2026-12-28, branch
  `fix/autonomy-pattern-margin`; a timing test failed once in CI on a pull request that did not touch the rule).
  - **Fault:** the 23 row patterns that take a program by path tried a path at every position of the text: 45 to 60 ms
    each on 1 MB, named program or not, so four times slower was enough to refuse a harmless command. In a long word
    with commas the cost was quadratic: 200 KB of it beside `kubectl get pods` was refused each time.
  - **Built:** a second form of each pattern, which looks for the program's name and then at the character before it,
    tells whether a text holds the call. The first form still says where the call starts. The limit is unchanged.
  - **Measured** on 1 MB of dry runs, slowest row pattern then the rule once warm (median of five): PowerShell 47 to
    10 ms and 622 to 242 ms, Bash 54 to 4 ms and 344 to 239 ms. The slowest pattern left takes 20 ms.
  - **Tests:** the long word, seen to fail first; `AutonomyPatternTests`, the two forms on 23 calls after 15,625
    prefixes each; eight vectors (dp-354 to dp-361) for a program's path and for names that only end like one.
  - **Mutations:** six, all caught. The vectors caught none of the first four until the eight were added.
  - **Found, not fixed:** a command that holds such a call still meets the first form (known gaps).
  - **Release gate:** replay of 83,115 calls (316 sessions, packs `azure-devops,tfvc`, enforce): v0.4.0 and the new
    code both allow 76209, deny 2878, ask 4028. No new refusal, no new question (12.75 per session, as v0.4.0), p99
    77 ms with test suites running beside it. Gate: pass.
  - **Counts now:** 4985 vectors (4977 before); 2286 tests passed, 35 skipped, 0 failed (`Category!=Timing`, in parts),
    and 106 timing tests passed, run alone (Windows).

- **v0.5.0** (2026-12-28, branch `chore/release-v0.5.0`): 25 pull requests since v0.4.0. It holds claims by
  compare-and-set #31, exact end-to-end verdicts #32, shadow or enforce per Project #33, the kill switch when a
  call's Project cannot be told #41, the lifts #34, #39, #40, #42 and #47, the reads that no pipe holds #48 to #51,
  the shell readings #35, #43, #44 and #46, the autonomy rule's patterns #53 and the suite on a Mac #52.
  - **Gate** (`tools/replay/gate.mjs`, the published v0.4.0 binary checked against its SHA256SUMS, a fresh extraction,
    2026-09-08 to 2026-12-28): replay of 83,505 calls (316 sessions, packs `azure-devops,tfvc`, enforce): v0.4.0 and
    v0.5.0 both allow 76536, deny 2909, ask 4060. New refusals 0. Questions 12.85 per session, as v0.4.0; none is new,
    none is gone. p50 9 ms, p90 23, p99 34, max 237; no deadline refusal. Gate: pass.
  - **Release dry run**, native builds included, on b373c9e (before #53 and #45): the image, both Linux binaries, the
    `linux-arm64` verdicts (emulated, their first run) and both Windows binaries passed. The two macOS builds never
    got a runner. #45 changed the base images after it.
  - **macOS:** the last run that tested anything is the pass on the branch of #52, before #53 and #45: 2284 passed,
    37 skipped. The run after #53 never got a runner.
  - **Counts:** 2286 tests passed, 35 skipped, 0 failed (`Category!=Timing`), and 106 timing tests passed, run alone
    (Windows), on the release content.
- **A release gets each macOS binary that was built** (2026-12-28, branch `fix/release-macos-attach`; decision log,
  the same day). No rule changed.
  - **Fault:** on v0.5.0 the `osx-arm64` build passed and the `osx-x64` one never got a runner, twice; the job that
    attaches them needed both, so the release has neither.
  - **Built:** the job runs once the release succeeded, whatever became of the two builds. `attach-macos.sh` attaches
    what was built and replaces its own lines in `SHA256SUMS`, so re-running the failed jobs adds the missing one.
  - **Tests:** six, five on the script with a folder in place of the release, one on the workflow's condition. Five
    broken versions, all caught (one by hanging instead of failing).
  - **Not proved:** the job itself on GitHub, which only a tag runs. If its condition is read otherwise there, a
    release stays without its macOS binaries, as before.
  - **Counts:** 273 affected tests passed, 0 failed, 0 skipped (Windows).
