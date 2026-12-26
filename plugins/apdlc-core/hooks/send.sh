#!/usr/bin/env bash
# The terroir hook: posts the hook payload (stdin) to the terroir service and prints its answer.
#   send.sh <event>
# Transport (design of the native service install, section 2a):
#   1. the socket when TERROIR_SOCKET is set, or on a service install (its service.json exists):
#      TERROIR_SOCKET, else the OS default socket;
#   2. otherwise loopback TCP on TERROIR_PORT (default 27613);
#   3. a chosen socket is never retried over TCP, even when its file is gone (a stopped service
#      removes it), so a program squatting the port cannot answer for a stopped service;
#   4. any failure exits 2, which blocks the call (fail closed).
# A variable from before the rename (APDLC_*, any case) exits 2 too, as in the CLI: it is named, with
# its replacement, never silently ignored and never shown with its value.
set -u

# This runs on every tool call, so builtins look first: no trace of the old prefix in the shell's own
# variables, names or values, and awk is not started. `set` leaves out an exported name that is not a
# shell identifier (APDLC_A.B): the hook misses it, the CLI and the service still refuse it.
vars=$(set) || {
  echo "terroir: the shell cannot list its variables to check for those from before the rename" >&2
  exit 2
}
legacy=
case "$vars" in
  *[Aa][Pp][Dd][Ll][Cc]_*)
    # awk reads the names themselves: in the output of `set` or `env`, a line of another variable's
    # value could pass for one.
    legacy=$(LC_ALL=C awk 'BEGIN {
      for (name in ENVIRON) {
        if (toupper(substr(name, 1, 6)) != "APDLC_") continue
        for (i = ++n; i > 1 && names[i - 1] > name; i--) names[i] = names[i - 1]
        names[i] = name
      }
      for (i = 1; i <= n; i++) printf "%s%s (now TERROIR_%s)", (i > 1 ? ", " : ""), names[i], toupper(substr(names[i], 7))
    }' </dev/null) || {
      echo "terroir: awk cannot check for variables from before the rename" >&2
      exit 2
    }
    ;;
esac
unset vars
if [ -n "$legacy" ]; then
  printf '%s\n' "terroir: variables from before the rename to terroir are still set; rename or remove them: $legacy" >&2
  exit 2
fi

case "${1:-}" in
  PreToolUse | PostToolUse | SessionEnd) event=$1 ;;
  *)
    echo "terroir: unknown hook event '${1:-}'" >&2
    exit 2
    ;;
esac

sock=${TERROIR_SOCKET:-}
if [ -z "$sock" ]; then
  config=
  default=
  case "$(uname -s)" in
    MINGW* | MSYS* | CYGWIN*)
      # Git Bash keeps the Windows spelling (ProgramData); either may be set.
      programdata=${PROGRAMDATA:-${ProgramData:-}}
      if [ -z "$programdata" ]; then
        # Without it a service install cannot be told from none; the CLI refuses too.
        echo "terroir: ProgramData is not set, so the service install cannot be found; set TERROIR_SOCKET, or restore ProgramData" >&2
        exit 2
      fi
      config=$programdata/terroir/config/service.json
      # The Windows form (D:\...) works with both Git Bash's curl and curl.exe.
      default=$(cygpath -w "$programdata/terroir/run/terroir.sock") || {
        echo "terroir: cygpath cannot convert the default socket path" >&2
        exit 2
      }
      ;;
    Linux)
      config=/etc/terroir/service.json
      default=/run/terroir/terroir.sock
      ;;
    Darwin)
      config="/Library/Application Support/terroir/config/service.json"
      default=/var/run/terroir/terroir.sock
      ;;
  esac
  if [ -n "$config" ] && [ -e "$config" ]; then
    sock=$default
  fi
fi

if [ -n "$sock" ]; then
  curl -sSf --connect-timeout 1 --max-time 5 --unix-socket "$sock" -X POST -T - "http://terroir/hook/$event" || exit 2
  exit 0
fi

port=${TERROIR_PORT:-27613}
case "$port" in
  '' | *[!0-9]*)
    echo "terroir: TERROIR_PORT is not a port number: '$port'" >&2
    exit 2
    ;;
esac

curl -sSf --connect-timeout 1 --max-time 5 -X POST -T - "http://127.0.0.1:$port/hook/$event" || exit 2
