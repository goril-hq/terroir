# Changelog

What changes for me in each version, newest first. The release workflow publishes the section of
a version as its release notes, so each release needs its section here before it is tagged
(`docs/development.md`, Releases).

## [Unreleased]

### Fixed

- **A release gets each macOS binary that was built.** GitHub may find a Mac for one build and not for the other;
  both were then left out, as in v0.5.0.

## [0.5.0] - 2026-12-28

**Enforcement can now start with one Project, and the kill switch and its lift hold where they did not.** No name,
setting or data format has to change on an install of v0.4.0.

**More calls are refused while a Project is killed or an integration is revoked**, in shadow too: those whose
Project cannot be told. With no kill in place, the 83,505 calls recorded in my Projects get the same answers as
from v0.4.0 (`docs/progress-log.md`, the release gate).

### Upgrade

From v0.4.0, with the new binary's own upgrade script (`docs/installation.md`, "Upgrade"). The plugin has not
changed: nothing to reinstall in the Projects. Then:

1. Run `terroir doctor`, elevated and not elevated.
2. **If a `resume` or `restore` was run on this install before**, run `terroir resume --project <id>` once, elevated,
   for a registered Project that is not killed: it lifts nothing and corrects the owner of the control files. On Linux
   and macOS a lock or log an older lift left to root needs one more command: `docs/known-gaps.md`, "Control files
   left to root".

**Before a rollback to v0.4.0**, take the modes of single Projects out of `service.json`: v0.4.0 does not start with
them (`docs/installation.md`, "Roll back").

From `apdlc` (v0.3.x), use the migrate script instead: the section of v0.4.0 below.

### Added

- **Shadow or enforce per registered Project** (audit CTRL-06). There was one switch for the whole
  service. `terroir service config` now takes `--enforce-project <root>`, `--shadow-project <root>`,
  `--default-project <root>` (follow the global mode again) and `--mode <shadow|enforce>`; restart the
  service after it. A call that names an enforced Project is enforced, from wherever it is made (its limits:
  `docs/known-gaps.md`, section 12). The
  Project's own mode wins over `TERROIR_MODE`. `terroir doctor` and `/health` (`enforcedProjects`) count the
  enforced Projects. Nothing changes until you give a Project a mode. **Before rolling back to v0.4.0,
  take these modes out of `service.json`** (`docs/installation.md`, "Roll back"): v0.4.0 does not start
  with them.

### Fixed

- **`terroir service config` keeps the owner and access of `service.json`** (its mode bits on Linux and
  macOS). It replaced the file with a new one that had the caller's, which only the grant and revoke
  scripts repaired. When they cannot be kept, nothing is written.

- **Two sessions racing for one checkout no longer both pass** (audit SEC-A05, CTRL-07). The claims
  rule read the claim while judging and wrote it later, with nothing holding the two together. A claim
  is now taken by compare-and-set, under a lock that holds across processes, before the call is
  answered: one session gets the checkout, the other is asked. A claim that cannot be recorded (the
  lock is held too long, the folder or the file cannot be reached) is now asked too; it used to pass
  and record nothing. An edit can therefore wait up to 2 seconds when another call holds the lock, and is
  then asked. So is a write whose `claims` mapping gives a name that cannot be a file name
  (one with a `/`, for example): the question says to fix the mapping, `sanitize` does it. A claim file is
  replaced whole, so a reader never sees a part of one. The Project's own `legacy_claims_dir` cannot
  be locked: `docs/known-gaps.md`, section 11.
- **`terroir backup` works beside a service that writes.** A lock or temp file met at the wrong moment
  made it fail and left an archive that opened as valid with files missing. The service's `*.lock` and
  `*.tmp` files are now left out, a data file that cannot be read fails the backup and is named, pipes,
  sockets and devices are refused by name, and a failed backup leaves no archive. **A link inside the
  data root now fails the backup**: it used to be followed, out of the data root too.
- **On Windows, a lift no longer blocks the uninstall.** On a service install, `terroir resume` and
  `terroir restore` left `control.json` to the account that ran them. From the built-in Administrator account,
  `uninstall -RemoveData`, an `install` over the kept data and `migrate` then refused it ("is owned by"). The
  files of a lift now belong to Administrators; if that cannot be set, the lift stops, names the file and
  changes nothing. `kill` and `revoke` are not concerned. To repair a running install,
  upgrade it, then run `terroir resume --project <id>` once, elevated, for a registered Project that is not
  killed: it lifts nothing and corrects the owners. For data kept after an uninstall, run
  `icacls <file> /setowner *S-1-5-32-544`, elevated, on each file the install names.
- **On Linux and macOS, a lift under a strict umask no longer leaves the kill switch on.** On a service
  install, `sudo terroir resume` and `restore` left `control.json` to root. With a umask of 077 (`sudo`
  adds yours to its own) the service could not read it, which acts as the switch on. The files a lift creates
  now go to the service account, whatever the umask; if that cannot be done, the lift stops, names the file and
  changes nothing. To repair an install where it happened, upgrade it, then run
  `sudo terroir resume --project <id>` once, for a registered Project that is not killed: it lifts nothing and
  hands `control.json` to the service.
  A `control.lock` or `control-log.jsonl` an older lift left to root stays so: `docs/known-gaps.md`, "Control
  files left to root".
- **On Linux and macOS, a lift no longer writes through a symbolic link.** `sudo terroir resume` and `restore`
  opened the control lock and log as root in a folder the service account owns. A compromised service could
  put a link there and have root add a line to another file, or create one. The lift now stops, names the file
  and changes nothing: look at the link, remove it, and run the command again.
- **On Linux and macOS, a pipe, an endless link or a huge state file no longer holds a lift.** `sudo terroir resume` and `restore`
  read `control.json` and the kill markers as root with a plain open: a pipe there, or a link to a device that
  never ends, kept the command waiting or filled its memory. A lift now stops at such a `control.json`, or at one
  over 16 MB, and says why. Such a kill marker counts as unreadable: `resume` for everything removes it.
- **On Linux and macOS, a pipe in place of a Project's configuration no longer holds the service.** The files of
  `.agentic` were read with a plain open on every call there: a program run in the Project could put a pipe in
  place of `project.json`, and each call then kept a thread of the service, a `kill` too. Such a file, or one over
  16 MB on any system, is now unreadable at once: an enforcing service refuses the calls there (changes only, for the policy
  files) until it is repaired, and `terroir doctor` says so. A policy file that cannot be read also puts each of
  its rows at the strictest level: a local commit then asks. A `kill` or `resume` of everything no longer reads any Project's file.
- **A file the rules must check, and that is there but cannot be read, is refused, and never waited for.** On Linux and
  macOS a pipe in place of a script, a commit's message file or a file `commit_forbidden` lists kept the call
  waiting. On every system a script or a message file that another program held could pass unchecked. Such a call
  is now refused at once and the refusal names the file, which is also refused over 256 MB. A script that cannot
  be read may also use a revoked integration. A log held by its writer still passes, and a program is still told
  by its first bytes. Git, worktree, compose and claim files are read without waiting too.
- **`terroir doctor` no longer waits on a pipe in place of a `.claude` settings file.** On Linux and macOS a pipe
  there made the command wait until it was stopped, and a link to a device that never ends filled its memory. Such a file, or
  one over 16 MB on any system, is now reported as not checked.
