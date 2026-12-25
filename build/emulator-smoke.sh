#!/usr/bin/env bash
# Installs the sample on a booted emulator and checks it starts (bam.maui#48): the app's activity reaches the
# foreground, its process is alive, and logcat holds no fatal exception from it. Sets a PIN first, because the
# device-key steps need a secure lock screen; bam.maui#86's probe steps run after this, on the same device.
#   emulator-smoke.sh <apk> <package>
#   ADB           adb to use (default adb)
#   SMOKE_PIN     lock-screen PIN to set (default 1234)
#   SMOKE_WAIT    seconds to wait for the activity (default 120)
set -euo pipefail
apk="${1:?usage: emulator-smoke.sh <apk> <package>}"
package="${2:?usage: emulator-smoke.sh <apk> <package>}"
adb="${ADB:-adb}"
pin="${SMOKE_PIN:-1234}"
wait_seconds="${SMOKE_WAIT:-120}"
[ -f "$apk" ] || { echo "::error::no APK at $apk"; exit 2; }

# An auth-bound key needs a secure lock screen; set it before anything else, then dismiss the keyguard.
"$adb" shell locksettings set-pin "$pin" >/dev/null
"$adb" shell input keyevent KEYCODE_WAKEUP
"$adb" shell input keyevent KEYCODE_MENU

"$adb" install -r -g "$apk"
"$adb" logcat -c
# monkey starts the launcher activity without needing its generated class name.
"$adb" shell monkey -p "$package" -c android.intent.category.LAUNCHER 1 >/dev/null

# crashed: true when logcat holds the runtime's fatal-exception report for this package.
crashed() { "$adb" logcat -d -s AndroidRuntime:E | grep -q -E "Process: $package([^.[:alnum:]_]|$)"; }
started=false
for _ in $(seq 1 "$wait_seconds"); do
    if crashed; then break; fi
    if "$adb" shell dumpsys activity activities | grep -E "(topResumedActivity|mResumedActivity|ResumedActivity)" | grep -q -F "$package/"; then
        started=true
        break
    fi
    sleep 1
done
# A few more seconds: a crash right after the first frame still counts.
[ "$started" = true ] && sleep "${SMOKE_SETTLE:-5}"

if crashed; then
    echo "::error::$package crashed on start"
    "$adb" logcat -d -s AndroidRuntime:E | tail -40
    exit 1
fi
if [ "$started" != true ]; then
    echo "::error::$package didn't reach the foreground within ${wait_seconds}s"
    "$adb" logcat -d | tail -60
    exit 1
fi
if [ -z "$("$adb" shell pidof "$package" | tr -d '[:space:]')" ]; then
    echo "::error::$package isn't running after it started"
    exit 1
fi
echo "$package started and is running, with a PIN set"
