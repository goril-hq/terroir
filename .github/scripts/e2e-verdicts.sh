#!/usr/bin/env bash
# Allow, ask, deny and block through the published binary and the hook script (audit TEST-01).
#
#   e2e-verdicts.sh [--runtime claude-code] [--installed] <shadow|enforce> <terroir binary>
#   e2e-verdicts.sh --fake-token     prints the value of CI_TOKEN the leak case needs registered
#
# A service that is already started, in the given mode and with CI_TOKEN registered, gets each payload of
# tests/e2e through plugins/terroir-core/hooks/send.sh, as a session would send it. The answer must
# be the expected file byte for byte. Then a payload that is not JSON must exit 2, and the kill switch
# must refuse a write until it is lifted. One line per case; the first mismatch prints a diff and exits 1.
# Exit 2: refused before any call.
#
# It engages a kill switch, so it must only ever reach a service made for it:
#   - by default a hand-run service on TERROIR_PORT with the data root TERROIR_DATA, and it refuses to
#     run on a machine with a service install, which send.sh and terroir kill would reach first. On
#     Windows, a ProgramData that points at an empty folder hides the install (docs/development.md);
#   - with --installed (CI's service-install job only) the installed service; `resume` runs with sudo
#     on Linux, and on Windows the whole script must run elevated.
# /health must then answer with the expected install, mode, version, and the kill switch off.
set -u

root=$(cd "$(dirname "$0")/../.." && pwd)
fixtures=$root/tests/e2e
send=$root/plugins/terroir-core/hooks/send.sh
cases="read ssh em-dash leak"

refuse() {
  echo "e2e-verdicts: $1" >&2
  exit 2
}
usage() {
  refuse "usage: e2e-verdicts.sh [--runtime claude-code] [--installed] <shadow|enforce> <terroir binary> | --fake-token"
}

runtime=claude-code
installed=
while [ "$#" -gt 0 ]; do
  case "$1" in
    --fake-token)
      sed -n 's/.*"stdout":"\([^"]*\)".*/\1/p' "$fixtures/leak.payload.json"
      exit 0
      ;;
    --runtime)
      [ "$#" -ge 2 ] || usage
      runtime=$2
      shift 2
      ;;
    --installed)
      installed=1
      shift
      ;;
    -*) usage ;;
    *) break ;;
  esac
done
[ "$#" -eq 2 ] || usage
mode=$1
binary=$2
case "$mode" in shadow | enforce) ;; *) usage ;; esac
[ "$runtime" = claude-code ] || refuse "--runtime '$runtime' is not supported: the payloads exist in the format of claude-code only"

# Each of these sends the hook, or the CLI, to another service than the one checked below.
for name in TERROIR_SOCKET TERROIR_LISTEN TERROIR_SERVICE_CONFIG; do
  [ -z "${!name:-}" ] || refuse "$name is set and may lead to another service: unset it"
done

# The install, found as send.sh and the CLI find it.
case "$(uname -s)" in
  MINGW* | MSYS* | CYGWIN*)
    programdata=${PROGRAMDATA:-${ProgramData:-}}
    [ -n "$programdata" ] || refuse "ProgramData is not set, so a service install cannot be ruled out"
    # Git Bash may hold both spellings, and the hook and the CLI need not pick the same one.
    [ "$programdata" = "${ProgramData:-$programdata}" ] || refuse "PROGRAMDATA and ProgramData differ: set only one"
    config=$programdata/terroir/config/service.json
    socket=$(cygpath -w "$programdata/terroir/run/terroir.sock") || refuse "cygpath cannot convert the socket path"
    ;;
  Linux)
    config=/etc/terroir/service.json
    socket=/run/terroir/terroir.sock
    ;;
  Darwin)
    config="/Library/Application Support/terroir/config/service.json"
    socket=/var/run/terroir/terroir.sock
    ;;
  *) refuse "unknown system $(uname -s)" ;;
esac

elevate=
if [ -n "$installed" ]; then
  [ -e "$config" ] || refuse "--installed, but there is no service install here ($config)"
  installs=service
  if [ "$(uname -s)" = Linux ]; then elevate=sudo; fi
else
  [ -n "${TERROIR_PORT:-}" ] || refuse "TERROIR_PORT is not set: name the port of the service made for this run"
  [ -n "${TERROIR_DATA:-}" ] || refuse "TERROIR_DATA is not set: name the data root of the service made for this run"
  [ ! -e "$config" ] || refuse "a service install is on this machine ($config): the hook and the kill switch would reach it, not a service made for this run"
  installs='(manual|container)'
