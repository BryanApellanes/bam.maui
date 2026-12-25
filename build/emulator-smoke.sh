#!/usr/bin/env bash
# Installs the sample on a booted emulator and checks it starts (bam.maui#48): the app's activity reaches the
# foreground and draws its first frame, its process is alive, and logcat holds no fatal exception from it. Sets a PIN first, because the
# device-key steps need a secure lock screen; bam.maui#86's probe steps run after this, on the same device.
#   emulator-smoke.sh <apk> <package>
#   ADB           adb to use (default adb)
#   SMOKE_PIN     lock-screen PIN to set (default 1234)
#   SMOKE_WAIT    seconds to wait for the first frame (default 120)
#   SMOKE_SETTLE  seconds to keep watching after it (default 5)
set -euo pipefail
apk="${1:?usage: emulator-smoke.sh <apk> <package>}"
package="${2:?usage: emulator-smoke.sh <apk> <package>}"
adb="${ADB:-adb}"
pin="${SMOKE_PIN:-1234}"
wait_seconds="${SMOKE_WAIT:-120}"
[ -f "$apk" ] || { echo "::error::no APK at $apk"; exit 2; }

# keyguard_showing: the lock screen is up.
keyguard_showing() { local state; state=$("$adb" shell dumpsys window) || return 1; grep -qE "(mShowingLockscreen|isKeyguardShowing|KeyguardShowing|mDreamingLockscreen)=true" <<<"$state"; }

# Keep the screen on, so the device doesn't lock under the app. An auth-bound key needs a secure lock screen, so set a
# PIN, then unlock: the screen may already have locked while the emulator booted, and with a PIN set MENU alone only
# shows the PIN pad. An app started behind the lock screen is resumed but never draws.
"$adb" shell svc power stayon true
"$adb" shell locksettings set-pin "$pin" >/dev/null
"$adb" shell input keyevent KEYCODE_WAKEUP
"$adb" shell input keyevent KEYCODE_MENU
if keyguard_showing; then
    "$adb" shell input text "$pin"
    "$adb" shell input keyevent KEYCODE_ENTER
fi

"$adb" install -r -g "$apk"
"$adb" logcat -c
# monkey starts the launcher activity without needing its generated class name.
"$adb" shell monkey -p "$package" -c android.intent.category.LAUNCHER 1 >/dev/null

# Dots in the package name are literal in these patterns.
package_re="${package//./\\.}"
# Each check reads all of adb's output before matching: grep -q stops at the first match, and under pipefail the
# SIGPIPE adb then gets would turn a found crash into "no crash".
# crashed: logcat holds the runtime's fatal-exception report for this package. Returns 2 when logcat can't be read,
# so the final check can't mistake an unreadable log for a clean one.
crashed() { local log; log=$("$adb" logcat -d -s AndroidRuntime:E) || return 2; grep -E "Process: $package_re([^.[:alnum:]_]|$)" >/dev/null <<<"$log"; }
# resumed: the app's activity is the resumed one. Android sets this as it launches the activity, before the app
# has finished onCreate or drawn anything, so on its own it doesn't mean the app started.
resumed() { local out; out=$("$adb" shell dumpsys activity activities) || return 1; grep -E "(topResumedActivity|mResumedActivity|ResumedActivity)" <<<"$out" | grep -F "$package/" >/dev/null; }
# drawn: Android logged "Displayed <package>/<activity>", which it does once the activity's first frame is drawn.
drawn() { local log; log=$("$adb" logcat -d -s ActivityTaskManager:I) || return 1; grep -E "Displayed $package_re/" >/dev/null <<<"$log"; }

started=false
seen_resumed=false
for _ in $(seq 1 "$wait_seconds"); do
    if crashed; then break; fi
    if resumed; then seen_resumed=true; fi
    if [ "$seen_resumed" = true ] && drawn; then
        started=true
        break
    fi
    sleep 1
done
# A few more seconds after the first frame: a crash or exit soon after it still counts.
[ "$started" = true ] && sleep "${SMOKE_SETTLE:-5}"

crash_rc=0; crashed || crash_rc=$?
if [ "$crash_rc" -eq 2 ]; then
    echo "::error::couldn't read logcat to check $package for a crash"
    exit 1
fi
if [ "$crash_rc" -eq 0 ]; then
    echo "::error::$package crashed on start"
    "$adb" logcat -d -s AndroidRuntime:E | tail -40
    exit 1
fi
if [ "$started" != true ]; then
    if [ "$seen_resumed" = true ]; then
        echo "::error::$package reached the foreground but didn't draw its first frame within ${wait_seconds}s"
    else
        echo "::error::$package didn't reach the foreground within ${wait_seconds}s"
    fi
    if "$adb" shell dumpsys window >/dev/null 2>&1; then
        keyguard_showing && echo "the lock screen is showing" || echo "the lock screen isn't showing"
    else
        echo "couldn't read whether the lock screen is showing"
    fi
    "$adb" logcat -d -s ActivityTaskManager:I | tail -30
    exit 1
fi
if [ -z "$("$adb" shell pidof "$package" | tr -d '[:space:]')" ]; then
    echo "::error::$package isn't running after it started"
    exit 1
fi
if ! resumed; then
    echo "::error::$package left the foreground after it started"
    exit 1
fi
echo "$package started and is running, with a PIN set"