- **`terroir check-names` and `terroir vectors` no longer wait on a pipe, and name a file they cannot read.** On Linux
  and macOS a pipe in the repository or among the vectors made the command wait until it was stopped. On every
  system a file held by another program stopped it with a stack trace. The file is now reported as not checked, or not
  run, the others still are, and the command fails (exit 1). A vectors file over 16 MB is not run.
- **On macOS, a plain file left at the socket path no longer stops the service from starting.** It is removed, as on
  Windows and Linux; macOS gives it an error of its own, which was read as "cannot tell".

- **The refusal of a lift no longer names a control tower that does not exist yet.** It says to run
  `terroir resume` or `terroir restore` in a terminal, elevated on a service install. The templates no
  longer offer chat as an approval channel: a chat message releases no write.

- **`terroir kill --project` and `terroir revoke` act even when the Project of a call cannot be told.** In
  shadow, a call in a killed Project went through when its `project.json` was missing or broken, when the
  service could not read its folder, when the call touched two Projects, when `git -C` was given a variable, or
  when a git call could not be read. Each is now refused. While any Project is killed, a change through
  `git -C "$D"` is therefore refused from every folder: write the directory literally. The same holds for a revoked
  integration, reads included. When a `project.json` cannot be read, a kill whose id no other
  registered Project has applies to it. Limits: `docs/known-gaps.md`, section 13.

- **Two sessions running the same PowerShell command at once no longer get a refusal by accident.** A
  command that sets variables could be refused with "the rule itself failed: NullReferenceException" when
  the service judged it twice at the same moment.

- **Lines after a Bash bit shift or a partly quoted heredoc are judged again.** `b[1<<k]=1`, `((i=1<<k))`,
  `$[1<<k]` and `${x:1<<k}` were read as the start of a heredoc, and `<<E'O'F`, `<<E\OF` or `<<E.x` as one that
  never closes, so a push through a variable on the lines after them passed. It is now refused.

- **A commit after a bit shift, a conflict marker or a heredoc is checked again.** After `n=$((1 << bits))`,
  `sed -i '/^<<<<<<< HEAD$/d' f`, `grep x <<<word` or `cat <<END-OF` ... `END-OF`, the commit message, commit
  content and claims rules took the lines that follow for text. Some clean commits were refused for the same
  reason, and now pass: a message that names `<<EOF`, a shift on the commit's line.

- **A long command that only names a program of the deploy and restricted rows is no longer refused for its
  length.** `kubectl get pods` beside a very long word with commas in it (200 KB) passed the 200 ms pattern
  limit each time, and a command of 1 MB could on a busy machine. The verdicts are otherwise the same. One that
  also holds a deploy, quoted or a dry run, still can: `docs/known-gaps.md`, the follow-ups.

- **A Bash array assignment that stands alone no longer gets a command refused.** `files+=("$f")`,
  `a[1]=$PWD`, `a[$i]=x` and `a=("$f" "$g")` were refused as "a program held in a variable"; they run no
  program and now pass.
  Some forms are still refused, a list over several lines among them: `docs/known-gaps.md`, follow-ups.
  Three forms that hid a program are refused in turn: `p=ls; p[0]=git; $p push`, `p=gi; p+=t; $p push`,
  and the same on a loop's variable. An index that is not a number stays refused in a command that also
  holds a quoted `$(...)`, since bash evaluates an index. A variable git runs a program from
  (`GIT_SSH_COMMAND`) is asked when set with `+=` or as an element, as it is with `=`.

### Changed

- **The vector kind `e2e` is now named `dispatch`**: it runs in process, not end to end. `terroir vectors`
  still reads `e2e` in a Project's own files, so nothing has to change there.
- **Two release binaries are renamed: `terroir-<version>-win-arm64-experimental.exe` and
  `terroir-<version>-osx-x64-experimental`** (audit TEST-07). They are built as before, but no check runs
  them, and the name now says so. Adapt a script that downloads one by name. The other names stay.

### Known limits

