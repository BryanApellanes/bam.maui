#!/usr/bin/env bash
# Checks checkout-bamtk-pin.sh against a throwaway bamtk-like repository: a merged pin is checked out; a commit off the
# branch, a short id, an unknown commit and a missing file are refused and leave the checkout where it was.
set -uo pipefail

script="$(cd "$(dirname "$0")" && pwd)/checkout-bamtk-pin.sh"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
git() { command git -c user.name=test -c user.email=test@example.invalid -c init.defaultBranch=bamtk -c advice.detachedHead=false "$@"; }

git init -q "$work/origin"
(cd "$work/origin" && git commit -q --allow-empty -m a && git commit -q --allow-empty -m b \
  && git checkout -q -b side && git commit -q --allow-empty -m off-branch && git checkout -q bamtk && git commit -q --allow-empty -m c)
merged=$(git -C "$work/origin" rev-parse bamtk~1)
side=$(git -C "$work/origin" rev-parse side)
git clone -q --depth 1 --branch bamtk "file://$work/origin" "$work/bamtk"
tip=$(git -C "$work/bamtk" rev-parse HEAD)

passed=0; failed=0
check() { if [ "$2" = "$3" ]; then passed=$((passed + 1)); else failed=$((failed + 1)); echo "FAILED: $1 (got '$2', want '$3')"; fi; }
run() { printf '%s\n' "$1" > "$work/pin"; (cd "$work/bamtk" && bash "$script" "$work/pin") > "$work/out" 2>&1; echo $?; }

check "an off-branch commit is refused" "$(run "$side")" 1
check "  with a reason" "$(grep -c "isn't on bamtk's bamtk branch" "$work/out")" 1
check "  and the checkout doesn't move" "$(git -C "$work/bamtk" rev-parse HEAD)" "$tip"
git -C "$work/bamtk" fetch -q origin "+refs/heads/side:refs/tags/origin/bamtk"
check "an off-branch commit is refused when a tag named origin/bamtk points at it" "$(run "$side")" 1
check "  by the branch check" "$(grep -c "isn't on bamtk's bamtk branch" "$work/out")" 1
git -C "$work/bamtk" tag -d origin/bamtk > /dev/null
check "a short id is refused" "$(run "${merged:0:12}")" 1
check "an unknown commit is refused" "$(run 0123456789abcdef0123456789abcdef01234567)" 1
rm -f "$work/pin"
check "a missing file is refused" "$( (cd "$work/bamtk" && bash "$script" "$work/pin") > /dev/null 2>&1; echo $?)" 1
check "a merged commit is checked out, from a shallow clone" "$(run "$merged")" 0
check "  at the pin" "$(git -C "$work/bamtk" rev-parse HEAD)" "$merged"
printf '%s\r\n' "$tip" > "$work/pin"
check "a CRLF file is read" "$( (cd "$work/bamtk" && bash "$script" "$work/pin") > /dev/null 2>&1; echo $?)" 0

# bam.maui#165: the branch moves while the job runs, and the commits it brings record a submodule commit that no
# longer exists. The pin script's fetch must not follow submodules.
export GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0=protocol.file.allow GIT_CONFIG_VALUE_0=always
git init -q "$work/lib" && git -C "$work/lib" commit -q --allow-empty -m lib
lib=$(git -C "$work/lib" rev-parse HEAD)
git -C "$work/origin" submodule --quiet add "file://$work/lib" submodules/lib && git -C "$work/origin" commit -q -m "add lib"
withlib=$(git -C "$work/origin" rev-parse HEAD)
git clone -q --depth 1 --branch bamtk "file://$work/origin" "$work/moved"
git -C "$work/moved" submodule --quiet update --init --depth 1
for id in 1111111111111111111111111111111111111111 "$lib"; do
  git -C "$work/origin" update-index --cacheinfo "160000,$id,submodules/lib" && git -C "$work/origin" commit -q -m "lib at $id"
done
printf '%s\n' "$withlib" > "$work/pin"
check "a pin is checked out when the branch moved past an unreachable submodule commit" "$( (cd "$work/moved" && bash "$script" "$work/pin") > /dev/null 2>&1; echo $?)" 0
check "  at the pin" "$(git -C "$work/moved" rev-parse HEAD)" "$withlib"

echo "checkout-bamtk-pin: $passed passed, $failed failed"
[ "$failed" = 0 ]
