#!/usr/bin/env bash
# Does a change touch anything ci tests? The ci workflow's first job pipes the changed files into
# this script and skips the steps of its other jobs, not the jobs, when the answer is no: a job
# skipped by a path filter or a job condition never reports its check, and a required check that
# never reports blocks the merge (docs/development.md, Pull requests into a protected master).
#
#   git diff --name-only <base>...<head> | code-changed.sh
#   code-changed.sh <file of paths>
#
# Reads one path per line on stdin (CRLF accepted) and prints one line on stdout, for
# $GITHUB_OUTPUT: "code=false" when every path is a document, a GitHub setting or Claude Code
# tooling, "code=true" otherwise. No path at all prints "code=true": when in doubt, ci runs.
# A count goes to stderr.
#
# What does not need ci (the list paths-ignore held until 2026-12-18):
#   *.md at the root, docs/, templates/**/*.md, .github/dependabot.yml, .github/release.yml,
#   .github/rulesets/, .claude/, .mcp.json
set -u

# A file argument replaces stdin (the tests use it).
if [ "$#" -ge 1 ]; then
  exec < "$1"
fi

is_doc() {
  case "$1" in
    docs/* | .claude/* | .github/rulesets/*) return 0 ;;
    .github/dependabot.yml | .github/release.yml | .mcp.json) return 0 ;;
    templates/*.md) return 0 ;; # a case pattern's * crosses folders
    */*) return 1 ;;
    *.md) return 0 ;; # a Markdown file at the root
  esac
  return 1
}

total=0
code=0
while IFS= read -r path || [ -n "$path" ]; do
  path=${path%$'\r'}
  [ -z "$path" ] && continue
  total=$((total + 1))
  if ! is_doc "$path"; then
    code=$((code + 1))
  fi
done

if [ "$total" -eq 0 ]; then
  echo "code-changed: no changed path read, ci runs" >&2
  echo "code=true"
elif [ "$code" -gt 0 ]; then
  echo "code-changed: $code of $total changed paths need ci" >&2
  echo "code=true"
else
  echo "code-changed: all $total changed paths are documents or settings, ci skips its steps" >&2
  echo "code=false"
fi