- **The macOS install is still untested**: the service has never been installed on a Mac. The test suite and the
  verdicts of the `osx-arm64` binary passed on one on 2026-12-28, just before the last rule change of this version
  (#53). No Mac was free to run them again after it.
- A folder named `terroir` before `restore` or `resume` is still read as the product, so
  `git -C <path>/terroir restore` is refused (`docs/known-gaps.md`).

## [0.4.0] - 2026-12-26

**The product is now named `terroir`; up to v0.3.x it was `apdlc`. Every name changes and no alias is
kept.** Follow "Upgrade" below, in order. The upgrade script does not cover this step: a migrate
script does.

**Check your Projects before installing (Upgrade, step 1): a `restricted_actions` name outside the
vocabulary, a `restricted_actions` that is not a list of names, or an `autonomy-policy.json` or
`client.json` that is not valid JSON now refuses every changing call in that Project.** A registered root without its
own `.agentic/project.json` no longer takes the id of the Project above it: doctor reports it as an
ERROR, `terroir kill` and `revoke` cannot name it, and `core.project-scope` refuses every changing call
under it until it has its own `project.json`.
The vocabulary is in the template `templates/.agentic/autonomy-policy.json` (the comment above
`restricted_actions`) and in `docs/security-and-autonomy.md` (R11).

### Upgrade

For an installed `apdlc` service. The commands, step by step with the same numbers:
`docs/installation.md`, "Move from apdlc to terroir".

**Do not update, move or delete the clone that your `apdlc` marketplace points at before step 4**
(`claude plugin marketplace list` shows its folder). Claude Code reads the old plugin from it: once the
clone holds this version, sessions run with no guard, and nothing says so.

1. **Check each Project first.** Download the `terroir` binary and `SHA256SUMS`, compare the hash, and run
   its `doctor` on the old service's list of Projects, in a shell where you cleared the `APDLC_*` variables:
   it refuses to run while one is set. Fix what its `projects` lines call an ERROR. The `doctor` of v0.3.1
   does not report a wrong `restricted_actions`.
2. **Remove the `APDLC_*` variables of every user**: shell profiles, user and machine variables, the
   `env` of Claude Code's settings. Sign out and in again. Whoever had set `APDLC_SOCKET` is blocked from
   here until step 4 is done.
3. **Close every session, then run the migrate script**, elevated: `terroir service script migrate` prints
   it. It moves the service, its settings, Projects, users and data. Hooks are blocked while it runs.
4. **Replace the plugin**, in this order:
   - in each Project, `claude plugin uninstall apdlc-core --scope project`. For a plugin installed at
     another scope (`local`, `user`), the new `terroir doctor` names the scope to give;
   - once, `claude plugin marketplace remove apdlc`. It must come before the `add`, which otherwise finds the
     folder already registered and adds nothing;
   - update the clone and, from it, `claude plugin marketplace add ./`;
   - in each Project, `claude plugin install terroir-core@terroir --scope project`.

   **A Project has no guard between its uninstall and its install.** Open no session there before
   `claude plugin list` shows `terroir-core` enabled.
5. **Run the `read` script again** on each folder you had opened with it: that is recorded nowhere.
6. **Register a secret again** with `terroir secret set NAME` (elevated) if it was only a User-scope
   environment variable. The secret store itself is carried over by the migration.
7. **Run `terroir doctor`**, elevated and not elevated.

**Container users:** close every session, stop the old container, and take the old plugin and marketplace
away (step 4) before you update the clone. Then give the variables of `.env` their new names
(`.env.example`), run `docker compose up -d --build`, and finish step 4. The data folder may stay where it
is: `TERROIR_DATA_HOST` points at it. The guide has the whole list.

### Changed (breaking)

| What | Up to v0.3.x | Now |
|---|---|---|
| program, service, Linux account, compose service | `apdlc` | `terroir` |
| service account | `NT SERVICE\apdlc`, `_apdlc` (macOS) | `NT SERVICE\terroir`, `_terroir` |
| clients group | `apdlc-clients`, `_apdlc-clients` (macOS) | `terroir-clients`, `_terroir-clients` |
| install folders, files and socket | `apdlc`, `apdlc.exe`, `apdlc.sock`, `apdlc.service`, `apdlc.plist`, `apdlc.rundir.plist` | the same with `terroir` |
| data root of a hand-run `serve` | `apdlc/data` in your profile | `terroir/data` there |
| variables, those of `.env` included | `APDLC_<X>` | `TERROIR_<X>` |
| header of the nonce door | `X-Apdlc-Nonce` | `X-Terroir-Nonce` |
| plugin and marketplace | `apdlc-core@apdlc` | `terroir-core@terroir` |
| release files | `apdlc-<version>-<os>-<arch>` | `terroir-<version>-<os>-<arch>` |
| published image | `ghcr.io/<owner>/apdlc` | `ghcr.io/<owner>/terroir` |
| local image | `agentic-pdlc/apdlc:<version>` | `terroir/terroir:<version>` |
| repository mount in the container | `/apdlc-repo` | `/terroir-repo` |
| backups | `apdlc-data-<stamp>Z.zip` | `terroir-data-<stamp>Z.zip` |
| C# projects and namespaces | `Apdlc.*` | `Terroir.*` |

- **A leftover `APDLC_*` variable is refused**: every command and the hook exit 2 and name it with its
  replacement, never its value. `terroir kill` and `terroir revoke` on a service install warn and go on,
  so that a variable cannot stop a kill.
- **The guard no longer protects the old names**: an `apdlc` service, install folder, plugin or container
  is judged as any unknown one. Its data stays protected: an `apdlc` data root, and the data roots a
  migration or an undo sets aside (`apdlc.migrated-<stamp>`, `terroir.rolled-back-<stamp>`).
- **What stays**: port 27613, the `.agentic/` folder, every rule id, the audit format (`terroir compare`
  reads what `apdlc` recorded), and the format ids `apdlc-vectors/1` (test vectors) and
  `apdlc-secrets/1` (the secret store).

### Added

- **`terroir service script migrate`** (Windows, Linux; macOS untested) moves an installed `apdlc`
  service to `terroir`. It checks everything it can before it stops anything, copies the data and
  compares the copy, and removes `apdlc` only once `terroir` answers. On a failure it goes back to
  `apdlc`; run again, it goes on or starts over. The old data is kept as `apdlc.migrated-<stamp>`.
- **`terroir doctor` names what is left of `apdlc`**: a service still registered, and a plugin
  `apdlc-core` still enabled, each with the command to run.
- **The Windows binary has an icon**, and its file details name the product, the company and the
  copyright.
- **A Project's `restricted_actions` hold matrix rows** (audit SPEC-01): the lists in
  `autonomy-policy.json` and `client.json` add to R11. `push` and `pull_request` hold R7 push,
  `local_commit` R7 local, `history_rewrite` both, `board_write` R2 and R3, `check_in` and
  `merge` R8, `deploy` R9 and R10: a held row is at APPROVAL at most, never lower than the matrix
  says. `terroir doctor` reports an unknown name (ERROR), the names no call shows yet (one WARN per
  Project), and `client.json` copies of one client that differ between Projects (ERROR).
- **The templates say what is read** (audit SPEC-03): each key the guard does not read yet carries
  `// reserved: I<n>`, the increment that will read it.

### Fixed

- **The Project of a call is found from every target** (audit SEC-A04): the cwd, a linked
  worktree's main checkout, `git -C` directories and the files of edit tools. A commit or a
  write-once file reached through a worktree in a temp folder is judged by its Project's rules. A
  changing call that touches two Projects, or a registered Project whose configuration cannot be
  read, or a `-C` directory built at run time under a registered root, is refused; reads pass.
- **An empty `git -C ""` no longer hides the verb**: git stays in the working directory, and the
  guard took the verb for the directory, so `git -C "" push` passed and `git -C '' commit` was not
  held by R7. An empty value of a git option that takes one (`-C`, `-c`, `--git-dir`,
  `--work-tree` and the others) is now read as that option's.
- **The leak detector reads the secret store**, so it works on a service install (audit CTRL-01):
  it reports a registered secret found in a tool's input or output, by name, never by value.
  User-scope variables are no longer read: **an install that relied on them now watches nothing
  until each secret is set again** with `terroir secret set NAME` (elevated on a service install).
  A value holding a quote, a backslash or a tab, or written with JSON `\u` escapes, is now caught
  too: the detector also scans the payload's decoded strings. A session's `terroir secret set` or
  `remove` is now asked, so it cannot silently stop the detection, a base64 form of a non-ASCII
  value is matched (UTF-8), and a store the detector cannot read is reported on each call (run
  `terroir doctor`) instead of being skipped in silence. In shadow mode that report, like any SECRET
  LEAK report, goes to the audit only: `terroir doctor` is what tells you.
- **The service scripts print safe commands**: a path in a command to type is quoted, and a path with a
  control character gets none.
- **A revoke that could not remove the service's access says so** and exits 1, after it has
  unregistered the Project. It used to exit 0.

### Known limits

- A folder named `terroir` before `restore` or `resume` is still read as the product, so
  `git -C <path>/terroir restore` is refused. v0.3.1 announced the fix with the rename; it comes later,
  as its own change (`docs/known-gaps.md`).

## [0.3.1] - 2026-12-19

The first release from the public repository `goril-hq/terroir`; v0.3.0 and earlier stay in the
private archive. The image is `ghcr.io/goril-hq/apdlc`.

### Added

- **`apdlc secret set|remove|list`**: a machine-wide secret store in the service's data root that
  keeps no value, only lengths and hashes. `set NAME` reads the value from stdin, never the command
  line; on a service install the three verbs go through the nonce door. `/health` reports how many
  secrets the store holds, never a name, and `apdlc doctor` warns when it holds none. The leak
  detector does not read the store yet: it still reads User-scope variables, which the service
  account cannot see. That comes in the next release.

### Fixed

- **A program word the guard cannot read is refused** (audit SEC-A01, SEC-A02): in Bash a name built
  by an expansion (`gi${x}t push`), a program variable set from a command's output, an alias the
  command defines, a `trap` or `eval` text; in PowerShell an alias or function the command defines,
  `& $v` on a value it cannot resolve (decision D1: run the locator first, then call the path it
  prints), and any call after a definition the guard cannot read. Reads still pass.
- **A search-path write followed by a bare program is refused** in PowerShell (`$env:PATH = ...`,
  `setx`, `PSModulePath`): the program may be a script the command put in its way. Call the tool by
  its full path.
- **Deploys and deletions are read through the same indirections** (rows R9 to R11): a computed
  verb, an alias of `terraform`, `Start-Process`, `Process.Start`, WMI, SQL on a client's stdin.
- **A dry run must be a real one to pass** (audit SEC-A03): a `--dry-run` or `-WhatIf` in a comment,
  in a heredoc body, after `--`, with a value that turns it off, or repeated no longer exempts a
  deploy, nor does one a value-taking option may swallow (`--field-manager --dry-run`); the refusal
  says why and where to put the flag (`kubectl apply --dry-run=client -f ...`). A real dry run still
  passes after a boolean option of kubectl, oc or helm (`--server-side`, `--prune`, `--install`,
  `--reuse-values` and the others), and when fed its manifest as a heredoc or here-string.
- **A quoted program word after a comment is read** (`# "` then `terraform "apply" -auto-approve`,
  vector dp-314): master let the comment's lone quote hide the verb.
- **An option that runs its value is read as code**: `script --command="kubectl apply ..."`,
  `env --split-string="..."` and their kin passed on master; a text option (`--title="..."`,
  `--body`, `--message`) stays text.
- **An unset variable before a verb no longer hides it**: `kubectl -n $ns get apply -f x.yaml` with
  `$ns` unset runs `kubectl apply`; it passed on master and is now refused (Bash and PowerShell).
- **A deeply nested command no longer crashes the service** (audit CTRL-02): more than 64 levels is
  refused, and a hook body over 8 MiB gets HTTP 413.
- **A slow command no longer passes unread**: each request has a 4 s deadline, past which a call
  that can change something is refused; under load the shell analysis used to answer "nothing
  found" (SEC-A08).
- **The kill switch fails closed** (audit CTRL-03, SPEC-06): an unreadable, corrupt or vanished
  control state stops every change; `apdlc kill` never waits for a lock and lands even when another
  program holds `control.json`; a lift cannot erase a kill it did not read.
- **The repository's pre-commit hook runs for PowerShell too, on the usual spellings of `git commit`**
  (audit SEC-A09): `git.exe`, a quoted or path-ending `git`, in any case, `-C` and `-c` options, a
  commit on any line of a multi-line command. With no registered Project it refuses instead of
  passing (`APDLC_PRECOMMIT_NO_PROJECT_OK=1` in the environment of the Claude Code process accepts
  such a machine; a prefix on the command does not reach the hook). Applies from the next Claude Code
  session.
- **Far fewer false blocks on real work** (the release gate's two rounds): a replay of 81,804 real
  calls of the first Project found 2,133 calls refused that v0.3.0 let through; 8 remain, each
  ruled on. The readers no longer take a comment, an escape or an assignment inside quoted text for
  code, nor an `@` in a mail address for a splat. They read splats and loops over literal values,
  paths under a drive or a known folder, located programs, `bash -c` with literal variables, and a
  library method named literally, instead of refusing them. Code cut from a script file is read as
  the whole file.
- **A process a command starts is judged by its program**: `[Diagnostics.Process]::Start('git',
  'push origin')` is refused, as the direct call is.
- **A kill or revoke that would stop nothing is refused**: an integration the rules do not know or
  a Project id no registered Project has used to be stored and then match nothing; the CLI and the
  `/control` route now refuse it. `apdlc kill` with no `--project` always works, and `apdlc doctor`
  names a registered Project with no id.
- **`apdlc doctor` names a socket folder that binds but cannot be connected to** (seen on some
  Windows machines under the profile's AppData), with the fix.

### Changed

- **A PowerShell here-string written to a document or code file is data**, when the rest of the
  command is plain reads: `Set-Content -Path docs/notes.md -Value @'...'@` whose text names
  `git push` now passes (it was refused). Writing a guard file this way is asked, as with the Write
  tool. Any other statement in the command keeps the old reading.
- **New refusals you may meet**, each with its reason: `trap "rm -f $tmp" EXIT` (use single quotes),
  `& (Join-Path $PSScriptRoot 'build.ps1')`, a variable the command never sets as an argument of an
  unknown PowerShell program (`mytool $x`), a bare program after a `PATH` change, a real dry run
  after an option the guard does not know (put the flag right after the subcommand), and
  `psql -c "$SQL"` or `pg_dump | psql`: these are now a restricted action the guard cannot read
  (row R11), so you ask, then run it with the approval marker, where they used to be refused as a
  deploy with no route.
- `eval "$(ssh-agent -s)"` as the first statement, PowerShell `kubectl -n $ns get pods` alone, a
  real dry run fed a heredoc, a real dry run after a kubectl, oc or helm boolean, and a marked
  `gh pr create --title="..."` whose title names a deploy pass or are asked again, as on master.
- A release now publishes only a commit whose `ci` run is green, and every workflow action is pinned
  by commit SHA.
- **The guard protects the terroir names before the rename**: every name it protects for `apdlc`
  (the kill switch lift and control file, the install folders, data roots, plugin hooks, service
  target and service commands) is protected for `terroir` too, so the running service guards the
  new names before they exist.

### Known limits

- **The rules are the intent layer**, not a wall against a session that sets out to bypass them:
  the spellings they do not catch, and what will close each, are listed in `docs/known-gaps.md`. An
  alias or function defined outside the command (your shell profile) is not seen.
- On a local or hand-run install the kill switch's data folder is yours, so it holds against a
  bypassing session only on the service install.
- A folder named `terroir` before `restore` or `resume` is read as the product, so
  `git -C <path>/terroir restore` is refused (this repository is named terroir). The fix comes with
  the rename, v0.4.0 (`docs/known-gaps.md`).
- A program located in a folder known only at run time is read by its name (decision D1, confirmed
  2026-12-18 and 2026-12-19), and a splat of a literal array is read: `$a = @('resume'); apdlc @a`
  now passes, where v0.3.0 asked. Both are recorded in `docs/known-gaps.md`.
- Reads are not scoped: one data root serves every Project, so a session can read any file its user
  can, another Client's Project included (FR-033, R1). Read scope comes with I2 or I6 (roadmap, open
  questions).

## [0.3.0] - 2026-12-16

The guard hardening release, the last step before enforce: every tool call is judged by a rule
that knows its tool, or refused, and every file that decides what the guard does, or that runs a
program beside it, is asked before a session changes it. Together with 0.2.3's route tiers and
nonce door, this closes the known limits that stood between shadow and enforce, apart from the two
the Known limits below still name.

### No tool passes unread

- **Map every MCP server you run, or it is refused.** A tool no rule knows is now refused, and so is
  an MCP server that is not a pack's, not in the Claude app's own table and not named in
  `mcp_servers` of the Project's `.agentic/project.json`. Add one line per server: a pack name
  (`"azure-devops"`), `"read-only"` (a documentation server, every tool passes) or `"app:<profile>"`
  (a Claude app connector with an opaque server name). Any other value stops `project.json` from
  loading: in enforce the service answers HTTP 500 and every call is refused, reads included; in
  shadow the call is judged without its Project. `apdlc check-names` and the pre-commit hook refuse
  until the file is fixed. A server of a pack that is not enabled is refused with "enable the pack"
  (it used to pass). `docs/usage.md` has the values and the profiles.
- **The Claude app's own tools are judged by profile.** Interface and session tools pass; starting
  a session in the cloud, on another host or folder, publishing, computer use and the editor tools
  are refused; changing a permission mode, the app's settings, a connector or auto-merge is always
  refused. `"app_tools": "by-target"` in `project.json` (default `"refuse"`) turns the refused
  ones into asks and judges the two browsers by the target of each call: `localhost`,
  `*.localhost`, `*.test` and loopback addresses pass, a URL with `@`, a backslash, a space or a
  control character is never local, and `javascript_tool` is asked. `app_tools` ignores case.
- **A remote agent counts as work outside the session.** `Agent` (or `Task`) with an `isolation`
  other than `worktree`, or an input that is not an object, may run in the cloud, where its calls
  never reach the hooks: it is refused, or asked under `by-target`, like `start_session` in the
  cloud.
- **The app's terminal opens only in the session's folder.** `run_in_terminal` or
  `open_terminal_tab` with a `cwd` (the key in any case) naming another folder, or one that is not
  a string, is refused: the shell rules and the Project lookup read the session's folder. Drop
  `cwd`, or ask.
- **`start_session` passes only with keys apdlc knows.** Any other input key counts as starting
  work elsewhere (`sessions-out`).
- **Narrower terminal tools.** Only the app's terminal server is read as a shell; a tool named
  `exec` or `run_command` on another server no longer is. `Monitor` is read as a shell command.
- **A tool left out on purpose is refused**: `PublishPlugin`, `ShareOnboardingGuide`,
  `RemoteTrigger`, `DesignSync` and the three MCP resource readers. Built-in tool names compare
  with exact case.

### Every file that runs a program beside the guard is asked

- **Hooks, agents, skills, commands and MCP configuration.** A write, copy, move, removal or link
  onto `.claude/hooks/`, `.claude/agents/`, `.claude/skills/`, `.claude/commands/` or
  `.claude/launch.json` (under any `.claude` folder), onto `.mcp.json`, `.claude.json` or a plugin
  manifest (in any folder), or onto a file named `.git` is asked in Claude Code's prompt. The 0.2.2 known limit "guard files
  beyond Claude Code's settings are not protected yet" is closed.
- **Git configuration that runs a program.** `git config`, `git -c`, `git clone -c` or a variable
  that sets `core.sshCommand`, `core.editor`, `core.pager`, a filter, a diff or merge driver, a
  credential helper, an include and the other keys and variables the decision log lists (2026-12-11)
  is asked, and so is a write to `.git/config`, `.gitconfig`, any `git/config` or a file the
  repository's configuration includes. An empty value, and `cat`, `true` or `:` for an editor or a
  pager (`GIT_PAGER=cat git log`), pass. A git alias is refused in every spelling, not only through
  `git config`, also behind a fake heredoc opener (`echo '<<EOF'` then
  `GIT_CONFIG_KEY_0=alias.p ...`); a shell write of an `[alias]` section into a file is asked.
- **Every spelling of a path written out.** NTFS streams (`.mcp.json::$DATA`), trailing dots and
  spaces, 8.3 short names (`CLAUDE~1`), the profile written as `~`, `$HOME`, `%USERPROFILE%` or
  `$env:USERPROFILE`, a `cd` before a relative write (`popd` and `cd -` back to a folder the
  command placed and did not rewrite through `OLDPWD`, `DIRSTACK` or a `-StackName`), every
  word of a copy or move and of `Set-Content`, `Add-Content`, `Out-File`, `New-Item` and
  `Tee-Object`, `&>` and `>&file`, a removal inside `cmd /c "..."`: all reach the same check. A path held in a
  variable or written as a glob does not (Known limits).
- **Links.** Creating a link, junction or hard link (`ln`, `link`, `New-Item`, `mklink`, `fsutil`),
  or a drive (`subst`, `New-PSDrive`), onto a guard path or a folder above one (the
  profile, a drive root, a Project root) is asked; a write through an existing link is judged as a
  write to its target. A link to a network share is never followed: a write there is asked.
- **The shell readers read each command every way a shell could** (both shells' escapes, comments,
  here-strings, heredoc openers, an empty heredoc body), so a write, a git variable or a service
  command hidden by a quote or a fake heredoc is seen.
- **A command with more than 4096 git words is refused** (reading it took quadratic time and
  memory), and `` g`it `` in PowerShell is read as `git` by every rule.

### Questions you may notice

- Copying *from* a guard folder (`cp .claude/settings.json /tmp/backup`), a recursive copy naming
  `.` or the working folder, and any copy naming `.claude` itself.
- Any command that sets `GIT_CONFIG_COUNT`, even only to pass a token through `http.extraheader`
  (`GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0=http.extraheader ... git fetch`): the guard asks whatever key
  it sets. On the first Project this is the most frequent new question.
- `git config core.fsmonitor false`, `git -c pager.log=false log` (only an empty value, `cat`, `true`
  and `:` pass), `git config --global credential.helper ...`, `git -c core.sshCommand=... fetch`,
  `HOME=$HOME git ...`, `GIT_SEQUENCE_EDITOR="sed ..." git rebase -i`,
  `docker run -e GIT_SSH_COMMAND=...`, a `gh pr create` body that names `GIT_EDITOR=vim`.
- A `.gitconfig`, `.mcp.json` or `.claude.json` written in a fixture folder; a file under a folder
  named `git` called `config`.
- A new file whose 8.3 shape starts like a guard name (`config~1.txt`).
- `cp -t . a.txt`, `env -i pip install .`, a `git config` short option cluster it does not know
  (`git config -zq ...`), `git config url.ext::...`, and a relative write after a `cd` the guard
  cannot place (`cd "$d" && echo x > notes.md`).
- A command that writes more than 256 paths or links onto more than 64 targets.
- A PowerShell write cmdlet whose value names a guard path (`Set-Content notes.md -Value
  .claude/settings.json`), `New-Item` of a bare `.claude` folder, and `New-PSDrive` onto the
  Project root or with its root in a variable.
- A heredoc whose opener line is not plain (after `${x}`, a `#`, a line ending in `\`, or a
  PowerShell here-string earlier in the command) when its body names a guard write.

### Also

- **An em dash that is only searched no longer blocks a write.** A command that writes a file and
  checks it with `grep -c` or `Select-String` for an em dash (`sed -i ... f; grep -c ... f`) was
  denied whenever its text held one. Now an em dash that sits only in the pattern of a search
  (`grep`, `egrep`, `fgrep`, `rg`, `git grep`, `findstr`, `Select-String`, `sls`), in a pipeline that
  writes nothing, does not count. A search whose output goes to a file, inside a substitution or a
  heredoc, or behind a program named by a variable or a path still denies.

### Install or upgrade

Before you upgrade, give each Project's `.agentic/project.json` an `mcp_servers` line for every
MCP server its sessions use (a pack name, `"read-only"` or `"app:<profile>"`, `docs/usage.md`),
and `"app_tools": "by-target"` if its sessions drive the browsers or start sessions elsewhere. In
shadow an unmapped server is only counted as refused; in enforce it is refused. On a service
install, write the upgrade script with the new `apdlc-0.3.0-*` binary and run it with that binary
and `SHA256SUMS` (`docs/installation.md`, Upgrade), then run `apdlc doctor` elevated and once
unelevated. For the container, `docker compose up -d --build`. On Windows, elevated, in the folder
that holds the download:

```
.\apdlc-0.3.0-win-x64.exe service script upgrade > apdlc-upgrade.ps1
.\apdlc-upgrade.ps1 -Binary .\apdlc-0.3.0-win-x64.exe -Sums .\SHA256SUMS
apdlc doctor
```

`apdlc check-names` and the pre-commit hook refuse while a `project.json` holds a value they do not
know: fix the line, then commit.

### Known limits

- The Monitor tool's `ws` source passes unread, and `run_in_terminal` is read as bash whatever the
  shell behind it (PowerShell on Windows). Both need a fix before enforce.
- A local MCP server named like a server of the Claude app's table (a `ccd_*` server, `visualize`,
  `terminal`, `Claude_Browser`, `claude-in-chrome`, `scheduled-tasks`...) passes as that profile.
  A session can no longer add one without a question (`.mcp.json` is a guard file), but a server
  already configured that way still passes.
