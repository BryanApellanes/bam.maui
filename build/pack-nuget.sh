#!/usr/bin/env bash
# Packs bam.maui for nuget.org and checks the package before anything is pushed (bam.maui#33).
#   bash build/pack-nuget.sh <version> <output-dir> [--allow-missing-dependencies] [--locked]
# Run from the repository root (bam.maui) on a Windows host with the MAUI workload: only Windows builds all four
# platform targets, and the pack refuses anything less (BAMMAUI002, bam.maui#15).
# The checks: the version is X.Y.Z or X.Y.Z-preview.N; the package holds lib/net10.0 and a lib folder for android,
# ios, maccatalyst and windows, and a buildTransitive folder of the same name for each (bam.maui#91), with the
# BAMMAUI005 check under net10.0 only; the README is in it; it depends on BamToolkit.Base; and every one of the owner's own
# packages it depends on (BamToolkit.*, or an older bam.* ID) is
# on nuget.org at the version it asks for, owned by the expected account (BAM_NUGET_OWNER, default bryanapellanes),
# and built from the same commit this package compiled against, so an app restores the code that was tested.
# --allow-missing-dependencies turns a missing or mismatched dependency into a warning, for a dry run before the
# framework packages are published.  A dependency owned by another account is an error either way.
# --locked restores from bam.maui/packages.release.lock.json in locked mode, and fails if the file is missing or the pack
# changed it (bam.maui#111).  The nuget workflow and the build job's release check pass it, with the release's pinned
# SDK and bamtk; without it, the pack resolves packages freely.
set -uo pipefail

version="${1:-}"
out="${2:-}"
allow_missing=""
locked=""
for flag in "${@:3}"; do
  case "$flag" in
    --allow-missing-dependencies) allow_missing="$flag" ;;
    --locked) locked="$flag" ;;
    *) echo "::error::unknown option '$flag'" >&2; exit 2 ;;
  esac
done
if [ -z "$version" ] || [ -z "$out" ]; then
  echo "usage: build/pack-nuget.sh <version> <output-dir> [--allow-missing-dependencies] [--locked]" >&2
  exit 2
fi
if ! [[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-preview\.[0-9]+)?$ ]]; then
  echo "::error::version '$version' isn't X.Y.Z or X.Y.Z-preview.N" >&2
  exit 2
fi

# Windows' own tar reads zip files; elsewhere use unzip.
list() { if [ -x /c/Windows/System32/tar.exe ]; then /c/Windows/System32/tar.exe -tf "$1"; else unzip -Z1 "$1"; fi; }
extract() { if [ -x /c/Windows/System32/tar.exe ]; then /c/Windows/System32/tar.exe -xOf "$1" "$2"; else unzip -p "$1" "$2"; fi; }

# Only packages are cleared from the output directory, never the directory itself, so a stale package can't be
# mistaken for this one.
mkdir -p "$out"
find "$out" -maxdepth 1 -name '*.nupkg' -type f -delete
lock_args=()
if [ -n "$locked" ]; then
  bash "$(dirname "${BASH_SOURCE[0]}")/release-lock.sh" present bam.maui/packages.release.lock.json || exit 1
  lock_args=(-p:BamMauiPackageLock=true -p:BamMauiLockedRestore=true)
fi
if ! dotnet pack bam.maui/bam.maui.csproj -c Release -nologo -p:Version="$version" "${lock_args[@]}" -o "$out"; then
  echo "::error::dotnet pack failed" >&2
  exit 1
fi
if [ -n "$locked" ]; then
  bash "$(dirname "${BASH_SOURCE[0]}")/release-lock.sh" unchanged bam.maui/packages.release.lock.json || exit 1
fi

# The nuget.org ID: the BamToolkit. prefix the owner chose (owner 2026-12-24); the namespace stays Bam.Maui.Passkeys.
package_id=BamToolkit.Maui.Passkeys
package="$out/$package_id.$version.nupkg"
if [ ! -f "$package" ]; then
  echo "::error::no $package (the pack wrote: $(ls "$out" | tr '\n' ' '))" >&2
  exit 1
fi

failed=0
entries=$(list "$package")
libs=$(printf '%s\n' "$entries" | sed -n 's#^lib/\([^/]*\)/.*#\1#p' | sort -u | tr '\n' ' ')
case " $libs" in *" net10.0 "*) ;; *) echo "::error::no lib/net10.0 in the package (it has: $libs)"; failed=1;; esac
# NuGet names the platform folders with their version (net10.0-android36.0), so match the platform prefix.
for platform in android ios maccatalyst windows; do
  case " $libs" in *" net10.0-$platform"*) ;; *) echo "::error::no lib/net10.0-$platform in the package (it has: $libs)"; failed=1;; esac
