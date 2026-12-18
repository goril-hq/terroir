#!/usr/bin/env bash
# PreToolUse hook on Bash and PowerShell (CLAUDE.md, Rules): before a `git commit` in this repository, run the
# checks a commit needs, and refuse the commit (exit 2) when one fails or cannot run.
#   1. hygiene.sh: no em dash in a document, no real home folder, no personal e-mail in a tracked file,
#      Markdown tables well formed, a status line on every plan, every action pinned by commit SHA;
#   2. apdlc check-names against every registered Project. It prints file and line only, never the
#      name, and scans only the files Git could commit (tracked, or untracked and not ignored), so
#      a git-ignored local file such as .agentic/project.json is left out.
#      - On a native service install (ADR 0012): the installed `apdlc`, over the Projects listed
#        in the service's service.json.
#      - Otherwise: a one-off container (development form), over the Project roots holding
#        .agentic/project.json under the projects mount; an image older than --files-from scans
#        the whole tree instead.
# Any other command passes untouched. The payload is read with grep (no jq on the host) and the
# trigger is plain text matching, not the product's git reader (the hook must work with an older
# installed binary and with no service): the tool is Bash or PowerShell, and the command holds a
# word `git` (bare, git.exe, quoted, or ending a path) followed later by a word `commit`, in any case
# (Windows runs `Git` and `GIT.EXE`). A command
# that merely mentions both (`git log --grep commit`) also triggers the checks, which is harmless.
# With no registered Project the hook refuses (exit 2): a check that scans nothing is no check.
# Read from the environment of the Claude Code process (a prefix on the command never reaches the
# hook; the script reads no other setting):
#   APDLC_PRECOMMIT_NO_PROJECT_OK=1      accept a machine with no registered Project: start Claude
#                                        Code with it set, or commit from your own terminal.
# Test-only variables:
#   APDLC_PRECOMMIT_DRY_RUN=1            print `check` or `pass` after the trigger test, exit 0;
#                                        never set it outside tests: it skips the checks;
#   APDLC_PRECOMMIT_SERVICE_JSON=<file>  read the Projects from this service.json, native branch
#                                        (no installed binary and no Docker needed to reach it).
set -u
payload=$(cat)

# q: a quote as JSON carries it (\" or \u0022, \u0027) or as typed; a backslash may precede it.
q='(\\|"|'"'"'|u00(22|27))'
# ws: a blank, or the JSON escape of a newline, carriage return or tab (\n, \r, \t): the letter
# after the backslash must not count as part of a word.
ws='([[:space:]]|\\[nrt])'
re="(^|[^[:alnum:]_.-]|u00(22|27)|\\\\[nrt])git(\\.exe)?${q}*${ws}(.*(${ws}|${q}))?commit([^[:alnum:]_-]|\$)"
trigger=0
if printf '%s' "$payload" | grep -Eq '"tool_name" *: *"(Bash|PowerShell)"' \
  && printf '%s' "$payload" | grep -Eiq "$re"; then
  trigger=1
fi
if [ -n "${APDLC_PRECOMMIT_DRY_RUN:-}" ]; then
  if [ "$trigger" = 1 ]; then echo check; else echo pass; fi
  exit 0
fi
[ "$trigger" = 1 ] || exit 0

# The tree the commit runs in: the call's working directory (a worktree has its own), else the
# project directory. The JSON string's escaped backslashes are undone first.
cwd=$(printf '%s' "$payload" | grep -o '"cwd" *: *"[^"]*"' | head -n 1 | sed -e 's/^"cwd" *: *"//' -e 's/"$//' -e 's/\\\\/\\/g')
repo=$( { [ -n "$cwd" ] && git -C "$cwd" rev-parse --show-toplevel 2>/dev/null; } || printf '%s' "${CLAUDE_PROJECT_DIR:-$(git rev-parse --show-toplevel 2>/dev/null)}")
cd "$repo" || { echo "pre-commit check: cannot enter the repository" >&2; exit 2; }