- `preview_start` by name runs a command from `.claude/launch.json` and passes: a session cannot
  change that file without a question (a guard file), so the command is the one the user kept.
- A server mapped `app:terminal` is refused for every tool; use Bash or the app's terminal.
- The `sessions` profile passes, so a session can read another session's transcript
  (`search_session_transcripts`, `get_session`, `list_events`, `export_transcript`) and stop or
  archive any session, across Projects (FR-020).
- The built-in `Artifact`, `ArtifactComments`, `ArtifactData` and `ArtifactCheck` tools are
  refused: they are not in the tool table. The release gate saw `Artifact` used (70 calls in 6
  sessions of the first Project); they are refused until the table reads the tool.
- `Workflow` passes: its agents may run remote, and the user opts in to each workflow in words.
- A Windows folder marked case-sensitive is compared ignoring case: the terminal `cwd` check folds
  case on every drive path.
- Guard files, still open: PowerShell's typographic quotes (U+2018 to U+201E) are quotes to pwsh
  and to no reader here; quote concatenation in a `cd` word (`cd .cl"aude"`) is not joined; ANSI-C
  `$'...'` quoting is not read; `Invoke-Expression` and `iex` text are not read as a copy or a
  link. A write target held in a variable or written as a glob is kept as written and matches no
  guard name: `d=.claude; echo x > $d/settings.json`, `$d='.claude'; 'x' > "$d\settings.json"`,
  `echo x > .mcp.jso?`, `echo x > .cl*/settings.json`, `tee .mcp.jso? < x`.
