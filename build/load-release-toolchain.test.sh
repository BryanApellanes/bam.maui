#!/usr/bin/env bash
# Checks load-release-toolchain.sh (bam.maui#111): it is all that stands between build/release-toolchain.pins and
# GITHUB_ENV in the jobs that later hold the signing key or push to nuget.org.  A good file writes exactly the three
# pins, whatever its line endings and extra keys; a bad one writes nothing and fails.
set -uo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkdir -p "$work/build"
cp "$here/load-release-toolchain.sh" "$work/build/"
sha=$(printf 'ab%.0s' $(seq 64))
good="RELEASE_DOTNET_SDK=10.0.405
RELEASE_DOTNET_SDK_SHA512=$sha
RELEASE_MAUI_WORKLOAD=10.0.405.2"

passed=0; failed=0
check() { if [ "$2" = "$3" ]; then passed=$((passed + 1)); else failed=$((failed + 1)); echo "FAILED: $1 (got '$2', want '$3')"; fi; }
# Writes the pins file with the given content, runs the loader, and prints its exit code.
run() { printf '%s' "$1" > "$work/build/release-toolchain.pins"; : > "$work/env"; GITHUB_ENV="$work/env" bash "$work/build/load-release-toolchain.sh" > /dev/null 2>&1; echo $?; }
lines() { wc -l < "$work/env" | tr -d ' '; }
want_three="RELEASE_DOTNET_SDK=10.0.405
RELEASE_DOTNET_SDK_SHA512=$sha
RELEASE_MAUI_WORKLOAD=10.0.405.2"

check "the good file is accepted" "$(run "$good
")" 0
check "  and writes exactly the three pins" "$(cat "$work/env")" "$want_three"
check "CRLF line endings are accepted" "$(run "$(printf '%s\n' "$good" | sed 's/$/\r/')")" 0
check "  and write no carriage returns" "$(tr -cd '\r' < "$work/env" | wc -c | tr -d ' ')" 0
check "no final newline is accepted" "$(run "$good")" 0
check "  and writes three lines" "$(lines)" 3
check "an extra key is accepted" "$(run "$good
BASH_ENV=/tmp/evil
")" 0
check "  but isn't passed on" "$(grep -c BASH_ENV "$work/env")" 0
check "  and three lines are written" "$(lines)" 3

check "a missing key is refused" "$(run "$(printf '%s\n' "$good" | grep -v WORKLOAD)")" 1
check "  and nothing is written" "$(lines)" 0
check "a duplicated key is refused" "$(run "$good
RELEASE_DOTNET_SDK=10.0.406
")" 1
check "  and nothing is written" "$(lines)" 0
check "trailing text after a value is refused" "$(run "$(printf '%s\n' "$good" | sed 's/^RELEASE_DOTNET_SDK=10.0.405$/RELEASE_DOTNET_SDK=10.0.405 extra/')")" 1
check "  and nothing is written" "$(lines)" 0
check "a value with a newline-injection attempt is refused" "$(run "$(printf '%s\n' "$good" | sed 's/^RELEASE_MAUI_WORKLOAD=.*/RELEASE_MAUI_WORKLOAD=10.0.405.2;BASH_ENV=x/')")" 1
check "  and nothing is written" "$(lines)" 0
check "a short SHA-512 is refused" "$(run "$(printf '%s\n' "$good" | sed 's/^RELEASE_DOTNET_SDK_SHA512=.*/RELEASE_DOTNET_SDK_SHA512=abcd/')")" 1
rm -f "$work/build/release-toolchain.pins"
check "a missing pins file is refused" "$( : > "$work/env"; GITHUB_ENV="$work/env" bash "$work/build/load-release-toolchain.sh" > /dev/null 2>&1; echo $?)" 1

echo "load-release-toolchain: $passed passed, $failed failed"
[ "$failed" = 0 ]
