#!/usr/bin/env bash
# The set of skipped tests of a job is pinned: a test that skips without being listed, or is listed
# and runs, fails the job (a skip is never silent, and never quietly widens).
#
#   expected-skips.sh <trx-file> <expected-file>
#
# <trx-file> is the TRX a `dotnet test --logger trx` run wrote. Every UnitTestResult whose outcome is
# NotExecuted is a skipped test; its testName is decoded (&quot; &amp; &lt; &gt; &apos;), then
# compared with <expected-file>: one name per line, blank lines and "#" comment lines ignored.
#
# Finding: "skipped now, not expected: <name>" or "expected to skip, ran: <name>" (sorted).
# Clean: "expected-skips: <n> skipped, as expected", exit 0. Any finding: exit 1. Unusable input
# (a file missing, a TRX with no result at all): exit 1 with the reason.
#
# One awk process reads both files (CR stripped inside it) and one sort orders the findings:
# process start is slow in Git Bash, and the awk is portable (no gawk extensions).
set -u

if [ "$#" -ne 2 ]; then
  echo "usage: expected-skips.sh <trx-file> <expected-file>" >&2
  exit 2
fi
trx=$1
expected=$2
for file in "$trx" "$expected"; do
  if [ ! -f "$file" ]; then
    echo "$file:0: file not found"
    exit 1
  fi
done

out=$(awk '
  function decode(s) {
    gsub(/&quot;/, "\"", s); gsub(/&lt;/, "<", s); gsub(/&gt;/, ">", s)
    gsub(/&apos;/, "\047", s); gsub(/&amp;/, "\\&", s)
    return s
  }
  { sub(/\r$/, "") }
  FILENAME == ARGV[1] { buf = buf $0 " "; next }
  /^[ \t]*(#|$)/ { next }
  { sub(/[ \t]+$/, ""); want[$0] = 1 }
  END {
    n = split(buf, parts, "<")
    for (i = 1; i <= n; i++) {
      if (parts[i] !~ /^UnitTestResult[ \t]/) { continue }
      seen++
      if (!match(parts[i], /testName="[^"]*"/)) { continue }
      name = decode(substr(parts[i], RSTART + 10, RLENGTH - 11))
      ran[name] = 1
      if (match(parts[i], /outcome="[^"]*"/) && substr(parts[i], RSTART + 9, RLENGTH - 10) == "NotExecuted") {
        skipped[name] = 1
      }
    }
    if (seen == 0) { print "no UnitTestResult in " ARGV[1]; exit }
    for (name in skipped) { count++; if (!(name in want)) { print "skipped now, not expected: " name; bad = 1 } }
    for (name in want) { if (!(name in skipped)) { print "expected to skip, " ((name in ran) ? "ran" : "not found") ": " name; bad = 1 } }
    if (!bad) { print "expected-skips: " count + 0 " skipped, as expected" }
  }
' "$trx" "$expected" | sort)

printf '%s\n' "$out"
case "$out" in
  expected-skips:*) exit 0 ;;
  *) echo "edit $expected if the change is intended"; exit 1 ;;
esac
