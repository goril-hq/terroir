#!/usr/bin/env bash
# PreToolUse hook on Bash and PowerShell (CLAUDE.md, Rules): before a `git commit` in this repository, run the
# checks a commit needs, and refuse the commit (exit 2) when one fails or cannot run.
#   1. hygiene.sh: no em dash in a document, no real home folder, no personal e-mail in a tracked file,
#      Markdown tables well formed, a status line on every plan, every action pinned by commit SHA;
#   2. terroir check-names against every registered Project. It prints file and line only, never the
#      name, and scans only the files Git could commit (tracked, or untracked and not ignored), so
#      a git-ignored local file such as .agentic/project.json is left out.
#      - On a native service install (ADR 0012): the installed `terroir`, else the installed `apdlc`
#        (the name before), each over the Projects listed in its own service.json.
#      - Otherwise: a one-off container (development form), over the Project roots holding
#        .agentic/project.json under the projects mount; an image older than --files-from scans
#        the whole tree instead.
# Both run in every tree the commit may run in: the call's working directory, and each worktree of
# the same repository the command moves to first (`cd`, `git -C`; see below), so a commit in a
# linked worktree checks that worktree. A container run there reads the main clone's .env.
# Any other command passes untouched. The payload is read with grep (no jq on the host) and the
# trigger is plain text matching, not the product's git reader (the hook must work with an older
# installed binary and with no service): the tool is Bash or PowerShell, and the command holds a
# word `git` (bare, git.exe, quoted, or ending a path) followed later by a word `commit`, in any case
# (Windows runs `Git` and `GIT.EXE`). A command
# that merely mentions both (`git log --grep commit`) also triggers the checks, which is harmless.
# With no registered Project the hook refuses (exit 2): a check that scans nothing is no check.
# Read from the environment of the Claude Code process (a prefix on the command never reaches the
# hook; the script reads no other setting):
#   TERROIR_PRECOMMIT_NO_PROJECT_OK=1      accept a machine with no registered Project: start Claude
#                                          Code with it set, or commit from your own terminal.
# Test-only variables:
#   TERROIR_PRECOMMIT_DRY_RUN=1            print `check` or `pass` after the trigger test, exit 0;
#                                          never set it outside tests: it skips the checks;
#   TERROIR_PRECOMMIT_SERVICE_JSON=<file>  read the Projects from this service.json, native branch
#                                          (no installed binary and no Docker needed to reach it);
#   TERROIR_PRECOMMIT_PRINT_TREES=1        print the trees the checks would run in, one per line,
#                                          and exit 0 without checking.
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
if [ -n "${TERROIR_PRECOMMIT_DRY_RUN:-}" ]; then
  if [ "$trigger" = 1 ]; then echo check; else echo pass; fi
  exit 0
fi
[ "$trigger" = 1 ] || exit 0

to_unix() {
  if command -v cygpath >/dev/null 2>&1; then
    case "$1" in [A-Za-z]:*) cygpath -u "$1"; return ;; esac
  fi
  printf '%s' "$1"
}

# A JSON string's value from the payload, escapes undone (\\ last, through a placeholder), the
# \u escapes of the shell's punctuation included (a serializer may escape & < > ' " + `).
json_value() {
  printf '%s' "$payload" | grep -oE "\"$1\" *: *\"(\\\\.|[^\"\\\\])*\"" | head -n 1 \
    | sed -E -e "s/^\"$1\" *: *\"//" -e 's/"$//' -e 's/\\\\/\x01/g' -e 's/\\"/"/g' -e 's/\\u0022/"/g' \
      -e "s/\\\\u0027/'/g" -e 's/\\u0026/\&/g' -e 's/\\u003[cC]/</g' -e 's/\\u003[eE]/>/g' \
      -e 's/\\u002[bB]/+/g' -e 's/\\u0060/`/g' -e 's/\\u0024/$/g' \
      -e 's/\\n/\n/g' -e 's/\\t/\t/g' -e 's/\\r//g' -e 's/\x01/\\/g'
}

