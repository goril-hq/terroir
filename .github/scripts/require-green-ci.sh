#!/usr/bin/env bash
# A release publishes only a commit whose `ci` run is green: the release workflow's first job runs
# this on the tagged commit.
#
#   require-green-ci.sh <sha>
#
# It lists the runs of ci.yml for <sha> (GitHub API, through gh, needs GH_TOKEN and
# GITHUB_REPOSITORY), as lines "status<TAB>conclusion<TAB>event". Only the events push and
# workflow_dispatch count: a pull request run proves the branch, not the commit that was tagged.
#
#   any run completed with success   exit 0, "ci green on <sha>" (a cancelled run followed by a
#                                    green rerun of the same commit passes)
#   a run queued or in progress      poll every REQUIRE_GREEN_POLL s (default 30) up to
#                                    REQUIRE_GREEN_TIMEOUT s (default 5400), then exit 1,
#                                    "ci still running on <sha>"
#   only completed, none succeeded   exit 1, "ci did not pass on <sha>"
#   no run at all (rare since 2026-12-18: ci runs on every commit; a run cancelled or lost): poll up to
#                                    REQUIRE_GREEN_NONE_TIMEOUT s (default 300), then exit 1 with
#                                    the command that starts one on the tag (GITHUB_REF_NAME)
#
# A failed listing (gh error, network) is retried, but on its own budget: REQUIRE_GREEN_ERROR_TIMEOUT s
# (default 300) counted from the first failure of a row, reset by a successful listing; then exit 1
# with the last error.
#
# Test seam: when GH_RUNS_TSV names a file, its lines replace the gh call; a missing file is a
# failed listing.
set -u

if [ "$#" -ne 1 ]; then
  echo "usage: require-green-ci.sh <sha>" >&2
  exit 2
fi
sha=$1
poll=${REQUIRE_GREEN_POLL:-30}
timeout=${REQUIRE_GREEN_TIMEOUT:-5400}
none_timeout=${REQUIRE_GREEN_NONE_TIMEOUT:-300}
error_timeout=${REQUIRE_GREEN_ERROR_TIMEOUT:-300}

runs() {
  if [ -n "${GH_RUNS_TSV:-}" ]; then
    cat "$GH_RUNS_TSV"
  else
    gh api "repos/$GITHUB_REPOSITORY/actions/workflows/ci.yml/runs?head_sha=$sha&per_page=50" \
      --jq '.workflow_runs[] | [.status, (.conclusion // "none"), .event] | @tsv'
  fi
}

ref=${GITHUB_REF_NAME:-<tag>}
errfile=$(mktemp)
trap 'rm -f "$errfile"' EXIT
start=$SECONDS
error_start=
while true; do
  if ! listing=$(runs 2>"$errfile"); then
    # A failed listing is no answer yet: keep polling for its own budget, counted from the first
    # failure in a row, and say the last error when it runs out.
    last_error=$(tr -d '\r' < "$errfile" | tail -n 1)
    error_start=${error_start:-$SECONDS}
    if [ "$((SECONDS - error_start))" -ge "$error_timeout" ]; then
      echo "require-green-ci: cannot list the ci runs of $sha: ${last_error:-no error output}"
      exit 1
    fi
    sleep "$poll"
    continue
  fi
  error_start=
  # Count what matters: green, still going, finished without success.
  read -r green active done_bad <<EOF2
$(printf '%s\n' "$listing" | tr -d '\r' | awk -F'\t' '
  $3 != "push" && $3 != "workflow_dispatch" { next }
  $1 == "completed" && $2 == "success" { g++; next }
  $1 == "completed" { b++; next }
  NF >= 3 { a++ }
  END { print g + 0, a + 0, b + 0 }')
EOF2
  elapsed=$((SECONDS - start))
  if [ "$green" -gt 0 ]; then
    echo "ci green on $sha"
    exit 0
  elif [ "$active" -gt 0 ]; then
    if [ "$elapsed" -ge "$timeout" ]; then
      echo "ci still running on $sha"
      exit 1
    fi
  elif [ "$done_bad" -gt 0 ]; then
    echo "ci did not pass on $sha"
    exit 1
  elif [ "$elapsed" -ge "$none_timeout" ]; then
    echo "no ci run for $sha: start one with gh workflow run ci.yml --ref $ref, then re-run this release"
    exit 1
  fi
  sleep "$poll"
done