if ! out=$(bash .github/scripts/hygiene.sh 2>&1); then
  printf 'pre-commit check refused the commit: hygiene failed.\n%s\n' "$out" >&2
  exit 2
fi

if ! files=$(git ls-files -co --exclude-standard); then
  echo "pre-commit check refused the commit: git ls-files failed" >&2
  exit 2
fi

# A native service install: its binary and its configuration, per OS (ADR 0012). Git Bash may
# expose ProgramFiles as PROGRAMFILES; ProgramData keeps its case.
native=""
config=""
case "$(uname -s)" in
  MINGW*|MSYS*|CYGWIN*)
    pf="${ProgramFiles:-${PROGRAMFILES:-}}"
    pd="${ProgramData:-${PROGRAMDATA:-}}"
    if [ -n "$pf" ] && [ -n "$pd" ]; then
      native="$(cygpath -u "$pf")/apdlc/apdlc.exe"
      config="$(cygpath -u "$pd")/apdlc/config/service.json"
    fi
    ;;
  Darwin)
    native="/usr/local/libexec/apdlc/apdlc"
    config="/Library/Application Support/apdlc/config/service.json"
    ;;
  *)
    native="/opt/apdlc/apdlc"
    config="/etc/apdlc/service.json"
    ;;
esac

no_project() {
  [ -n "${APDLC_PRECOMMIT_NO_PROJECT_OK:-}" ] && return 0
  echo "pre-commit check refused the commit: no registered Project, so the private-name check would scan nothing. Register a Project, start Claude Code with APDLC_PRECOMMIT_NO_PROJECT_OK=1 in its environment, or commit from your own terminal." >&2
  exit 2
}

[ -n "${APDLC_PRECOMMIT_SERVICE_JSON:-}" ] && config="$APDLC_PRECOMMIT_SERVICE_JSON"
if [ -f "$config" ] && { [ -x "$native" ] || [ -n "${APDLC_PRECOMMIT_SERVICE_JSON:-}" ]; }; then
  # The registered Projects: the strings of the "projects" array, JSON escapes undone.
  set --
  while IFS= read -r project; do
    [ -n "$project" ] && set -- "$@" --project "$project"
  done < <(tr -d '\r\n' < "$config" | grep -o '"projects" *: *\[[^]]*\]' | grep -o '"[^"]*"' | sed -n '2,$p' | sed -e 's/^"//' -e 's/"$//' -e 's/\\\\/\\/g')
  if [ $# -eq 0 ]; then
    no_project
    exit 0
  fi
  repo_arg="$repo"
  command -v cygpath >/dev/null 2>&1 && repo_arg=$(cygpath -w "$repo")
  if ! out=$(printf '%s\n' "$files" | "$native" check-names --repo "$repo_arg" "$@" --files-from - 2>&1); then
    printf 'pre-commit check refused the commit: the private-name check failed or could not run.\n%s\n' "$out" >&2
    exit 2
  fi
  exit 0
fi

# shellcheck disable=SC2016 # expanded by the container's shell
names='set --; for d in /work/projects/*/; do [ -f "$d.agentic/project.json" ] && set -- "$@" --project "$d"; done
if [ $# -eq 0 ]; then echo "no registered Project"; exit 0; fi
if apdlc help | grep -q -- --files-from; then set -- "$@" --files-from -; fi
exec apdlc check-names --repo /apdlc-repo "$@"'
if ! out=$(printf '%s\n' "$files" | MSYS_NO_PATHCONV=1 docker compose run --rm --no-deps -T --entrypoint sh apdlc -c "$names" 2>/dev/null); then
  printf 'pre-commit check refused the commit: the private-name check failed or could not run (is Docker up?).\n%s\n' "$out" >&2
  exit 2
fi
case "$out" in *"no registered Project"*) no_project ;; esac

exit 0
