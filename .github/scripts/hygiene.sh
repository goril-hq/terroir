#!/usr/bin/env bash
# Repository hygiene that CI can check without any private data (docs/development.md, Checks before
# a commit). The private-name check (terroir check-names) needs each Project's own name list, which
# never leaves the PC: it stays a local check.
#
#   1. No em dash (U+2014) in a tracked document (.md .markdown .mdx .txt .rst .adoc .html .htm, or a
#      file with no extension), SPEC.md included since its version 3.0. Code and data files are free
#      since 2026-12-16.
#   2. No real user's home folder: only the synthetic users of tests and examples (someone, or one
#      letter, and its Windows short name SOMEON~1) may appear in C:\Users\..., /home/... or
#      /Users/... paths.
#   3. No e-mail address other than a no-reply or example one.
#   4. Every row of a Markdown table as wide as its header (md-tables.sh), in every tracked .md
#      except SPEC.md (the user's normative text) and audit/ (dated reports).
#   5. Every plan in docs/superpowers/plans/ has a status line under its title
#      (**Status:** executed in #nn, in progress, not started, superseded, to be revised).
#   6. Every remote action in .github/workflows is pinned by a 40 hex commit SHA (a tag can move; a
#      commit cannot). Dependabot updates the SHA and its version comment.
set -u
fail=0

report() {
  echo "::error::$1"
  echo "$2" | head -20
  fail=1
}

em_dash=$(git grep -n -I $'\xe2\x80\x94' -- . \
  | grep -i -E '^([^:]*/)?([^/:.]+|[^/:]*\.(md|markdown|mdx|txt|rst|adoc|html|htm)):[0-9]+:' || true)
[ -n "$em_dash" ] && report "em dash (U+2014) in tracked documents: use a comma, a colon, parentheses or two sentences" "$em_dash"

user_paths=$(git grep -n -I -P '[A-Za-z]:[\\/]{1,2}Users[\\/]{1,2}(?!someone\b|SOMEON~\d)[A-Za-z][\w.-]+|/home/(?!someone\b)[a-z][\w.-]+|/Users/(?!someone\b)[A-Za-z][\w.-]+' -- . ':!.github/scripts/hygiene.sh' || true)
[ -n "$user_paths" ] && report "a real user's home folder in tracked files: use a parameter (.env) or a synthetic user (someone)" "$user_paths"

emails=$(git grep -n -I -o -P '[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}' -- . ':!.github/scripts/hygiene.sh' \
  | grep -v -i -E '@(users\.noreply\.github\.com|anthropic\.com|example\.(com|org|net))$' \
  | grep -v -i -E ':noreply@' \
  | grep -v -E ':git@[A-Za-z0-9.-]+$' || true)  # the SSH user of a remote URL (git@host:owner/repo), not a person
[ -n "$emails" ] && report "an e-mail address in tracked files: keep only no-reply or example addresses" "$emails"

# Only files present in the working tree: a tracked file deleted but not yet staged is not a finding
# (md-tables.sh itself still reports a missing file when called directly). No process per file.
md_files=()
while IFS= read -r -d '' f; do
  [ -f "$f" ] && md_files+=("$f")
done < <(git ls-files -z -- '*.md' ':!SPEC.md' ':!audit/**')
if [ "${#md_files[@]}" -gt 0 ]; then
  tables=$(bash .github/scripts/md-tables.sh "${md_files[@]}" 2>&1)
  [ $? -ne 0 ] && report "a Markdown table row with a different cell count than its header (write a literal pipe as \\|)" "$tables"
fi

# One awk over every plan: the status line must be within the first 5 lines (under the title). The
# CR of a CRLF line is stripped, so CRLF reads as LF.
plans=$(awk '
  FNR == 1 { if (NR > 1 && !ok) print prev ":1: no status line (**Status:** executed in #nn | in progress | not started | superseded by <file> | to be revised against vX.Y.Z before use)"; ok = 0; prev = FILENAME }
  FNR <= 5 { l = $0; sub(/\r$/, "", l); if (l ~ /^\*\*Status:\*\* (executed|in progress|not started|superseded|to be revised)/) ok = 1 }
  END { if (NR > 0 && !ok) print prev ":1: no status line (**Status:** executed in #nn | in progress | not started | superseded by <file> | to be revised against vX.Y.Z before use)" }
' docs/superpowers/plans/*.md 2>/dev/null)
[ -n "$plans" ] && report "a plan without a status line under its title" "$plans"

# One git grep over every workflow: a `uses:` of a remote action (not a local ./ one) whose ref is not
# a 40 hex commit SHA, with or without the leading `- `.
unpinned=$(git grep -n -P '^\s*(-\s*)?uses:\s*(?!\./)[^@\s]+@(?![0-9a-f]{40}\b)' -- .github/workflows || true)
[ -n "$unpinned" ] && report "an action not pinned by commit SHA (write owner/repo@<40 hex> # vX.Y.Z)" "$unpinned"

if [ "$fail" -eq 0 ]; then
  echo "hygiene: no em dash in a document, no real home folder, no personal e-mail, tables well formed, every plan has a status, actions pinned"
fi
exit "$fail"
