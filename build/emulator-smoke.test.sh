#!/usr/bin/env bash
# Tests build/emulator-smoke.sh against a stub adb, so its verdicts are checked without an emulator (bam.maui#48).
set -uo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
pass=0; fail=0
check() { if [ "$2" -eq 0 ]; then pass=$((pass+1)); echo "ok   $1"; else fail=$((fail+1)); echo "FAIL $1"; fi; }
pkg=net.bamapps.passkeysample.dev
: >"$tmp/app.apk"

# Stub adb. STUB acts out a device: started, crash, crash-other, never, dies, undrawn, long-crash, leaves, no-logcat, locked, undrawn-nowin, nowin, lost-pin, late-lock, stuck-lock, slow-ui. Every call is logged to $LOG.
cat >"$tmp/adb" <<'STUB'
#!/usr/bin/env bash
echo "$*" >>"$LOG"
case "$*" in
  "logcat -d -s AndroidRuntime:E")
    [ "$STUB" = no-logcat ] && exit 1
    case "$STUB" in
      crash) printf 'E AndroidRuntime: FATAL EXCEPTION: main\nE AndroidRuntime: Process: %s, PID: 42\n' "$PKG" ;;
      crash-other) printf 'E AndroidRuntime: FATAL EXCEPTION: main\nE AndroidRuntime: Process: %s.other, PID: 43\n' "$PKG" ;;
      long-crash) # a full-length trace, written a line at a time the way a real report streams out
        echo "E AndroidRuntime: FATAL EXCEPTION: main"; echo "E AndroidRuntime: Process: $PKG, PID: 44"
        for i in $(seq 1 200); do echo "E AndroidRuntime:   at Frame$i.Method(Source:$i)"; sleep 0.001; done ;;
    esac ;;
  "shell dumpsys window")
    [ "$STUB" = nowin ] && exit 1
    [ "$STUB" = undrawn-nowin ] && [ -f "$LOG.launched" ] && exit 1
    # late-lock: the lock screen comes up after the first look said it hadn't
    if [ "$STUB" = late-lock ]; then echo x >>"$LOG.looks"; [ "$(wc -l <"$LOG.looks")" -eq 2 ] && touch "$LOG.locked"; fi
    [ -f "$LOG.locked" ] && echo "  isKeyguardShowing=true" || echo "  isKeyguardShowing=false" ;;
  "shell input keyevent KEYCODE_MENU") [ -f "$LOG.locked" ] && touch "$LOG.pad" ;;
  "shell input text 1234")
    # lost-pin: the first PIN arrives before the pad takes keys; stuck-lock: it never takes
    [ "$STUB" = stuck-lock ] && exit 0
    # slow-ui: the lock screen ignores the PIN until the system UI is up, after the first 6 tries
    if [ "$STUB" = slow-ui ]; then echo x >>"$LOG.pins"; [ "$(wc -l <"$LOG.pins")" -le 6 ] && exit 0; fi
    if [ "$STUB" = lost-pin ] && [ ! -f "$LOG.lost" ]; then touch "$LOG.lost"; exit 0; fi
    [ -f "$LOG.pad" ] && touch "$LOG.typed" ;;
  "shell input keyevent KEYCODE_ENTER") [ -f "$LOG.typed" ] && rm -f "$LOG.locked" ;;
  "logcat -d -s ActivityTaskManager:I")
    [ -f "$LOG.locked" ] && exit 0   # behind the lock screen the app never draws
    case "$STUB" in
      started|crash-other|dies|long-crash|leaves|no-logcat|locked|lost-pin|late-lock|slow-ui) echo "I ActivityTaskManager: Displayed $PKG/crc64.MainActivity for user 0: +2s100ms" ;;
    esac ;;
  "shell dumpsys activity activities")
    case "$STUB" in
      started|crash-other|dies|undrawn|long-crash|no-logcat|locked|undrawn-nowin|lost-pin|late-lock|slow-ui) echo "  topResumedActivity=ActivityRecord{1 u0 $PKG/crc64.MainActivity t5}" ;;
      leaves) # in front until the first-frame check has run, then gone from the foreground
        if grep -q ActivityTaskManager "$LOG"; then echo "  topResumedActivity=ActivityRecord{1 u0 com.android.launcher3/.Launcher t1}"
        else echo "  topResumedActivity=ActivityRecord{1 u0 $PKG/crc64.MainActivity t5}"; fi ;;
      *) echo "  topResumedActivity=ActivityRecord{1 u0 com.android.launcher3/.Launcher t1}" ;;
    esac ;;
  "shell monkey -p $PKG -c android.intent.category.LAUNCHER 1") touch "$LOG.launched" ;;
  "shell pidof $PKG") case "$STUB" in dies) ;; *) echo 4242 ;; esac ;;
esac
exit 0
STUB
chmod +x "$tmp/adb"
smoke() { # mode -> rc, out
    : >"$tmp/log-$1"; rm -f "$tmp/log-$1".*
    case "$1" in locked|lost-pin|stuck-lock|slow-ui) touch "$tmp/log-$1.locked" ;; esac   # the screen locked while the emulator booted
    out=$(ADB="$tmp/adb" STUB="$1" PKG="$pkg" LOG="$tmp/log-$1" SMOKE_WAIT=3 SMOKE_SETTLE=0 SMOKE_UNLOCK_PAUSE=0 SMOKE_UNLOCK_WAIT=${UNLOCK_WAIT:-2} bash "$here/emulator-smoke.sh" "$tmp/app.apk" "$pkg" 2>&1); rc=$?
}

