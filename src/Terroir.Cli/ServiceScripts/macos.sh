#### header
#!/bin/sh
# terroir {{version}}: service script {{action}} for macOS (launchd, POSIX sh).
# macOS is untested: written to the same plan as the Linux script, never run on a Mac (no Mac or
# hosted macOS job yet).
# Printed by `terroir service script {{action}} --os macos`. It holds no value of the machine that
# printed it: every machine value comes from its options.
# Save it, read it, then run it as root:
{{usage}}
#### common
set -eu
umask 022

# The install layout (design, section 1 and 2a).
layout_account=_terroir
layout_clients=_terroir-clients
layout_binary_dir=/usr/local/libexec/terroir
layout_binary=/usr/local/libexec/terroir/terroir
layout_previous=/usr/local/libexec/terroir/terroir.previous
layout_root="/Library/Application Support/terroir"
layout_config_dir="/Library/Application Support/terroir/config"
layout_nonce_dir="/Library/Application Support/terroir/config/nonce"
layout_config="/Library/Application Support/terroir/config/service.json"
layout_transcripts_record="/Library/Application Support/terroir/config/transcripts.path"
layout_data="/Library/Application Support/terroir/data"
layout_run=/var/run/terroir
layout_socket=/var/run/terroir/terroir.sock
layout_logs=/Library/Logs/terroir
layout_plist=/Library/LaunchDaemons/terroir.plist
layout_rundir_plist=/Library/LaunchDaemons/terroir.rundir.plist
layout_link=/usr/local/bin/terroir

die() {
  echo "terroir: $*" >&2
  exit 1
}

say() {
  echo "terroir: $*"
}

require_root() {
  [ "$(id -u)" -eq 0 ] || die "run this script as root (sudo sh <script> ...)"
}

require_installed() {
  [ -f "$layout_plist" ] && [ -x "$layout_binary" ] || die "terroir is not installed (run the install script first)"
}

require_file() {
  [ -f "$1" ] || die "$2 not found: $1"
}

# Compares a file's SHA-256 with its line in SHA256SUMS (found by the file name, by default the
# file's own). No line, or another hash, stops the script. The hash catches a corrupt or swapped
# download; it is no proof of origin (no signature, no attestation for this repository).
verify_sha256() {
  vs_file=$1
  vs_sums=$2
  vs_name=${3:-$(basename "$1")}
  vs_expected=$(awk -v name="$vs_name" '{ sub(/\r$/, ""); n = substr($0, 67) } length($1) == 64 && n == name { print tolower($1) }' "$vs_sums" | tail -n 1)
  [ -n "$vs_expected" ] || die "no line for $vs_name in $vs_sums"
  vs_actual=$(shasum -a 256 "$vs_file" | cut -d ' ' -f 1)
  [ "$vs_actual" = "$vs_expected" ] || die "SHA-256 mismatch for $vs_file (expected $vs_expected, got $vs_actual)"
  say "the SHA-256 of $vs_name matches $vs_sums"
}

# service.json is replaced by a rename on every write (atomic), so the file takes the owner and
# mode of the temp file; they are put back after every write: root writes, everyone reads.
protect_config() {
  chown root:wheel "$layout_config"
  chmod 0644 "$layout_config"
}

binary_version() {
  "$1" version | sed -n 's/^terroir //p'
}

