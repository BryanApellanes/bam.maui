#!/usr/bin/env bash
# Tests build/emulator-smoke.sh against a stub adb, so its verdicts are checked without an emulator (bam.maui#48).
set -uo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
pass=0; fail=0
check() { if [ "$2" -eq 0 ]; then pass=$((pass+1)); echo "ok   $1"; else fail=$((fail+1)); echo "FAIL $1"; fi; }
pkg=net.bamapps.passkeysample.dev
: >"$tmp/app.apk"

# Stub adb. STUB acts out a device: started, crash, crash-other, never, dies. Every call is logged to $LOG.
cat >"$tmp/adb" <<'STUB'
#!/usr/bin/env bash
echo "$*" >>"$LOG"
case "$*" in
  "logcat -d -s AndroidRuntime:E")
    case "$STUB" in
      crash) printf 'E AndroidRuntime: FATAL EXCEPTION: main\nE AndroidRuntime: Process: %s, PID: 42\n' "$PKG" ;;
      crash-other) printf 'E AndroidRuntime: FATAL EXCEPTION: main\nE AndroidRuntime: Process: %s.other, PID: 43\n' "$PKG" ;;
    esac ;;
  "shell dumpsys activity activities")
    case "$STUB" in
      started|crash-other|dies) echo "  topResumedActivity=ActivityRecord{1 u0 $PKG/crc64.MainActivity t5}" ;;
      *) echo "  topResumedActivity=ActivityRecord{1 u0 com.android.launcher3/.Launcher t1}" ;;
    esac ;;
  "shell pidof $PKG") case "$STUB" in dies) ;; *) echo 4242 ;; esac ;;
esac
exit 0
STUB
chmod +x "$tmp/adb"
smoke() { # mode -> rc, out
    : >"$tmp/log-$1"
    out=$(ADB="$tmp/adb" STUB="$1" PKG="$pkg" LOG="$tmp/log-$1" SMOKE_WAIT=3 SMOKE_SETTLE=0 bash "$here/emulator-smoke.sh" "$tmp/app.apk" "$pkg" 2>&1); rc=$?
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

out=$(ADB="$tmp/adb" bash "$here/emulator-smoke.sh" "$tmp/missing.apk" "$pkg" 2>&1); rc=$?
[ $rc -eq 2 ] && [[ "$out" == *"no APK at"* ]]
check "a missing APK fails before touching the device" $?

echo "$pass passed, $fail failed"
[ "$fail" -eq 0 ]