- Writes made by a program the guard does not read (`node -e`, `python -c`, `ssh host 'cp ...'`,
  `[IO.File]::WriteAllText`, `curl -o`, `Invoke-WebRequest -OutFile`, `tar -C`, `git apply`) are
  not seen, nor is a hard link onto a guard file made before the guard or by such a program.
  `GIT_DIR` or `git -C` into a repository planted that way runs its configuration.
- A copy or link behind a stage start the reader does not know (`bash -ce '...'`,
  `cmd /c"copy ..."`, `iex "Copy-Item ..."`) is not read. Git includes
  are read from the working folder's repository only, and git's fallbacks `EDITOR`, `VISUAL`,
  `PAGER` and `SSH_ASKPASS` are not read.
- A crafted command of hundreds of kilobytes can push some shell readers (the heredoc split, the
  copy-stage pattern, the remote-writes reader on long runs of quotes or backslashes) past the
  200 ms pattern limit or the hook's 5 s: the call is refused, but the service spends seconds of CPU
  on it, up to more than a minute for `core.remote-writes` on a 200 KB run.

## [0.2.3] - 2026-12-10

v0.2.2 was tagged on 2026-12-09 but never published: GitHub's macOS runners never started its
macOS builds, and the release waited for them. This version carries its changes, the shell readings
of the first Project's old guard, the first part of the guard hardening (route tiers, the nonce
door, network paths), and a release that no longer waits for macOS.

