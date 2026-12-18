#!/usr/bin/env bash
# Markdown tables checked: every row of a table has as many cells as its header.
#
#   md-tables.sh [--dates] <file>...
#
# A table is a header row, a separator row (|---|---|), then rows that start with "|". Cells are
# counted by unescaped "|": a "\|" is text, also inside a code span (GitHub reads it that way, and
# an unescaped one inside a code span still breaks the row). Lines inside a fenced code block are
# not tables; a fence closes only on the same character (` or ~), at least as long as the opening
# one (CommonMark). With --dates, the first cell of each row that holds a YYYY-MM-DD date must not be
# earlier than the date of the row before.
#
# Finding: <file>:<line>: <n> cells, header has <m>   (or: <date> after <previous date>, or
#   a table row outside a table: a line starting with "|" that is no header of a table, or follows
#   a table after a break)
# One awk process reads every file; CR is stripped inside awk (no tr per file).
# Clean: one summary line, exit 0. Any finding: exit 1.
set -u

dates=0
if [ "${1:-}" = "--dates" ]; then
  dates=1
  shift
fi
if [ "$#" -eq 0 ]; then
  echo "usage: md-tables.sh [--dates] <file>..." >&2
  exit 2
fi

fail=0
files=()
for file in "$@"; do
  if [ -f "$file" ]; then
    files+=("$file")
  else
    echo "$file:0: file not found"
    fail=1
  fi
done

# One awk process for all files (process start is slow in Git Bash). The CR of a CRLF line is
# stripped inside awk, which is how this script meets the "read CRLF as LF" rule without tr.
if [ "${#files[@]}" -gt 0 ]; then
  result=$(awk -v dates="$dates" '
    function pipes(s,   t) { t = s; gsub(/\\\|/, "", t); return gsub(/\|/, "", t) }
    function cells(s,   n) {
      sub(/^[ \t]+/, "", s); sub(/[ \t]+$/, "", s)
      n = pipes(s)
      if (s ~ /\|$/ && s !~ /\\\|$/) { n-- }
      return n
    }
    function first(s,   t) {
      t = s; sub(/^[ \t]*\|[ \t]*/, "", t); sub(/[ \t]*\|.*$/, "", t); return t
    }
    function flush() {
      if (header != "") { printf "%s:%d: a table row outside a table\n", curfile, hline; bad = 1 }
      header = ""
    }
    FNR == 1 { flush(); curfile = FILENAME; fence = 0; intable = 0; prev = "" }
    { sub(/\r$/, "") }
    /^[ \t]*(```|~~~)/ {
      t = $0; sub(/^[ \t]+/, "", t)
      ch = substr(t, 1, 1)
      run = t; sub("^[" ch "]+", "", run); len = length(t) - length(run)
      if (!fence) { fence = 1; fch = ch; flen = len }
      else if (ch == fch && len >= flen && run ~ /^[ \t]*$/) { fence = 0 }
      else { next }
      intable = 0; next
    }
    fence { next }
    {
      line = $0
      if (intable) {
        if (line ~ /^[ \t]*\|/) {
          n = cells(line)
          if (n != width) { printf "%s:%d: %d cells, header has %d\n", FILENAME, FNR, n, width; bad = 1 }
          if (dates) {
            d = first(line)
            if (d ~ /^[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]$/) {
              if (prev != "" && d < prev) { printf "%s:%d: %s after %s\n", FILENAME, FNR, d, prev; bad = 1 }
              prev = d
            }
          }
          next
        }
        intable = 0
      }
      if (header != "" && line ~ /^[ \t]*\|[ \t:|-]*-[ \t:|-]*$/ && cells(line) == cells(header)) {
        intable = 1; width = cells(header); tables++; prev = ""; header = ""; next
      }
      flush()
      if (line ~ /^[ \t]*\|/) { header = line; hline = FNR }
    }
    END {
      flush()
      printf "TABLES %d\n", tables + 0; exit bad ? 1 : 0 }
  ' "${files[@]}")
  status=$?
  total=$(echo "$result" | sed -n 's/^TABLES \([0-9]*\)$/\1/p')
  echo "$result" | grep -v '^TABLES '
  [ "$status" -ne 0 ] && fail=1
fi

if [ "$fail" -eq 0 ]; then
  echo "md-tables: ${total:-0} tables, every row as wide as its header"
fi
exit "$fail"
