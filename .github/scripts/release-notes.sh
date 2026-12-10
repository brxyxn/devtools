#!/usr/bin/env bash
# Prints the CHANGELOG.md section of one version: everything between "## [X.Y.Z]" and the next "## [" heading.
# Used for the GitHub Release text and the release notes Velopack stores in the package.
#   bash .github/scripts/release-notes.sh 0.1.0 > notes.md
# A pre-release (0.1.0-rc.1) without its own section uses the section of the version it leads to (0.1.0).
set -euo pipefail
version="${1:?usage: release-notes.sh <version>}"

section() {
  awk -v v="$1" '
    index($0, "## [" v "]") == 1 { found = 1; next }
    found && /^## \[/ { exit }
    found { print }
  ' CHANGELOG.md
}

notes="$(section "$version")"
if [ -z "${notes//[[:space:]]/}" ] && [[ "$version" == *-* ]]; then
  notes="$(section "${version%%-*}")"
fi
if [ -z "${notes//[[:space:]]/}" ]; then
  echo "CHANGELOG.md has no section for $version" >&2
  exit 1
fi
printf '%s\n' "$notes"