### The service says less to a session, and reads more only to you

- **Tiers.** Every route of the service is either open to any local caller (tier 1) or needs an
  elevated shell (tier 3). An open answer holds no Project id, no path and no client name beyond
  the caller's own: `/health` says the kill switch as all, some or off and the revocations as a
  count; `/control` and the kill and revoke answers show one Project; `/access` gives positions,
  and a path only when it is local and under a registered root or the transcripts folder (UNC,
  device and linked paths are refused); `/path-map` refuses a path no map covers. The hook routes
  are covered too (next section). The 0.2.1 known limit "any local caller can read the
  audit through the service" is closed: `/audit` is tier 3 only.
- **The nonce door and `apdlc door`.** The audit, the full control state and the access check of an
  arbitrary path go through a one-use nonce file (60 seconds) that an elevated `apdlc door
  <operation>` writes in the nonce folder. On Windows only administrators and SYSTEM have full
  control of it and the service has Modify; users have nothing. On POSIX it is owned by the
  service user, mode 0700, and a nonce must be owned by root. The elevated client sends only to the
  installed service's socket, never to one named in the environment. The install and the upgrade
  script create that folder (on Linux the upgrade also rewrites the systemd unit so the service
  may write it); `doctor` checks it.
- **`apdlc compare` and the full `apdlc status` now need an elevated shell** on a service
  install. Unelevated, `compare` stops and says so, and `status` shows the open view with a note.
  The grant scripts call `apdlc door access.check` instead of `curl`.
- **Run `apdlc doctor` elevated after the upgrade** (and unelevated for the rights check): the
  service's read access and the nonce folder are checked only elevated.
- **The kill switch talks only to the installed service.** On a service install `kill`, `revoke`,
  `status` and an elevated `doctor` use the install's own socket, never one `APDLC_SOCKET` names
  (they print a note when it differs), and `APDLC_SERVICE_CONFIG` cannot stop them: a session
  could set either to take a kill on a listener of its own.
- **The nonce door is quieter and stricter.** A refused nonce that any local caller could send (a
  header with no file behind it) is logged at Debug, so a session cannot flood the Windows
  Application log or the journal; a refused file the door claimed is still a Warning. On Linux
  and macOS the door stays shut, with one Warning at start, when the service runs as neither root
  nor the service account. `apdlc door` deletes its nonce file and refuses when it cannot hand
  the file to the service account, including when the binary cannot bind `fchown`.
- **A pattern that takes more than 200 ms refuses the call** instead of holding the service
  (`doctor` has a `pattern` line for it).
- **`APDLC_MODE` is read the same way everywhere**: exactly `shadow` or `enforce`, lower case. A
  value with a capital letter (`Enforce`) or a typo now stops the start with the reason, where the
  container and a hand-run `serve` took it for shadow.

### A hook call never makes the service open a network path