# Waits for the service to answer /health on its socket; prints the version it reports.
wait_health() {
  wh_try=0
  while [ "$wh_try" -lt 30 ]; do
    if wh_answer=$(curl -sSf --max-time 3 --unix-socket "$layout_socket" http://terroir/health 2>/dev/null); then
      printf '%s\n' "$wh_answer" | sed -n 's/.*"version":"\([^"]*\)".*/\1/p'
      return 0
    fi
    wh_try=$((wh_try + 1))
    sleep 1
  done
  return 1
}

service_start() {
  launchctl bootstrap system "$layout_plist"
}

service_stop() {
  launchctl bootout system/terroir 2>/dev/null || true
}

restart_if_running() {
  # The service reads its Projects at start.
  if launchctl print system/terroir >/dev/null 2>&1; then
    launchctl kickstart -k system/terroir
    wait_health >/dev/null || die "no answer from /health on $layout_socket after the restart"
  fi
}

# The nonce door's folder (design, slice (c) 2): only an elevated process can write in it, and only
# the service's own user (and root) can list or read it, so a session cannot see a nonce's name, let
# alone send the call first. Owned by the service user, group wheel, mode 0700: no group and no other
# access at all, and never the clients group (every client user is a member). The door refuses
# anything else. Install creates it; upgrade creates or corrects it. A link in its place is refused.
# A folder that is already exactly right is left alone. Otherwise a new one is made beside it with
# mode 0700 from its first moment (mkdir -m), given to the service user, and renamed into place; a
# wrong one is first renamed aside and deleted after, so nothing a session held open stays usable.
nonce_dir_right() {
  [ -d "$layout_nonce_dir" ] && [ ! -L "$layout_nonce_dir" ] || return 1
  [ "$(stat -f %Su:%Sg:%Lp "$layout_nonce_dir")" = "$layout_account:wheel:700" ]
}

ensure_nonce_dir() {
  [ ! -L "$layout_nonce_dir" ] || die "$layout_nonce_dir is a link; remove it and run this again"
  if nonce_dir_right; then
    return 0
  fi
  nd_new="$layout_nonce_dir.new.$$"
  nd_old="$layout_nonce_dir.old.$$"
  rm -rf "$nd_new" "$nd_old"
  mkdir -m 0700 "$nd_new"
  chown "$layout_account":wheel "$nd_new"
  chmod 0700 "$nd_new"
  if [ -e "$layout_nonce_dir" ]; then
    mv "$layout_nonce_dir" "$nd_old"
  fi
  mv "$nd_new" "$layout_nonce_dir"
  rm -rf "$nd_old"
}

# Succeeds when the running service, as itself, can list folder $1: its own /access check, asked over
# the nonce door (terroir door access.check, run elevated like this script). Fails when the service is
# not running or the door does not open, so the caller then grants.
service_reads() {
  launchctl print system/terroir >/dev/null 2>&1 || return 1
  sr_answer=$("$layout_binary" door access.check --path "$1" 2>/dev/null) || return 1
  # Only an answer about this folder counts: a service older than ?path= answers with its
  # registered Projects instead, and the caller then grants.
  printf '%s' "$sr_answer" | grep -q '"kind":"path"[^}]*"readable":true'
}

# Puts $1 in place of the running binary, which becomes the previous one, and checks that /health
# then reports $2. On failure the binaries go back as they were (the incoming one is deleted, or
# kept as the previous one when $3 is "keep") and the script stops.
switch_binary() {
  sb_incoming=$1
  sb_expected=$2
  sb_keep=${3:-}
  sb_version=
  sb_moved=0
  # Every step, the stop and both moves included, is in the guarded chain: whatever fails, the
  # restore below puts back what was moved and starts the service again (a stopped service blocks
  # every hook).
  if service_stop && mv -f "$layout_binary" "$layout_previous" && sb_moved=1 && mv -f "$sb_incoming" "$layout_binary" && sb_moved=2 && service_start && sb_version=$(wait_health) && [ "$sb_version" = "$sb_expected" ]; then
    say "the service runs $sb_version"
    return 0
  fi
  echo "terroir: the switch failed (/health: '${sb_version:-no answer}', expected $sb_expected); putting the previous binary back" >&2
  service_stop
  if [ "$sb_moved" -ge 2 ]; then
    mv -f "$layout_binary" "$sb_incoming" || true
  fi
  if [ "$sb_moved" -ge 1 ]; then
    mv -f "$layout_previous" "$layout_binary" || true
  fi
  if [ -e "$sb_incoming" ]; then
    if [ "$sb_keep" = keep ]; then
      mv -f "$sb_incoming" "$layout_previous" || true
    else
      rm -f "$sb_incoming"
    fi
  fi
  service_start || true
  die "the switch failed; the binary that ran before is back (see: $layout_logs/terroir.log)"
}

project_root() {
  [ -d "$1" ] || die "$1 is not a folder"
  (cd "$1" && pwd -P)
}

# Read-only access for the service to a folder (a Project root, the transcripts): search (traverse,
# not list) on each folder above it, read on it, with entries its folders pass down so files
# created later stay readable.
grant_read() {
  gr_dir=$(dirname "$1")
  while [ "$gr_dir" != / ]; do
    chmod -a "user:$layout_account allow search" "$gr_dir" 2>/dev/null || true
    chmod +a "user:$layout_account allow search" "$gr_dir"
    gr_dir=$(dirname "$gr_dir")
  done
  find "$1" -type d -exec chmod +a "user:$layout_account allow list,search,readattr,readextattr,readsecurity,file_inherit,directory_inherit" {} +
  find "$1" -type f -exec chmod +a "user:$layout_account allow read,readattr,readextattr,readsecurity" {} +
}

# Removes the service's entries on a folder; search entries on the folders above stay (another
# granted folder may need them).
remove_read() {
  find "$1" -type d -exec chmod -a "user:$layout_account allow list,search,readattr,readextattr,readsecurity,file_inherit,directory_inherit" {} + 2>/dev/null || true
  find "$1" -type f -exec chmod -a "user:$layout_account allow read,readattr,readextattr,readsecurity" {} + 2>/dev/null || true
}

# The first id from 300 to 499 that no record of the kind ($1: /Users or /Groups, $2: its id
# attribute) uses; nothing when there is none.
free_id() {
  fi_used=$(dscl . -list "$1" "$2" | awk '{ print $2 }')
  fi_id=300
  while [ "$fi_id" -lt 500 ]; do
    if ! printf '%s\n' "$fi_used" | grep -qx "$fi_id"; then
      echo "$fi_id"
      return 0
    fi
    fi_id=$((fi_id + 1))
  done
}

ensure_group() {
  if ! dscl . -read "/Groups/$1" >/dev/null 2>&1; then
    eg_id=$(free_id /Groups PrimaryGroupID)
    [ -n "$eg_id" ] || die "no free group id below 500"
    dscl . -create "/Groups/$1"
    dscl . -create "/Groups/$1" PrimaryGroupID "$eg_id"
    dscl . -create "/Groups/$1" RealName "$2"
  fi
}

#### install
# Usage:
#   sudo sh terroir-install.sh --binary <terroir-<version>-osx-<arch>> --sums <SHA256SUMS> [--import <old data root>] [--user <account>] [--transcripts <folder>]
# Installs terroir as the launchd daemon terroir, run by the system user _terroir. --user names the
# account whose sessions may connect to the socket, by joining the group _terroir-clients (by default
# the account that ran sudo). --import copies audit, claims and control state from an earlier data
# root. --transcripts names Claude Code's transcripts folder the service may read (by default
# .claude/projects in that account's home folder).
terroir_install() {
  binary=
  sums=
  import=
  transcripts=
  user=${SUDO_USER:-}
  while [ "$#" -gt 0 ]; do
    case "$1" in
      --binary) [ "$#" -ge 2 ] || die "--binary needs a value"; binary=$2; shift 2 ;;
      --sums) [ "$#" -ge 2 ] || die "--sums needs a value"; sums=$2; shift 2 ;;
      --import) [ "$#" -ge 2 ] || die "--import needs a value"; import=$2; shift 2 ;;
      --user) [ "$#" -ge 2 ] || die "--user needs a value"; user=$2; shift 2 ;;
      --transcripts) [ "$#" -ge 2 ] || die "--transcripts needs a value"; transcripts=$2; shift 2 ;;
      *) die "unexpected argument $1" ;;
    esac
  done
  [ -n "$binary" ] && [ -n "$sums" ] || die "install needs --binary <path> and --sums <path>"
  require_root
  require_file "$binary" "the binary"
  require_file "$sums" "the SHA256SUMS file"
  [ ! -e "$layout_plist" ] || die "terroir is installed already; run the upgrade script, or the uninstall script first"
  [ -n "$user" ] || die "name the account whose sessions may connect with --user <account>"
  id "$user" >/dev/null 2>&1 || die "no account named $user"
  if [ -z "$transcripts" ]; then
    user_home=$(dscl . -read "/Users/$user" NFSHomeDirectory 2>/dev/null | sed -n 's/^NFSHomeDirectory: //p')
    if [ -n "$user_home" ]; then
      transcripts=$user_home/.claude/projects
    fi
  fi
  if [ -n "$import" ]; then
    [ -d "$import" ] || die "$import is not a folder"
    if [ -d "$layout_data" ] && [ -n "$(ls -A "$layout_data")" ]; then
      die "$layout_data is not empty; import only into a new install"
    fi
  fi

  verify_sha256 "$binary" "$sums"

  # The account (hidden, no shell) with its own group, and the group whose members may connect to
  # the socket.
  ensure_group "$layout_account" "terroir service"
  ensure_group "$layout_clients" "terroir clients"
  if ! dscl . -read "/Users/$layout_account" >/dev/null 2>&1; then
    account_id=$(free_id /Users UniqueID)
    [ -n "$account_id" ] || die "no free user id below 500"
    dscl . -create "/Users/$layout_account"
    dscl . -create "/Users/$layout_account" UniqueID "$account_id"
    dscl . -create "/Users/$layout_account" PrimaryGroupID "$(dscl . -read "/Groups/$layout_account" PrimaryGroupID | awk '{ print $2 }')"
    dscl . -create "/Users/$layout_account" UserShell /usr/bin/false
    dscl . -create "/Users/$layout_account" NFSHomeDirectory /var/empty
    dscl . -create "/Users/$layout_account" RealName "terroir service"
    dscl . -create "/Users/$layout_account" IsHidden 1
  fi
  dseditgroup -o edit -a "$user" -t user "$layout_clients"
  say "$user joins $layout_clients (it applies to sessions started after the next sign-in)"

  # Access (design, section 1): binary and configuration written by root, read by everyone; the data
  # root for the service only; the socket folder for the service and the clients group.
  install -d -o root -g wheel -m 0755 "$layout_binary_dir" "$layout_root" "$layout_config_dir"
  chown root:wheel "$layout_binary_dir" "$layout_root" "$layout_config_dir"
  chmod 0755 "$layout_binary_dir" "$layout_root" "$layout_config_dir"
  ensure_nonce_dir

  # Claude Code's transcripts (for usage import, a later step): read only, and nothing else of the
  # user's home folder beyond passing through it. The granted folder is recorded for uninstall.
  if [ -z "$transcripts" ]; then
    say "no home folder found for $user; transcripts not granted (usage import comes in a later version)"
  elif [ ! -d "$transcripts" ]; then
    say "$transcripts does not exist; transcripts not granted (usage import comes in a later version)"
  else
    transcripts=$(cd "$transcripts" && pwd -P)
    grant_read "$transcripts"
    printf '%s\n' "$transcripts" > "$layout_transcripts_record"
    chown root:wheel "$layout_transcripts_record"
    chmod 0644 "$layout_transcripts_record"
    say "the service may read the transcripts in $transcripts (read only)"
  fi
  # Copied next to its place, checked again there (the source could change after the check).
  cp "$binary" "$layout_binary.new"
  verify_sha256 "$layout_binary.new" "$sums" "$(basename "$binary")"
  chown root:wheel "$layout_binary.new"
  chmod 0755 "$layout_binary.new"
  mv -f "$layout_binary.new" "$layout_binary"

  install -d -o "$layout_account" -g "$layout_account" -m 0700 "$layout_data"
  if [ -n "$import" ]; then
    for item in audit claims control.json control-log.jsonl; do
      if [ -e "$import/$item" ]; then
        cp -R "$import/$item" "$layout_data/"
        say "imported $item"
      fi
    done
  else
    say "the service starts with an empty data root (no --import)"
  fi
  chown -R "$layout_account:$layout_account" "$layout_data"
  chmod -R u+rwX,go-rwx "$layout_data"

  if [ ! -e "$layout_config" ]; then
    cat > "$layout_config" <<'EOF'
{
  "port": 27613,
  "mode": "shadow",
  "packs": [],
  "projects": []
}
EOF
    say "wrote $layout_config (mode shadow, no Project yet)"
  fi
  protect_config

  install -d -o "$layout_account" -g wheel -m 0755 "$layout_logs"
  install -d -o "$layout_account" -g "$layout_clients" -m 0750 "$layout_run"

  # /var/run is emptied at each boot: a small daemon run as root makes the socket folder again
  # (owner _terroir, group _terroir-clients, mode 0750) before the service needs it; until it exists
  # the service fails to start and launchd tries again.
  cat > "$layout_rundir_plist" <<'EOF'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>Label</key>
  <string>terroir.rundir</string>
  <key>ProgramArguments</key>
  <array>
    <string>/usr/bin/install</string>
    <string>-d</string>
    <string>-o</string>
    <string>_terroir</string>
    <string>-g</string>
    <string>_terroir-clients</string>
    <string>-m</string>
    <string>0750</string>
    <string>/var/run/terroir</string>
  </array>
  <key>RunAtLoad</key>
  <true/>
