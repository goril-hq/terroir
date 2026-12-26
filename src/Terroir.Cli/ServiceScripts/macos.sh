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
layout_service=terroir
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

# Prints one line, whatever a path in it holds: a control character shows as "?", so a line break in a
# name cannot make a line of its own. Not with echo, which turns a "\n" typed in a name into one.
say() {
  printf 'terroir: %s\n' "$(printf '%s' "$*" | LC_ALL=C tr '\000-\037\177' '[?*]')"
}

die() {
  say "$*" >&2
  exit 1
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

# Waits for a service to answer /health on a socket ($1), $2 tries of a second each (30); prints the
# answer.
wait_answer() {
  wa_try=0
  while [ "$wa_try" -lt "${2:-30}" ]; do
    if curl -sSf --max-time 3 --unix-socket "$1" http://terroir/health 2>/dev/null; then
      return 0
    fi
    wa_try=$((wa_try + 1))
    sleep 1
  done
  return 1
}

# One field of such an answer ($1): $2 is its name.
answer_field() {
  printf '%s\n' "$1" | sed -n "s/.*\"$2\":\"\{0,1\}\([^\",}]*\).*/\1/p"
}

# Waits for the service to answer /health on its socket; prints the version it reports.
wait_health() {
  wh_answer=$(wait_answer "$layout_socket") || return 1
  answer_field "$wh_answer" version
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
# granted folder may need them). chmod also fails on an item that has no such entry, so what is left
# tells, not chmod: fails when an entry that lets the service read stays, or when ls cannot tell.
remove_read() {
  find "$1" -type d -exec chmod -a "user:$layout_account allow list,search,readattr,readextattr,readsecurity,file_inherit,directory_inherit" {} + 2>/dev/null || true
  find "$1" -type f -exec chmod -a "user:$layout_account allow read,readattr,readextattr,readsecurity" {} + 2>/dev/null || true
  ! { find "$1" \( -type d -o -type f \) -exec ls -lde {} + || echo "cannot list"; } | LC_ALL=C grep -Eq "^cannot list|^ *[0-9]+: user:$layout_account (inherited )?allow (list|read)(,|\$)"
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

#### install-steps
# The steps of an install that migrate takes too.

# The account (hidden, no shell) with its own group, and the group whose members may connect to the
# socket.
create_accounts() {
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
}

join_clients() {
  user=$1
  dseditgroup -o edit -a "$user" -t user "$layout_clients" || return 1
  say "$user joins $layout_clients (it applies to sessions started after the next sign-in)"
}

# Access (design, section 1): binary and configuration written by root, read by everyone; the data
# root for the service only; the socket folder for the service and the clients group.
make_folders() {
  install -d -o root -g wheel -m 0755 "$layout_binary_dir" "$layout_root" "$layout_config_dir"
  chown root:wheel "$layout_binary_dir" "$layout_root" "$layout_config_dir"
  chmod 0755 "$layout_binary_dir" "$layout_root" "$layout_config_dir"
  ensure_nonce_dir
}

# Claude Code's transcripts (for usage import, a later step): read only, and nothing else of the
# user's home folder beyond passing through it. The granted folder is recorded for uninstall.
grant_transcripts() {
  transcripts=$(cd "$1" && pwd -P)
  grant_read "$transcripts"
  printf '%s\n' "$transcripts" > "$layout_transcripts_record"
  chown root:wheel "$layout_transcripts_record"
  chmod 0644 "$layout_transcripts_record"
  say "the service may read the transcripts in $transcripts (read only)"
}

# Checked, copied next to its place, checked again there (the source could change after the check).
install_binary() {
  binary=$1
  sums=$2
  verify_sha256 "$binary" "$sums"
  cp "$binary" "$layout_binary.new"
  verify_sha256 "$layout_binary.new" "$sums" "$(basename "$binary")"
  chown root:wheel "$layout_binary.new"
  chmod 0755 "$layout_binary.new"
  mv -f "$layout_binary.new" "$layout_binary"
}

protect_data() {
  chown -R "$layout_account:$layout_account" "$layout_data"
  chmod -R u+rwX,go-rwx "$layout_data"
}

# The folders and the two daemons. Loading them is the caller's.
write_daemons() {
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
}

link_binary() {
  install -d -m 0755 "$(dirname "$layout_link")"
  ln -sfn "$layout_binary" "$layout_link"
  say "linked $layout_link to $layout_binary"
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

  create_accounts
  join_clients "$user"
  make_folders
  if [ -z "$transcripts" ]; then
    say "no home folder found for $user; transcripts not granted (usage import comes in a later version)"
  elif [ ! -d "$transcripts" ]; then
    say "$transcripts does not exist; transcripts not granted (usage import comes in a later version)"
  else
    grant_transcripts "$transcripts"
  fi
  install_binary "$binary" "$sums"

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
  protect_data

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

  write_daemons

  link_binary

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
  rv_left=
  if [ -d "$root" ]; then
    # Not the end: the service must still learn that the Project is gone.
    if ! remove_read "$root"; then
      rv_left=yes
      say "WARNING: not every entry of $layout_account under $root could be removed; run this script again with the same --path" >&2
    fi
    say "$root is no longer a Project; entries on the folders above stay (remove one with: chmod -a 'user:$layout_account allow search' '<folder>')"
  fi
  restart_if_running
  [ -z "$rv_left" ] || die "the Project is unregistered, but the service may still read it (above)"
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
    remove_read "$folder" || die "not every entry of $layout_account under $folder could be removed; run this script again with the same options"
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

#### uninstall-steps
# Takes the service of the layout off the machine (migrate also uses it on the layout of apdlc): the
# two daemons, the link, the entries on the transcripts. The folders and accounts stay. What is gone
# already is passed over, so a run that stopped half way can be finished.
unregister_install() {
  launchctl bootout "system/$layout_service" 2>/dev/null || true
  launchctl bootout "system/$layout_service.rundir" 2>/dev/null || true
  rm -f "$layout_plist" "$layout_rundir_plist"
  say "the daemon $layout_service is stopped and removed"
  if [ -L "$layout_link" ] && [ "$(readlink "$layout_link")" = "$layout_binary" ]; then
    rm -f "$layout_link"
  fi
  # The transcripts folder the install granted (recorded there), before its record goes.
  if [ -f "$layout_transcripts_record" ]; then
    granted=$(head -n 1 "$layout_transcripts_record")
    if [ -n "$granted" ] && [ -d "$granted" ]; then
      if remove_read "$granted"; then
        say "the service $layout_service may no longer read the transcripts in $granted"
      else
        say "not every entry of $layout_account under $granted could be removed"
      fi
    fi
  fi
}

remove_accounts() {
  dscl . -delete "/Users/$layout_account" 2>/dev/null || true
  dscl . -delete "/Groups/$layout_account" 2>/dev/null || true
  dscl . -delete "/Groups/$layout_clients" 2>/dev/null || true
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
  unregister_install
  rm -rf "$layout_binary_dir" "$layout_config_dir" "$layout_run"
  say "binary and configuration removed"
  say "Project folders granted to the service keep their entries for $layout_account; remove them with chmod -a (see the revoke script), before --remove-data deletes the account that the entries name"
  if [ "$remove_data" = yes ]; then
    rm -rf "$layout_root" "$layout_logs"
    remove_accounts
    say "data root, logs, account $layout_account and its groups removed"
  else
    say "data kept in $layout_data, with the account $layout_account that owns it; delete it yourself when you no longer need it (run the uninstall script with --remove-data, after a backup)"
  fi
}

#### migrate-steps
# The names before the rename, for migrate alone: the layout, accounts and variables of apdlc.
legacy_layout() {
  layout_service=apdlc
  layout_account=_apdlc
  layout_clients=_apdlc-clients
  layout_binary_dir=/usr/local/libexec/apdlc
  layout_binary=/usr/local/libexec/apdlc/apdlc
  layout_root="/Library/Application Support/apdlc"
  layout_config_dir="/Library/Application Support/apdlc/config"
  layout_config="/Library/Application Support/apdlc/config/service.json"
  layout_transcripts_record="/Library/Application Support/apdlc/config/transcripts.path"
  layout_data="/Library/Application Support/apdlc/data"
  layout_run=/var/run/apdlc
  layout_socket=/var/run/apdlc/apdlc.sock
  layout_logs=/Library/Logs/apdlc
  layout_plist=/Library/LaunchDaemons/apdlc.plist
  layout_rundir_plist=/Library/LaunchDaemons/apdlc.rundir.plist
  layout_link=/usr/local/bin/apdlc
}
legacy_variables=APDLC_

# Runs a command with the layout of apdlc in place of terroir's, in a shell of its own.
legacy() {
  (
    legacy_layout
    "$@"
  )
}

# How far a migration went, one word in a file of the configuration folder, which only root can
# write (its owner and mode are checked before it is believed):
#   preparing     terroir is being put in place and never ran; the data of apdlc is the live one
#   started       terroir has all of it and may have run: its data root is never copied over again
#   rolling-back  terroir may have run and is being taken away; apdlc is the live one again
#   healthy       terroir passed the health check: only the removal of apdlc is left
#   done          nothing is left to do
marker_name=migrated-from-apdlc

# True when anything is at a path, a link to nowhere included.
present() {
  [ -e "$1" ] || [ -L "$1" ]
}

# Refuses a file or folder that is a link, that belongs to anyone but root (or $2, the service's
# account where it writes), or that a group or everyone may change, by its mode or by an ACL entry.
check_closed() {
  [ ! -L "$1" ] || die "$1 is a link; remove it, and find out who created it, before running this script"
  cc_owner=$(stat -f %u "$1")
  cc_account=$(id -u "${2:-root}" 2>/dev/null || echo 0)
  [ "$cc_owner" = 0 ] || [ "$cc_owner" = "$cc_account" ] || die "$1 is owned by uid $cc_owner, not by root; remove it, and find out who created it, before running this script"
  cc_mode=$(stat -f %Lp "$1")
  [ "$((0$cc_mode & 022))" -eq 0 ] || die "$1 may be changed by others than its owner (mode $cc_mode); find out who opened it before running this script"
  if ls -lde "$1" | tail -n +2 | grep -Eq ' allow .*(write|append|delete|add_file|add_subdirectory|chown)'; then
    die "$1 may be changed by others than its owner (an ACL entry); find out who opened it before running this script"
  fi
}

# Refuses a data root ($1) that holds anything but folders and plain files with one name, each owned
# by root or the account $2: a copy as root would follow a link out of it.
check_tree() {
  ct_account=$(id -u "$2" 2>/dev/null || echo 0)
  ct_bad=$(find "$1" ! -type d ! -type f | head -n 1)
  [ -z "$ct_bad" ] || die "$ct_bad, inside $1, is a link or no plain file; find out who created it before running this script"
  ct_bad=$(find "$1" -type f -links +1 | head -n 1)
  [ -z "$ct_bad" ] || die "$ct_bad, inside $1, has more than one hard link; find out who created it before running this script"
  ct_bad=$(find "$1" ! -uid 0 ! -uid "$ct_account" | head -n 1)
  [ -z "$ct_bad" ] || die "$ct_bad, inside $1, belongs to neither root nor $2; find out who created it before running this script"
}

# What is there of the layout, as install leaves it: root's, and the data root the account's.
check_layout() {
  for cl_path in "$layout_binary_dir" "$layout_binary" "$layout_root" "$layout_config_dir" "$layout_config" "$layout_plist" "$layout_rundir_plist"; do
    if present "$cl_path"; then
      check_closed "$cl_path"
    fi
  done
  if present "$layout_data"; then
    check_closed "$layout_data" "$layout_account"
    check_tree "$layout_data" "$layout_account"
  fi
}

# The stage the marker holds; nothing when there is no marker, and "unknown" when it cannot be read or
# others than root could have written it. The undo decides on it, so it is not a guess.
read_stage() {
  rs_marker="$layout_config_dir/$marker_name"
  present "$rs_marker" || return 0
  rs_word=$( (check_closed "$layout_config_dir"; check_closed "$rs_marker"; cat "$rs_marker") 2>/dev/null) || rs_word=
  case "$rs_word" in
    preparing | started | rolling-back | healthy | done) echo "$rs_word" ;;
    *) echo unknown ;;
  esac
}

# Written beside, then renamed: a run that stops here leaves the stage before or the one after. What
# was copied is on the disk before the stage that says so. $1: the stage, $2: the folder.
write_stage() {
  ws_dir=${2:-$layout_config_dir}
  # Chained: in the undo errexit is off, and a write that failed must not replace the marker.
  printf '%s\n' "$1" > "$ws_dir/$marker_name.new" &&
  chown root:wheel "$ws_dir/$marker_name.new" &&
  chmod 0644 "$ws_dir/$marker_name.new" &&
  sync &&
  mv -f "$ws_dir/$marker_name.new" "$ws_dir/$marker_name"
}

# Prints what is on the terroir side: "none", or the stage a run of this script left. Anything it did
# not leave is refused by name. Who made a folder is checked first, so a folder somebody prepared is
# refused whatever it holds, a marker included.
migration_stage() {
  ms_found=
  for ms_path in "$layout_binary_dir" "$layout_root" "$layout_plist" "$layout_rundir_plist" "$layout_link" "$layout_run" "$layout_logs"; do
    if present "$ms_path"; then
      ms_found="$ms_found, $ms_path"
    fi
  done
  if ! present "$layout_plist" && is_loaded; then
    ms_found="$ms_found, the daemon $layout_service"
  fi
  if dscl . -read "/Users/$layout_account" >/dev/null 2>&1; then
    ms_found="$ms_found, the account $layout_account"
  fi
  for ms_group in "$layout_account" "$layout_clients"; do
    if dscl . -read "/Groups/$ms_group" >/dev/null 2>&1; then
      ms_found="$ms_found, the group $ms_group"
    fi
  done
  if [ -z "$ms_found" ]; then
    echo none
    return 0
  fi
  check_layout
  ms_marker="$layout_config_dir/$marker_name"
  [ -f "$ms_marker" ] || die "there already, and left by no run of this script (no $ms_marker): ${ms_found#, }; remove them, and find out who created them, before running it"
  check_closed "$ms_marker"
  ms_stage=$(read_stage)
  case "$ms_stage" in
    preparing | started | rolling-back | healthy | done) echo "$ms_stage" ;;
    *) die "$ms_marker holds no stage this script knows" ;;
  esac
}

