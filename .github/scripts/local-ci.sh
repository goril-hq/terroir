#!/usr/bin/env bash
# Run from a trusted checkout. No credentials, hosted runner or privileged install required.
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
mode=${1:-full}
case "$mode" in
  full|quick|hygiene) ;;
  *) echo "usage: bash .github/scripts/local-ci.sh [full|quick|hygiene]" >&2; exit 2 ;;
esac
git diff --check
git diff --cached --check
bash .github/scripts/hygiene.sh
if [[ $mode == hygiene ]]; then exit 0; fi
dotnet --version
if [[ $mode == quick ]]; then
  base=${CI_BASE:-origin/main}
  if git rev-parse --verify --quiet "$base^{commit}" >/dev/null &&
     filter=$(bash .github/scripts/affected-tests.sh "$base") &&
     [[ -n $filter && $filter != full ]]; then
    dotnet test --configuration Release --filter "$filter"
    exit 0
  fi
  echo 'Using the full suite because the base or a narrow filter is unavailable.'
fi
dotnet test --configuration Release --filter 'Category!=Timing'
dotnet test --configuration Release --no-build --filter 'Category=Timing' -- xUnit.ParallelizeTestCollections=false
