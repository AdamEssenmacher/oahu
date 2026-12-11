#!/usr/bin/env bash
set -euo pipefail

run_adb() {
    local limit=$1
    shift
    # The alarm survives exec, so it also bounds an adb call that stops responding.
    perl -e 'alarm shift; exec @ARGV or die "Could not run adb: $!\n"' "$limit" adb "$@"
}

# The caller selects a dedicated test emulator with ANDROID_SERIAL if needed.
# With only the APK, the script runs the JNI smoke app. Another app passes its package, its activity, the log tag
# it reports under and the exact line that means success. Either app logs a line starting with FAIL for a failure.
usage='Usage: run-smoke.sh APK [PACKAGE ACTIVITY LOG_TAG PASS_LINE]'
if (( $# == 1 )); then
    set -- "$1" com.adamessenmacher.oahu.jnismoke .ProbeActivity OahuJniSmoke PASS
fi
# An empty argument would name no app or tag. An empty pass line, or one with a line break, which grep reads as
# several patterns, could match an empty log read and pass a run in which the app logged nothing.
if (( $# != 5 )) || [[ -z $1 || -z $2 || -z $3 || -z $4 || -z $5 || $5 == *$'\n'* ]]; then
    echo "$usage" >&2
    exit 2
fi
apk=$1 package=$2 activity=$3 tag=$4 pass_line=$5
run_adb 120 install -r "$apk"
run_adb 10 shell am force-stop "$package"

# Clearing the logs just after boot can fail while logd is busy, so retry it.
# An uncleared main log could hold an old PASS, and an uncleared event log an old process's start,
# so the run stops if every attempt fails.
cleared=
for _ in 1 2 3 4 5; do
    if run_adb 10 logcat -b main -b events -c; then
        cleared=1
        break
    fi
    sleep 1
done
if [[ -z $cleared ]]; then
    echo 'Could not clear the main and event logs before launch.' >&2
    exit 1
fi

# The activity finishes from OnCreate, so waiting for its window with -W can hang.
# A rejected launch can exit 0 and print an error to stderr.
if ! launch=$(run_adb 10 shell am start -n "$package/$activity" 2>&1) ||
    grep -q '^Error' <<< "$launch"; then
    printf '%s\n' "$launch" >&2
    echo "The activity $package/$activity did not start." >&2
    exit 1
fi
printf '%s\n' "$launch"

report_logs() {
    # The runtime's own message is in the main log, the signal in the crash log.
    run_adb 3 logcat -b main -d >&2 || true
    run_adb 3 logcat -b crash -d >&2 || true
}

# The runner's own tests shorten the wait.
timeout=${SMOKE_TIMEOUT_SECONDS:-60}
deadline=$((SECONDS + timeout))

poll_adb() {
    local remaining=$((deadline - SECONDS))
    (( remaining > 0 )) || return 1
    # Leave time for another attempt when the transport stalls briefly.
    run_adb "$((remaining < 5 ? remaining : 5))" "$@"
}

saw_process=
while (( SECONDS < deadline )); do
    # The activity manager logs am_proc_bound with the process's ID when the process attaches. On Android 9 that is
    # before the process takes the package's name, so pidof cannot be asked about it yet; its /proc entry can.
    # A process that dies before any sample names it is then still seen. Only an entry whose process name is
    # exactly the package counts, not one of the package's other processes such as "$package:remote".
    pids=
    if bound=$(poll_adb logcat -b events -d -v raw -s am_proc_bound:I); then
        pids=$(awk -F '[][,]' -v name="$package" 'NF == 5 && $4 == name && $3 ~ /^[0-9]+$/ { print $3 }' <<< "$bound")
    fi
    # Check the process before reading the log, so a result logged just before it exits still counts.
    # The device prints "gone" only when a process is missing; a failed adb call is not taken as an exit.
    if [[ -n $pids ]]; then
        saw_process=1
        # Any bound process that ended means the app died, even if it was started again. An ID the system reused
        # for another process reads as alive, which can only delay a failure to the deadline.
        process=$(poll_adb shell "for pid in $(echo $pids); do [ -d /proc/\$pid ] || echo gone; done; echo checked") ||
            process=
        if [[ $process == *gone* ]]; then
            process=gone
        fi
    else
        process=$(poll_adb shell "pidof $package || echo gone") || process=
        if [[ -n $process && $process != gone ]]; then
            saw_process=1
        fi
    fi
    # A failed poll is retried until the deadline instead of ending the script.
    if ! messages=$(poll_adb logcat -b main -d -v raw -s "$tag:I"); then
        (( SECONDS < deadline )) || break
        sleep 1
        continue
    fi
    (( SECONDS < deadline )) || break
    if grep -q '^FAIL' <<< "$messages"; then
        echo "$messages" >&2
        exit 1
    fi
    if grep -qFx -e "$pass_line" <<< "$messages"; then
        echo "$package passed."
        exit 0
    fi
    # Android 9 starts the app process asynchronously, so "gone" before the process is first seen
    # can mean a slow start. Only a process that was seen, by pidof or by its am_proc_bound entry,
    # and then disappears ends the run early.
    if [[ $process == gone && -n $saw_process ]]; then
        # A fatal bridge error can end the process before either entry appears.
        echo "The process of $package exited without logging $pass_line or FAIL." >&2
        report_logs
        exit 1
    fi
    sleep 1
done

echo "$package did not log $pass_line within $timeout seconds." >&2
report_logs
exit 1
