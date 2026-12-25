#!/usr/bin/env bash
# Tests build/device-key-probe.sh against a stub adb that acts out the sample's probe (bam.maui#86), so its verdicts
# are checked without an emulator (bam.maui#48).
set -uo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
pass=0; fail=0
check() { if [ "$2" -eq 0 ]; then pass=$((pass+1)); echo "ok   $1"; else fail=$((fail+1)); echo "FAIL $1"; fi; }
pkg=net.bamapps.passkeysample.dev

# Stub adb: a device with the probe on it. State lives in $ST: the probe's logcat lines, the key (absent, present),
# whether a PIN is set, whether the device is locked, and a sign waiting at its prompt. STUB changes one behavior:
# happy, locked, strongbox, unverified, back-ok, silent-create, wrong-step, unresolved, stale-ui, lost-back, log-fail, start-fail, lost-pin.
cat >"$tmp/adb" <<'STUB'
#!/usr/bin/env bash
echo "$*" >>"$ST/calls"
emit() { echo "12-25 10:00:00.000  4242  4242 I BamProbe: $*" >>"$ST/probe"; }
key=$(cat "$ST/key")
case "$*" in
  "logcat -d -s BamProbe:I")
    # log-fail: once the first eight steps have written their lines, the first read finds the eighth and the next one,
    # made before the last step starts, fails
    if [ "$STUB" = log-fail ] && [ "$(wc -l <"$ST/probe")" -ge 8 ]; then
      echo x >>"$ST/reads8"; [ "$(wc -l <"$ST/reads8")" -eq 2 ] && exit 1
    fi
    cat "$ST/probe" ;;
  "shell cmd package resolve-activity --brief $PKG")
    echo "priority=0 preferredOrder=0 match=0x108000 specificIndex=-1 isDefault=true"
    [ "$STUB" = unresolved ] && echo "No activity found" || echo "$PKG/crc64abc.MainActivity" ;;
  "shell dumpsys window") [ -f "$ST/locked" ] && echo "  isKeyguardShowing=true" || echo "  isKeyguardShowing=false" ;;
  "shell am start -n $PKG/crc64abc.MainActivity --es probe "*)
    # start-fail: am start fails for the second step
    if [ "$STUB" = start-fail ]; then echo x >>"$ST/starts"; [ "$(wc -l <"$ST/starts")" -eq 2 ] && exit 1; fi
    [ -f "$ST/locked" ] && exit 0   # a step waits while the window has no focus
    step="${!#}"
    case "$step" in
      status) emit "probe status ok best=Software attestation=true access=DevicePasscode key=$key" ;;
      create)
        echo present >"$ST/key"
        prot=Software; [ "$STUB" = strongbox ] && prot=StrongBox
        case "$STUB" in
          silent-create) ;;
          wrong-step) emit "probe status ok best=Software attestation=true access=DevicePasscode key=present" ;;
          *) emit "probe create ok protection=$prot access=BiometryOrDevicePasscode attestation=android-key certificates=3 fingerprint=ab12" ;;
        esac ;;
      sign)
        if [ "$key" = absent ]; then emit "probe sign fail category=KeyNotFound"
        elif [ ! -f "$ST/pin" ]; then echo absent >"$ST/key"; emit "probe sign invalidated category=KeyInvalidated"
        else rm -f "$ST/dumps" "$ST/up"; touch "$ST/pending"; fi ;;
      delete) [ "$key" = present ] && e=true || e=false; echo absent >"$ST/key"; emit "probe delete ok existed=$e" ;;
    esac ;;
  "shell rm -f /sdcard/ui.xml") rm -f "$ST/ui.xml" ;;
  "shell uiautomator dump /sdcard/ui.xml")
    # The prompt is up from the second dump after a sign starts. Under stale-ui a dump with no prompt fails and
    # writes nothing, so only a deleted file keeps an old dump from being read.
    if [ -f "$ST/pending" ]; then
      echo x >>"$ST/dumps"
      if [ "$(wc -l <"$ST/dumps")" -ge 2 ]; then touch "$ST/up"; echo '<node text="Sign the probe&apos;s challenge"/>' >"$ST/ui.xml"; exit 0; fi
    fi
    [ "$STUB" = stale-ui ] && exit 1
    echo '<node text="Passkey sample"/>' >"$ST/ui.xml" ;;
  "shell cat /sdcard/ui.xml") cat "$ST/ui.xml" 2>/dev/null || exit 1 ;;
  "shell input text "*) # keys typed before the prompt is up don't reach it
    # lost-pin: the first PIN at the lock screen arrives before the pad takes keys
    if [ "$STUB" = lost-pin ] && [ -f "$ST/locked" ] && [ ! -f "$ST/lostpin" ]; then touch "$ST/lostpin"; rm -f "$ST/typed"; exit 0; fi
    if [ -f "$ST/pending" ]; then [ -f "$ST/up" ] && echo "${!#}" >"$ST/typed" || rm -f "$ST/typed"
    else echo "${!#}" >"$ST/typed"; fi ;;
  "shell input keyevent KEYCODE_ENTER")
    typed=$(cat "$ST/typed" 2>/dev/null)
    if [ -f "$ST/pending" ] && [ -f "$ST/up" ] && [ "$typed" = 1234 ]; then
      rm -f "$ST/pending" "$ST/up" "$ST/dumps"; v=true; [ "$STUB" = unverified ] && v=false; emit "probe sign ok verified=$v"
    elif [ -f "$ST/locked" ] && [ "$typed" = 1234 ] && [ -f "$ST/menu" ]; then rm -f "$ST/locked"; fi ;;
  "shell input keyevent KEYCODE_MENU") touch "$ST/menu" ;;
  "shell input keyevent KEYCODE_BACK")
    # lost-back: the first Back at the prompt arrives before it takes keys and is lost
    if [ "$STUB" = lost-back ] && [ -f "$ST/up" ] && [ ! -f "$ST/lost" ]; then touch "$ST/lost"; exit 0; fi
    [ -f "$ST/pending" ] || echo "back reached the app" >>"$ST/app"
    if [ -f "$ST/pending" ] && [ -f "$ST/up" ]; then
      rm -f "$ST/pending" "$ST/up" "$ST/dumps"
      [ "$STUB" = back-ok ] && emit "probe sign ok verified=true" || emit "probe sign cancelled category=Cancelled"
    fi ;;
  "shell locksettings clear --old 1234") rm -f "$ST/pin" ;;
