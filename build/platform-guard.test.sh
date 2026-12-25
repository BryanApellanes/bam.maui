#!/usr/bin/env bash
# Tests the two checks that stop a platform app getting the net10.0 build of bam.maui (bam.maui#91), with plain
# MSBuild and stand-in references, so it needs only the .NET SDK: BAMMAUI004 (build/BamMauiPlatformReference.targets,
# for project references) and BAMMAUI005 (build/BamMauiPackageAsset.targets, packed into the NuGet package).
set -uo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
pass=0; fail=0
check() { if [ "$2" -eq 0 ]; then pass=$((pass+1)); echo "ok   $1"; else fail=$((fail+1)); echo "FAIL $1"; fi; }
native() { if command -v cygpath >/dev/null 2>&1; then cygpath -m "$1"; else echo "$1"; fi; }
targets="$(native "$here")"

# A project reference as the SDK leaves it after _GetProjectReferenceTargetFrameworkProperties: one item per
# reference, with the target framework it picked from the library's list.
reference_app() { # name, target platform, then path=nearest pairs; EXTRA adds properties (a MAUI app sets UseMaui)
  local name="$1" platform="$2"; shift 2
  { echo '<Project>'
    echo "  <PropertyGroup><TargetFramework>net10.0-$platform</TargetFramework><TargetPlatformIdentifier>$platform</TargetPlatformIdentifier>${EXTRA:-<UseMaui>true</UseMaui>}</PropertyGroup>"
    echo '  <ItemGroup>'
    for pair in "$@"; do echo "    <_MSBuildProjectReferenceExistent Include=\"libs/${pair%%=*}\" NearestTargetFramework=\"${pair#*=}\" />"; done
    echo '  </ItemGroup>'
    echo '  <Target Name="_GetProjectReferenceTargetFrameworkProperties" />'
    echo "  <Import Project=\"$targets/BamMauiPlatformReference.targets\" />"
    echo '</Project>'; } >"$tmp/$name.proj"
  dotnet msbuild "$tmp/$name.proj" -t:_GetProjectReferenceTargetFrameworkProperties -nologo -v:m >"$tmp/$name.out" 2>&1
}

reference_app free android bam.maui.csproj=net10.0 bam.maui.devicekeys.csproj=net10.0 other.csproj=net10.0; code=$?
check "an android app given net10.0 builds of both libraries fails" "$([ $code -ne 0 ] && grep -q BAMMAUI004 "$tmp/free.out"; echo $?)"
check "and the error names both, not the other reference" "$(grep -q 'build of bam.maui and bam.maui.devicekeys,' "$tmp/free.out" && ! grep -q 'other' "$tmp/free.out"; echo $?)"
reference_app native android bam.maui.csproj=net10.0-android bam.maui.devicekeys.csproj=net10.0-android; code=$?
check "an android app given the android builds passes" "$([ $code -eq 0 ] && ! grep -q BAMMAUI004 "$tmp/native.out"; echo $?)"
reference_app one ios bam.maui.csproj=net10.0-ios bam.maui.devicekeys.csproj=net10.0; code=$?
check "one platform-free library is enough to fail, and only it is named" "$([ $code -ne 0 ] && grep -q 'build of bam.maui.devicekeys,' "$tmp/one.out"; echo $?)"
reference_app win windows bam.maui.csproj=net10.0; code=$?
check "a MAUI windows app given net10.0 fails" "$([ $code -ne 0 ] && grep -q BAMMAUI004 "$tmp/win.out"; echo $?)"
EXTRA=" " reference_app wpf windows bam.maui.csproj=net10.0; code=$?
check "a windows app that isn't MAUI (WPF, WinForms) may use net10.0" "$([ $code -eq 0 ] && ! grep -q BAMMAUI004 "$tmp/wpf.out"; echo $?)"
EXTRA="<UseMaui>true</UseMaui><BamMauiAllowPlatformFreeBuild>true</BamMauiAllowPlatformFreeBuild>" reference_app optout android bam.maui.csproj=net10.0; code=$?
check "BamMauiAllowPlatformFreeBuild=true lets an app use net10.0 on purpose" "$([ $code -eq 0 ]; echo $?)"
reference_app others android other.csproj=net10.0; code=$?
check "other platform-free references are left alone" "$([ $code -eq 0 ]; echo $?)"
reference_app plain "" bam.maui.csproj=net10.0; code=$?
check "a net10.0 app (a test project) is left alone" "$([ $code -eq 0 ] && ! grep -q BAMMAUI004 "$tmp/plain.out"; echo $?)"