- **Network and device paths are unreadable to every rule.** On Windows the service authenticates
  on the network as the machine account, and a path in a hook call (a Write's file, a script a
  command runs, `git commit -F`, a worktree's `commondir`) could make it open a share:
  `//host/share`, `\\host@80\x` (WebDAV), `\\?\UNC\...`. Any path that starts with two separators,
  or with `\??\`, is now never opened. A script there is refused, a commit message file there is
  refused, and a Write's em dash check reads no old text.
- **The `core.project-access` deny names no Project root.** It names the command with a
  placeholder; `apdlc doctor` names the Project.

### A script a command runs is read, or refused

- **A script the service cannot read is refused.** The second shadow week showed a force push
  inside a script under the user's profile passing: the service account could not read the file,
  and the guard took it as empty. Now a script a command runs (`bash x.sh`, `pwsh -File x.ps1`,
  `. ./x.ps1`, ...) is read before it runs. One that is not there, that the service may not read,
  or whose path is known only when the command runs (a loop variable, another command's output, an
  environment variable) is refused, and asked with the approval marker. A relative script is found
  from the folder a `cd` of the command moved to.
- **The service can be given read on the scratch folders** (`apdlc service script read`, new).
  Sessions often write a script to a scratch folder outside the Project, then run it: without read
  there, those scripts are refused as unreadable. See Install or upgrade.

### Shapes the first Project's old guard allows

- **Commands the old guard allows are no longer refused for their shape.** The first Project's old
  guard was fixed after the port of 2026-11-28, and the shadow week showed the service refusing what
  it allows: a command after `if`, `then`, `else` or `do`; a bash call that only runs
  `pwsh -Command '...'` (now judged as PowerShell); an awk comparison in parentheses taken for a
  redirect. A real write in the same shapes stays refused.
- **A redirect into a path that holds a backslash or a variable counts as writing that file.** A
  script written that way and then run used to pass unseen.
- **A PowerShell status line or `node --check` no longer counts as running the file it names.** A
  quoted string printed as a statement of its own (`"downloaded a.md, ... bytes"`) runs nothing, and
  `node --check` only parses its file. Piped on, or inside a block, the string still counts as a run.

### Also

- **A claim released with the Project's own script ends in the service too.** A Project that
  releases a claim by deleting its file in `rules.claims.legacy_claims_dir` was still held by the
  service's own claim store until its TTL (up to two hours), so the next session's commit or edit
  of that file was refused. A claim that folder held when the service recorded it now ends when the
  folder no longer holds it; a claim it never held, or a folder that cannot be read, keeps counting.
- **A pull request whose text says "merge" is no longer refused as a merge.** Row R8 is read from
  the verb of a `gh`, `glab`, `az` or `tf` call, not from its whole text: a marked `gh pr create`
  whose body held the word "merge" was denied where R8 is FORBIDDEN. A verb, group or status held
  in a variable counts as a merge, and `--status=completed` or a quoted verb is now denied at
  FORBIDDEN even when marked.
- **The Azure CLI is judged with its organization.** Revoking the `azure-devops` pack now covers
  `az` calls (a DevOps group, a token asked for Azure DevOps), in the command or a script it runs.
  An `az repos` write's repository is read with its organization and project, so the same name in
  another organization no longer counts as authorized.
- **`apdlc compare` pairs parallel calls by their input.** Calls sent together could be paired
  with each other's verdicts, which showed a miss on one and a new block on the other where both
  sides agreed. A comparison read with an older version may count such pairs.
- `/pr-flow` opens and merges pull requests with `gh` (with the approval marker) instead of the
  GitHub connector, which the `github` pack refuses.
- Built on the latest .NET 11 base images.
- **A release no longer waits for the macOS binaries.** They are attached once GitHub's macOS
  runners have built them, and a release is published without them if those runners never start
  (macOS is untested).

### Install or upgrade

First check that `APDLC_MODE`, where you set it, is exactly `shadow` or `enforce` in lower case:
any other value now stops the start. On a service install, write the upgrade script with the new
`apdlc-0.2.3-*` binary, not the installed `apdlc`, and run it with that binary and `SHA256SUMS`
(`docs/installation.md`, Upgrade): it creates the nonce folder (on Linux it rewrites the systemd
unit so the service may write it), which a script written by an older version does not. For the
container, `docker compose up -d --build`. Then, elevated, from your own account: give the service
read on the folders where sessions keep the scripts they run (`docs/installation.md`, "Folders of
scripts sessions run"), and run `apdlc doctor`, then once unelevated for the rights check. On
Windows, elevated, in the folder that holds the download:

```
.\apdlc-0.2.3-win-x64.exe service script upgrade > apdlc-upgrade.ps1
.\apdlc-upgrade.ps1 -Binary .\apdlc-0.2.3-win-x64.exe -Sums .\SHA256SUMS
apdlc service script read > apdlc-read.ps1
.\apdlc-read.ps1 -Path "$env:TEMP\claude"
apdlc doctor
```

In shadow mode nothing is blocked meanwhile, but until then the audit counts those scripts as
refused.

### Known limits

- Still shadow mode on the first PC: enforcing waits for the shadow comparison, to be read again
  with this version's `compare`.
- A script whose path goes through a variable (`$env:TEMP\x.ps1`, `$S/x.sh` with `S` set by
  another command) is refused: write the path out. A `cd` inside a loop, a branch, a block or a
  pipe leaves a relative script after it unknown, so refused too.
- An MCP server no pack maps is not judged; guard files beyond Claude Code's settings (hook scripts,
  `.mcp.json`) are not protected yet. These come before enforcing.
- A few ways to run a script stay unseen: a program held in a variable that a substitution sets, a
  script overwritten and run in the same bash command, and a file piped to a shell. They come with
  the hardening before enforcing.
- Under a heavy CPU load a long command can pass the 200 ms pattern limit and be refused (once in
  76,527 replayed calls, with the test suite running alongside); sent again, it passes.
- macOS is untested: the door's `lstat` path has not run there, and the mode check does not see
  extended ACLs on the nonce folder.

## [0.2.2] - 2026-12-09

Tagged but never published: GitHub's macOS runners never started its macOS builds. Its changes
ship in 0.2.3.

## [0.2.1] - 2026-11-29

### Shadow mode no longer blocks

- **A command that only names a lift passes.** The kill switch, which acts in shadow mode too,
  refused any command that mentioned lifting it, a `grep` of the docs or an `echo` included. It now
  refuses only a lift that runs; a session still never lifts the switch or restores an integration.
- **No more refusals while the audit is read.** `apdlc compare` and the service's audit reading
  locked the audit file on Windows, so a hook that wrote to it at the same moment got an HTTP 500
  and refused the call, reads included. The file is now shared; `compare` no longer locks Claude
  Code's live transcripts either. A failed audit write blocks nothing in shadow mode; enforcing, it
  refuses only a call that can change something.

### Also

- **Granting a Project no longer walks a tree the service already reads.** The grant script asks
  the running service whether it can list the root (`/access?path=`, new); on a data drive whose
  folders inherit read for `Users`, it just registers the Project instead of writing an entry into
  every file, which took over an hour on a large Project. `-Force` (`--force`) adds the entries
  anyway, for a subfolder with stricter permissions.
- The pre-commit check runs the private-name check with the installed `apdlc` on a native install,
  so commits no longer need Docker.

### Install or upgrade

On a service install, the upgrade script (`docs/installation.md`, Upgrade) with the
`apdlc-0.2.1-*` binary and `SHA256SUMS`; for the container, `docker compose up -d --build`.

### Known limits

- Still shadow mode on the first PC: enforcing waits for the shadow comparison.
- An MCP server no pack maps is not judged; guard files beyond Claude Code's settings (hook scripts,
  `.mcp.json`) are not protected yet; any local caller can read the audit through the service.
  These come before enforcing.

## [0.2.0] - 2026-11-29

### A native service install, no Docker needed

- **`apdlc` installs as an OS service** under its own account (`NT SERVICE\apdlc` on Windows,
  `apdlc` on Linux, `_apdlc` on macOS), started at boot and restarted on failure. Its audit, claims
  and kill switch live in a data root my own account cannot write, so a session cannot change them.
  The container stays, for developing `apdlc`. Guides: `docs/installation.md`, `docs/usage.md`.
- **Scripts I run elevated**, printed by the binary: `apdlc service script
  install|grant|revoke|upgrade|rollback|uninstall` (PowerShell on Windows, shell elsewhere). Each
  checks the binary's SHA-256 against `SHA256SUMS`; upgrade keeps the previous binary and puts it
  back if the new one fails; uninstall keeps the data unless told otherwise; `install -Import`
  brings a container install's data along.
- **Hooks reach the service over a local socket**, never TCP on a service install, so no port can
  collide and no web page can reach it. The plugin's hook is now a script, `hooks/send.sh`, and
  still fails closed.
- **The port moves from 7600 to 27613** for the container. Every TCP endpoint refuses a browser
  request (an `Origin` header or a foreign `Host`).
- **The service reads only the Projects I grant** (`service script grant`); a change inside a
  registered Project it cannot read is refused, with the grant script named.
- **Loosening needs elevation** on a service install: `apdlc resume`, `restore` and `backup` run in
  an elevated terminal; `kill` and `revoke` still work from anywhere. The guard asks before a session
  starts an elevation, manages the `apdlc` service or writes to its folders.
- **`apdlc doctor`** tells which install answers and over what, refuses two at once, and checks the
  socket's rights, the service's access to each Project and that my account cannot write the
  install.

Known limits: macOS is untested (scripts generated and unit-tested, never run on a Mac). The hash
check catches corruption only: no code signing, no build attestation for a private repository. The
first PC switches in one sitting, plugin hook and service together, and then runs a new one-week
shadow comparison on this version before anything is enforced.

### Rules that answer by who must act

- **The approval marker no longer approves on its own.** A gated write that carries
  `CLAUDE_REMOTE_WRITE_OK=1` is put to me in Claude Code's prompt, with the whole command; before,
  the marker anywhere in a command let every write in it through.
- **I am asked, not refused,** when only I can judge: another session's claim on a checkout (and my
  yes hands it over), work nobody can get back (`reset --hard`, `restore .`, `clean -f`, `worktree
  remove --force`, a history rewrite), a shell, copy or mail leaving the PC (`ssh`, `scp`, `rsync`,
  PowerShell remoting, mail, `git send-email`), and any change to what decides the guard (a
  Project's `.agentic/`, Claude Code settings and plugins, the service and its `.env`, git hooks and
  `core.hooksPath`). The audit, the kill switch and the claims are never written by a session.
- **More refusals the model fixes by itself:** a credential written into a file or a command; an em
  dash or a write-once file overwritten through the shell; a Project's forbidden text in a commit
  (`commit_forbidden`, for a mock switch left on).
- **More remote writes seen:** pushes however they are spelled (`sh -c`, `$(...)`, quotes inside
  the verb, `Start-Process`, MCP terminal tools), the `gitlab` pack, Azure CLI writes, TFVC verbs
  that change the server at once (`destroy`, `label`, `lock`, `shelve`), and the Azure DevOps MCP
  server's writes once a Project names it in `mcp_servers`.
- A refused call no longer takes a claim that blocks other sessions.
- A rule that fails refuses every call that can change something; reads still pass (spec 3.0,
  SEC-17).
- A merge, pull request completion or check-in is refused outright, marker or not, in a Project
  whose autonomy policy leaves R8 at FORBIDDEN, the default; it is asked only where R8 is APPROVAL.
- **Deploys and restricted actions are refused by default** (spec 3.0, AT-10). A deploy
  (`terraform apply`, `kubectl apply`, `helm upgrade`, `az webapp deploy`, `gcloud run deploy` and
  the like) is refused outright while R9 and R10 are FORBIDDEN, the default. Data deleted or
  permissions changed through a SQL client, a cloud resource deleted, or a role, key vault, network
  or IAM policy changed (R11) is refused without my approval and asked when marked. Dry runs and
  reads pass.
- **The guard follows the Project's matrix**: where I set R2, R3, R7 or R8 to AUTONOMOUS, the calls
  that row covers pass (a plain push, a pull request or issue created, a merge); a force push, a
  comment or a release still waits for me. NOTIFY waits for me too until notification exists. With
  R7 local at APPROVAL, commits and new branches wait for me.
- **Long commands no longer time out.** A long script of distinct lines (many `echo ... >> file`
  lines, for example) took seconds to minutes to judge, past the hook's 5 s limit, so it was
  refused; it is now judged in linear time.
- **Writes stay in my authorized repositories.** Where a Project lists its repositories, a push or
  a pull request to any other remote, or to one I marked read-only, is refused outright, marker or
  not. A Project with no list never gets AUTONOMOUS pushes.
- The core plugin `apdlc-core` registers the hooks for a Project in one command.
- `tools/replay/` replays a Project's real tool calls through two versions before a release.

### Fixes

- `apdlc check-names --files-from <file|->` scans only the listed paths, so the pre-commit check
  no longer reports git-ignored local files (`.agentic/`, `.env`) that can never be committed.
- `apdlc help` lists `compare`.

## [0.1.0] - 2026-11-28

The first release: the policy check on Claude Code tool calls (increments I0 and I1), running in
shadow mode on one real Project.

### Highlights

- **Every tool call checked by rules** before it runs, from a one-line `curl` hook to the `apdlc`
  service in a local container. The hook fails closed: no container, no call.
- **Core rules**: commit message format, no em dash, no secret in a written file, no push or
  history rewrite without approval, write-once files, one writer per checkout (claims).
- **Packs**: `azure-devops` (board writes, pull requests), `tfvc` (check-ins), `github` (`gh`
  writes, GitHub API writes, the GitHub MCP server's write tools).
- **Proof by vectors**: about 600 JSON test vectors, 551 of them extracted from the old PowerShell
  guards and matched one for one.
- **Shadow and enforce modes**, an audit of every verdict (hashes, never the command text), and
  `apdlc compare` to check shadow verdicts against what the old hooks really did.
- **Kill switch and revocation**: `apdlc kill` lets only reads through; `apdlc revoke` cuts one
  pack or MCP server for a Project.
- **Distribution**: an image for amd64 and arm64 on GHCR, and native binaries for Windows, Linux
  and macOS as the fallback without Docker.

### Install or upgrade

`docker compose up -d --build` from this repository (see the README), or pull
`ghcr.io/<owner>/apdlc:0.1.0` after signing Docker in to `ghcr.io`.

### Known limits

- Shadow mode only so far: verdicts are recorded, nothing is refused yet. Enforce comes after the
  shadow week (about 2026-12-05).
- Approval is still the `CLAUDE_REMOTE_WRITE_OK=1` marker; approval by action ID is I2.
- No GitLab rules yet; macOS binaries are built but untested; the hooks are registered per Project
  by hand until the core plugin exists.
