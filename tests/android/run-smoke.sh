#!/usr/bin/env bash
set -euo pipefail

# The caller selects a dedicated test emulator with ANDROID_SERIAL if needed.
package=com.adamessenmacher.oahu.jnismoke
adb install -r "${1:?Pass the signed smoke APK path}"
adb shell am force-stop "$package"
adb logcat -b main -c
adb shell am start -n "$package/.ProbeActivity"

deadline=$((SECONDS + 60))
while (( SECONDS < deadline )); do
    messages=$(adb logcat -b main -d -v raw -s OahuJniSmoke:I)
    if grep -q '^FAIL' <<< "$messages"; then
        echo "$messages" >&2
        exit 1
    fi
    if grep -qx 'PASS' <<< "$messages"; then
        echo 'Oahu JNI smoke passed.'
        exit 0
    fi
    sleep 1
done

echo 'The smoke activity did not log PASS within 60 seconds.' >&2
adb logcat -b crash -d >&2
exit 1
