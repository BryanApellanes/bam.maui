#!/usr/bin/env bash
# Guards the sample's release lock file around a locked restore (bam.maui#102).  NuGet's locked mode writes a new lock
# file when there is none instead of failing, so the release and the build job's release check refuse to start without
# the committed one and fail if the build changed it.  Run from the bam.maui root.
#   bash build/release-lock.sh present     # before the restore
#   bash build/release-lock.sh unchanged   # after the build
set -euo pipefail

lock=bam.maui.sample/packages.release.lock.json
case "${1:-}" in
  present)
    git ls-files --error-unmatch "$lock" > /dev/null 2>&1 || { echo "::error::$lock isn't committed; a release restores only from it."; exit 1; }
    [ -f "$lock" ] || { echo "::error::$lock is missing from the checkout."; exit 1; }
    ;;
  unchanged)
    [ -f "$lock" ] || { echo "::error::$lock was removed by the build."; exit 1; }
    git diff --quiet HEAD -- "$lock" || { git diff --stat HEAD -- "$lock"; echo "::error::the build changed $lock; regenerate it with the release's SDK and pinned bamtk."; exit 1; }
    ;;
  *) echo "usage: release-lock.sh present|unchanged" >&2; exit 2 ;;
esac
echo "$lock: $1"
