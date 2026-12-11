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

# Time kept back from the optional reads below for the main log read that ends each poll.
main_read_reserve=2

poll_adb() {
    local remaining=$((deadline - SECONDS))
    (( remaining > 0 )) || return 1
    # Leave time for another attempt when the transport stalls briefly.
    run_adb "$((remaining < 5 ? remaining : 5))" "$@"
}

# An optional read: it may not use the time the main log read needs, and is skipped once only that time is left.
poll_optional() {
    local remaining=$((deadline - SECONDS - main_read_reserve))
    (( remaining > 0 )) || return 1
    run_adb "$((remaining < 5 ? remaining : 5))" "$@"
}

report_result() {
    if grep -q '^FAIL' <<< "$1"; then
        echo "$1" >&2
        exit 1
    fi
    if grep -qFx -e "$pass_line" <<< "$1"; then
        echo "$package passed."
        exit 0
    fi
}

# Each poll makes up to three adb calls, each of which answers, fails or stalls until its bound:
#   1. The event log read (optional). Its am_proc_bound entries give the IDs of the package's process. On Android 9
#      the entry comes before the process takes the package's name, so pidof cannot name it yet.
#   2. The liveness check (optional): the /proc entry of each known ID, or, while no ID is known, pidof.
#   3. The main log read, after the liveness check, so a result logged just before an exit is in it.
# State kept between polls: the known IDs, which only grow; whether pidof has named the process; the deadline.
# Rules:
#   - A PASS or FAIL in the main log decides the run, also from one last read after the deadline.
#   - Only a call that answered gives evidence. The process has exited when a known ID has no /proc entry, or,
#     while no ID is known, when pidof answers "gone" after it has named the process. A failed or stalled call says
#     nothing; a failed event read keeps the known IDs, so pidof is never consulted once an ID is known.
#   - The optional calls leave main_read_reserve seconds for the main log read.
#   - An exit is reported only after a main log read that followed the evidence answered without a result.
pids=()
saw_process=
while (( SECONDS < deadline )); do
    # Only an entry whose process name is exactly the package counts, not another process such as "$package:remote".
    if bound=$(poll_optional logcat -b events -d -v raw -s am_proc_bound:I); then
        for pid in $(awk -F '[][,]' -v name="$package" 'NF == 5 && $4 == name && $3 ~ /^[0-9]+$/ { print $3 }' <<< "$bound"); do
            [[ " ${pids[*]-} " == *" $pid "* ]] || pids+=("$pid")
        done
    fi
    exited=
    if (( ${#pids[@]} )); then
        # Any bound process that ended means the app died, even if it was started again. An ID the system reused
        # for another process reads as alive, which can only delay a failure to the deadline.
        if process=$(poll_optional shell "for pid in ${pids[*]}; do [ -d /proc/\$pid ] || echo gone; done; echo checked") &&
            [[ $process == *checked* && $process == *gone* ]]; then
            exited=1
        fi
    elif process=$(poll_optional shell "pidof $package || echo gone"); then
        # Android 9 starts the app process asynchronously, so "gone" before pidof first names it can mean a slow start.
        if [[ $process == gone ]]; then
            [[ -z $saw_process ]] || exited=1
        elif [[ -n $process ]]; then
            saw_process=1
        fi
    fi
    # A failed read is retried until the deadline instead of ending the script.
    if messages=$(poll_adb logcat -b main -d -v raw -s "$tag:I"); then
        report_result "$messages"
        if [[ -n $exited ]]; then
            # A fatal bridge error can end the process before either entry appears.
            echo "The process of $package exited without logging $pass_line or FAIL." >&2
            report_logs
            exit 1
        fi
    fi
    (( SECONDS < deadline )) || break
    sleep 1
done

# A result logged just before the deadline still counts.
if messages=$(run_adb 3 logcat -b main -d -v raw -s "$tag:I"); then
    report_result "$messages"
fi
echo "$package did not log $pass_line within $timeout seconds." >&2
report_logs
exit 1