# The package's check is imported only when NuGet gave the app the net10.0 asset; it refuses platform apps.
package_app() { # name, target platform identifier; EXTRA adds properties, as above
  cat >"$tmp/$1.proj" <<PROJ
<Project>
  <PropertyGroup><TargetFramework>net10.0</TargetFramework><TargetPlatformIdentifier>$2</TargetPlatformIdentifier>${EXTRA:-<UseMaui>true</UseMaui>}</PropertyGroup>
  <Target Name="Build" />
  <Import Project="$targets/BamMauiPackageAsset.targets" />
</Project>
PROJ
  dotnet msbuild "$tmp/$1.proj" -t:Build -nologo -v:m >"$tmp/$1.out" 2>&1
}
for platform in android ios maccatalyst windows; do
  package_app "pkg-$platform" "$platform"; code=$?
  check "a $platform app given the package's net10.0 asset fails" "$([ $code -ne 0 ] && grep -q BAMMAUI005 "$tmp/pkg-$platform.out"; echo $?)"
done
package_app pkg-plain ""; code=$?
check "a net10.0 app given it is left alone" "$([ $code -eq 0 ] && ! grep -q BAMMAUI005 "$tmp/pkg-plain.out"; echo $?)"
EXTRA=" " package_app pkg-wpf windows; code=$?
check "a windows app that isn't MAUI given it is left alone" "$([ $code -eq 0 ]; echo $?)"
EXTRA="<UseMaui>true</UseMaui><BamMauiAllowPlatformFreeBuild>true</BamMauiAllowPlatformFreeBuild>" package_app pkg-optout ios; code=$?
check "and so is an app that opts out" "$([ $code -eq 0 ]; echo $?)"

# The package layout check pack-nuget.sh runs: buildTransitive's platform folders mirror lib's.
. "$here/package-layout.sh"
good='lib/net10.0/bam.maui.dll
lib/net10.0-android36.0/bam.maui.dll
lib/net10.0-ios26.0/bam.maui.dll
lib/net10.0-maccatalyst26.0/bam.maui.dll
lib/net10.0-windows10.0.19041/bam.maui.dll
buildTransitive/net10.0/BamToolkit.Maui.Passkeys.targets
buildTransitive/net10.0-android36.0/_._
buildTransitive/net10.0-ios26.0/_._
buildTransitive/net10.0-maccatalyst26.0/_._
buildTransitive/net10.0-windows10.0.19041.0/_._'
layout() { printf '%s\n' "$1" | check_package_layout >"$tmp/layout.out"; }
layout "$good"; check "the full package's layout passes (windows 19041 and 19041.0 are the same folder)" "$?"
layout "$(printf '%s\n' "$good" | grep -v 'buildTransitive/net10.0-ios')"; code=$?
check "a platform with no buildTransitive folder fails" "$([ $code -ne 0 ] && grep -q "don't match" "$tmp/layout.out"; echo $?)"
layout "$(printf '%s\n' "$good" | sed 's#buildTransitive/net10.0-android36.0#buildTransitive/net10.0-android37.0#')"; code=$?
check "a buildTransitive folder with another version fails" "$([ $code -ne 0 ]; echo $?)"
layout "$(printf '%s\n' "$good" | grep -v '\.targets$')"; code=$?
check "a package without the check fails" "$([ $code -ne 0 ] && grep -q 'must hold' "$tmp/layout.out"; echo $?)"
layout "$(printf '%s\nbuildTransitive/net10.0-android36.0/BamToolkit.Maui.Passkeys.targets' "$good")"; code=$?
check "the check anywhere but net10.0 fails" "$([ $code -ne 0 ]; echo $?)"
layout "$(printf '%s\n' "$good" | grep -v -e 'net10.0-ios' -e 'net10.0-maccatalyst')"; check "a partial package with matching folders passes" "$?"

echo "$pass passed, $fail failed"
[ "$fail" -eq 0 ]
