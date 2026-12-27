#!/usr/bin/env bash
# Helpers shared by the emulator probes (device-key-probe.sh, fingerprint-probe.sh): read the BamProbe lines, bring
# the app to the front, start a step, wait for its line and for the signing prompt. Source it after setting package,
# adb, pin, probe_wait, prompt_wait and pin_set. Sourcing it keeps the screen on and resolves the app's activity.

fail() { { echo "::error::$*"; echo "probe lines so far:"; probe_lines | sed 's/^/  /'; } >&2; exit 1; }

# probe_lines: every "probe ..." line the app has written, oldest first.
probe_lines() { local log; log=$("$adb" logcat -d -s BamProbe:I) || return 1; sed -n 's/.*\(probe [^ ].*\)$/\1/p' <<<"$log" | tr -d '\r'; }

# The prompt dismisses itself when the screen locks, so keep the screen on.
"$adb" shell svc power stayon true
# MAUI hashes the activity's name; ask the package manager for it.
activity=$("$adb" shell cmd package resolve-activity --brief "$package" | tail -1 | tr -d '\r')
case "$activity" in "$package"/*) ;; *) fail "couldn't resolve $package's launcher activity (got '$activity')" ;; esac

# to_front: a step starts only while the app's window has focus, so wake and unlock the device first. am start then
# brings the app to the front.
# A PIN typed before the pad takes keys is lost, so this tries a few times, reading the lock state after each. A device
# it can't unlock fails loudly later, when the step writes no line.
to_front() {
    local state
    for _ in 1 2 3 4 5; do
        "$adb" shell input keyevent KEYCODE_WAKEUP
        state=$("$adb" shell dumpsys window) || return 0
        grep -qE "(mShowingLockscreen|isKeyguardShowing|KeyguardShowing|mDreamingLockscreen)=true" <<<"$state" || return 0
        # With a PIN set, wm dismiss-keyguard only shows the PIN pad; MENU then the PIN unlocks.
        "$adb" shell input keyevent KEYCODE_MENU
        [ "$pin_set" = true ] || return 0
        "$adb" shell input text "$pin"; "$adb" shell input keyevent KEYCODE_ENTER
        sleep "${UNLOCK_PAUSE:-2}"
    done
}

# send <step>: start the step; prints how many probe lines there were before it.
send() {
    # A read that fails here must stop the run: counting it as "no lines yet" would let the step's check read an old
    # line, and the last status would pass on the first one.
    local log before
    log=$(probe_lines) || fail "couldn't read the probe's log before '$1'"
    before=$(grep -c '^probe ' <<<"$log" || true)
    to_front
    "$adb" shell am start -n "$activity" --es probe "$1" >/dev/null || fail "couldn't start the '$1' step"
    echo "$before"
}

# result <step> <lines before>: wait for the step's line and print it.
result() {
    local step="$1" before="$2" lines line
    for _ in $(seq 1 "$probe_wait"); do
        lines=$(probe_lines || true)
        if [ "$(printf '%s' "$lines" | grep -c '^probe ' || true)" -gt "$before" ]; then
            line=$(sed -n "$((before + 1))p" <<<"$lines")
            case "$line" in "probe $step "*) echo "$line"; return 0 ;; esac
            fail "expected a '$step' line, got: $line"
        fi
        sleep 1
    done
    fail "no '$step' line within ${probe_wait}s"
}

# wait_prompt: the device's signing prompt is up, then a moment for it to take keys. Each dump goes to a fresh file,
# so an old one can't answer.
wait_prompt() {
    for _ in $(seq 1 "$prompt_wait"); do
        if prompt_up; then sleep "${PROMPT_SETTLE:-1}"; return 0; fi
        sleep 1
    done
    fail "the signing prompt didn't appear within ${prompt_wait}s"
}

# prompt_up: a fresh dump shows the signing prompt.
prompt_up() {
    local ui
    "$adb" shell rm -f /sdcard/ui.xml
    "$adb" shell uiautomator dump /sdcard/ui.xml >/dev/null 2>&1 || true
    ui=$("$adb" shell cat /sdcard/ui.xml 2>/dev/null || true)
    grep -qE "Sign the probe|auth_credential_input" <<<"$ui"
}

# cancel_prompt <lines before>: press Back at the prompt. The prompt can show in a dump before it takes keys, and a
# Back pressed then is lost, so wait a few seconds for the sign's line and press again only while a fresh dump still
# shows the prompt, so a Back reaches the app only if the prompt closes between that dump and the key press.
cancel_prompt() {
    local before="$1"
    for _ in 1 2 3 4 5; do
        "$adb" shell input keyevent KEYCODE_BACK
        for _ in 1 2 3 4 5; do
            [ "$(probe_lines | grep -c '^probe ' || true)" -gt "$before" ] && return 0
            sleep 1
        done
        prompt_up || return 0
    done
}

# expect <line> <pattern> <what>: the line matches the extended regex, or the run fails.
expect() { grep -qE "$2" <<<"$1" || fail "$3: $1"; echo "ok   $3: $1"; }