</dict>
</plist>
EOF

  # Group _terroir-clients and umask 007 (Umask is a decimal integer: 7) make the socket group
  # _terroir-clients, mode 0660 in effect; the logs go to a file, not the unified log.
  cat > "$layout_plist" <<'EOF'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>Label</key>
  <string>terroir</string>
  <key>ProgramArguments</key>
  <array>
    <string>/usr/local/libexec/terroir/terroir</string>
    <string>serve</string>
    <string>--service</string>
  </array>
  <key>UserName</key>
  <string>_terroir</string>
  <key>GroupName</key>
  <string>_terroir-clients</string>
  <key>Umask</key>
  <integer>7</integer>
  <key>RunAtLoad</key>
  <true/>
  <key>KeepAlive</key>
  <dict>
    <key>SuccessfulExit</key>
    <false/>
  </dict>
  <key>ThrottleInterval</key>
  <integer>10</integer>
  <key>StandardOutPath</key>
  <string>/Library/Logs/terroir/terroir.log</string>
  <key>StandardErrorPath</key>
  <string>/Library/Logs/terroir/terroir.log</string>
</dict>
</plist>
EOF
  chown root:wheel "$layout_plist" "$layout_rundir_plist"
  chmod 0644 "$layout_plist" "$layout_rundir_plist"

  install -d -m 0755 "$(dirname "$layout_link")"
  ln -sfn "$layout_binary" "$layout_link"
  say "linked $layout_link to $layout_binary"

  launchctl bootstrap system "$layout_rundir_plist"
  service_start
  version=$(wait_health) || die "no answer from /health on $layout_socket (see: $layout_logs/terroir.log)"
  say "the service runs $version on $layout_socket"
  say "next, give it each Project with the grant script"
  "$layout_binary" doctor || say "doctor found something to look at (above)"
}

