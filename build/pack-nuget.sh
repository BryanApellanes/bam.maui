#!/usr/bin/env bash
# Packs bam.maui for nuget.org and checks the package before anything is pushed (bam.maui#33).
#   bash build/pack-nuget.sh <version> <output-dir> [--allow-missing-dependencies]
# Run from the repository root (bam.maui) on a Windows host with the MAUI workload: only Windows builds all four
# platform targets, and the pack refuses anything less (BAMMAUI002, bam.maui#15).
# The checks: the version is X.Y.Z or X.Y.Z-preview.N; the package holds lib/net10.0 and a lib folder for android,
# ios, maccatalyst and windows; the README is in it; and every bam.* package it depends on is already on nuget.org at
# the version it asks for, so an app can restore it.  --allow-missing-dependencies reports a missing one instead of
# failing, for a dry run before the framework packages are published.
set -uo pipefail

version="${1:-}"
out="${2:-}"
allow_missing="${3:-}"
if [ -z "$version" ] || [ -z "$out" ]; then
  echo "usage: build/pack-nuget.sh <version> <output-dir> [--allow-missing-dependencies]" >&2
  exit 2
fi
if ! [[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-preview\.[0-9]+)?$ ]]; then
  echo "::error::version '$version' isn't X.Y.Z or X.Y.Z-preview.N" >&2
  exit 2
fi

# Windows' own tar reads zip files; elsewhere use unzip.
list() { if [ -x /c/Windows/System32/tar.exe ]; then /c/Windows/System32/tar.exe -tf "$1"; else unzip -Z1 "$1"; fi; }
extract() { if [ -x /c/Windows/System32/tar.exe ]; then /c/Windows/System32/tar.exe -xOf "$1" "$2"; else unzip -p "$1" "$2"; fi; }

rm -rf "$out"
mkdir -p "$out"
if ! dotnet pack bam.maui/bam.maui.csproj -c Release -nologo -p:Version="$version" -o "$out"; then
  echo "::error::dotnet pack failed" >&2
  exit 1
fi

package="$out/bam.maui.$version.nupkg"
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

nuspec=$(extract "$package" bam.maui.nuspec | tr -d '\r')
# Each bam.* dependency, once per id and version, as "id version".
deps=$(printf '%s\n' "$nuspec" | grep -o '<dependency id="[Bb]am\.[^"]*" version="[^"]*"' \
  | sed 's/<dependency id="\([^"]*\)" version="\([^"]*\)"/\1 \2/' | sort -u)
while read -r id range; do
  [ -z "$id" ] && continue
  # A plain version in a nuspec means "this or later"; the package must have at least this one.
  wanted=$(printf '%s' "$range" | tr -d '[]()' | cut -d, -f1)
  lower=$(printf '%s' "$id" | tr '[:upper:]' '[:lower:]')
  versions=$(curl -fsS "https://api.nuget.org/v3-flatcontainer/$lower/index.json" 2>/dev/null || true)
  if printf '%s' "$versions" | grep -qi "\"$wanted\""; then
    echo "dependency $id $wanted: on nuget.org"
  elif [ "$allow_missing" = "--allow-missing-dependencies" ]; then
    echo "::warning::dependency $id $wanted isn't on nuget.org yet; an app couldn't restore this package"
  else
    echo "::error::dependency $id $wanted isn't on nuget.org, so an app couldn't restore this package. Publish $id $wanted first (bam.base#78)."
    failed=1
  fi
done <<< "$deps"

echo "package: $package"
echo "lib: $libs"
exit $failed
