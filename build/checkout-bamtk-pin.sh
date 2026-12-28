#!/usr/bin/env bash
# Moves the bamtk checkout it runs in to the commit named in the given file (bam.maui#102), so the release builds the
# framework this bam.maui commit names, not bamtk's tip at release time.  Refuses a pin that isn't a full commit id or
# isn't on bamtk's bamtk branch: a pin always names merged framework code.  Run from the bamtk root; then run
# init-framework.sh, which follows the pinned commit's submodule pointers.
#   bash submodules/bam.maui/build/checkout-bamtk-pin.sh submodules/bam.maui/build/release-bamtk.commit
set -euo pipefail

file=${1:?usage: checkout-bamtk-pin.sh <pin-file>}
[ -f "$file" ] || { echo "::error::$file is missing."; exit 1; }
pin=$(tr -d ' \r\n' < "$file")
[[ "$pin" =~ ^[0-9a-f]{40}$ ]] || { echo "::error::$file must hold one full 40-character commit id, not '$pin'."; exit 1; }

# A shallow checkout can't tell whether the pin is on the branch.
# --no-recurse-submodules (bam.maui#165): bamtk can move while a job runs. The submodules are already checked out, so
# without it git tries to fetch every submodule commit the newly fetched history records, and some of those no longer
# exist. init-framework.sh checks out the submodules the build needs, at the pinned commits, afterwards.
if [ "$(git rev-parse --is-shallow-repository)" = true ]; then
  git fetch -q --no-tags --no-recurse-submodules --unshallow origin +refs/heads/bamtk:refs/remotes/origin/bamtk
else
  git fetch -q --no-tags --no-recurse-submodules origin +refs/heads/bamtk:refs/remotes/origin/bamtk
fi
# A commit only on another branch isn't fetched above; fetch it by id so the refusal can say why.
git cat-file -e "$pin^{commit}" 2>/dev/null || git fetch -q --no-tags --no-recurse-submodules origin "$pin" 2>/dev/null || true
git cat-file -e "$pin^{commit}" 2>/dev/null || { echo "::error::bamtk has no commit $pin."; exit 1; }
# The full ref name: a tag called origin/bamtk would shadow the short one (bam.maui#106).
git merge-base --is-ancestor "$pin" refs/remotes/origin/bamtk || { echo "::error::$pin isn't on bamtk's bamtk branch; pin a merged commit."; exit 1; }
git checkout -q --detach "$pin"
echo "bamtk at $pin"
