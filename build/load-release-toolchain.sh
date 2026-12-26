#!/usr/bin/env bash
# Puts the release toolchain pins from build/release-toolchain.pins into the job's environment (bam.maui#89, #111): the
# .NET SDK, its win-x64 zip SHA-512 and the MAUI workload set that the sample release, the nuget pack and the build
# job's release check all install with build/install-dotnet-verified.ps1.  Each value is checked before it's used.
# Raise all three together: the SDK and workload set to ones the build and emulator jobs have passed with (their logs
# print "Installed version is" and "Installing workload version"), and the SHA-512 of that SDK's win-x64 zip from
# https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json.  Then regenerate both
# packages.release.lock.json files with that SDK: they hold the SDK's own packs.
#   bash build/load-release-toolchain.sh   # from the bam.maui root, in a GitHub Actions step
set -euo pipefail

file="$(dirname "${BASH_SOURCE[0]}")/release-toolchain.pins"
[ -f "$file" ] || { echo "::error::$file is missing."; exit 1; }
value() { sed -n "s/^$1=\\([^[:space:]]*\\)[[:space:]]*\$/\\1/p" "$file" | tr -d '\r'; }
sdk=$(value RELEASE_DOTNET_SDK)
sha=$(value RELEASE_DOTNET_SDK_SHA512)
workload=$(value RELEASE_MAUI_WORKLOAD)
[[ "$sdk" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "::error::RELEASE_DOTNET_SDK in $file isn't a version: '$sdk'"; exit 1; }
[[ "$sha" =~ ^[0-9a-fA-F]{128}$ ]] || { echo "::error::RELEASE_DOTNET_SDK_SHA512 in $file isn't a SHA-512"; exit 1; }
[[ "$workload" =~ ^[0-9]+\.[0-9]+\.[0-9]+(\.[0-9]+)?$ ]] || { echo "::error::RELEASE_MAUI_WORKLOAD in $file isn't a version: '$workload'"; exit 1; }
{
  echo "RELEASE_DOTNET_SDK=$sdk"
  echo "RELEASE_DOTNET_SDK_SHA512=$sha"
  echo "RELEASE_MAUI_WORKLOAD=$workload"
} >> "${GITHUB_ENV:?not in a GitHub Actions step}"
echo "release toolchain: SDK $sdk, workload set $workload"
