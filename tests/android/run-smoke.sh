#!/usr/bin/env bash
set -euo pipefail

# The caller selects a dedicated test emulator with ANDROID_SERIAL if needed.
package=com.adamessenmacher.oahu.jnismoke
adb install -r "${1:?Pass the signed smoke APK path}"
adb shell am force-stop "$package"

# Clearing the log just after boot can fail while logd is busy, so retry it.
# An uncleared log could hold an old PASS, so the run stops if every attempt fails.
cleared=
for _ in 1 2 3 4 5; do
    if adb logcat -b main -c; then
        cleared=1
        break
    fi
    sleep 1
done
if [[ -z $cleared ]]; then
    echo 'Could not clear the main log before launch.' >&2
    exit 1
fi

# am start can report an error and still exit 0, so check what it prints.
# Its errors go to stderr, which adb keeps apart from stdout, so capture both.
launch=$(adb shell am start -W -n "$package/.ProbeActivity" 2>&1)
echo "$launch"
if grep -q 'Error' <<< "$launch"; then
    echo 'The smoke activity did not start.' >&2
    exit 1
fi

report_logs() {
    # The runtime's own message is in the main log, the signal in the crash log.
    adb logcat -b main -d >&2 || true
    adb logcat -b crash -d >&2 || true
}

deadline=$((SECONDS + 60))
while (( SECONDS < deadline )); do
    # Check the process before reading the log, so a result logged just before it exits still counts.
    # The device prints "gone" only when pidof finds no process; a failed adb call is not taken as an exit.
    process=$(adb shell "pidof $package || echo gone") || process=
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
    if grep -qx 'gone' <<< "$process"; then
        # A fatal bridge error can end the process before either entry appears.
        echo 'The smoke process exited without logging PASS or FAIL.' >&2
        report_logs
        exit 1
    fi
    sleep 1
done

echo 'The smoke activity did not log PASS within 60 seconds.' >&2
report_logs
exit 1
