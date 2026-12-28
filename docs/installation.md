# Installing terroir

How to put `terroir` on a machine, give it your Projects, keep it up to date and remove it. What to
do with it once it runs: `docs/usage.md`. Why it is built this way: ADR 0012.

## Choose an install

| | Service install | Container install |
|---|---|---|
| For | daily use | developing `terroir` itself |
| Runs as | an OS service under its own account, started at boot | a Linux container on Docker |
| Needs | admin rights once, at install and for each Project you grant | Docker (on Windows, Docker Desktop and its WSL VM) |
| Hooks reach it over | a local socket file | TCP on `127.0.0.1:27613` |
| Its data | out of your account's reach: a session cannot change the audit or the kill switch | a folder of your own on the host |

Run one install per machine, not both: `terroir doctor` refuses a machine where both answer.

Examples use the account `someone` and a Project `example`. `<version>` is the release you install,
`<arch>` is `x64` or `arm64`. Two binaries carry `-experimental` at the end of their name after v0.4.0,
`win-arm64` and `osx-x64`: they are built, but no check of the project ever runs them.

## The service install

### What it puts where

| | Windows | Linux | macOS (untested) |
|---|---|---|---|
| Service account | `NT SERVICE\terroir` | `terroir` | `_terroir` |
| Binary | `%ProgramFiles%\terroir\terroir.exe` | `/opt/terroir/terroir`, linked from `/usr/local/bin/terroir` | `/usr/local/libexec/terroir/terroir` |
| Configuration | `%ProgramData%\terroir\config\service.json` | `/etc/terroir/service.json` | `/Library/Application Support/terroir/config/service.json` |
| Data root | `%ProgramData%\terroir\data` | `/var/lib/terroir` | `/Library/Application Support/terroir/data` |
| Socket | `%ProgramData%\terroir\run\terroir.sock` | `/run/terroir/terroir.sock` | `/var/run/terroir/terroir.sock` |
| Who may connect | the account named at install, and administrators (an ACL on the socket) | members of `terroir-clients` | members of `_terroir-clients` |
| Logs | Event Log, Application, source `terroir` | `journalctl -u terroir` | the unified log |

The binary and `service.json` are written by administrators only. The data root belongs to the
service account: your own account cannot read or write it, so you read it through the service
(`docs/usage.md`).

**The macOS install is untested.** The scripts are generated and checked by unit tests, but have never run on a
Mac. Read them closely before you run them there.

### 1. Download and check the binary

From the project's GitHub release, download the binary for your machine and `SHA256SUMS` into one
folder: `terroir-<version>-win-<arch>.exe`, `terroir-<version>-linux-<arch>` or
`terroir-<version>-osx-<arch>`. Every script checks the binary's SHA-256 against `SHA256SUMS` and
stops on a mismatch.

**What the hash check proves, and what it does not.** It catches a corrupt or truncated download.
It does not prove where the binary came from: the binaries are not code signed (that needs a paid
certificate), and there is no GitHub build attestation (GitHub refuses them for a private
repository of a user account). Download only from the project's own release page.

### 2. Print the install script and read it

The downloaded binary prints its own scripts. A script holds no value of the machine that printed
it: every path comes from its parameters or from the OS it runs on.

Windows (PowerShell, in the download folder):

```
.\terroir-<version>-win-x64.exe service script install > terroir-install.ps1
```

Linux and macOS:

```
chmod +x terroir-<version>-linux-x64
./terroir-<version>-linux-x64 service script install > terroir-install.sh
```

`--os windows|linux|macos` prints the script of another OS, for reading.

### 3. Run it elevated

Windows, in an elevated PowerShell (Run as administrator), in the download folder:

```
.\terroir-install.ps1 -Binary .\terroir-<version>-win-x64.exe -Sums .\SHA256SUMS -User someone
```

If the execution policy refuses a saved script:
`powershell -ExecutionPolicy Bypass -File .\terroir-install.ps1 -Binary ... -Sums ... -User someone`.

