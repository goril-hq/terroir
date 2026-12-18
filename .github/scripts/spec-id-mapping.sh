#!/usr/bin/env bash
# Checks that a specification change gives every old ID a recorded fate (SPEC.md §0.2: IDs are
# stable, a retired ID is never reused). Used for the 2.2 to 3.0 rewrite:
#
#   bash .github/scripts/spec-id-mapping.sh <(git show master:SPEC.md) \
#     docs/spec-history/2026-11-29-v2.2-to-v3.0.md SPEC.md
#
#   1. Every ID of the old spec has a row in the mapping table (first column).
#   2. Every row's fate is Kept, Changed, Moved to annex, Merged into <ID>, or Retired.
#   3. With the new spec: an ID marked Retired or Merged is no longer defined there
#      (a table row "| <ID> |" or a rule "**<ID>.**").
#   4. With the new spec: an ID defined there in the new ranges (K.., FR-031+, SEC-15+, AT-32+)
#      does not appear in the old spec.
set -u
old=$1 note=$2 new=${3:-}
id_re='\b[A-K][0-9]{2}\b|FR-[0-9]{3}|POL-[0-9]{2}|ECON-[0-9]{2}|SEC-[0-9]{2}|AT-[0-9]{2}|\bR[0-9]{1,2}\b'
fail=0

old_ids=$(grep -oE "$id_re" "$old" | sort -u)
# An unreadable or empty old spec would leave nothing to map and pass: fail closed instead.
[ -z "$old_ids" ] && { echo "no IDs read from $old"; exit 1; }
# Mapping rows: "| <ID> | <fate> | ...", after the header "| 2.2 ID | Fate |".
rows=$(awk '/^\| 2\.2 ID \| Fate \|/{t=1;next} t&&/^\|/{print} t&&!/^\|/{t=0}' "$note" | grep -vE '^\|[- |]+\|$')
mapped=$(echo "$rows" | awk -F'|' '{gsub(/ /,"",$2); print $2}' | sort -u)

missing=$(comm -23 <(echo "$old_ids") <(echo "$mapped"))
if [ -n "$missing" ]; then
  echo "unmapped old IDs ($(echo "$missing" | wc -l)):"; echo "$missing" | tr '\n' ' '; echo; fail=1
fi

bad=$(echo "$rows" | awk -F'|' 'NF>2{f=$3; gsub(/^ +| +$/,"",f); if (f !~ /^(Kept|Changed|Moved to annex|Retired|Merged into [A-Z]+-?[0-9]+)$/) print $2": "f}')
if [ -n "$bad" ]; then echo "rows with an invalid fate:"; echo "$bad"; fail=1; fi

if [ -n "$new" ]; then
  gone=$(echo "$rows" | awk -F'|' '$3 ~ /Retired|Merged into/ {gsub(/ /,"",$2); print $2}')
  for id in $gone; do
    if grep -qE "^\| *$id *\||\*\*$id\.\*\*" "$new"; then echo "retired or merged ID still defined: $id"; fail=1; fi
  done
  defined=$(grep -oE "^\| *(K[0-9]{2}|FR-0(3[1-9]|[4-9][0-9])|SEC-(1[5-9]|[2-9][0-9])|AT-(3[2-9]|[4-9][0-9])) *\||\*\*(SEC|FR)-[0-9]+\.\*\*" "$new" \
    | grep -oE "$id_re" | sort -u)
  reused=$(comm -12 <(echo "$defined") <(echo "$old_ids"))
  if [ -n "$reused" ]; then echo "new IDs that reuse an old number:"; echo "$reused"; fail=1; fi
fi

[ "$fail" -eq 0 ] && echo "spec-id-mapping: every old ID has a fate, no ID reused"
exit "$fail"