# The directory a `cd` or `-C` argument names, relative to $1, or nothing when it does not exist
# (the cd then fails and the commit runs where the shell already was, which is checked anyway).
resolve() {
  local base=$1 arg=$2
  case "$arg" in \"*\") arg=${arg:1:${#arg}-2} ;; \'*\') arg=${arg:1:${#arg}-2} ;; esac
  case "$arg" in "~" | "~/"*) arg="$HOME${arg:1}" ;; esac
  arg=$(to_unix "$arg")
  case "$arg" in /*) ;; *) arg="$base/$arg" ;; esac
  (cd "$arg" 2>/dev/null && pwd)
}

# The trees the commit may run in. The call's working directory first (a worktree has its own),
# else the project directory. Then every directory the command moves to before committing: `cd`,
# `pushd`, `Set-Location`, `Push-Location` (`sl`, `chdir`), and `git -C`, so that
# `cd <worktree> && git commit` from a session opened in the main clone checks the worktree. A
# tree of another repository is left to that repository. An argument the shell expands (`$`, a
# backquote) cannot be read before it runs: the commit is refused (fail closed).
cwd=$(json_value cwd | head -n 1)
base=""
[ -n "$cwd" ] && base=$(resolve / "$cwd")
first=$( { [ -n "$base" ] && git -C "$base" rev-parse --show-toplevel 2>/dev/null; } || printf '%s' "${CLAUDE_PROJECT_DIR:-$(git rev-parse --show-toplevel 2>/dev/null)}")
first=$(resolve / "$first")
[ -n "$first" ] || { echo "pre-commit check refused the commit: cannot find the repository" >&2; exit 2; }
[ -n "$base" ] || base=$first
common=$(git -C "$first" rev-parse --path-format=absolute --git-common-dir 2>/dev/null)
trees=$(git -C "$first" rev-parse --show-toplevel 2>/dev/null || printf '%s' "$first")

command=$(json_value command)
arg='("[^"]*"|'"'"'[^'"'"']*'"'"'|[^[:space:];&|()]+)'
nav="(^|[;&|({])[[:space:]]*(cd|chdir|pushd|sl|Set-Location|Push-Location)[[:space:]]+(-(Literal)?Path[[:space:]]+)?${arg}"
targets=$( {
  printf '%s\n' "$command" | grep -oiE "$nav" \
    | sed -E 's/^[;&|({]?[[:space:]]*[A-Za-z-]+[[:space:]]+(-[A-Za-z]+[[:space:]]+)?/cd\t/'
  printf '%s\n' "$command" | grep -oE "(^|[[:space:]])-C[[:space:]]+${arg}" \
    | sed -E 's/^[[:space:]]*-C[[:space:]]+/C\t/'
} )
here=$base
while IFS=$'\t' read -r kind target; do
  [ -n "$target" ] || continue
  case "$target" in
    \'*) ;;
    *[\$\`]*)
      printf 'pre-commit check refused the commit: cannot tell which tree it runs in, %s is expanded by the shell. Use a literal path, or run the commit from the tree.\n' "$target" >&2
      exit 2
      ;;
  esac
  dir=$(resolve "$here" "$target")
  [ -n "$dir" ] || continue
  [ "$kind" = cd ] && here=$dir
  tree=$(git -C "$dir" rev-parse --show-toplevel 2>/dev/null) || continue
  [ "$(git -C "$tree" rev-parse --path-format=absolute --git-common-dir 2>/dev/null)" = "$common" ] || continue
  trees=$(printf '%s\n%s' "$trees" "$tree" | awk '!seen[$0]++')
done <<<"$targets"

if [ -n "${TERROIR_PRECOMMIT_PRINT_TREES:-}" ]; then
  printf '%s\n' "$trees"
  exit 0
fi

# Sets native and config to the binary and the configuration of a service install named $1, per OS
# (ADR 0012), and fails when either is missing: a binary only ever reads its own install's list. Git
# Bash may expose ProgramFiles as PROGRAMFILES; ProgramData keeps its case.
find_install() {
  local pf pd
  native=""
  config=""
  case "$(uname -s)" in
    MINGW*|MSYS*|CYGWIN*)
      pf="${ProgramFiles:-${PROGRAMFILES:-}}"
      pd="${ProgramData:-${PROGRAMDATA:-}}"
      [ -n "$pf" ] && [ -n "$pd" ] || return 1
      native="$(cygpath -u "$pf")/$1/$1.exe"
      config="$(cygpath -u "$pd")/$1/config/service.json"
      ;;
    Darwin)
      native="/usr/local/libexec/$1/$1"
      config="/Library/Application Support/$1/config/service.json"
      ;;
    *)
      native="/opt/$1/$1"
      config="/etc/$1/service.json"
      ;;
  esac
  [ -f "$config" ] && [ -x "$native" ]
}

# Remove the apdlc fallback once the user's machine is migrated (terroir service script migrate).
find_install terroir || find_install apdlc || { native=""; config=""; }

no_project() {
  [ -n "${TERROIR_PRECOMMIT_NO_PROJECT_OK:-}" ] && return 0
  echo "pre-commit check refused the commit: no registered Project, so the private-name check would scan nothing. Register a Project, start Claude Code with TERROIR_PRECOMMIT_NO_PROJECT_OK=1 in its environment, or commit from your own terminal." >&2
  exit 2
}

[ -n "${TERROIR_PRECOMMIT_SERVICE_JSON:-}" ] && config="$TERROIR_PRECOMMIT_SERVICE_JSON"

# Hygiene and the private-name check over one tree (the current directory).
check_tree() {
  local out files
  if ! out=$(bash .github/scripts/hygiene.sh 2>&1); then
    printf 'pre-commit check refused the commit: hygiene failed in %s.\n%s\n' "$PWD" "$out" >&2
    exit 2
  fi

  if ! files=$(git ls-files -co --exclude-standard); then
    echo "pre-commit check refused the commit: git ls-files failed" >&2
    exit 2
  fi

  if [ -f "$config" ]; then
    # The registered Projects: the strings of the "projects" array, JSON escapes undone.
    set --
    while IFS= read -r project; do
      [ -n "$project" ] && set -- "$@" --project "$project"
    done < <(tr -d '\r\n' < "$config" | grep -o '"projects" *: *\[[^]]*\]' | grep -o '"[^"]*"' | sed -n '2,$p' | sed -e 's/^"//' -e 's/"$//' -e 's/\\\\/\\/g')
    if [ $# -eq 0 ]; then
      no_project
      return 0
    fi
    local repo_arg="$PWD"
    command -v cygpath >/dev/null 2>&1 && repo_arg=$(cygpath -w "$PWD")
    if ! out=$(printf '%s\n' "$files" | "$native" check-names --repo "$repo_arg" "$@" --files-from - 2>&1); then
      printf 'pre-commit check refused the commit: the private-name check failed or could not run in %s.\n%s\n' "$PWD" "$out" >&2
      exit 2
    fi
    return 0
  fi

  # The container mounts the tree compose runs in (compose.yaml, `source: .`) at /terroir-repo. A
  # linked worktree has no .env (git-ignored): it reads the main clone's.
  local env_file=() main
  if [ ! -f .env ]; then
    main=$(git worktree list --porcelain | sed -n '1s/^worktree //p')
    [ -n "$main" ] && [ -f "$main/.env" ] && env_file=(--env-file "$main/.env")
  fi
  # shellcheck disable=SC2016 # expanded by the container's shell
  local names='set --; for d in /work/projects/*/; do [ -f "$d.agentic/project.json" ] && set -- "$@" --project "$d"; done
if [ $# -eq 0 ]; then echo "no registered Project"; exit 0; fi
if terroir help | grep -q -- --files-from; then set -- "$@" --files-from -; fi
exec terroir check-names --repo /terroir-repo "$@"'
  if ! out=$(printf '%s\n' "$files" | MSYS_NO_PATHCONV=1 docker compose ${env_file[@]+"${env_file[@]}"} run --rm --no-deps -T --entrypoint sh terroir -c "$names" 2>/dev/null); then
    printf 'pre-commit check refused the commit: the private-name check failed or could not run in %s (is Docker up, and does .env hold the TERROIR_ names of .env.example?).\n%s\n' "$PWD" "$out" >&2
    exit 2
  fi
  case "$out" in *"no registered Project"*) no_project ;; esac
}

while IFS= read -r tree; do
  cd "$tree" || { echo "pre-commit check refused the commit: cannot enter $tree" >&2; exit 2; }
  check_tree
done <<<"$trees"

exit 0
