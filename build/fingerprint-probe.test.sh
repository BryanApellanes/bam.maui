#!/usr/bin/env bash
# Tests build/fingerprint-probe.sh against a stub adb that acts out the sample's probe and the emulator's fingerprint
# sensor (bam.maui#49), so its verdicts are checked without an emulator.
set -uo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
tmp="$(mktemp -d)"; [ -n "${KEEP:-}" ] && echo "kept $tmp" || trap 'rm -rf "$tmp"' EXIT
pass=0; fail=0
check() { if [ "$2" -eq 0 ]; then pass=$((pass+1)); echo "ok   $1"; else fail=$((fail+1)); echo "FAIL $1"; fi; }
pkg=net.bamapps.passkeysample.dev

# Stub adb. State in $ST: probe lines, enrolled fingerprints, the screen ("enrol-pin", "enrol-intro", "enrol-touch",
# "prompt" or "app"), a sign waiting at its prompt, and each key's state. STUB changes one behavior:
# happy, stays-valid (a new fingerprint doesn't invalidate the current-set key), no-enrol (touches never count),
# wrong-access (the biometry key comes back with another access).
cat >"$tmp/adb" <<'STUB'
#!/usr/bin/env bash
echo "$*" >>"$ST/calls"
emit() { echo "12-26 10:00:00.000  4242  4242 I BamProbe: $*" >>"$ST/probe"; }
screen=$(cat "$ST/screen")
case "$*" in
  "logcat -d -s BamProbe:I") cat "$ST/probe" ;;
  "shell cmd package resolve-activity --brief $PKG") echo "$PKG/crc64abc.MainActivity" ;;
  "shell dumpsys window") echo "  isKeyguardShowing=false" ;;
  "shell dumpsys fingerprint") echo "{\"prints\":[{\"id\":0,\"count\":$(cat "$ST/enrolled"),\"accept\":0}]}" ;;
  "shell am start -a android.settings.FINGERPRINT_ENROLL") echo enrol-pin >"$ST/screen"; echo 0 >"$ST/touches" ;;
  "shell rm -f /sdcard/ui.xml") ;;
  "shell uiautomator dump /sdcard/ui.xml") ;;
  "shell cat /sdcard/ui.xml")
    case "$screen" in
      enrol-pin) echo '<node resource-id="com.android.settings:id/password_entry" bounds="[0,0][10,10]"/>' ;;
      enrol-intro) echo '<node text="I agree" clickable="true" bounds="[100,200][300,260]"/>' ;;
      enrol-done) echo '<node text="Done" clickable="true" bounds="[100,200][300,260]"/>' ;;
      prompt) echo '<node text="Sign the probe&apos;s challenge" bounds="[0,0][10,10]"/>' ;;
      *) echo '<node text="Passkeys" bounds="[0,0][10,10]"/>' ;;
    esac ;;
  "shell input text "*) [ "$screen" = enrol-pin ] && echo enrol-intro >"$ST/screen" ;;
  "shell input keyevent "*) ;;
  "shell input tap 200 230")
    case "$screen" in enrol-intro) echo enrol-touch >"$ST/screen" ;; enrol-done) echo app >"$ST/screen" ;; esac ;;
  "emu finger touch "*)
    finger="${!#}"
    if [ "$screen" = enrol-touch ] && [ "$STUB" != no-enrol ]; then
      t=$(( $(cat "$ST/touches") + 1 )); echo $t >"$ST/touches"
      if [ $t -ge 3 ]; then
        echo $(( $(cat "$ST/enrolled") + 1 )) >"$ST/enrolled"; echo enrol-done >"$ST/screen"; echo "$finger" >>"$ST/fingers"
        # A new fingerprint invalidates every current-set key made before it.
        if [ "$STUB" != stays-valid ] && [ "$(cat "$ST/currentset")" = present ]; then echo invalidated >"$ST/currentset"; fi
      fi
    elif [ "$screen" = prompt ]; then
      key=$(cat "$ST/signing")
      grep -qx "$finger" "$ST/fingers" && emit "probe sign:$key ok verified=true" || emit "probe sign:$key fail category=AuthenticationFailed"
      echo app >"$ST/screen"
    fi ;;
  "shell am start -n $PKG/crc64abc.MainActivity --es probe "*)
    step="${!#}"; key="${step#*:}"
    case "$step" in
      create:*)
        echo present >"$ST/$key"
        access=Biometry; [ "$key" = currentset ] && access=BiometryCurrentSet; [ "$STUB" = wrong-access ] && [ "$key" = biometry ] && access=BiometryOrDevicePasscode
        emit "probe $step ok protection=Software access=$access attestation=android-key certificates=4 fingerprint=ab" ;;
      sign:*)
        if [ "$(cat "$ST/$key")" = invalidated ]; then emit "probe $step invalidated category=KeyInvalidated"
        else echo "$key" >"$ST/signing"; echo prompt >"$ST/screen"; fi ;;
      delete:*) existed=true; [ "$(cat "$ST/$key")" = absent ] && existed=false; echo absent >"$ST/$key"; emit "probe $step ok existed=$existed" ;;
    esac ;;
  "shell locksettings "*|"shell svc power stayon true") ;;
  *) echo "stub adb: unexpected: $*" >&2; exit 1 ;;
esac
STUB
chmod +x "$tmp/adb"

# run <case>: run the probe against a fresh stub; prints its output, returns its exit code.
run() {
    export ST="$tmp/st-$1" STUB="$1" PKG="$pkg"
    rm -rf "$ST"; mkdir -p "$ST"
    : >"$ST/probe"; : >"$ST/fingers"; echo 0 >"$ST/enrolled"; echo app >"$ST/screen"
    echo absent >"$ST/biometry"; echo absent >"$ST/currentset"
    ADB="$tmp/adb" PROBE_WAIT=3 PROMPT_WAIT=3 PROMPT_SETTLE=0 ENROL_WAIT=12 UNLOCK_PAUSE=0 \
        bash "$here/fingerprint-probe.sh" "$pkg" >"$tmp/out-$1" 2>&1
}

run happy; code=$?; check "every step passes on a device that behaves" "$code"
grep -q "fingerprint 2 enrolled" "$tmp/out-happy"; check "it enrols a second fingerprint" $?
grep -q "a new fingerprint invalidates the BiometryCurrentSet key" "$tmp/out-happy"; check "it checks the current-set key is invalidated" $?
grep -q "locksettings clear --old 1234" "$ST/calls"; check "it clears the PIN at the end, taking the fingerprints with it" $?

run stays-valid; code=$?; [ "$code" -ne 0 ] && grep -q "invalidates the BiometryCurrentSet key" "$tmp/out-stays-valid"; check "a current-set key that still signs fails the run" $?
run no-enrol; code=$?; [ "$code" -ne 0 ] && grep -q "wasn't enrolled" "$tmp/out-no-enrol"; check "an enrolment that never counts fails the run" $?
run wrong-access; code=$?; [ "$code" -ne 0 ] && grep -q "create a key any enrolled fingerprint unlocks" "$tmp/out-wrong-access"; check "a key made with the wrong access fails the run" $?

echo "$pass passed, $fail failed"
[ "$fail" -eq 0 ]
