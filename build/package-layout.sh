#!/usr/bin/env bash
# The buildTransitive layout check for BamToolkit.Maui.Passkeys (bam.maui#91), sourced by build/pack-nuget.sh and
# tested by build/platform-guard.test.sh.  NuGet imports buildTransitive/net10.0/BamToolkit.Maui.Passkeys.targets, which
# refuses a platform app (BAMMAUI005), into any app whose nearest buildTransitive folder is net10.0.  So every platform
# lib folder needs a buildTransitive folder of the same name: one missing, or with a higher version, would make NuGet
# serve an app the right lib and still refuse it.  And the targets file must be under net10.0 and nowhere else, or the
# check is lost or refuses every app.
#   check_package_layout < <package file list, one path per line>
# Prints one ::error:: line per problem and returns 1 if there is any.

# A folder name with its platform version's trailing .0s dropped: NuGet writes lib/net10.0-windows10.0.19041 and
# buildTransitive/net10.0-windows10.0.19041.0 for the same target.  Names without a platform (net10.0) are kept.
package_folder_key() { sed -E '/-/ s/(\.0)+$//'; }

check_package_layout() {
  local entries libs transitive targets failed=0
  entries="$(tr -d '\r')"
  libs="$(printf '%s\n' "$entries" | sed -n 's#^lib/\([^/]*-[^/]*\)/.*#\1#p' | package_folder_key | sort -u)"
  transitive="$(printf '%s\n' "$entries" | sed -n 's#^buildTransitive/\([^/]*-[^/]*\)/.*#\1#p' | package_folder_key | sort -u)"
  if [ "$libs" != "$transitive" ]; then
    echo "::error::the platform folders under buildTransitive ($(echo $transitive)) don't match those under lib ($(echo $libs)), so NuGet would refuse apps it serves a platform build, or let through ones it doesn't"
    failed=1
  fi
  targets="$(printf '%s\n' "$entries" | grep -E '^buildTransitive/.*\.targets$' || true)"
  if [ "$targets" != "buildTransitive/net10.0/BamToolkit.Maui.Passkeys.targets" ]; then
    echo "::error::the package must hold buildTransitive/net10.0/BamToolkit.Maui.Passkeys.targets and no other buildTransitive targets (it has: $(echo ${targets:-none}))"
    failed=1
  fi
  return $failed
}