#### grant
# Usage:
#   sudo sh terroir-grant.sh --path <Project root> [--force]
# Gives the service search (traverse, not list) on each folder above a Project root and read on the
# root, with entries its folders pass down so files created later stay readable; then registers the
# Project in service.json and restarts the service. A Project under Documents, Desktop or Downloads
# also needs Full Disk Access for the service (System Settings, Privacy and Security). When the
# running service already reads the root through the folder's own permissions, no entry is added:
# the walk takes minutes on a large tree. --force adds them anyway.
terroir_grant() {
  path=
  force=
  while [ "$#" -gt 0 ]; do
    case "$1" in
      --path) [ "$#" -ge 2 ] || die "--path needs a value"; path=$2; shift 2 ;;
      --force) force=1; shift ;;
      *) die "unexpected argument $1" ;;
    esac
  done
  [ -n "$path" ] || die "grant needs --path <Project root>"
  require_root
  require_installed
  root=$(project_root "$path")
  if [ -z "$force" ] && service_reads "$root"; then
    say "the service already reads $root through the folder's own permissions; no entry added (--force adds them)"
  else
    say "giving the service read on $root and everything under it (a large tree takes minutes)"
    grant_read "$root"
    say "the service may read $root (and pass through the folders above it)"
  fi
  say "a Project under Documents, Desktop or Downloads also needs Full Disk Access for $layout_binary (doctor checks it)"
  "$layout_binary" service config --file "$layout_config" --add-project "$root"
  protect_config
  restart_if_running
}