done
printf '%s\n' "$entries" | grep -qx 'README.md' || { echo "::error::the package has no README.md"; failed=1; }
# The BAMMAUI005 check's folders must mirror lib exactly (bam.maui#91).
. "$(dirname "${BASH_SOURCE[0]}")/package-layout.sh"
printf '%s\n' "$entries" | check_package_layout || failed=1

nuspec=$(extract "$package" "$package_id.nuspec" | tr -d '\r')
if ! printf '%s\n' "$nuspec" | grep -q "<id>$package_id</id>"; then
  echo "::error::couldn't read $package_id.nuspec from the package"
  exit 1
fi
# Each of the owner's own dependencies (BamToolkit.*, or an older bam.* ID), once per id and version, as "id version".
deps=$(printf '%s\n' "$nuspec" | grep -oiE '<dependency id="(BamToolkit|bam)\.[^"]*" version="[^"]*"' \
  | sed 's/<dependency id="\([^"]*\)" version="\([^"]*\)"/\1 \2/' | sort -u)
printf '%s\n' "$deps" | grep -q '^BamToolkit\.Base ' || { echo "::error::the package doesn't depend on BamToolkit.Base (its own dependencies: ${deps:-none})"; failed=1; }

# Where a dependency's source is checked out, by its nuget.org ID. An ID not listed has no checkout, so its
# built-from commit can't be matched and the check below fails closed.
source_of() {
  case "$(printf '%s' "$1" | tr '[:upper:]' '[:lower:]')" in
    bamtoolkit.base|bamtoolkit.base.*) echo bam.base;;
    bam.*) echo "$1";;
    *) echo "";;
  esac
}

owner="${BAM_NUGET_OWNER:-bryanapellanes}"
# The framework sources this package compiled against: bamtk's siblings, or this repo's nested submodules.
if [ -f ../../bamtk.sln ]; then framework=..; else framework=submodules; fi
# A dependency that is missing or doesn't match: an error, or a warning in a dry run.
problem() {
  if [ "$allow_missing" = "--allow-missing-dependencies" ]; then echo "::warning::$1; an app couldn't restore the code this package was tested with"
  else echo "::error::$1, so this package can't be published yet."; failed=1; fi
}
while read -r id range; do
  [ -z "$id" ] && continue
  # A plain version in a nuspec means "this or later"; the package must have at least this one.
  wanted=$(printf '%s' "$range" | tr -d '[]()' | cut -d, -f1)
  lower=$(printf '%s' "$id" | tr '[:upper:]' '[:lower:]')
  # Whoever owns the id on nuget.org decides what apps get, so it must be the expected account. This comes first:
  # an id held by another account is an error in a dry run too, whatever versions it has.
  if ! search=$(curl -fsS "https://azuresearch-usnc.nuget.org/query?q=packageid:$lower&prerelease=true&semVerLevel=2.0.0" 2>&1); then
    echo "::error::couldn't ask nuget.org who owns $id ($search); re-run when its search answers"
    failed=1
    continue
  fi
  owners=$(printf '%s' "$search" | grep -o '"owners":\[[^]]*\]' | head -1)
  if [ -n "$owners" ] && ! printf '%s' "$owners" | grep -qiF "\"$owner\""; then
    echo "::error::dependency $id on nuget.org is owned by $owners, not $owner; refusing to depend on it"
    failed=1
    continue
  fi
  versions=$(curl -fsS "https://api.nuget.org/v3-flatcontainer/$lower/index.json" 2>/dev/null || true)
  if [ -z "$owners" ] && [ -n "$versions" ]; then
    # nuget.org holds the id but search names no owner (unlisted, or not indexed yet): nobody can say who controls it.
    echo "::error::nuget.org has $id but its search shows no owner, so who controls it can't be checked; re-run once it's indexed, or find out who holds the id"
    failed=1
    continue
  fi
  if [ -z "$owners" ] || ! printf '%s' "$versions" | grep -qiF "\"$wanted\""; then
    problem "dependency $id $wanted isn't on nuget.org: publish it first"
    continue
  fi
  # The published package records the commit it was built from; it must be the one this package compiled against.
  published=$(curl -fsS "https://api.nuget.org/v3-flatcontainer/$lower/$wanted/$lower.nuspec" 2>/dev/null \
    | grep -o '<repository [^>]*commit="[0-9a-f]*"' | sed 's/.*commit="\([0-9a-f]*\)"/\1/')
  src=$(source_of "$id")
  built=$([ -n "$src" ] && git -C "$framework/$src" rev-parse HEAD 2>/dev/null || true)
  if [ -z "$published" ] || [ "$published" != "$built" ]; then
    problem "dependency $id $wanted on nuget.org was built from ${published:-an unrecorded commit}, but this package compiled against $id ${built:-(no checkout at $framework/${src:-?})}: publish $id from that commit under a new version"
    continue
  fi
  echo "dependency $id $wanted: on nuget.org, owned by $owner, built from $built"
done <<< "$deps"

echo "package: $package"
echo "lib: $libs"
exit $failed
