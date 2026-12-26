#!/usr/bin/env bash
# Guards release lock files around a locked restore (bam.maui#102, #111).  NuGet's locked mode writes a new lock file
# when there is none instead of failing, so the release, the nuget pack and the build job's release check refuse to
# start without the committed file and fail if the build changed it.  Run from the bam.maui root.  With no files given,
# it guards the sample's.
#   bash build/release-lock.sh present   [lock-file...]   # before the restore
#   bash build/release-lock.sh unchanged [lock-file...]   # after the build
set -euo pipefail

mode="${1:-}"
shift || true
[ $# -gt 0 ] || set -- bam.maui.sample/packages.release.lock.json
for lock in "$@"; do
  case "$mode" in
    present)
      git ls-files --error-unmatch "$lock" > /dev/null 2>&1 || { echo "::error::$lock isn't committed; a release restores only from it."; exit 1; }
      [ -f "$lock" ] || { echo "::error::$lock is missing from the checkout."; exit 1; }
      ;;
    unchanged)
      [ -f "$lock" ] || { echo "::error::$lock was removed by the build."; exit 1; }
      git diff --quiet HEAD -- "$lock" || { git diff --stat HEAD -- "$lock"; echo "::error::the build changed $lock; regenerate it with the release's SDK and pinned bamtk."; exit 1; }
      ;;
    *) echo "usage: release-lock.sh present|unchanged [lock-file...]" >&2; exit 2 ;;
  esac
  echo "$lock: $mode"
done