#### revoke
# Usage:
#   sudo sh terroir-revoke.sh --path <Project root>
# Unregisters a Project from service.json, removes the service's entries on it, and restarts the
# service. Search entries on the folders above stay (another Project may need them).
terroir_revoke() {
  path=
  while [ "$#" -gt 0 ]; do
    case "$1" in
      --path) [ "$#" -ge 2 ] || die "--path needs a value"; path=$2; shift 2 ;;
      *) die "unexpected argument $1" ;;
    esac
  done
  [ -n "$path" ] || die "revoke needs --path <Project root>"
  require_root
  require_installed
  root=$path
  if [ -d "$path" ]; then
    root=$(project_root "$path")
  fi
  "$layout_binary" service config --file "$layout_config" --remove-project "$root"
  protect_config
  if [ -d "$root" ]; then
    remove_read "$root"
    say "the service may no longer read $root; entries on the folders above stay (remove one with: chmod -a \"user:$layout_account allow search\" <folder>)"
  fi
  restart_if_running
}

#### read
# Usage:
#   sudo sh terroir-read.sh --path <folder> [--remove]
# Gives the service read access to a folder that is not a Project but holds scripts that sessions
# run: Claude Code's scratchpads or the desktop app's side-session notes. A script a command runs is
# read before it runs, and one the service cannot read is refused. Nothing is registered and the
# service keeps running. --remove takes the access away.
terroir_read() {
  path=
  remove=
  while [ "$#" -gt 0 ]; do
    case "$1" in
      --path) [ "$#" -ge 2 ] || die "--path needs a value"; path=$2; shift 2 ;;
      --remove) remove=1; shift ;;
      *) die "unexpected argument $1" ;;
    esac
  done
  [ -n "$path" ] || die "read needs --path <folder>"
  require_root
  require_installed
  [ -d "$path" ] || die "$path is not a folder"
  folder=$(cd "$path" && pwd -P)
  if [ -n "$remove" ]; then
    remove_read "$folder"
    say "the service may no longer read $folder; entries on the folders above stay"
    return
  fi
  if service_reads "$folder"; then
    say "the service already reads $folder; no entry added"
    return
  fi
  grant_read "$folder"
  say "the service may read $folder (and pass through the folders above it)"
}

