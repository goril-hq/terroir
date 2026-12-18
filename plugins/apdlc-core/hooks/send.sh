#!/usr/bin/env bash
# The apdlc hook: posts the hook payload (stdin) to the apdlc service and prints its answer.
#   send.sh <event>
# Transport (design of the native service install, section 2a):
#   1. the socket when APDLC_SOCKET is set, or on a service install (its service.json exists):
#      APDLC_SOCKET, else the OS default socket;
#   2. otherwise loopback TCP on APDLC_PORT (default 27613);
#   3. a chosen socket is never retried over TCP, even when its file is gone (a stopped service
#      removes it), so a program squatting the port cannot answer for a stopped service;
#   4. any failure exits 2, which blocks the call (fail closed).
set -u

case "${1:-}" in
  PreToolUse | PostToolUse | SessionEnd) event=$1 ;;
  *)
    echo "apdlc: unknown hook event '${1:-}'" >&2
    exit 2
    ;;
esac

sock=${APDLC_SOCKET:-}
if [ -z "$sock" ]; then
  config=
  default=
  case "$(uname -s)" in
    MINGW* | MSYS* | CYGWIN*)
      # Git Bash keeps the Windows spelling (ProgramData); either may be set.
      programdata=${PROGRAMDATA:-${ProgramData:-}}
      if [ -z "$programdata" ]; then
        # Without it a service install cannot be told from none; the CLI refuses too.
        echo "apdlc: ProgramData is not set, so the service install cannot be found; set APDLC_SOCKET, or restore ProgramData" >&2
        exit 2
      fi
      config=$programdata/apdlc/config/service.json
      # The Windows form (D:\...) works with both Git Bash's curl and curl.exe.
      default=$(cygpath -w "$programdata/apdlc/run/apdlc.sock") || {
        echo "apdlc: cygpath cannot convert the default socket path" >&2
        exit 2
      }
      ;;
    Linux)
      config=/etc/apdlc/service.json
      default=/run/apdlc/apdlc.sock
      ;;
    Darwin)
      config="/Library/Application Support/apdlc/config/service.json"
      default=/var/run/apdlc/apdlc.sock
      ;;
  esac
  if [ -n "$config" ] && [ -e "$config" ]; then
    sock=$default
  fi
fi

if [ -n "$sock" ]; then
  curl -sSf --connect-timeout 1 --max-time 5 --unix-socket "$sock" -X POST -T - "http://apdlc/hook/$event" || exit 2
  exit 0
fi

port=${APDLC_PORT:-27613}
case "$port" in
  '' | *[!0-9]*)
    echo "apdlc: APDLC_PORT is not a port number: '$port'" >&2
    exit 2
    ;;
esac

curl -sSf --connect-timeout 1 --max-time 5 -X POST -T - "http://127.0.0.1:$port/hook/$event" || exit 2
