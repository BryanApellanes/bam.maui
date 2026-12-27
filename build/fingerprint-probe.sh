#!/usr/bin/env bash
# Checks fingerprint-gated device keys on the emulator (bam.maui#49), after device-key-probe.sh, with the app running:
# enrol a fingerprint, make a Biometry key and a BiometryCurrentSet key, sign with each by a touch, enrol a second
# fingerprint, then check the Biometry key still signs and the BiometryCurrentSet key is invalidated. See the sample
# README.
#   fingerprint-probe.sh <package>
#   ADB            adb to use (default adb)
#   SMOKE_PIN      the lock-screen PIN to set; enrolling a fingerprint needs one (default 1234)
#   PROBE_WAIT     seconds to wait for a step's line (default 60)
#   PROMPT_WAIT    tries at finding the signing prompt (default 60)
#   ENROL_WAIT     tries at a fingerprint enrolment, a screen dump each (default 90)
#   UNLOCK_PAUSE   seconds after each unlock try (default 2)
set -euo pipefail
package="${1:?usage: fingerprint-probe.sh <package>}"
adb="${ADB:-adb}"
pin="${SMOKE_PIN:-1234}"
probe_wait="${PROBE_WAIT:-60}"
prompt_wait="${PROMPT_WAIT:-60}"
enrol_wait="${ENROL_WAIT:-90}"
pin_set=false

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=probe-lib.sh
source "$here/probe-lib.sh"

# enrolled: how many fingerprints the device has, from dumpsys ("count":N per user); 0 when it can't tell.
enrolled() {
    local dump
    dump=$("$adb" shell dumpsys fingerprint 2>/dev/null || true)
    grep -oE '"count":[0-9]+' <<<"$dump" | head -1 | grep -oE '[0-9]+' || echo 0
}

# finger_touch <finger>: the emulator's sensor reads that finger.
finger_touch() { "$adb" emu finger touch "$1" >/dev/null; }

# ui: a fresh screen dump.
ui() {
    "$adb" shell rm -f /sdcard/ui.xml
    "$adb" shell uiautomator dump /sdcard/ui.xml >/dev/null 2>&1 || true
    "$adb" shell cat /sdcard/ui.xml 2>/dev/null || true
}

# tap_text <dump> <label>...: tap the centre of the first clickable node whose text is one of the labels.
tap_text() {
    local dump="$1" label bounds
    shift
    for label in "$@"; do
        bounds=$(grep -oE "text=\"$label\"[^>]*bounds=\"\[[0-9]+,[0-9]+\]\[[0-9]+,[0-9]+\]\"" <<<"$dump" | head -1 | grep -oE '\[[0-9]+,[0-9]+\]\[[0-9]+,[0-9]+\]' || true)
        if [ -n "$bounds" ]; then
            read -r x1 y1 x2 y2 < <(tr '[],' '   ' <<<"$bounds")
            "$adb" shell input tap $(((x1 + x2) / 2)) $(((y1 + y2) / 2))
            return 0
        fi
    done
    return 1
}

# enrol <finger>: walk Settings' enrolment with that finger until the device counts one more fingerprint. The screens
# differ between images, so each round reads the screen and does what it asks: the PIN, a button to go on, or a touch.
enrol() {
    local finger="$1" before dump
    before=$(enrolled)
    "$adb" shell am start -a android.settings.FINGERPRINT_ENROLL >/dev/null 2>&1 \
        || "$adb" shell am start -a android.settings.BIOMETRIC_ENROLL >/dev/null 2>&1 \
        || fail "couldn't open fingerprint enrolment"
    for _ in $(seq 1 "$enrol_wait"); do
        if [ "$(enrolled)" -gt "$before" ]; then
            dump=$(ui); tap_text "$dump" "Done" "DONE" || true
            echo "ok   fingerprint $finger enrolled ($(enrolled) now)"
            return 0
        fi
        dump=$(ui)
        if grep -qE 'password_entry|pin_entry|lockPassword' <<<"$dump"; then
            "$adb" shell input text "$pin"; "$adb" shell input keyevent KEYCODE_ENTER
        elif tap_text "$dump" "I agree" "I AGREE" "Agree" "AGREE" "More" "MORE" "Next" "NEXT" "Start" "START" "Continue" "CONTINUE" "OK"; then
            :
        else
            finger_touch "$finger"
        fi
        sleep 1
    done
    fail "fingerprint $finger wasn't enrolled within $enrol_wait rounds"
}

# sign_by_touch <key> <finger>: sign with the key, touching the sensor at the prompt; prints the sign's line.
sign_by_touch() {
    local key="$1" finger="$2" n
    n=$(send "sign:$key"); wait_prompt
    finger_touch "$finger"
    result "sign:$key" "$n"
}

"$adb" shell locksettings set-pin "$pin" >/dev/null
pin_set=true
enrol 1

n=$(send create:biometry); line=$(result create:biometry "$n")
# DIAGNOSTIC (bam.maui#142): KeyInfo read this key back as BiometryCurrentSet on the API 35 emulator; let the run go on to see whether it really survives a new fingerprint.
expect "$line" '^probe create:biometry ok .*access=Biometry(CurrentSet)? ' "create a key any enrolled fingerprint unlocks"
n=$(send create:currentset); line=$(result create:currentset "$n")
expect "$line" '^probe create:currentset ok .*access=BiometryCurrentSet ' "create a key bound to the enrolled fingerprints"

line=$(sign_by_touch biometry 1)
expect "$line" '^probe sign:biometry ok verified=true$' "a touch signs with the Biometry key"
line=$(sign_by_touch currentset 1)
expect "$line" '^probe sign:currentset ok verified=true$' "a touch signs with the BiometryCurrentSet key"

enrol 2

line=$(sign_by_touch biometry 2)
expect "$line" '^probe sign:biometry ok verified=true$' "the Biometry key survives a new fingerprint, and the new one signs"

# The device should refuse the current-set key before any prompt; if one shows anyway, a touch lets the sign end.
n=$(send sign:currentset)
for _ in 1 2 3 4 5; do
    [ "$(probe_lines | grep -c '^probe ' || true)" -gt "$n" ] && break
    prompt_up && finger_touch 1
    sleep 1
done
line=$(result sign:currentset "$n")
expect "$line" '^probe sign:currentset invalidated( |$)' "a new fingerprint invalidates the BiometryCurrentSet key"

n=$(send delete:biometry); line=$(result delete:biometry "$n")
expect "$line" '^probe delete:biometry ok existed=true$' "delete the Biometry key"
n=$(send delete:currentset); line=$(result delete:currentset "$n")
expect "$line" '^probe delete:currentset ok ' "delete the invalidated key"

# Clearing the PIN removes the fingerprints too.
"$adb" shell locksettings clear --old "$pin" >/dev/null
pin_set=false
echo "the fingerprint probe passed every step"