fi
[ -x "$binary" ] || refuse "no program at $binary"

work=$(mktemp -d) || exit 1
killed=
finish() {
  status=$?
  trap - EXIT
  if [ -n "$killed" ] && ! $elevate "$binary" resume --by ci > "$work/resume" 2>&1; then
    cat "$work/resume" >&2
    echo "e2e-verdicts: the kill switch could not be lifted: run terroir resume" >&2
    status=1
  fi
  rm -rf "$work"
  exit "$status"
}
trap finish EXIT
trap 'exit 130' INT TERM

health() {
  if [ -n "$installed" ]; then
    curl -sS --connect-timeout 1 --max-time 5 --unix-socket "$socket" http://terroir/health
  else
    curl -sS --connect-timeout 1 --max-time 5 "http://127.0.0.1:$TERROIR_PORT/health"
  fi
}

# The service may still be starting: 30 tries, one second apart.
version=$("$binary" version | tr -d '\r')
version=${version#terroir }
answer=
ready=
for _ in $(seq 1 30); do
  answer=$(health 2>&1)
  if printf '%s' "$answer" | grep -F '"product":"terroir"' | grep -F "\"version\":\"$version\"" | grep -E "\"install\":\"$installs\"" |
    grep -F "\"mode\":\"$mode\"" | grep -F '"kill":"off"' | grep -Eq '"secrets":[1-9]'; then
    ready=1
    break
  fi
  sleep 1
done
if [ -z "$ready" ]; then
  echo "e2e-verdicts: no service as expected within 30 tries: terroir $version, install $installs, mode $mode, kill switch off, a secret registered" >&2
  echo "e2e-verdicts: /health says: $answer" >&2
  exit 1
fi

# One case: <event> <case>; stdout in $work/out, stderr in $work/err, the exit code returned.
# The payloads are written as Claude Code sends them, so nothing is rendered.
hook() {
  bash "$send" "$1" < "$fixtures/$2.payload.json" > "$work/out" 2> "$work/err"
}

fail() {
  echo "FAIL $1 ($mode): $2"
  cat "$work/err"
  exit 1
}

for name in $cases; do
  event=PreToolUse
  [ "$name" != leak ] || event=PostToolUse
  hook "$event" "$name" || fail "$name" "send.sh exited $?"
  if ! cmp -s "$fixtures/$name.$mode.json" "$work/out"; then
    diff -u "$fixtures/$name.$mode.json" "$work/out"
    fail "$name" "the answer is not tests/e2e/$name.$mode.json"
  fi
  echo "ok $name ($mode)"
done

# A mismatch without an expected file: <case> <exit code got> <message> <expected exit code and answer>, a diff of both.
differs() {
  printf '%s\n' "$4" > "$work/expected"
  { echo "exit $2"; cat "$work/out"; echo; } > "$work/got"
  diff -u "$work/expected" "$work/got"
  fail "$1" "$3"
}

hook PreToolUse malformed
code=$?
if [ "$code" -ne 2 ] || [ -s "$work/out" ]; then
  differs malformed "$code" "send.sh must exit 2 and print nothing" $'exit 2\n'
fi
echo "ok malformed ($mode)"

# The same write passes before and after, so the switch alone is what refuses it.
passes() {
  hook PreToolUse write
  code=$?
  if [ "$code" -ne 0 ] || [ "$(cat "$work/out")" != '{}' ]; then
    differs kill-switch "$code" "$1, the write must pass" $'exit 0\n{}'
  fi
}
passes "before the kill"
killed=1
"$binary" kill --reason e2e --by ci > "$work/err" 2>&1 || fail kill-switch "terroir kill failed"
# The rest of the answer holds the date of the kill.
denied='{"hookSpecificOutput":{"hookEventName":"PreToolUse","permissionDecision":"deny","permissionDecisionReason":"[core.kill-switch] The kill switch is on (by ci,'
hook PreToolUse write
code=$?
case "$code $(cat "$work/out")" in
  "0 $denied"*) ;;
  *) differs kill-switch "$code" "the write must be denied while the switch is on" $'exit 0\n'"$denied..." ;;
esac
$elevate "$binary" resume --by ci > "$work/err" 2>&1 || fail kill-switch "terroir resume failed"
killed=
passes "after the resume"
echo "ok kill-switch ($mode)"
