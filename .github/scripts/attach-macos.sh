#!/usr/bin/env bash
# Attaches the macOS binaries that were built to a release that is already published, with their
# sums: the last job of the release workflow. GitHub may find a Mac for one build and not for the
# other, so it takes what is there, and running it again later adds what was missing.
#
#   attach-macos.sh <version> <folder of the built binaries>
#
#   no binary in the folder          exit 0, says so; the release stays as it is
#   one or both                      SHA256SUMS of the release gets one line for each, in place of
#                                    any it already had, then the binaries and SHA256SUMS are uploaded
#   SHA256SUMS cannot be read        exit 1, nothing is uploaded
#
# Needs gh, GH_TOKEN and GITHUB_REPOSITORY. Test seam: when RELEASE_DIR names a folder, it stands
# for the release's files.
set -euo pipefail

if [ "$#" -ne 2 ]; then
  echo "usage: attach-macos.sh <version> <folder>" >&2
  exit 2
fi
version=$1
folder=$2

shopt -s nullglob
built=("$folder"/terroir-"$version"-osx-*)
if [ "${#built[@]}" -eq 0 ]; then
  echo "attach-macos: no macOS binary was built, v$version stays without one"
  exit 0
fi

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

if [ -n "${RELEASE_DIR:-}" ]; then
  cp "$RELEASE_DIR/SHA256SUMS" "$work/published"
else
  gh release download "v$version" --repo "$GITHUB_REPOSITORY" --pattern SHA256SUMS --output "$work/published"
fi
[ -s "$work/published" ] || { echo "attach-macos: SHA256SUMS of v$version is empty" >&2; exit 1; }

names=()
for file in "${built[@]}"; do names+=("$(basename "$file")"); done

# The lines of the other files stay as published.
awk 'BEGIN { for (i = 2; i < ARGC; i++) { drop[ARGV[i]] = 1; delete ARGV[i] } } !($2 in drop)' \
  "$work/published" "${names[@]}" > "$work/SHA256SUMS"
(cd "$folder" && sha256sum --text "${names[@]}") >> "$work/SHA256SUMS"

if [ -n "${RELEASE_DIR:-}" ]; then
  cp "${built[@]}" "$work/SHA256SUMS" "$RELEASE_DIR/"
else
  gh release upload "v$version" --repo "$GITHUB_REPOSITORY" --clobber "${built[@]}" "$work/SHA256SUMS"
fi
echo "attach-macos: attached to v$version: ${names[*]}"