**Pass `-User` when UAC elevates you as another account.** Without it, the socket is opened to the
account that runs the script. If you are asked for an administrator's password (a different admin
account), that account would be the one allowed on the socket, and your own sessions would be
refused. `-User someone` names your everyday account.

Linux:

```
sudo sh terroir-install.sh --binary ./terroir-<version>-linux-x64 --sums ./SHA256SUMS
```

`--user` defaults to the account that ran `sudo`; pass `--user someone` if you are root another
way. Your account joins `terroir-clients`, which takes effect in sessions started after you sign in
again. The script needs `systemctl`, `curl` and, for the transcripts and every grant, `setfacl`
(package `acl`).

macOS (untested): the same as Linux with the `osx` binary; your account joins `_terroir-clients`.

Optional parameters of the install script:

| Windows | Linux, macOS | What it does |
|---|---|---|
| `-Import <folder>` | `--import <folder>` | copies the audit, claims and control state from an earlier data root (a container install's, for example); refused if the new data root is not empty. It does not copy the registered secrets |
| `-User <account>` | `--user <account>` | the account whose sessions may connect to the socket |
| `-Transcripts <folder>` | `--transcripts <folder>` | Claude Code's transcripts folder the service may read (default: `.claude/projects` in that account's home folder); read only, for usage import in a later version |

The install creates the account (Linux, macOS), the clients group or socket ACL, copies the binary
after a second hash check, writes a default `service.json` (mode `shadow`, no Project), sets the
rights, registers and starts the service, puts the binary on the machine PATH (Windows: new
terminals see it after you sign in again), and prints `terroir doctor`'s result.

**A failed install leaves a half install.** The script stops at the first error and does not undo
what it already did. Read the error, fix its cause, then run the uninstall script (step
"Uninstall" below), and run the install script again.

### 4. Check it

Twice, once in a normal (not elevated) terminal and once in an elevated one:

```
terroir doctor
```

It tells which install answers and over what, checks the socket's rights, the nonce folder, the
time limit of the patterns, what the service can read, and that your account cannot write the
binary, the configuration or the data root. Unelevated, it does the last check (elevated, it skips
it: an administrator can write them all) and prints `not checked (run elevated)` for the nonce
folder and for what the service can read, since those are read through the nonce door, which an
elevated caller opens.

**The nonce folder.** The install creates `nonce` in the configuration folder (`%ProgramData%\terroir\config`
on Windows, `/etc/terroir` on Linux, `/Library/Application Support/terroir/config` on macOS). It holds the
one-use files `terroir door` writes, and a session must not be able to see their names. On Windows
only Administrators and SYSTEM (full control) and `NT SERVICE\terroir` (modify, to delete a used
nonce) have an entry, none for users; on Linux and macOS it is owned by the service user, group
`root` (`wheel`), mode 0700. The service refuses to open the door when the folder or a nonce is
readable by users, and `doctor` reports it.

## Grant a Project

The service reads only what it is granted. Give it each registered Project root once:

Windows (elevated PowerShell):

```
terroir service script grant "D:\work\example" > terroir-grant.ps1
.\terroir-grant.ps1
```

Linux and macOS:

```
terroir service script grant /home/someone/work/example > terroir-grant.sh
sudo sh terroir-grant.sh
```

Given a Project root (an absolute path), the command prints the script with that root as the
default of `-Path` (`--path`); without one, the script asks for it when it runs
(`.\terroir-grant.ps1 -Path D:\work\example`, `sudo sh terroir-grant.sh --path <root>`). A `-Path` or
`--path` given when it runs wins.

The script gives the service read access to the root and everything under it (worktrees and new
clones included), adds the root to `projects` in `service.json`, and **restarts the service** (it
reads its Projects at start; hooks fail closed for the second or two this takes).

- **Linux** gives the service traverse (`x`, not read) on each folder above the root, read on the
  root, and **default ACLs** on its folders, so files created later in the Project are readable by
  the service whatever your umask.
- **macOS** does the same with macOS ACLs. A Project under `~/Documents`, `~/Desktop` or
  `~/Downloads` also needs Full Disk Access for the service's binary (System Settings, Privacy and
  Security); `terroir doctor` says when it is missing.