is_loaded() {
  launchctl print "system/$layout_service" >/dev/null 2>&1
}

# The old variables a settings or profile file gives a value (NAME=, "NAME":, set -x NAME), by name.
names_in_file() {
  [ -f "$1" ] && [ -r "$1" ] || return 0
  awk -v prefix="$legacy_variables" -v place="$1" '
    /^[ \t]*(#|\/\/)/ { next }
    {
      rest = $0
      while ((at = index(toupper(rest), prefix)) > 0) {
        before = at == 1 ? " " : substr(rest, at - 1, 1)
        rest = substr(rest, at)
        match(rest, /^[A-Za-z0-9_]+/)
        name = substr(rest, 1, RLENGTH)
        rest = substr(rest, RLENGTH + 1)
        if (before !~ /[A-Za-z0-9_${]/ && (rest ~ /^["\047]?[ \t]*[:=]/ || $0 ~ /^[ \t]*set[ \t]+-/)) print name " (" place ")"
      }
    }' "$1" 2>/dev/null || true
}

# Claude Code's settings in a folder. sh reads no JSON, and a permission rule may hold the text of a
# variable that nothing sets: said, not refused.
mention_in_settings() {
  for ms_file in "$1/.claude/settings.json" "$1/.claude/settings.local.json"; do
    ms_names=$(names_in_file "$ms_file" | LC_ALL=C sort -u | sed 's/ (.*//' | tr '\n' ' ')
    if [ -n "$ms_names" ]; then
      say "WARNING: $ms_file names $ms_names: if its env sets one, remove it there before going on with your work, as terroir and its hooks refuse to run with it. The text of a permission rule does no harm" >&2
    fi
  done
}

# The same for the people who use the service (the members of its group, and who ran sudo) and for its
# Projects ($1: a file of their roots): sudo passes on none of their variables.
find_user_variables() {
  { printf '%s\n' "${SUDO_USER:-}"; client_names; } | LC_ALL=C sort -u | while IFS= read -r fu_user; do
    if [ -n "$fu_user" ] && id -u "$fu_user" >/dev/null 2>&1; then
      running_variables "$fu_user"
      fu_home=$(home_of "$fu_user")
      if [ -n "$fu_home" ]; then
        for fu_file in .profile .bash_profile .bash_login .bashrc .zshenv .zprofile .zshrc .pam_environment .config/fish/config.fish; do
          names_in_file "$fu_home/$fu_file"
        done
        mention_in_settings "$fu_home"
        for fu_file in "$fu_home"/.config/environment.d/*.conf; do
          names_in_file "$fu_file"
        done
      fi
    fi
  done
  while IFS= read -r fu_root; do
    mention_in_settings "$fu_root"
  done < "$1"
}

client_names() {
  dscl . -read "/Groups/$(legacy eval 'echo "$layout_clients"')" GroupMembership 2>/dev/null | sed -n 's/^GroupMembership: //p' | tr ' ' '\n'
}

home_of() {
  dscl . -read "/Users/$1" NFSHomeDirectory 2>/dev/null | sed -n 's/^NFSHomeDirectory: //p'
}

# macOS shows nobody the variables of a running program for sure, so none are read.
running_variables() {
  :
}

# The variables of the old name that are still set, by name and place, never by value: in this
# shell, and in the daemon (its plist, and what launchd says it has, inherited ones included).
find_legacy_variables() {
  awk -v prefix="$legacy_variables" 'BEGIN { for (n in ENVIRON) if (index(toupper(n), prefix) == 1) print n " (this shell)" }'
  { legacy daemon_text || true; } | awk -v prefix="$legacy_variables" '
    {
      rest = $0
      while ((at = index(toupper(rest), prefix)) > 0) {
        before = at == 1 ? " " : substr(rest, at - 1, 1)
        rest = substr(rest, at)
        match(rest, /^[A-Za-z0-9_]+/)
        if (before ~ /[ \t">=]/) print substr(rest, 1, RLENGTH) " (its launchd daemon)"
        rest = substr(rest, RLENGTH + 1)
      }
    }'
}

daemon_text() {
  cat "$layout_plist" 2>/dev/null
  launchctl print "system/$layout_service" 2>/dev/null
}

# $1: a file of Project roots, to look at the users' settings too (before the stop only: a run that
# has to go on must not wait for them).
check_no_legacy_variables() {
  cn_names=$({ find_legacy_variables; [ -z "${1:-}" ] || find_user_variables "$1"; } | LC_ALL=C sort -u | awk '{ printf "%s%s", (NR > 1 ? ", " : ""), $0 }')
  [ -z "$cn_names" ] || die "variables from before the rename are still set, and terroir refuses to run with one: $cn_names. Remove each, or give it its TERROIR_ name (what the service itself reads belongs in service.json), then run this again from a new shell. Where a running program is named, its user signs out of every session first, and in again: open programs keep what was set"
}

# The socket of the layout, its custom one if service.json names one. Read without the program,
# which may not be able to run any more.
socket_of() {
  so_custom=
  if [ -f "$layout_config" ]; then
    so_custom=$(grep -v '^[[:space:]]*//' "$layout_config" | sed -n 's/^\(.*[^A-Za-z0-9_]\)\{0,1\}"socket"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\2/p' | head -n 1)
  fi
  printf '%s\n' "${so_custom:-$layout_socket}"
}

# The settings of a service.json ($2) as the new program ($1) reads them, one a line in
# $mg_staging/$3.settings, and its own file of them beside. It refuses, by name, one it does not know.
read_settings() {
  "$1" service config --from "$2" --default-socket /var/run/apdlc/apdlc.sock --default-socket /private/var/run/apdlc/apdlc.sock --file "$mg_staging/$3.json" > "$mg_staging/$3.settings"
}

settings_projects() {
  sed -n 's/^project //p' "$1"
}

# Succeeds when $1 carries an entry of its own for the account $2.
has_entry() {
  ls -lde "$1" 2>/dev/null | grep -q " user:$2 .*allow"
}

# The old install (run with its layout): registered, running, whole, its folders as install leaves them.
check_legacy_install() {
  [ -f "$layout_plist" ] || die "no service $layout_service is installed, so there is nothing to migrate (use the install script)"
  for cl_path in "$layout_binary" "$layout_config" "$layout_data"; do
    present "$cl_path" || die "the $layout_service install is not complete: no $cl_path"
  done
  id -u "$layout_account" >/dev/null 2>&1 || die "the $layout_service install is not complete: no account $layout_account"
  check_layout
  grep -q "<string>$layout_binary</string>" "$layout_plist" || die "$layout_plist is not the daemon the install script writes (another program)"
  [ "$(stat -f %d "$layout_data")" = "$(stat -f %d "$(dirname "$layout_root")")" ] || die "$layout_data is a file system of its own, so it cannot be renamed; move its content into a plain folder first"
  is_loaded || die "the daemon $layout_service is not running; start it (sudo launchctl bootstrap system $layout_plist), check that it works, then run this again"
}

# Room for a copy of $1, and for the binary: a margin of 256 MB each.
check_space() {
  cs_data=$(du -sk "$1" | awk '{ print $1 }')
  check_free "$(dirname "$layout_root")" "$((cs_data + 262144))"
  check_free "$(dirname "$layout_binary_dir")" 262144
}

check_free() {
  cf_free=$(df -Pk "$1" | awk 'NR == 2 { print $4 }')
  [ "$cf_free" -ge "$2" ] || die "not enough free space in $1 ($cf_free KB free, $2 KB needed)"
}

# The members of the old clients group that still exist, one a line.
known_clients() {
  client_names | while IFS= read -r kc_user; do
    if [ -z "$kc_user" ]; then
      continue
    elif id -u "$kc_user" >/dev/null 2>&1; then
      printf '%s\n' "$kc_user"
    else
      say "$kc_user may connect to apdlc but this machine does not know it (deleted, or a directory does not answer); add it to $layout_clients yourself after this" >&2
    fi
  done
}

# Every check, and what the change needs to know (mg_*). Only $mg_staging, root's alone, is written.
make_plan() {
  legacy check_legacy_install
  # The binary and its sums where only root can write: from here on nobody can change what was
  # checked. It runs here once, so one that cannot run stops the script now.
  mg_program="$mg_staging/$(basename "$binary")"
  mg_sums="$mg_staging/SHA256SUMS"
  cp "$sums" "$mg_sums"
  cp "$binary" "$mg_program"
  verify_sha256 "$mg_program" "$mg_sums"
  chmod 0700 "$mg_program"
  mg_expected=$(binary_version "$mg_program")
  [ -n "$mg_expected" ] || die "$binary does not run on this machine"

  read_settings "$mg_program" "$(legacy eval 'echo "$layout_config"')" new
  settings_projects "$mg_staging/new.settings" > "$mg_staging/projects"
  check_no_legacy_variables "$mg_staging/projects"
  mg_socket=$layout_socket
  mg_old_socket=$(legacy eval 'echo "$layout_socket"')
  mp_custom=$(sed -n 's/^socket //p' "$mg_staging/new.settings")
  if [ -n "$mp_custom" ]; then
    case "$mp_custom" in
      /usr/local/libexec/apdlc/* | "/Library/Application Support/apdlc/"* | /Library/Logs/apdlc/* | /var/run/apdlc/* | /private/var/run/apdlc/*) die "the custom socket $mp_custom is inside a folder that goes away with apdlc; change it in its service.json first" ;;
    esac
    mg_socket=$mp_custom
    mg_old_socket=$mp_custom
    say "the custom socket $mp_custom is kept: its folder must let $layout_account create a file, and TERROIR_SOCKET must name it for the hooks"
  fi

  mg_before=$(wait_answer "$mg_old_socket" 5) || die "no answer from /health on $mg_old_socket"
  [ "$(answer_field "$mg_before" product)" = apdlc ] || die "what answers on $mg_old_socket is not apdlc"

  mg_old_data=$(legacy eval 'echo "$layout_data"')
  check_space "$mg_old_data"
  mg_clients=$(known_clients)
  mg_transcripts=
  mp_record=$(legacy eval 'echo "$layout_transcripts_record"')
  if [ -f "$mp_record" ]; then
    mg_transcripts=$(head -n 1 "$mp_record")
  fi
}

# Every folder and file under $1, relative, each file with its SHA-256.
list_tree() {
  (
    cd "$1"
    find . | LC_ALL=C sort
    find . -type f -exec shasum -a 256 {} + | LC_ALL=C sort
  )
}

# Copies the whole data root $1 (audit, control state and its kill markers, claims, secret store),
# which belongs to the account $3, into a new folder $2, and compares the two.
copy_data() {
  check_tree "$1" "$3"
  mkdir -m 0700 "$2"
  cp -R "$1/." "$2/"
  list_tree "$1" > "$mg_staging/source.list"
  list_tree "$2" > "$mg_staging/copy.list"
  cmp -s "$mg_staging/source.list" "$mg_staging/copy.list" || die "the copy of $1 in $2 is not the same as the original"
  say "copied $1 to $2 ($(find "$2" -type f | wc -l | tr -d ' ') files, checked by SHA-256)"
}

# On a run that goes on after the copy: the audit files of apdlc ($1) are all in the data of terroir
# ($2), each as it was or longer (the service only adds lines). After a power cut a copy may be damaged
# without a word; the kill switch and the claims may have changed since, and are not compared.
check_audit_carried() {
  [ -d "$1/audit" ] || return 0
  (cd "$1" && find audit -type f) > "$mg_staging/audit.list"
  while IFS= read -r ca_file <&3; do
    ca_size=$(wc -c < "$1/$ca_file" | tr -d ' ')
    [ -f "$2/$ca_file" ] && head -c "$ca_size" "$2/$ca_file" | cmp -s - "$1/$ca_file" || die "$ca_file is not in $2 as $1 has it; the copy was damaged (a power cut?)"
  done 3< "$mg_staging/audit.list"
}

# Gives terroir read on a folder that is not ours; go_code is 0 when it did. One that refuses must not
# stop the migration. Not to be called as a condition: errexit would be off in the subshell.
grant_or_say() {
  say "giving the service read on $1 and everything under it (a large tree takes minutes)"
  set +e
  (set -e; grant_read "$1")
  go_code=$?
  set -e
  if [ "$go_code" -ne 0 ]; then
    say "WARNING: the service could not be given read on all of $1 (above); going on without. Once the migration is done, repair the folder and run the read script of terroir on it (terroir service script read)" >&2
  fi
}

# Stops apdlc and puts terroir in place with a copy of its data, without starting it.
install_from_legacy() {
  # Said now: a closed terminal or a power cut leaves no time to say it later.
  say "this script cannot see every place a user sets variables. Before going on with their work, each user removes the ones named ${legacy_variables}* from their own shell profile and from the env of their Claude Code settings: terroir and its hooks refuse to run with one"
  say "if this script is stopped from here on, run it again: it goes on or goes back. To only bring apdlc back before that: sudo launchctl enable system/apdlc, then sudo launchctl bootstrap system /Library/LaunchDaemons/apdlc.plist"
  say "stopping apdlc; every hook call is blocked until a service answers again"
  legacy stop_service

  # The root folder is made beside with its configuration folder and marker, then renamed: it never
  # exists without.
  il_new="$layout_root.new.$$"
  mkdir -m 0755 "$il_new" "$il_new/config"
  write_stage preparing "$il_new/config"
  mv "$il_new" "$layout_root"

  create_accounts
  if [ -z "$mg_clients" ]; then
    say "nobody joins $layout_clients, as nobody was in the group of apdlc"
  fi
  printf '%s\n' "$mg_clients" > "$mg_staging/clients"
  while IFS= read -r il_user <&3; do
    if [ -n "$il_user" ]; then
      # Not worth a machine without a service: the user can be added by hand.
      join_clients "$il_user" || say "$il_user could not join $layout_clients (above); add this account yourself"
    fi
  done 3< "$mg_staging/clients"
  make_folders
  install_binary "$mg_program" "$mg_sums"

  copy_data "$mg_old_data" "$layout_data" "$(legacy eval 'echo "$layout_account"')"
  protect_data
  cp "$mg_staging/new.json" "$layout_config"
  protect_config

  if [ -n "$mg_transcripts" ] && [ -d "$mg_transcripts" ]; then
    # First alone: a folder that refuses is passed over, a record that cannot be written is not.
    grant_or_say "$mg_transcripts"
    [ "$go_code" -ne 0 ] || grant_transcripts "$mg_transcripts"
  fi
  settings_projects "$mg_staging/new.settings" > "$mg_staging/projects"
  while IFS= read -r il_root <&3; do
    if [ ! -d "$il_root" ]; then
      say "$il_root does not exist; it stays registered, without access"
    elif has_entry "$il_root" "$(legacy eval 'echo "$layout_account"')"; then
      grant_or_say "$il_root"
    fi
  done 3< "$mg_staging/projects"

  link_binary
  # From the next stage on, a restart of the machine must bring back terroir alone; until then it
  # brings back apdlc alone (launchd loads whatever plist it finds, so terroir's come after).
  legacy check_stopped
  legacy eval 'launchctl disable "system/$layout_service"'
  write_stage started
}

stop_service() {
  # Seen by start_legacy: the daemon may still be going down.
  : > "$mg_staging/stopping"
  # It may answer "Operation now in progress" and go on; what counts is that the daemon goes.
  launchctl bootout "system/$layout_service" || true
  check_stopped
}

# launchd answers before the process is gone; up to 30 s for that.
check_stopped() {
  cs_try=0
  while is_loaded || pgrep -u "$layout_account" >/dev/null 2>&1; do
    [ "$cs_try" -lt 30 ] || die "the service $layout_service is running"
    cs_try=$((cs_try + 1))
    sleep 1
  done
}

# The health check that decides. The exit code of doctor would be the wrong test: it also reports
# the old service (still there), the old plugin and warnings. terroir passes when the answer on its
# own socket ($1) comes from terroir, of the version installed ($2), as a service; when the mode, the
# kill switch, the revocations and the secrets it reports are the ones apdlc reported ($3, may be
# empty); when launchd runs it; and when its door opens to root, which proves that the service
# reads its nonce folder.
confirm_migrated() {
  cm_answer=$(wait_answer "$1") || die "no answer from /health on $1 (see: $layout_logs/terroir.log)"
  for cm_field in product=terroir "version=$2" install=service; do
    [ "$(answer_field "$cm_answer" "${cm_field%%=*}")" = "${cm_field#*=}" ] || die "/health on $1 reports ${cm_field%%=*} '$(answer_field "$cm_answer" "${cm_field%%=*}")', expected '${cm_field#*=}'"
  done
  if [ -n "$3" ]; then
    for cm_field in mode kill revoked secrets; do
      cm_want=$(answer_field "$3" "$cm_field")
      cm_got=$(answer_field "$cm_answer" "$cm_field")
      [ -z "$cm_want" ] || [ "$cm_got" = "$cm_want" ] || die "/health on $1 reports $cm_field '$cm_got', where apdlc reported '$cm_want'"
    done
  fi
  launchctl print system/terroir 2>/dev/null | grep -q 'state = running' || die "the service terroir is not running"
  # The door goes to the default socket only.
  if [ "$1" = "$layout_socket" ]; then
    "$layout_binary" door control.read >/dev/null || die "the nonce door of terroir does not open"
  fi
  say "the service terroir runs $2 on $1 (kill switch: $(answer_field "$cm_answer" kill))"
}

# Starts terroir and checks it. $1: its socket, $2: its version, $3: what apdlc answered (may be
# empty), $4: the file of its Projects.
start_migrated() {
  write_daemons
  launchctl enable system/terroir
  launchctl bootstrap system "$layout_rundir_plist" 2>/dev/null || true
  if ! is_loaded; then
    service_start
  fi
  confirm_migrated "$1" "$2" "$3"

  # The Projects apdlc read without an entry of its own: the service says whether it does too.
  sm_granted=
  if [ "$1" = "$layout_socket" ]; then
    while IFS= read -r sm_root <&3; do
      if [ -d "$sm_root" ] && ! service_reads "$sm_root"; then
        grant_or_say "$sm_root"
        [ "$go_code" -ne 0 ] || sm_granted=yes
      fi
    done 3< "$4"
  fi
  if [ -n "$sm_granted" ]; then
    launchctl kickstart -k system/terroir
    confirm_migrated "$1" "$2" "$3"
  fi
}

# Prints a free name beside the folder $1 for what is set aside: <folder>.<$2>-<UTC stamp>.
aside_path() {
  while :; do
    ap_path="$1.$2-$(date -u +%Y%m%dT%H%M%SZ)"
    if ! present "$ap_path"; then
      printf '%s\n' "$ap_path"
      return 0
    fi
    sleep 1
  done
}

# Sets the data root aside as $1, never deleting it. Its account goes away, and its number may be
# given to another one later, so root owns it first; nobody else may enter it.
set_data_aside() {
  check_tree "$layout_data" "$layout_account"
  chown -hR root:wheel "$layout_data"
  chmod 0700 "$layout_data"
  mv "$layout_data" "$1"
}

# Takes the entries of the account off a folder and off the folders above it.
remove_all_entries() {
  remove_read "$1" || say "not every entry of $layout_account under $1 could be removed"
  re_dir=$(dirname "$1")
  while [ "$re_dir" != / ]; do
    chmod -a "user:$layout_account allow search" "$re_dir" 2>/dev/null || true
    re_dir=$(dirname "$re_dir")
  done
}

# Takes the install of the layout away: its entries on the Projects (listed in the file $1) and the
# transcripts, its service, folders and accounts. Its data root becomes $2, or is deleted when $2 is
# empty (a copy that never ran); its logs are kept the same way. What is gone already is passed over.
# The root folder, which holds the marker, goes last and at once.
take_away() {
  if id -u "$layout_account" >/dev/null 2>&1; then
    ta_transcripts=
    if [ -f "$layout_transcripts_record" ]; then
      ta_transcripts=$(head -n 1 "$layout_transcripts_record")
    fi
    while IFS= read -r ta_root <&3; do
      if [ -d "$ta_root" ] && has_entry "$ta_root" "$layout_account"; then
        say "removing the entries of $layout_account on $ta_root and everything under it"
        remove_all_entries "$ta_root"
      fi
    done 3< "$1"
    if [ -n "$ta_transcripts" ] && [ -d "$ta_transcripts" ]; then
      remove_all_entries "$ta_transcripts"
    fi
  fi
  unregister_install
  check_stopped
  if present "$layout_data"; then
    if [ -n "$2" ]; then
      set_data_aside "$2"
    else
      rm -rf "$layout_data"
    fi
  fi
  if [ -n "$2" ] && [ -d "$layout_logs" ] && [ ! -L "$layout_logs" ]; then
    chown -hR root:wheel "$layout_logs"
    chmod 0700 "$layout_logs"
    mv "$layout_logs" "$(aside_path "$layout_logs" kept)"
  fi
  rm -rf "$layout_binary_dir" "$layout_run" "$layout_logs"
  remove_accounts
  if dscl . -read "/Users/$layout_account" >/dev/null 2>&1 || dscl . -read "/Groups/$layout_account" >/dev/null 2>&1 || dscl . -read "/Groups/$layout_clients" >/dev/null 2>&1; then
    die "the account $layout_account or its groups could not be removed"
  fi
  if present "$layout_root"; then
    mv "$layout_root" "$layout_root.removed.$$"
    rm -rf "$layout_root.removed.$$"
  fi
  # launchd keeps the word "disabled" for a name after its plist is gone.
  launchctl enable "system/$layout_service" 2>/dev/null || true
}

# Takes terroir away once apdlc runs again. $1 is not empty when terroir may have run, or when nothing
# says that it did not: its data root is then set aside, not deleted.
remove_terroir() {
  rt_aside=
  if [ -n "$1" ] && present "$layout_data"; then
    rt_control=$(legacy eval 'echo "$layout_data"')/control.json
    if [ -f "$layout_data/control.json" ] && ! cmp -s "$layout_data/control.json" "$rt_control"; then
      echo "terroir: THE KILL SWITCH OR A REVOCATION CHANGED while terroir ran, and apdlc does not know it: check it now with sudo apdlc status" >&2
    fi
    rt_aside=$(aside_path "$layout_root" rolled-back)
  fi
  : > "$mg_staging/undo.projects"
  if [ -f "$layout_config" ] && [ -x "$layout_binary" ]; then
    # Not worth stopping for: what is lost is the list of Projects that carry an entry.
    read_settings "$layout_binary" "$layout_config" undo || say "its service.json could not be read, so its entries on the Projects stay"
    settings_projects "$mg_staging/undo.settings" > "$mg_staging/undo.projects"
  fi
  take_away "$mg_staging/undo.projects" "$rt_aside"
  if [ -n "$rt_aside" ]; then
    say "what terroir recorded while it ran is kept in $rt_aside"
  fi
}

# Starts the daemon of the layout again, unless it runs.
start_legacy() {
  launchctl enable "system/$layout_service"
  launchctl bootstrap system "$layout_rundir_plist" 2>/dev/null
  # One that is still going down looks loaded, and would be gone a moment later: up to 60 s for it.
  sl_try=0
  while [ -f "$mg_staging/stopping" ] && [ "$sl_try" -lt 60 ] && { is_loaded || pgrep -u "$layout_account" >/dev/null 2>&1; }; do
    sl_try=$((sl_try + 1))
    sleep 1
  done
  rm -f "$mg_staging/stopping"
  # launchd may refuse a name it has just let go of.
  sl_try=0
  while ! is_loaded && [ "$sl_try" -lt 10 ]; do
    launchctl bootstrap system "$layout_plist"
    sl_try=$((sl_try + 1))
    sleep 1
  done
  # Loaded, but not running after all: this starts it, and changes nothing for one that runs.
  launchctl kickstart "system/$layout_service"
}

# Back to apdlc: terroir stopped, apdlc started and answering, then terroir taken away. Does nothing
# once terroir passed its check. Fails when apdlc does not answer. Run with errexit off: whatever
# goes wrong on the way, the next step is tried.
undo_migration() {
  um_stage=$(read_stage)
  # Deleted only when the marker says that terroir never ran; an unreadable one says nothing.
  um_ran=yes
  case "$um_stage" in
    healthy | done) return 0 ;;
    preparing) um_ran= ;;
  esac
  echo "terroir: going back to apdlc" >&2
  if [ "$um_stage" = started ]; then
    write_stage rolling-back || echo "terroir: the marker could not be written; going on" >&2
  fi
  launchctl bootout system/terroir 2>/dev/null
  launchctl disable system/terroir

  # The machine is guarded again before anything else is done.
  legacy start_legacy
  um_answer=$(wait_answer "$(legacy socket_of)")
  if [ "$(answer_field "$um_answer" product)" != apdlc ]; then
    if is_loaded; then
      echo "terroir: apdlc DOES NOT RUN, and terroir, which did not pass its check, could not be stopped." >&2
    else
      echo "terroir: NO SERVICE IS RUNNING: apdlc did not start again. Every hook call is blocked until one runs." >&2
    fi
    echo "terroir: start it by hand: sudo launchctl enable system/apdlc, then sudo launchctl bootstrap system /Library/LaunchDaemons/apdlc.plist (its log: /Library/Logs/apdlc/apdlc.log). Its binary, configuration and data are untouched. Then run this script again." >&2
    return 1
  fi
  echo "terroir: apdlc runs again, version $(answer_field "$um_answer" version), with its own data" >&2

  (
    set -e
    remove_terroir "$um_ran"
  )
  um_code=$?
  if [ "$um_code" -ne 0 ]; then
    echo "terroir: terroir is stopped but not all of it could be removed (above); running this script again finishes that" >&2
  fi
  return 0
}

# The last part: apdlc goes, and its data root stays beside, renamed.
complete_migration() {
  # Where an earlier run put the data, if it did.
  cp_before=$(find "$(dirname "$(legacy eval 'echo "$layout_root"')")" -maxdepth 1 -name 'apdlc.migrated-*')
  cp_config=$(legacy eval 'echo "$layout_config"')
  : > "$mg_staging/old.projects"
  if [ -f "$cp_config" ]; then
    read_settings "$layout_binary" "$cp_config" old
    settings_projects "$mg_staging/old.settings" > "$mg_staging/old.projects"
  fi
  cp_aside=
  if present "$(legacy eval 'echo "$layout_data"')"; then
    cp_aside=$(aside_path "$(legacy eval 'echo "$layout_root"')" migrated)
  fi
  legacy take_away "$mg_staging/old.projects" "$cp_aside"
  write_stage done
  say "apdlc is removed: service, accounts, binary, configuration, and its entries on the Projects and the transcripts"
  if [ -n "$cp_aside" ]; then
    say "its data root is kept in $cp_aside, for root only; delete it yourself when you no longer need it"
  else
    say "its data root was renamed by an earlier run: ${cp_before:-not found}"
  fi
  say "next, in Claude Code: until the plugin is replaced, the hooks of apdlc-core find no service and block every call"
  say "  in each Project: claude plugin uninstall apdlc-core --scope project"
  say "  once: claude plugin marketplace remove apdlc, then update your clone of the repository and, in it, claude plugin marketplace add ./"
  say "  in each Project: claude plugin install terroir-core@terroir --scope project"
  say "  between uninstall and install no hook guards a Project: open no session there before claude plugin list shows terroir-core enabled"
  say "  terroir doctor names a plugin apdlc-core installed at another scope (user, local)"
  say "a folder opened with the read script (scratchpads, notes) is recorded nowhere: run the read script of terroir on it again"
}

# Which service guards the machine now, for a run that did not get to its end.
show_state() {
  ss_running=
  ss_words=
  for ss_name in apdlc terroir; do
    if launchctl print "system/$ss_name" 2>/dev/null | grep -q 'state = running'; then
      ss_running=yes
      ss_words="$ss_words$ss_name runs, "
    else
      ss_words="$ss_words$ss_name does not run, "
    fi
  done
  ss_stage=$(read_stage)
  echo "terroir: state of the machine: ${ss_words}stage of the migration: ${ss_stage:-none}" >&2
  # In the first phase migrate_exit has said that nothing was changed.
  if [ "$mg_phase" = checking ] && { [ -n "$ss_running" ] || ! present "$(legacy eval 'echo "$layout_binary"')"; }; then
    return 0
  fi
  if [ -n "$ss_running" ]; then
    echo "terroir: the migration is not finished; run this script again, with the same options, to go on" >&2
  else
    echo "terroir: NO SERVICE IS RUNNING, every hook call is blocked. Run this script again, or start apdlc by hand: sudo launchctl enable system/apdlc, then sudo launchctl bootstrap system /Library/LaunchDaemons/apdlc.plist" >&2
  fi
}

# What a run that was stopped may have left beside the folders. Named, never deleted here.
show_leftovers() {
  sl_found=
  for sl_path in "$layout_root".new.* "$layout_root".removed.* "$(legacy eval 'echo "$layout_root"')".removed.* "$layout_root".migrate.*; do
    if present "$sl_path"; then
      sl_found="$sl_found, $sl_path"
    fi
  done
  if [ -n "$sl_found" ]; then
    say "left by a run that was stopped, and safe to delete: ${sl_found#, }"
  fi
}

# Whatever ends the script (an error, a refusal, Ctrl+C, a closed terminal) ends here: with apdlc
# stopped and terroir not yet proven, it goes back. $mg_phase says how far things are.
migrate_exit() {
  mx_code=$?
  trap '' HUP INT PIPE TERM
  trap - EXIT
  set +e
  case "$mg_phase" in
    finished) ;;
    checking) echo "terroir: nothing was changed; remove the cause above, then run this script again" >&2 ;;
    checked-again) echo "terroir: apdlc runs; the earlier run is undone and nothing else was changed" >&2 ;;
    completing) echo "terroir: terroir runs and keeps the machine guarded, but apdlc is not all removed (above); run this script again to finish" >&2 ;;
    guarded)
      # Not as a condition: errexit, which the last part of the undo relies on, would be off in it.
      undo_migration
      mx_undone=$?
      if [ "$mx_undone" -eq 0 ]; then
        if [ "$(read_stage)" = healthy ]; then
          echo "terroir: terroir runs and keeps the machine guarded, but apdlc is not removed; run this script again to finish" >&2
        else
          echo "terroir: the migration failed (above) and apdlc runs again with its own data" >&2
        fi
      fi
      ;;
  esac
  if [ -n "$mg_staging" ]; then
    rm -rf "$mg_staging"
  fi
  if [ "$mg_phase" != finished ]; then
    show_state
  fi
  if [ "$mg_phase" != finished ] && [ "$mx_code" -eq 0 ]; then
    mx_code=1
  fi
  exit "$mx_code"
}

#### migrate
# Usage:
#   sudo sh terroir-migrate.sh --binary <terroir-<version>-osx-<arch>> --sums <SHA256SUMS>
# Moves an installed apdlc service (the name before terroir) and its data to terroir. It checks
# everything first and changes nothing when it refuses. Then it stops apdlc, installs terroir with a
# checked copy of the data root and the same settings, Projects and users, starts it, and removes
# apdlc only once terroir answers. The data root of apdlc is kept, renamed
# apdlc.migrated-<UTC stamp>. On a failure before that, apdlc is started again and terroir removed.
# Run it again after an interruption: it goes on from where it stopped.
terroir_migrate() {
  binary=
  sums=
  while [ "$#" -gt 0 ]; do
    case "$1" in
      --binary) [ "$#" -ge 2 ] || die "--binary needs a value"; binary=$2; shift 2 ;;
      --sums) [ "$#" -ge 2 ] || die "--sums needs a value"; sums=$2; shift 2 ;;
      *) die "unexpected argument $1" ;;
    esac
  done
  [ -n "$binary" ] && [ -n "$sums" ] || die "migrate needs --binary <path> and --sums <path>"
  require_root
  require_file "$binary" "the binary"
  require_file "$sums" "the SHA256SUMS file"

  mg_phase=checking
  mg_staging=
  trap migrate_exit EXIT
  trap 'exit 1' HUP INT PIPE TERM
  verify_sha256 "$binary" "$sums"
  mg_stage=$(migration_stage)
  show_leftovers
  if [ "$mg_stage" = none ]; then
    legacy check_legacy_install
  fi
  mg_staging=$(mktemp -d "$layout_root.migrate.XXXXXX")

  if [ "$mg_stage" = preparing ] || [ "$mg_stage" = rolling-back ]; then
    # First of all: nothing may be running now, and every hook call is then blocked.
    say "an earlier run stopped half way ($mg_stage); going back to apdlc before starting again"
    mg_phase=undoing
    trap '' HUP INT PIPE TERM
    set +e
    undo_migration
    mg_code=$?
    set -e
    trap 'exit 1' HUP INT PIPE TERM
    [ "$mg_code" -eq 0 ] || exit 1
    mg_phase=checked-again
    mg_stage=$(migration_stage)
    [ "$mg_stage" = none ] || die "what the earlier run left could not be removed (above); remove the cause and run this again"
  fi

  check_no_legacy_variables
  case "$mg_stage" in
    done)
      if present "$(legacy eval 'echo "$layout_plist"')"; then
        die "this machine was migrated already, and a service apdlc is registered again: remove it with its own uninstall script"
      fi
      confirm_migrated "$(socket_of)" "$(binary_version "$layout_binary")" ""
      say "this machine was migrated already; nothing was changed"
      mg_phase=finished
      return 0
      ;;
    healthy)
      # apdlc is taken away only while terroir answers, now as on the first run.
      confirm_migrated "$(socket_of)" "$(binary_version "$layout_binary")" ""
      ;;
    started)
      present "$(legacy eval 'echo "$layout_plist"')" || die "an earlier run stopped half way and apdlc is gone since; start terroir (sudo launchctl bootstrap system $layout_plist) and check it with terroir doctor"
      # Neither copy may be thrown away for the other without somebody choosing.
      if legacy is_loaded; then
        die "an earlier run had handed over to terroir, and apdlc was started since, so both hold data of their own. To go on with terroir: sudo launchctl bootout system/apdlc, then run this again"
      fi
      say "an earlier run stopped after the copy; going on with the data terroir has"
      # Before anything is read: a file that a power cut damaged is a reason to go back.
      mg_phase=guarded
      read_settings "$layout_binary" "$layout_config" new
      settings_projects "$mg_staging/new.settings" > "$mg_staging/projects"
      mg_expected=$(binary_version "$layout_binary")
      [ -n "$mg_expected" ] || die "$layout_binary does not run"
      check_audit_carried "$(legacy eval 'echo "$layout_data"')" "$layout_data"
      start_migrated "$(socket_of)" "$mg_expected" "" "$mg_staging/projects"
      write_stage healthy
      ;;
    none)
      make_plan
      mg_phase=guarded
      install_from_legacy
      start_migrated "$mg_socket" "$mg_expected" "$mg_before" "$mg_staging/projects"
      write_stage healthy
      ;;
  esac

  mg_phase=completing
  complete_migration
  mg_phase=finished
  "$layout_binary" doctor || say "doctor found something to look at (above)"
}
