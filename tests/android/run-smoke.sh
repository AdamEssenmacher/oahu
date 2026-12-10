#!/usr/bin/env bash
set -euo pipefail

# The caller selects a dedicated test emulator with ANDROID_SERIAL if needed.
package=com.adamessenmacher.oahu.jnismoke
adb install -r "${1:?Pass the signed smoke APK path}"
adb shell am force-stop "$package"
adb logcat -b main -c

# am start can report an error and still exit 0, so check what it prints.
launch=$(adb shell am start -W -n "$package/.ProbeActivity")
echo "$launch"
if grep -q 'Error' <<< "$launch"; then
    echo 'The smoke activity did not start.' >&2
    exit 1
fi

deadline=$((SECONDS + 60))
while (( SECONDS < deadline )); do
    # A failed poll is retried until the deadline instead of ending the script.
    messages=$(adb logcat -b main -d -v raw -s OahuJniSmoke:I) || messages=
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

# A fatal bridge error can end the process before either entry appears.
# The runtime's own message is in the main log, the signal in the crash log.
echo 'The smoke activity did not log PASS within 60 seconds.' >&2
adb logcat -b main -d >&2 || true
adb logcat -b crash -d >&2 || true
exit 1