- **Windows** adds a read entry for `NT SERVICE\terroir`, inherited by everything under the root.

**When the service can already read the root, no entry is added.** The script first asks the
running service, through the nonce door (`terroir door access.check --path <root>`, which is why the
script runs elevated), whether it can list the root as itself. On a
data drive such as `D:`, a folder usually inherits read for `Users`, which the service's account is a
member of: the script then only registers the Project and says so. This matters on a large tree,
where writing the entry into every file takes minutes (over an hour on a big client root). A
subfolder with its own, stricter permissions is not seen by this check: grant with `-Force`
(`--force`) to add the entries anyway. With the service stopped, an older one without the door, or
a door that does not open, the script adds the entries as before.

**Nested grants are not supported.** Do not grant a folder inside another granted Project, or the
parent of one: revoking one would remove the service's entries from folders the other still needs.
Grant each Project root once, side by side.

A call inside a registered Project that the service cannot read is refused ("terroir cannot read this
Project"), and the reason says how to grant it: save the script printed by
`terroir service script grant "<root>"` and run it elevated. A call outside every registered Project is
judged by the core rules only.

To take a Project back, the revoke script removes it from `service.json`, removes the service's
entries on it, and restarts the service:

```
terroir service script revoke "D:\work\example" > terroir-revoke.ps1
.\terroir-revoke.ps1
```

(`terroir service script revoke <root> > terroir-revoke.sh`, then `sudo sh terroir-revoke.sh`, on Linux
and macOS.)

### Enforce one Project first

A new install is in shadow. You can enforce one registered Project and leave the others in shadow,
elevated (`sudo` on Linux and macOS, with the file of the table above):

```
terroir service config --file "$env:ProgramData\terroir\config\service.json" --enforce-project "D:\work\example"
Restart-Service terroir
```

On Linux restart with `sudo systemctl restart terroir`, on macOS with
`sudo launchctl kickstart -k system/terroir`. `terroir doctor` then says how many Projects are enforced.
`--shadow-project <root>` puts it back in shadow, `--default-project <root>` lets it follow the global
mode again. Which mode a call gets: `docs/usage.md`, "Shadow and enforce".

### Folders of scripts sessions run

A script a command runs is read before it runs, and one the service cannot read is refused
(decision log, 2026-12-09). Sessions often write a script to a scratch folder outside the Project,
then run it: give the service read on those folders, without making them Projects. On Windows,
Claude Code's scratchpads are under `%TEMP%\claude`, and the desktop app keeps side-session notes
under `%LOCALAPPDATA%\Claude-Data\<install>\side-session-notes`:

```
terroir service script read > terroir-read.ps1
.\terroir-read.ps1 -Path "$env:TEMP\claude"
```

(`terroir service script read --os linux > terroir-read.sh`, then
`sudo sh terroir-read.sh --path <folder>`, on Linux and macOS.) Nothing is registered and the
service keeps running; `-Remove` (`--remove`) takes the access away. Run it from your own account,
elevated: `$env:TEMP` then names your temporary folder, not an administrator's.

## Turn the plugin on

The hooks come from the core plugin, served by this repository as the local marketplace `terroir`.
Once per machine, from a clone of the repository:

```
claude plugin marketplace add ./
```

Keep the clone where it is: Claude Code reads the plugin from that folder each time.

Then, from each Project root:

```
claude plugin install terroir-core@terroir --scope project
```

Registering a Project, its `.agentic/` folder and what the guard then does: `docs/usage.md`.

## How the hooks reach the service

The plugin's hook (`hooks/send.sh`, run by Git Bash on Windows) picks one transport:

1. **the socket**, when `TERROIR_SOCKET` is set or a service install is present (its
   `service.json` exists): `TERROIR_SOCKET`, else the socket of the table above;
2. otherwise **TCP** on `127.0.0.1:${TERROIR_PORT:-27613}` (the container install);
3. a socket it picked is **never retried over TCP**, even when its file is gone, so a program
   listening on the port cannot answer for a stopped service;
4. any failure exits 2, and Claude Code refuses the call (fail closed).

The CLI follows the same rule. On a service install neither the hook nor the CLI ever uses TCP.
The kill switch is the exception: on a service install `kill`, `revoke`, `status` (and `control`)
and an elevated `doctor` talk to the install's own socket, the one of the table above, whatever
`TERROIR_SOCKET` or `TERROIR_SERVICE_CONFIG` say, and print a note when `TERROIR_SOCKET` names another.
A session can set those variables; it must not be able to take a kill on a listener of its own.

**Changing the socket.** Set `socket` in `service.json` (elevated, then restart the service), and
`TERROIR_SOCKET` to the same path in the `env` of Claude Code's settings, so the hooks follow. A
socket path is limited by the OS to **104 bytes on macOS and 108 elsewhere**, counted in UTF-8
with the terminating NUL (so at most 103 or 107 bytes of path, fewer characters when the path
holds non-ASCII ones); the service refuses a longer one.

**Changing the port.** Only the container install uses TCP today; a service install listens on its
socket only (`port` in `service.json` waits for the control tower). For the container, set
`TERROIR_PORT` in `.env` (compose publishes `127.0.0.1:${TERROIR_PORT}`) and the same value in the `env`
of Claude Code's settings, so the hooks follow. On Windows, `terroir doctor` checks that the port is
outside the ranges Hyper-V and WSL reserve.

A change to Claude Code's settings is asked by the guard (`core.self-protection`), like any change
to what decides it.

## Move from the container to the service

The data of a container install can come along. Do steps 1 to 3 in one sitting: between the first
and the last, the hooks fail closed.

From a container of before v0.4.0 (named `apdlc`), first close every Claude Code session until step 3 is
done, and remove the `APDLC_*` variables (step 2 of "Move from apdlc to terroir" below): `terroir` refuses to
run while one is set.

1. Stop the container: `docker compose down` in the repository folder. Until the service runs,
   the hooks fail closed. Stop a container from before v0.4.0 before you update the repository folder:
   the new `compose.yaml` no longer knows it.
2. Install the service with `-Import <container data root>` (`--import` on Linux and macOS): the
   folder `.env` names as `TERROIR_DATA_HOST` (`APDLC_DATA_HOST` before v0.4.0).
3. Grant each Project, bring the plugin up to date, and run `terroir doctor`. For `terroir-core`: pull the
   repository, then `claude plugin marketplace update terroir`. An `apdlc-core` plugin is replaced:
   follow step 4 of "Move from apdlc to terroir" below, which says when to update the repository folder.
   A Project that calls the service with hand-written `curl` hooks in its `.claude/settings.json` gets the
   plugin instead (`claude plugin install terroir-core@terroir --scope project`, then remove those hooks).
4. Register each secret again with `terroir secret set NAME` (elevated), and check the kill switch
   with `terroir control` (elevated): the import copies neither the secret store nor a kill that was
   recorded beside `control.json` while another program held that file.

The hook posts to the socket as soon as the service is installed, and nothing answers there before
the service runs. Keep `mode` at `shadow` in `service.json` after a switch, and read the new version's
verdicts with `terroir compare --since <switch date>` before enforcing (decision log, 2026-11-29).

## Move from apdlc to terroir

Up to v0.3.x the program and its service were named `apdlc`. `terroir service script migrate` prints a
script that moves such a service install to `terroir`: it stops `apdlc`, copies its data root and
checks the copy, installs `terroir` with the same settings, Projects and users, starts it, and
removes `apdlc` once `terroir` has passed its checks. Every hook call is blocked in between. A
container has its own steps, at the end of this section.

**Before you start:**

- **Do not update, move or delete the clone that your `apdlc` marketplace points at** before step 4 tells
  you to (`claude plugin marketplace list` shows its folder). Claude Code reads the old plugin from that
  folder each time. Once the folder holds this version, the old hook is gone: sessions run with no guard,
  and nothing says so.
- With a custom `socket` in `service.json`, make sure its folder is not one of `apdlc`'s, which go
  away, and that the new service account may create a file there. The script keeps the socket.
- Run every `claude` command below in a terminal of your own, not in a Claude Code session.

**1. Download, check the binary, check the Projects.** Put the `terroir` binary and its `SHA256SUMS` into
one folder. You run the binary before any script has checked it, so compare its hash yourself. On
Windows, in that folder, the two values must be the same:

```
(Get-FileHash .\terroir-<version>-win-x64.exe).Hash
Select-String win-x64 .\SHA256SUMS
```

On Linux: `sha256sum --check --ignore-missing SHA256SUMS`, then `chmod +x` on the binary. On macOS:
`shasum -a 256 --check --ignore-missing SHA256SUMS`, then `chmod +x`.

Then check the Projects, before anything changes. From v0.4.0 on, a `restricted_actions` name outside the
vocabulary, or an `autonomy-policy.json` or `client.json` that cannot be read, refuses every changing
call in that Project. No released `apdlc` version reports it. The `doctor` of the new binary does, when it
reads the old service's list of Projects. It refuses to run while a variable `APDLC_*` is set, so the first
line clears them, for this window only. On Windows, in a PowerShell window that you close afterwards:

```
Get-ChildItem Env:APDLC_* | Remove-Item
$env:TERROIR_SERVICE_CONFIG = "$env:ProgramData\apdlc\config\service.json"
.\terroir-<version>-win-x64.exe doctor
Remove-Item Env:TERROIR_SERVICE_CONFIG
```

On Linux: `TERROIR_SERVICE_CONFIG=/etc/apdlc/service.json ./terroir-<version>-linux-<arch> doctor` (on macOS
the file is `/Library/Application Support/apdlc/config/service.json`). If it names a variable `APDLC_*`, put
`env -u <that variable>` in front of the line, once for each one.

Read the `projects` lines only. The other errors are expected: `terroir` is not installed yet. A line about
one Project ends with its place in the `projects` list of that `service.json` (an elevated `doctor` prints
its folder instead). Fix each ERROR in the Project's `.agentic/` folder, and run `doctor` again until
none is left. The names allowed are in `templates/.agentic/autonomy-policy.json` of the new version: read it
on the repository's page, since your clone must stay as it is for now. If the line says `not checked`, run
`doctor` elevated.

**2. Remove the `APDLC_*` variables for good.** Every user removes them from their own shell profile, from
their user variables and from the `env` of their Claude Code settings; an administrator removes the
machine ones. Then sign out and in again: programs that are open keep what was set. The migrate script
refuses when it finds one, and names it without its value, but it cannot see every place a user sets
variables. On Linux and macOS it only warns about Claude Code settings that name one, as it cannot tell
their `env` from a permission rule.

Whoever had `APDLC_SOCKET` sets `TERROIR_SOCKET` to the same path instead. Their sessions are blocked from here
until step 4 is done: the old hook now calls the default socket, where nothing answers.

**3. Close every Claude Code session, then migrate.** Leave them closed until the end of step 4: an open
session keeps the old hook. Save the script and read it. On Windows:

```
.\terroir-<version>-win-x64.exe service script migrate > terroir-migrate.ps1
```

On Linux and macOS:

```
./terroir-<version>-<os>-<arch> service script migrate > terroir-migrate.sh
```

Then run it elevated. It checks the sums again. On Windows, from an elevated PowerShell in that folder:

```
.\terroir-migrate.ps1 -Binary .\terroir-<version>-win-x64.exe -Sums .\SHA256SUMS
```

If the execution policy refuses a saved script:
`powershell -ExecutionPolicy Bypass -File .\terroir-migrate.ps1 -Binary ... -Sums ...`.

On Linux and macOS:

```
sudo sh terroir-migrate.sh --binary <file> --sums <SHA256SUMS>
```

The macOS script has not been run on a real machine yet, only its functions in tests. Take a backup
first there.

**4. Replace the plugin right away.** Until you do, the hook of `apdlc-core` finds no service and blocks
every call. **Between the uninstall and the install below, no hook guards the Project:** open no session
before the last command of this step says so.

From each Project root:

```
claude plugin uninstall apdlc-core --scope project
```

If it answers that the plugin is not installed in that scope, it was installed at another one (`local` or
`user`). `doctor` names the scope for each settings file that still enables `apdlc-core`: use it here and in
the install below. Run it from the download folder, as in step 1 but without the variable.

Then once, from anywhere:

```
claude plugin marketplace remove apdlc
```

Only now update your clone of the repository to this version. Then, from the clone:

```
claude plugin marketplace add ./
```

The order matters. While the folder is still registered as `apdlc`, the `add` answers that it is already on
disk and adds nothing. The `./` is needed too: Claude Code refuses a plain `.`.

Then, from each Project root again:

```
claude plugin install terroir-core@terroir --scope project
claude plugin list
```

Open sessions in a Project again once the list shows `terroir-core@terroir` enabled there.

**5. Open the other folders again.** A folder that you opened with the `read` script (scratchpads,
side-session notes) is recorded nowhere, so the migration cannot carry it over. Run the `read` script
of `terroir` on each one (`terroir service script read`). Do the same for a folder that the migration
warned it could not give access to. On Windows, a terminal knows the command `terroir` once you have
signed in again; until then, call the downloaded binary by its path.

**6. Register the secrets that were only variables.** The secret store comes along with the data. A secret
that was only a User-scope environment variable is watched no more: register it with
`terroir secret set NAME` (elevated).

**7. Check it.** Run `terroir doctor` twice, elevated and not elevated. It also names an `apdlc-core` plugin
that is still enabled somewhere.

**What it refuses.** It checks everything it can before the stop, and a refusal there changes nothing:

- a binary that does not match its sums, or a shell that is not elevated;
- no installed and running `apdlc` service, or a `terroir` install that this script did not make;
- a folder or file of either install that somebody other than an administrator could have changed: the
  script runs elevated and must not act on what a session prepared;
- a variable `APDLC_*` that is still set, since `terroir` would not read it and the setting would be
  lost without a word;
- settings that `terroir` would not start with, such as an unknown pack;
- on Windows, a user of the service whose domain does not answer: run it again when it does.

**After a failure.** The script starts `apdlc` again, with its own data, and takes `terroir` away. It
ends with a line that begins with `state of the machine`: which service runs, and how far the
migration got. Then:

- run the script again, with the same parameters. It goes on from where it stopped, or goes back and
  starts over. This holds after Ctrl+C, a closed window or a power cut too;
- a Project or transcripts folder whose access list cannot be changed does not stop the migration. The
  script names it, with the command to type;
- if it says `NO SERVICE IS RUNNING`, every hook call is blocked. Run it again, or start `apdlc` by
  hand with the command it prints.

**Where the old data stays.** The data root of `apdlc` is renamed `apdlc.migrated-<stamp>`, next to
where it was, and only administrators can read it. The script never deletes it; do so yourself when
you no longer need it. When a run went back after `terroir` may have started, what `terroir`
recorded is kept in the same way as `terroir.rolled-back-<stamp>`.

**A container install** has no script. In your clone of the repository:

1. Close every Claude Code session, and leave them closed until the last step: from step 3 on, no hook
   guards the Projects.
2. Stop the old container with `docker compose down`, before you update the clone: the new
   `compose.yaml` no longer knows it.
3. Uninstall the old plugin from each Project and remove the marketplace `apdlc`: the first two commands
   of "Replace the plugin right away" above.
4. Update the clone, and rename the variables of `.env`: `APDLC_<X>` becomes `TERROIR_<X>`, with the
   same value (`.env.example` lists them). The data folder may stay where it is: only the name of the
   variable that points at it changes, `TERROIR_DATA_HOST`.
5. Check the `restricted_actions` of each Project yourself against
   `templates/.agentic/autonomy-policy.json`: `doctor` reads the Projects of a service install only.
6. Rename or remove the `APDLC_*` variables everywhere else, as in step 2 above, the `env` of Claude Code's
   settings included.
7. `docker compose up -d --build`, then `docker compose exec terroir terroir doctor`.
8. Add the marketplace and install the new plugin: the rest of "Replace the plugin right away" above.

## Upgrade

From one `terroir` version to a newer one. An installed `apdlc` moves with the migrate script above
instead.

Download the new binary and its `SHA256SUMS` into one folder. Write the upgrade script with that new
binary, not the installed `terroir`: each version prints its own script, and an older one does not
know what the new version needs. Then (Windows, elevated, in that folder):

```
.\terroir-<version>-win-x64.exe service script upgrade > terroir-upgrade.ps1
.\terroir-upgrade.ps1 -Binary .\terroir-<version>-win-x64.exe -Sums .\SHA256SUMS
```

On Linux and macOS, `chmod +x` the new binary, write the script with it
(`./terroir-<version>-<os>-<arch> service script upgrade > terroir-upgrade.sh`), then
`sudo sh terroir-upgrade.sh --binary <file> --sums <SHA256SUMS>`.

The script checks the hash, stops the service, keeps the running binary as the previous one
(`terroir.previous.exe` on Windows, `terroir.previous` elsewhere), puts the new one in place, starts the
service and checks that `/health` reports the new version. If anything fails, the previous binary
is put back and started. It also sets the nonce folder right, and on Linux rewrites the systemd unit
(the service must be able to write that folder) and reloads systemd before the restart. After an
upgrade, run `terroir doctor` elevated and unelevated (step 4 of the install).

## Roll back

```
terroir service script rollback > terroir-rollback.ps1
.\terroir-rollback.ps1
```

(`sudo sh terroir-rollback.sh` on Linux and macOS.) It swaps the running binary and the previous one,
starts the service and checks `/health`; on failure the binaries go back as they were. Rolling back
twice returns to where you started.

**Before going back to v0.4.0, take the modes of single Projects out of `service.json`.** v0.4.0 does not
know `projectModes` and does not start with it; the rollback then fails and puts the binaries back. For
each root under `projectModes`, elevated:

```
terroir service config --file "$env:ProgramData\terroir\config\service.json" --default-project "D:\work\example"
```

On Linux and macOS:

```
sudo terroir service config --file /etc/terroir/service.json --default-project /home/someone/example
sudo terroir service config --file "/Library/Application Support/terroir/config/service.json" --default-project /Users/someone/example
```

The field goes with its last entry. Every Project then has the global mode, so check `mode` first. A
`service.json` that never gave a Project its own mode needs nothing.

## Uninstall

`terroir uninstall-hint` prints the steps for the install present. For the service:

1. Turn the plugin off: `claude plugin uninstall terroir-core --scope project` from each Project root (or
   the scope it was installed at), then once `claude plugin marketplace remove terroir`.
2. Take a backup if you may want the data (elevated: `terroir backup --to <folder>`).
3. Print and run the uninstall script:

   ```
   terroir service script uninstall > terroir-uninstall.ps1
   .\terroir-uninstall.ps1
   ```

   (`sudo sh terroir-uninstall.sh` on Linux and macOS.)

The script stops and unregisters the service, removes the binary, the configuration and the socket
folder, takes the binary off the PATH, and removes the service's access to the transcripts. **The
data root stays**, and the script says where; add `-RemoveData` (`--remove-data`) to delete it too
(on Linux and macOS this also removes the account and the clients group). Granted Project folders
keep their entry for the service account, and the script says how to remove it. On Windows, run the
revoke script for each Project before the uninstall: it cannot name the account afterwards.

## The container install, for development

The container runs the same binary on TCP. It is the development loop for `terroir` itself
(`docs/development.md`), and the future runtime of background sandboxes.

1. Copy `.env.example` to `.env` and set the host paths: the data root, the folder holding your
   Projects, Claude Code's transcripts, the backup folder, and the path map between host and
   container paths.
2. Start it and check it:

   ```
   docker compose up -d --build
   curl http://127.0.0.1:27613/health
   docker compose exec terroir terroir doctor
   ```

3. Add the marketplace and turn the plugin on per Project, as above. With no service install
   present, the hook uses TCP on `TERROIR_PORT` (default 27613).

The CLI runs inside the container: `docker compose exec terroir terroir <command>`. To remove it:
`docker compose down`, optionally `docker image rm terroir/terroir:<version>`; the data root
stays on the host.