#### upgrade
# Usage:
#   sudo sh terroir-upgrade.sh --binary <terroir-<version>-osx-<arch>> --sums <SHA256SUMS>
# Checks the new binary's hash, stops the service, keeps the running binary as terroir.previous,
# puts the new one in place, starts, and checks /health reports the new version; on failure the
# previous binary is put back.
terroir_upgrade() {
  binary=
  sums=
  while [ "$#" -gt 0 ]; do
    case "$1" in
      --binary) [ "$#" -ge 2 ] || die "--binary needs a value"; binary=$2; shift 2 ;;
      --sums) [ "$#" -ge 2 ] || die "--sums needs a value"; sums=$2; shift 2 ;;
      *) die "unexpected argument $1" ;;
    esac
  done
  [ -n "$binary" ] && [ -n "$sums" ] || die "upgrade needs --binary <path> and --sums <path>"
  require_root
  require_installed
  require_file "$binary" "the binary"
  require_file "$sums" "the SHA256SUMS file"
  verify_sha256 "$binary" "$sums"
  cp "$binary" "$layout_binary.new"
  verify_sha256 "$layout_binary.new" "$sums" "$(basename "$binary")"
  chown root:wheel "$layout_binary.new"
  chmod 0755 "$layout_binary.new"
  # An install made before the nonce door has no folder for it, or one with the wrong access.
  ensure_nonce_dir
  expected=$(binary_version "$layout_binary.new")
  switch_binary "$layout_binary.new" "$expected"
}