esac
exit 0
STUB
chmod +x "$tmp/adb"
probe() { # mode -> rc, out, $st
    st="$tmp/st-$1"; mkdir -p "$st"; : >"$st/probe"; : >"$st/calls"; echo absent >"$st/key"; touch "$st/pin"
    case "$1" in locked|lost-pin) touch "$st/locked" ;; esac
    [ "$1" = stale-ui ] && echo '<node text="Sign the probe&apos;s challenge"/>' >"$st/ui.xml"
    out=$(ADB="$tmp/adb" STUB="$1" PKG="$pkg" ST="$st" PROBE_WAIT=2 PROMPT_WAIT=2 PROMPT_SETTLE=0 UNLOCK_PAUSE=0 bash "$here/device-key-probe.sh" "$pkg" 2>&1); rc=$?
}
lines() { sed 's/.*BamProbe: //' "$st/probe"; }

probe happy
[ $rc -eq 0 ] && [[ "$out" == *"passed every step"* ]]
check "a probe that answers every step as expected passes" $?
[ "$(lines | cut -d' ' -f1-3 | tr '\n' ',')" = "probe status ok,probe create ok,probe sign ok,probe delete ok,probe create ok,probe sign cancelled,probe sign invalidated,probe delete ok,probe status ok," ]
check "the steps run in order: status, create, sign, delete, create, cancelled sign, invalidated sign, delete, status" $?
lines | grep -qx "probe delete ok existed=true" && [ "$(lines | sed -n 4p)" = "probe delete ok existed=true" ]
check "the first delete removes a valid key" $?
grep -qx "shell svc power stayon true" "$st/calls" && [ "$(grep -n 'locksettings clear' "$st/calls" | cut -d: -f1)" -gt "$(grep -n 'KEYCODE_BACK' "$st/calls" | cut -d: -f1)" ]
check "the screen stays on, and the lock screen is cleared only after the cancelled sign" $?

probe locked
[ $rc -eq 0 ] && grep -qx "shell input keyevent KEYCODE_MENU" "$st/calls"
check "a locked device is unlocked with MENU and the PIN before the first step" $?

probe lost-pin
[ $rc -eq 0 ] && [ "$(grep -c '^shell input text 1234$' "$st/calls")" -ge 2 ] && [[ "$out" == *"passed every step"* ]]
check "a PIN lost at the lock screen is typed again before the step starts" $?

probe start-fail
[ $rc -eq 1 ] && [[ "$out" == *"couldn't start the 'create' step"* ]]
check "an am start that fails stops the run" $?

probe strongbox
[ $rc -eq 1 ] && [[ "$out" == *"attested Software or Hardware key"* ]]
check "a StrongBox key on the emulator fails" $?

probe unverified
[ $rc -eq 1 ] && [[ "$out" == *"verifies: probe sign ok verified=false"* ]]
check "a signature that doesn't verify fails" $?

probe back-ok
[ $rc -eq 1 ] && [[ "$out" == *"cancels the sign"* ]]
check "a sign that succeeds after Back fails" $?

probe silent-create
[ $rc -eq 1 ] && [[ "$out" == *"no 'create' line within 2s"* ]]
check "a step that writes no line fails after the wait" $?

probe wrong-step
[ $rc -eq 1 ] && [[ "$out" == *"expected a 'create' line, got: probe status"* ]]
check "a line from another step fails" $?

probe unresolved
[ $rc -eq 1 ] && [[ "$out" == *"couldn't resolve"* ]]
check "an unresolved launcher activity fails" $?

probe lost-back
[ $rc -eq 0 ] && lines | grep -q "^probe sign cancelled" && [ "$(grep -c '^shell input keyevent KEYCODE_BACK$' "$st/calls")" -eq 2 ] && [ ! -f "$st/app" ]
check "a Back lost before the prompt takes keys is pressed again, and no Back reaches the app" $?

probe log-fail
[ $rc -eq 1 ] && [[ "$out" == *"couldn't read the probe's log before 'status'"* ]] && [[ "$out" != *"no key left"* ]]
check "a log read that fails before a step stops the run instead of checking an old line" $?

probe stale-ui
[ $rc -eq 0 ] && lines | grep -qx "probe sign ok verified=true"
check "a prompt dump left from earlier isn't read as the prompt: the PIN waits for a fresh one" $?

echo "$pass passed, $fail failed"
[ "$fail" -eq 0 ]
