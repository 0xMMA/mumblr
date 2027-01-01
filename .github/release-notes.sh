#!/usr/bin/env bash
# The text of a release: what changed in that version, from CHANGELOG.md, and how to get it.
# A pre-release gets the section of the version it leads up to.
#
#   .github/release-notes.sh v0.4.0-beta.2
set -euo pipefail

tag=$1
repository="https://github.com/${GITHUB_REPOSITORY:-0xMMA/mumblr}"

version=${tag#v}
version=${version%%-*}

# The runner checks out with Windows line endings.
changes=$(awk -v heading="## $version" '{ sub(/\r$/, "") } /^## / { inside = ($0 == heading); next } inside' CHANGELOG.md)
if [ -z "${changes//[[:space:]]/}" ]; then
  echo "CHANGELOG.md has no section '## $version'" >&2
  exit 1
fi

# A stable release is compared with the stable one before it, a beta with whatever came last.
if [ "$tag" = "v$version" ]; then
  previous=$(git describe --tags --abbrev=0 --match 'v*' --exclude '*-*' "$tag^" 2>/dev/null || true)
else
  previous=$(git describe --tags --abbrev=0 --match 'v*' "$tag^" 2>/dev/null || true)
fi

printf '%s\n' "$changes"
cat <<END

### Download

- **Setup.exe** installs mumblr for your user and puts it on your \`PATH\`. Open a new terminal afterwards, and start herdr again if you use it.
- **Portable.zip** runs from wherever you unzip it. Put \`current\\bin\` in there on your \`PATH\` yourself.

New here? The [setup]($repository#install) takes an ElevenLabs key and Claude Code.
END

if [ -n "$previous" ]; then
  printf '\n[Every commit since %s](%s/compare/%s...%s)\n' "$previous" "$repository" "$previous" "$tag"
fi