#### rollback
# Usage:
#   sudo sh terroir-rollback.sh
# Swaps the running binary and terroir.previous, starts, and checks /health reports the previous
# version; on failure the binaries go back as they were.
terroir_rollback() {
  [ "$#" -eq 0 ] || die "rollback takes no argument"
  require_root
  require_installed
  [ -f "$layout_previous" ] || die "no previous binary at $layout_previous (nothing to roll back to)"
  mv -f "$layout_previous" "$layout_binary.rollback"
  expected=$(binary_version "$layout_binary.rollback")
  switch_binary "$layout_binary.rollback" "$expected" keep
}

#### uninstall
# Usage:
#   sudo sh terroir-uninstall.sh [--remove-data]
# Stops and removes the daemon, the binary and the configuration. The data root, and the account
# and groups that own it, stay unless --remove-data is given.
terroir_uninstall() {
  remove_data=no
  while [ "$#" -gt 0 ]; do
    case "$1" in
      --remove-data) remove_data=yes; shift ;;
      *) die "unexpected argument $1" ;;
    esac
  done
  require_root
  launchctl bootout system/terroir 2>/dev/null || true
  launchctl bootout system/terroir.rundir 2>/dev/null || true
  rm -f "$layout_plist" "$layout_rundir_plist"
  say "the daemon is stopped and removed"
  if [ -L "$layout_link" ] && [ "$(readlink "$layout_link")" = "$layout_binary" ]; then
    rm -f "$layout_link"
  fi
  # The transcripts folder the install granted (recorded there), before its record goes.
  if [ -f "$layout_transcripts_record" ]; then
    granted=$(head -n 1 "$layout_transcripts_record")
    if [ -n "$granted" ] && [ -d "$granted" ]; then
      remove_read "$granted"
      say "the service may no longer read the transcripts in $granted"
    fi
  fi
  rm -rf "$layout_binary_dir" "$layout_config_dir" "$layout_run"
  say "binary and configuration removed"
  say "Project folders granted to the service keep their entries for $layout_account; remove them with chmod -a (see the revoke script)"
  if [ "$remove_data" = yes ]; then
    rm -rf "$layout_root" "$layout_logs"
    dscl . -delete "/Users/$layout_account" 2>/dev/null || true
    dscl . -delete "/Groups/$layout_account" 2>/dev/null || true
    dscl . -delete "/Groups/$layout_clients" 2>/dev/null || true
    say "data root, logs, account $layout_account and its groups removed"
  else
    say "data kept in $layout_data, with the account $layout_account that owns it; delete it yourself when you no longer need it (run the uninstall script with --remove-data, after a backup)"
  fi
}
