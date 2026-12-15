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
# Arguments after the pass line are added to the am start command, as words of the device shell, such as an extra
# that selects a mode. With --ends-the-process first, the pass line is one the app's runtime logs, under any tag, as
# the app ends the process on purpose, such as a fail-fast message: the run passes only once the process has exited
# with that line in the main log, and fails if the app logs anything under its own tag.
usage='Usage: run-smoke.sh [--ends-the-process] APK [PACKAGE ACTIVITY LOG_TAG PASS_LINE [AM_START_ARGUMENT...]]'
ends_the_process=
if [[ ${1-} == --ends-the-process ]]; then
    ends_the_process=1
    shift
fi
if (( $# == 1 )) && [[ -z $ends_the_process ]]; then
    set -- "$1" com.adamessenmacher.oahu.jnismoke .ProbeActivity OahuJniSmoke PASS
fi
# An empty argument would name no app or tag. An empty pass line, or one with a line break, which grep reads as
# several patterns, could match an empty log read and pass a run in which the app logged nothing.
if (( $# < 5 )) || [[ -z $1 || -z $2 || -z $3 || -z $4 || -z $5 || $5 == *$'\n'* ]]; then
    echo "$usage" >&2
    exit 2
fi
apk=$1 package=$2 activity=$3 tag=$4 pass_line=$5
shift 5
run_adb 120 install -r "$apk"
run_adb 10 shell am force-stop "$package"

# An awk function: whether an activity manager entry's message names the package, as one of its fields: the package,
# which is also its main process's name, one of its processes whose name starts with a colon, such as "$package:remote",
# or one of its components, such as "$package/.Main". Another app whose name only starts with the package's, such as
# "$package.other", is not named, and nor is a process the app gives a global name of its own, such as
# "com.example.worker". Such a process's start is still named, as am_proc_start ends with the component it hosts, such
# as "$package/.Worker", but its end is not: am_kill, am_proc_died and am_crash give only the process's name. So the
# report can show such a process starting and never ending. The smoke app and the probe declare no such process.
names_package_awk='
    function names_package(message,    fields, count, i) {
        count = split(message, fields, /[][,]/)
        for (i = 1; i <= count; i++) {
            if (fields[i] == ENVIRON["SMOKE_PACKAGE"] || index(fields[i], ENVIRON["SMOKE_PACKAGE"] ":") == 1 ||
                index(fields[i], ENVIRON["SMOKE_PACKAGE"] "/") == 1) return 1
        }
        return 0
    }'

# The script reads no entry logged before a starting point it sets just before the launch: a marker line with a random
# ID, which it writes to the main log. The device's logger stamps every entry, the marker included, with one clock, so
# the marker's own time bounds each read of the main, event and crash logs, and entries of an earlier run of the app
# are left out without clearing the logs, which on API 28 can answer success and leave the entries. The clock can step
# back just after boot, which would stamp the marker before an earlier run's entries, so the point counts only once a
# read from it finds none of what an earlier run of this app leaves: an entry under its tag, an activity manager entry
# that names its package, such as a process start or kill, or, with --ends-the-process, the pass line under any tag.
# A new point is set after a second, up to ten times, as after a failed write or read, and the run stops if none counts.
# The values reach awk through the environment, as awk -v would rewrite backslash escapes in them.
mark_tag=OahuSmokeStart
log_is_clear() {
    # Each line is "P/tag: message", the tag padded with spaces. Status 0 only for a scan that read every line and
    # found nothing stale: 1 for a stale entry, and awk's own status for an error.
    SMOKE_TAG=$tag SMOKE_PASS_LINE=$pass_line SMOKE_ANY_TAG=$ends_the_process SMOKE_PACKAGE=$package awk "$names_package_awk"'
        {
            at = index($0, ": ")
            if (at == 0) next
            entry_tag = substr($0, 3, at - 3)
            sub(/ +$/, "", entry_tag)
            message = substr($0, at + 2)
            if (entry_tag == ENVIRON["SMOKE_TAG"]) stale = 1
            if (ENVIRON["SMOKE_ANY_TAG"] != "" && message == ENVIRON["SMOKE_PASS_LINE"]) stale = 1
            if (entry_tag ~ /^am_/ && names_package(message)) stale = 1
        }
        END { exit stale ? 1 : 0 }'
}
# The marker's time, as "seconds.milliseconds" since the epoch, which logcat -t reads as a time and not as a count.
mark_time() {
    SMOKE_MARK=$mark SMOKE_MARK_TAG=$mark_tag awk '
        $5 == ENVIRON["SMOKE_MARK_TAG"] ":" && $6 == ENVIRON["SMOKE_MARK"] && NF == 6 && $1 ~ /^[0-9]+\.[0-9][0-9][0-9]$/ {
            print $1
            exit
        }'
}
since=
for attempt in 1 2 3 4 5 6 7 8 9 10; do
    mark=$(od -An -N8 -tx1 /dev/urandom | tr -d ' \n')-$attempt
    if run_adb 10 shell log -t "$mark_tag" "$mark" &&
        marks=$(run_adb 10 logcat -b main -d -v epoch -s "$mark_tag:I") && since=$(mark_time <<< "$marks") &&
        [[ -n $since ]] && entries=$(run_adb 10 logcat -b main -b events -b crash -d -v tag -t "$since") &&
        log_is_clear <<< "$entries"; then
        break
    fi
    since=
    sleep 1
done
if [[ -z $since ]]; then
    echo 'Could not set a starting point in the logs before launch.' >&2
    exit 1
fi

# The activity finishes from OnCreate, so waiting for its window with -W can hang.
# A rejected launch can exit 0 and print an error to stderr.
if ! launch=$(run_adb 10 shell am start -n "$package/$activity" "$@" 2>&1) ||
    grep -q '^Error' <<< "$launch"; then
    printf '%s\n' "$launch" >&2
    echo "The activity $package/$activity did not start." >&2
    exit 1
fi
printf '%s\n' "$launch"

# The activity manager's event-log entries that name the package, in the order logged, with their times: among them
# each process's start (am_proc_start, am_proc_bound), its end and the reason (am_kill, am_proc_died, am_crash, am_anr)
# and each relaunch of the activity (am_restart_activity). The app's own lifecycle callbacks, am_on_*, are left out.
# The arguments are the command that makes the adb call with its time bound. The read starts at the starting point, so
# the entries are this run's.
app_events() {
    local entries
    entries=$("$@" logcat -b events -d -v time -t "$since") || return
    # Each line is "MM-DD HH:MM:SS.mmm P/tag( PID): message", a tag shorter than eight characters padded with spaces.
    SMOKE_PACKAGE=$package awk "$names_package_awk"'
        {
            at = index($0, "): ")
            if (at == 0) next
            header = substr($0, 1, at)
            slash = index(header, "/")
            paren = index(header, "(")
            if (slash == 0 || paren < slash) next
            # Only the start of the tag is matched, so the padding of a short tag, as "am_kill (", needs no trimming.
            entry_tag = substr(header, slash + 1, paren - slash - 1)
            if (entry_tag ~ /^am_/ && entry_tag !~ /^am_on_/ && names_package(substr($0, at + 3)))
                print
        }' <<< "$entries"
}

report_logs() {
    # The runtime's own message is in the main log, the signal in the crash log, and why the system ended or started a
    # process in the activity manager's events. A failed read prints nothing more, and the run still fails as reported.
    run_adb 3 logcat -b main -d -t "$since" >&2 || true
    run_adb 3 logcat -b crash -d -t "$since" >&2 || true
    local events
    if events=$(app_events run_adb 3); then
        if [[ -n $events ]]; then
            echo "The activity manager's events for $package since the launch, at most the last 30:" >&2
            tail -n 30 <<< "$events" >&2
        else
            echo "The activity manager logged no events for $package since the launch." >&2
        fi
    fi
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

# A read of the main log from the starting point, which holds the marker unless the log has since wrapped and dropped
# it, and entries of this run with it. Prints the lines other than the marker. Status 1 for a failed read, and 2 for a
# read that no longer holds the marker, which ends the run as a failure, whatever the rest of the read holds.
main_log() {
    local read
    read=$(poll_adb logcat -b main -d -v raw -t "$since" "$@") || return 1
    if ! grep -qFx -e "$mark" <<< "$read"; then
        echo "The main log no longer holds the marker set before the launch, so it has wrapped and lost entries of this run." >&2
        return 2
    fi
    grep -vFx -e "$mark" <<< "$read" || true
}

report_result() {
    if grep -q '^FAIL' <<< "$1"; then
        echo "$1" >&2
        exit 1
    fi
    if [[ -n $ends_the_process ]]; then
        # The app ends before it reports, so any line under its tag means it went on.
        if [[ -n $1 ]]; then
            echo "$1" >&2
            echo "$package logged under $tag instead of ending the process." >&2
            exit 1
        fi
        return 0
    fi
    if grep -qFx -e "$pass_line" <<< "$1"; then
        echo "$package passed."
        exit 0
    fi
}

# Each poll makes up to three adb calls, each of which answers, fails or stalls until its bound:
#   1. The event log read (optional), the one a failure report prints. Its am_proc_bound entries give the IDs of the
#      package's process. On Android 9 the entry comes before the process takes the package's name, so pidof cannot
#      name it yet.
#   2. The liveness check (optional): the /proc entry of each known ID, or, while no ID is known, pidof.
#   3. The main log read, after the liveness check, so a result logged just before an exit is in it.
# State kept between polls: the known IDs, which only grow; whether pidof has named the process; the deadline.
# Rules:
#   - A PASS or FAIL in the main log decides the run when a read that started before the deadline returns it.
#     A line first logged after the deadline does not count.
#   - Only a call that answered gives evidence. The process has exited when a known ID has no /proc entry, or,
#     while no ID is known, when pidof answers "gone" after it has named the process. A failed or stalled call says
#     nothing; a failed event read keeps the known IDs, so pidof is never consulted once an ID is known.
#   - The optional calls leave main_read_reserve seconds for the main log read.
#   - An exit is reported only after a main log read that followed the evidence answered without a result.
pids=()
saw_process=
while (( SECONDS < deadline )); do
    # Only an entry whose process name is exactly the package counts, not another process such as "$package:remote".
    if bound=$(app_events poll_optional); then
        for pid in $(SMOKE_PACKAGE=$package awk -F '[][,]' 'index($1, "/am_proc_bound(") && NF == 5 && $4 == ENVIRON["SMOKE_PACKAGE"] && $3 ~ /^[0-9]+$/ { print $3 }' <<< "$bound"); do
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
    status=0
    messages=$(main_log -s "$tag:I" "$mark_tag:I") || status=$?
    if (( status == 2 )); then
        report_logs
        exit 1
    fi
    if (( status == 0 )); then
        report_result "$messages"
        if [[ -n $exited && -n $ends_the_process ]]; then
            # The runtime logs its line before the process ends, so it is in a read that follows the evidence. A
            # failed read is retried in the next poll, which finds the process gone again.
            status=0
            all=$(main_log) || status=$?
            if (( status == 2 )); then
                report_logs
                exit 1
            fi
            if (( status == 0 )); then
                if grep -qFx -e "$pass_line" <<< "$all"; then
                    echo "$package ended the process with the expected line."
                    exit 0
                fi
                echo "The process of $package exited without logging $pass_line." >&2
                report_logs
                exit 1
            fi
        elif [[ -n $exited ]]; then
            # A fatal bridge error can end the process before either entry appears.
            echo "The process of $package exited without logging $pass_line or FAIL." >&2
            report_logs
            exit 1
        fi
    fi
    (( SECONDS < deadline )) || break
    sleep 1
done

if [[ -n $ends_the_process ]]; then
    echo "$package did not end the process with $pass_line within $timeout seconds." >&2
else
    echo "$package did not log $pass_line within $timeout seconds." >&2
fi
report_logs
exit 1