smoke started
[ $rc -eq 0 ] && [[ "$out" == *"started and is running"* ]]
check "an app that reaches the foreground and keeps running passes" $?
grep -qx "shell locksettings set-pin 1234" "$tmp/log-started" && [ "$(grep -n 'set-pin' "$tmp/log-started" | cut -d: -f1)" -lt "$(grep -n '^install' "$tmp/log-started" | cut -d: -f1)" ]
check "the PIN is set before the app is installed" $?
grep -q "^install -r -g $tmp/app.apk$" "$tmp/log-started" && grep -q "^shell monkey -p $pkg -c android.intent.category.LAUNCHER 1$" "$tmp/log-started"
check "the APK is installed and its launcher activity started" $?

smoke crash
[ $rc -eq 1 ] && [[ "$out" == *"crashed on start"* ]] && [[ "$out" == *"Process: $pkg, PID: 42"* ]]
check "a fatal exception from the app fails, and its report is shown" $?

smoke crash-other
[ $rc -eq 0 ]
check "a crash in another package whose name only starts with the app's doesn't count" $?

smoke never
[ $rc -eq 1 ] && [[ "$out" == *"didn't reach the foreground within 3s"* ]]
check "an app that never reaches the foreground fails" $?

smoke dies
[ $rc -eq 1 ] && [[ "$out" == *"isn't running after it started"* ]]
check "an app whose process is gone after it started fails" $?

smoke undrawn
[ $rc -eq 1 ] && [[ "$out" == *"didn't draw its first frame within 3s"* ]]
check "an app that's resumed but never draws its first frame fails" $?

smoke long-crash
[ $rc -eq 1 ] && [[ "$out" == *"crashed on start"* ]]
check "a crash with a long trace fails while the process is still alive" $?

smoke leaves
[ $rc -eq 1 ] && [[ "$out" == *"left the foreground after it started"* ]]
check "an app that leaves the foreground after its first frame fails" $?

smoke locked
[ $rc -eq 0 ] && grep -qx "shell input text 1234" "$tmp/log-locked" && grep -qx "shell svc power stayon true" "$tmp/log-locked"
check "a device that locked while booting is unlocked with the PIN, and the screen stays on" $?
[ "$(grep -n '^shell input keyevent KEYCODE_ENTER$' "$tmp/log-locked" | head -1 | cut -d: -f1)" -lt "$(grep -n '^shell monkey' "$tmp/log-locked" | cut -d: -f1)" ]
check "the device is unlocked before the app starts" $?

smoke undrawn
[[ "$out" == *"the lock screen isn't showing"* ]]
check "a first frame that never comes says whether the lock screen was up" $?

smoke undrawn-nowin
[ $rc -eq 1 ] && [[ "$out" == *"couldn't read whether the lock screen is showing"* ]]
check "a lock-screen state that can't be read is reported as unknown, not as not showing" $?

smoke nowin
[ $rc -eq 1 ] && [[ "$out" == *"couldn't read whether the lock screen is showing"* ]] && ! grep -q '^shell monkey' "$tmp/log-nowin"
check "a lock state that can't be read stops the run before the app is started" $?

smoke lost-pin
[ $rc -eq 0 ] && [ "$(grep -c '^shell input text 1234$' "$tmp/log-lost-pin")" -eq 2 ]
check "a PIN lost before the pad takes keys is typed again until the device unlocks" $?

smoke late-lock
[ $rc -eq 0 ] && grep -qx "shell input text 1234" "$tmp/log-late-lock"
check "a lock screen that comes up after the first look is unlocked before the app starts" $?

smoke slow-ui
[ $rc -eq 0 ] && [ "$(grep -c '^shell input text 1234$' "$tmp/log-slow-ui")" -ge 7 ]
check "a lock screen that ignores the PIN until the system UI is up is unlocked once it does" $?

UNLOCK_WAIT=0 smoke stuck-lock
[ $rc -eq 1 ] && [[ "$out" == *"couldn't unlock the device"* ]] && ! grep -q '^shell monkey' "$tmp/log-stuck-lock"
check "a device that won't unlock stops the run before the app is started" $?

smoke no-logcat
[ $rc -eq 1 ] && [[ "$out" == *"couldn't read logcat"* ]]
check "a crash log that can't be read fails instead of passing as no crash" $?

grep -q "^logcat -d -s ActivityTaskManager:I$" "$tmp/log-started"
check "the first-frame check reads Android's Displayed line" $?

out=$(ADB="$tmp/adb" bash "$here/emulator-smoke.sh" "$tmp/missing.apk" "$pkg" 2>&1); rc=$?
[ $rc -eq 2 ] && [[ "$out" == *"no APK at"* ]]
check "a missing APK fails before touching the device" $?

echo "$pass passed, $fail failed"
[ "$fail" -eq 0 ]
