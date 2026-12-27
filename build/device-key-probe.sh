#!/usr/bin/env bash
# Drives the sample's device-key probe (bam.maui#86) on the emulator emulator-smoke.sh left the app running on, and
# checks each step's BamProbe line (bam.maui#48): create with attestation, sign with the PIN, delete, sign cancelled
# with Back, sign invalidated once the lock screen is cleared, delete, and no key left. See the sample README.
#   device-key-probe.sh <package>
#   ADB            adb to use (default adb)
#   SMOKE_PIN      the lock-screen PIN emulator-smoke.sh set (default 1234)
#   PROBE_WAIT     seconds to wait for a step's line (default 60)
#   PROMPT_WAIT    tries at finding the signing prompt, about a second plus a screen dump each (default 60)
#   PROMPT_SETTLE  seconds to let the prompt settle before typing (default 1)
#   UNLOCK_PAUSE   seconds after each unlock try (default 2)
set -euo pipefail
package="${1:?usage: device-key-probe.sh <package>}"
adb="${ADB:-adb}"
pin="${SMOKE_PIN:-1234}"
probe_wait="${PROBE_WAIT:-60}"
prompt_wait="${PROMPT_WAIT:-60}"
pin_set=true

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=probe-lib.sh
source "$here/probe-lib.sh"

n=$(send status); line=$(result status "$n")
expect "$line" '^probe status ok .*key=absent$' "no key before the run"

n=$(send create); line=$(result create "$n")
expect "$line" '^probe create ok protection=(Software|Hardware) .*attestation=android-key ' "create makes an attested Software or Hardware key"

n=$(send sign); wait_prompt
"$adb" shell input text "$pin"; "$adb" shell input keyevent KEYCODE_ENTER
line=$(result sign "$n")
expect "$line" '^probe sign ok verified=true$' "sign with the PIN gives a signature that verifies"

n=$(send delete); line=$(result delete "$n")
expect "$line" '^probe delete ok existed=true$' "delete removes the key"

n=$(send create); line=$(result create "$n")
expect "$line" '^probe create ok ' "create again"

n=$(send sign); wait_prompt
cancel_prompt "$n"
line=$(result sign "$n")
expect "$line" '^probe sign cancelled( |$)' "Back at the prompt cancels the sign"

"$adb" shell locksettings clear --old "$pin" >/dev/null
pin_set=false
n=$(send sign); line=$(result sign "$n")
expect "$line" '^probe sign invalidated( |$)' "clearing the lock screen invalidates the key"

n=$(send delete); line=$(result delete "$n")
expect "$line" '^probe delete ok ' "delete after the invalidation"

n=$(send status); line=$(result status "$n")
expect "$line" '^probe status ok .*key=absent$' "no key left"

echo "the device-key probe passed every step"
