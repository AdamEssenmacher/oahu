#!/usr/bin/env bash
set -euo pipefail

runner="$(dirname "$0")/run-smoke.sh"
test_dir=$(mktemp -d)
trap 'rm -rf "$test_dir"' EXIT
export PATH="$test_dir:$PATH"
export POLL_COUNT_FILE="$test_dir/polls"
export MARK_COUNT_FILE="$test_dir/marks"
export MARK_FILE="$test_dir/mark"
export STARTED_FILE="$test_dir/started"
export LAUNCH_FILE="$test_dir/launched"
export REPORTED_FILE="$test_dir/reported"

# The runner's scan of the log from its starting point fails, as awk does on an error, in the scan_error cases. Every other awk call
# runs the real awk.
REAL_AWK=$(command -v awk)
export REAL_AWK
cat > "$test_dir/awk" <<'AWK'
#!/usr/bin/env bash
if [[ $* == *entry_tag* ]]; then
    read -r marks < "$MARK_COUNT_FILE"
    case "$SMOKE_CASE:$marks" in
        scan_error:*|scan_error_once:1)
            cat > /dev/null
            echo 'awk: simulated error' >&2
            exit 2
            ;;
    esac
fi
exec "$REAL_AWK" "$@"
AWK
chmod +x "$test_dir/awk"

cat > "$test_dir/adb" <<'ADB'
#!/usr/bin/env bash
set -euo pipefail

read -r polls < "$POLL_COUNT_FILE"
read -r started < "$STARTED_FILE"
read -r marks < "$MARK_COUNT_FILE"
# The runner's marker, which sets its starting point in the logs. The device stamps the n-th marker 1500.00n.
if [[ $* == 'shell log -t OahuSmokeStart '* && $# == 5 ]]; then
    echo "$((marks + 1))" > "$MARK_COUNT_FILE"
    case "$SMOKE_CASE:$marks" in
        busy_log:0|busy_log:1)
            echo 'log: failed to write' >&2
            exit 1
            ;;
    esac
    printf '%s\n' "$5" > "$MARK_FILE"
    exit 0
fi
read -r mark < "$MARK_FILE" || mark=
# A read from a time, as logcat -t gives it, which must be "seconds.milliseconds": a bare number would be a count.
since=
rest=()
while (( $# )); do
    if [[ $1 == -t ]]; then
        if ! [[ ${2-} =~ ^[0-9]+\.[0-9]{3}$ ]]; then
            echo "Not a time for logcat -t: ${2-}" >&2
            exit 2
        fi
        since=$2
        shift 2
    else
        rest+=("$1")
        shift
    fi
done
set -- ${rest[@]+"${rest[@]}"}
# Whether an entry stamped at the given time is in the read. Every read holds an earlier run of the app, stamped 1000,
# before the runner's starting point, and this run, stamped 2000, after it, so a read from no time, or from a time
# before the marker, finds the earlier run's entries, and a case that sees them fails.
in_read() { [[ -z $since ]] || "$REAL_AWK" -v since="$since" -v at="$1" 'BEGIN { exit !(since + 0 <= at + 0) }'; }
# Only the app the runner was asked for answers, so a call that names another fails the case.
case "$*" in
    "install -r $EXPECT_APK"|"shell am force-stop $EXPECT_PACKAGE")
        ;;
    # The marker read, which gives the runner the marker's time. An earlier run's marker is also in it.
    'logcat -b main -d -v epoch -s OahuSmokeStart:I')
        echo '         1000.000  2515  2515 I OahuSmokeStart: 0123456789abcdef-1'
        [[ $SMOKE_CASE == mark_not_read ]] || printf '         1500.%03d  2516  2516 I OahuSmokeStart: %s\n' "$marks" "$mark"
        ;;
    # The read that checks the starting point. In these cases the first point is stamped before one kind of entry an
    # earlier run left, as after the clock stepped back, and in stale_log and scan_error every point is. Each such
    # case launches only after a second point, below, so a runner that misses the entry fails it.
    'logcat -b main -b events -b crash -d -v tag')
        if in_read 1000; then
            echo "I/$EXPECT_TAG: PASS"
            echo "I/am_proc_bound: [0,77,$EXPECT_PACKAGE]"
        fi
        echo "I/OahuSmokeStart: $mark"
        case "$SMOKE_CASE:$marks" in
            # An entry under the app's tag.
            stale_first_clear:1|ends_other_line:1|stale_log:*|scan_error:*) echo "I/$EXPECT_TAG: PASS" ;;
            # The runtime's line, under another tag.
            ends_expected:1|ends_backslash:1) echo "E/DOTNET  : $EXPECT_END_LINE" ;;
            # A process start for the package.
            registration:1|ends_bound:1) echo "I/am_proc_bound: [0,99,$EXPECT_PACKAGE]" ;;
            # Another activity manager entry that names the package, its tag padded as logcat pads a short one.
            stale_kill:1) echo "I/am_kill : [0,77,$EXPECT_PACKAGE,0,stop $EXPECT_PACKAGE]" ;;
            # An entry that names the package only as a component of it.
            stale_component:1) echo "I/am_restart_activity: [0,77,44,$EXPECT_PACKAGE/.Main]" ;;
        esac
        # Entries an earlier run of this app does not leave.
        echo "I/am_proc_bound: [0,98,$EXPECT_PACKAGE.other]"
        [[ $SMOKE_CASE == ends_* ]] || echo 'I/ActivityManager: PASS'
        ;;
    "shell am start -n $EXPECT_PACKAGE/$EXPECT_ACTIVITY${EXPECT_START_ARGS:+ $EXPECT_START_ARGS}")
        perl -MTime::HiRes=time -e 'printf "%d\n", time * 1000' > "$LAUNCH_FILE"
        case "$SMOKE_CASE:$marks" in
            stale_first_clear:1|ends_other_line:1|ends_expected:1|ends_backslash:1|registration:1|ends_bound:1|scan_error_once:1|stale_kill:1|stale_component:1)
                echo 'Error: launched from a starting point stamped before the earlier run'"'"'s entry.' >&2
                exit 0
                ;;
        esac
        case "$SMOKE_CASE" in
            missing_activity)
                echo 'Starting: Intent'
                echo 'Error: Activity class does not exist.' >&2
                ;;
            failed_launch)
                echo 'adb: device offline' >&2
                exit 1
                ;;
        esac
        ;;
    # The event log, which the runner reads in each poll and once more for a failure report.
    "logcat -b events -d -v time")
        if [[ -e $REPORTED_FILE ]]; then
            case "$SMOKE_CASE" in
                # The report's read fails or stalls after the polls' reads answered.
                events_report_fails)
                    echo 'adb: device offline' >&2
                    exit 1
                    ;;
                events_report_stalls) exec sleep 20 ;;
            esac
        fi
        # Entries the report leaves out: another app's, one of an app whose name starts with the package's, the app's own
        # lifecycle callbacks, a tag outside the activity manager's that names the package, and a line that is not an
        # entry. logcat pads a tag shorter than eight characters with spaces, as in "am_kill (".
        echo '--------- beginning of events'
        if in_read 1000; then
            echo "12-12 09:00:00.000 I/am_proc_bound(  600): [0,77,$EXPECT_PACKAGE]"
            echo "12-12 09:00:00.100 I/am_kill (  600): [0,77,$EXPECT_PACKAGE,0,earlier run]"
        fi
        echo '12-12 10:00:00.100 I/am_kill (  600): [0,999,com.example.other,900,empty #17]'
        echo "12-12 10:00:00.150 I/am_proc_start(  600): [0,1301,10074,$EXPECT_PACKAGE.other,activity,$EXPECT_PACKAGE.other/.Main]"
        echo "12-12 10:00:00.200 I/am_on_resume_called( 1234): [0,$EXPECT_PACKAGE.ProbeActivity,RESUME_ACTIVITY]"
        echo "12-12 10:00:00.300 I/sysui_action(  700): [$EXPECT_PACKAGE]"
        if [[ $SMOKE_CASE != no_events ]]; then
            echo "12-12 10:00:00.400 I/am_proc_start(  600): [0,1234,10073,$EXPECT_PACKAGE,activity,$EXPECT_PACKAGE/.Main]"
            echo "12-12 10:00:00.500 I/am_kill (  600): [0,1234,$EXPECT_PACKAGE,0,simulated reason]"
            echo "12-12 10:00:00.520 I/am_restart_activity(  600): [0,123,45,$EXPECT_PACKAGE/.Main]"
            echo "12-12 10:00:00.550 I/am_anr  (  600): [0,1235,$EXPECT_PACKAGE:remote,0,simulated anr]"
        fi
        # More entries than the report prints.
        if [[ $SMOKE_CASE == many_events ]]; then
            for extra in $(seq 1 32); do
                echo "12-12 10:00:01.$((100 + extra)) I/am_kill (  600): [0,$((2000 + extra)),$EXPECT_PACKAGE,0,extra $extra]"
            done
        fi
        # The process starts, as the runner's poll finds them.
        bound() { echo "12-12 10:00:00.600 I/am_proc_bound(  600): $1"; }
        case "$SMOKE_CASE:$polls:$started" in
            # A failed read says nothing, and the IDs found earlier still count.
            bound_read_fails:2:*|events_unavailable:*)
                echo 'adb: device offline' >&2
                exit 1
                ;;
            # A stalled read near the deadline must leave time to read the main log.
            stalled_event_read:1:*) exec sleep 20 ;;
            # The process attached and died between two pidof samples.
            early_crash:[1-9]:*|crash_after_bound:*|bound_slow_start:*:1|liveness_fails:*|liveness_stalls:*|bound_exit_after_pass:*|ends_bound:*|events_report_fails:*|events_report_stalls:*)
                bound "[0,1234,$EXPECT_PACKAGE]"
                ;;
            # Android 9 logs the entry before the process takes the package's name.
            pre_initialized:*|bound_read_fails:[1-9]:*) bound "[0,4321,$EXPECT_PACKAGE]" ;;
            # Another app's process, whose name only starts with this one's.
            other_process:*) bound "[0,1234,$EXPECT_PACKAGE.other]" ;;
            # Another process of the same app, which is not the one launched.
            remote_process:*) bound "[0,1234,$EXPECT_PACKAGE:remote]" ;;
            # The entry's tag is not am_proc_bound, so it names no process start.
            other_tag:*) echo "12-12 10:00:00.600 I/am_proc_died(  600): [0,1234,$EXPECT_PACKAGE]" ;;
        esac
        ;;
    # The device prints "gone" for each listed process that has no /proc entry.
    'shell for pid in 1234; do [ -d /proc/$pid ] || echo gone; done; echo checked')
        case "$SMOKE_CASE:$polls" in
            # The other processes have ended, which says nothing about the launched one.
            early_crash:*|crash_after_bound:1|other_process:*|remote_process:*|bound_exit_after_pass:*|ends_bound:*|events_report_fails:*|events_report_stalls:*|other_tag:*) echo gone ;;
            liveness_fails:1)
                echo 'adb: device offline' >&2
                exit 1
                ;;
            # Output cut off by the bound is not an answer.
            liveness_stalls:0)
                echo gone
                exec sleep 20
                ;;
        esac
        echo checked
        ;;
    'shell for pid in 4321; do [ -d /proc/$pid ] || echo gone; done; echo checked')
        echo checked
        ;;
    "shell pidof $EXPECT_PACKAGE || echo gone")
        if [[ $SMOKE_CASE == bound_slow_start ]]; then
            # The process starts just after this sample, before the next event read.
            if [[ $started == 1 ]]; then
                echo 1234
            else
                echo gone
                if (( polls == 2 )); then
                    echo 1 > "$STARTED_FILE"
                fi
            fi
            exit 0
        fi
        case "$SMOKE_CASE:$polls" in
            # A failed call says nothing about the process.
            failed_process_check:1)
                echo 'adb: device offline' >&2
                exit 1
                ;;
            pidof_stalls:0) exec sleep 20 ;;
            # Named at the first sample, gone at the next.
            # pidof always names the process in ends_bound, so only the event and /proc path can see it end.
            ends_expected:0|ends_lost_marker:0|ends_backslash:0|ends_other_line:0|ends_reports:*|ends_never:*|ends_bound:*) echo 1234 ;;
            ends_expected:*|ends_lost_marker:*|ends_backslash:*|ends_other_line:*|ends_never_started:*) echo gone ;;
            delayed_start:0|slow_start:[0-6]|late_result:1|late_result:2|crash:1|crash_after_bound:1|registration_crash:1|stalled_diagnostics:1|never_started:*|early_crash:*|other_process:*|remote_process:*|pre_initialized:*|bound_read_fails:*|events_unavailable:1|liveness_fails:*|liveness_stalls:*) echo gone ;;
            *) echo 1234 ;;
        esac
        ;;
    "logcat -b main -d -v raw -s $EXPECT_TAG:I OahuSmokeStart:I")
        echo "$((polls + 1))" > "$POLL_COUNT_FILE"
        # The earlier run's result, and the marker, unless the log has wrapped and dropped it.
        if in_read 1000; then
            if [[ $SMOKE_CASE == uncleared_log ]]; then echo 'FAIL from an earlier run'; else echo PASS; fi
        fi
        [[ $SMOKE_CASE == lost_marker ]] || printf '%s\n' "$mark"
        case "$SMOKE_CASE:$polls" in
            delayed_start:1|uncleared_log:1|lost_marker:*|slow_start:7|bound_slow_start:4|pre_initialized:3|bound_read_fails:3|liveness_fails:2|liveness_stalls:1|pidof_stalls:1|bound_exit_after_pass:0|failed_process_check:2|late_result:2|stalled_poll:1|busy_log:0|stale_first_clear:0|scan_error_once:0|stale_kill:0|stale_component:0) echo PASS ;;
            # An old PASS after a starting point whose scan failed.
            scan_error:*) echo PASS ;;
            # Only an entry that is exactly PASS counts.
            no_result:*) echo PASSED ;;
            late_result:1) exit 1 ;;
            stalled_poll:0) exec sleep 20 ;;
            # PASS from the first poll on.
            stalled_event_read:[1-9]) echo PASS ;;
            # PASS is first logged five seconds after launch, two seconds past the deadline, and a read waits for it.
            # A read the runner bounds by the deadline ends first; a read started after the deadline would get it.
            result_after_deadline:*)
                read -r launched < "$LAUNCH_FILE"
                perl -MTime::HiRes=time,sleep -e 'my $wait = $ARGV[0] / 1000 + 5 - time; sleep $wait if $wait > 0' "$launched"
                echo PASS
                ;;
            missing_activity:0) echo 'FAIL log polling started after a rejected launch' ;;
            failed_probe:0|registration_failed:0) echo 'FAIL example failure' ;;
            registration:1) echo 'PASS registered ItemViewModel' ;;
            # The other app's success line is not this one's.
            registration_default_pass:*) echo PASS ;;
            # A success line that starts with a dash is text, not a grep option.
            dash_pass:*) echo '--PASS' ;;
            # The app went on to its checks instead of ending.
            ends_reports:*) echo PASS ;;
        esac
        ;;
    # The whole main log, read only to find the line the runtime logs as the process ends.
    'logcat -b main -d -v raw')
        if in_read 1000 && [[ -n $EXPECT_END_LINE ]]; then
            echo "$EXPECT_END_LINE"
        fi
        [[ $SMOKE_CASE == ends_lost_marker ]] || printf '%s\n' "$mark"
        echo 'Process terminated.'
        if [[ $SMOKE_CASE == ends_expected || $SMOKE_CASE == ends_lost_marker || $SMOKE_CASE == ends_backslash || $SMOKE_CASE == ends_bound ]]; then
            echo "$EXPECT_END_LINE"
            echo '   at System.Environment.FailFast(System.String)'
        fi
        ;;
    'logcat -b main -d')
        if in_read 1000; then echo 'earlier run diagnostics'; fi
        echo 'main diagnostics'
        if [[ $SMOKE_CASE == stalled_diagnostics ]]; then
            exec sleep 20
        fi
        ;;
    'logcat -b crash -d')
        touch "$REPORTED_FILE"
        if in_read 1000; then echo 'earlier run crash'; fi
        echo 'crash diagnostics'
        ;;
    *)
        echo "Unexpected adb arguments: $*" >&2
        exit 2
        ;;
esac
ADB
chmod +x "$test_dir/adb"

smoke_app=(com.adamessenmacher.oahu.jnismoke .ProbeActivity OahuJniSmoke)
registration_app=(com.adamessenmacher.oahu.registrationprobe .Main OahuRegistration 'PASS registered ItemViewModel')
# The arguments after the APK, which select another app. None run the smoke app.
runner_args=()
# The runner's option before the APK, and the arguments it must add to am start.
runner_option=()
start_args=''

check() {
    local scenario=$1 expected_status=$2 output status=0 apk=smoke.apk app=("${smoke_app[@]}") events_error=
    shift 2
    if (( ${#runner_args[@]} )); then
        apk=app.apk
        app=("${runner_args[@]}")
    fi
    echo 0 > "$POLL_COUNT_FILE"
    echo 0 > "$MARK_COUNT_FILE"
    : > "$MARK_FILE"
    echo 0 > "$STARTED_FILE"
    rm -f "$REPORTED_FILE"
    # Bound the test itself in case the runner stops enforcing an adb timeout.
    output=$(SMOKE_CASE="$scenario" EXPECT_APK="$apk" EXPECT_PACKAGE="${app[0]}" EXPECT_ACTIVITY="${app[1]}" \
        EXPECT_TAG="${app[2]-}" EXPECT_END_LINE="${app[3]-}" EXPECT_START_ARGS="$start_args" \
        perl -e 'alarm 15; exec @ARGV or die $!' bash "$runner" ${runner_option[@]+"${runner_option[@]}"} "$apk" \
        ${runner_args[@]+"${runner_args[@]}"} 2>&1) ||
        status=$?
    if [[ $status != "$expected_status" ]]; then
        printf '%s returned %s (expected %s)\n%s\n' "$scenario" "$status" "$expected_status" "$output" >&2
        exit 1
    fi
    # A failure report, which prints the crash log, ends with the activity manager's events for the package and only
    # those, unless the case makes their read fail or find none. No other outcome prints them.
    if [[ $output == *'crash diagnostics'* ]]; then
        case "$scenario" in
            # A failed read prints nothing about the events.
            events_unavailable|events_report_fails|events_report_stalls)
                [[ $output != *'activity manager'* ]] || events_error='printed events from a read that failed'
                ;;
            no_events)
                [[ $output != *'at most the last 30'* ]] || events_error='printed a heading for no events'
                ;;
            # 36 entries name the package: the report prints the last 30, extra 3 to extra 32.
            many_events)
                [[ $output == *"at most the last 30:"$'\n'"12-12 10:00:01.103 I/am_kill (  600): [0,2003,${app[0]},0,extra 3]"$'\n'* &&
                    $output == *"[0,2032,${app[0]},0,extra 32]"* && $output != *'extra 2]'* && $output != *'simulated anr'* ]] ||
                    events_error='did not print exactly the last 30 events'
                ;;
            *)
                [[ $output == *"The activity manager's events for ${app[0]} since the launch, at most the last 30:"$'\n'"12-12 10:00:00.400 I/am_proc_start(  600): [0,1234,10073,${app[0]},activity,${app[0]}/.Main]"$'\n'"12-12 10:00:00.500 I/am_kill (  600): [0,1234,${app[0]},0,simulated reason]"$'\n'"12-12 10:00:00.520 I/am_restart_activity(  600): [0,123,45,${app[0]}/.Main]"$'\n'"12-12 10:00:00.550 I/am_anr  (  600): [0,1235,${app[0]}:remote,0,simulated anr]"* ]] ||
                    events_error="did not print the activity manager's events for the package"
                ;;
        esac
        [[ $output != *'com.example.other'* && $output != *"${app[0]}.other"* && $output != *am_on_resume_called* && $output != *sysui_action* && $output != *'beginning of events'* ]] ||
            events_error='printed an event the report leaves out'
    elif [[ $output == *'activity manager'* ]]; then
        events_error='printed the activity manager events without a failure report'
    fi
    # An earlier run's entry, from before the starting point, is never in the output.
    [[ $output != *'earlier run'* && $output != *'[0,77,'* ]] || events_error='printed an entry from before the starting point'
    if [[ -n $events_error ]]; then
        printf '%s %s\n%s\n' "$scenario" "$events_error" "$output" >&2
        exit 1
    fi
    local expected
    for expected in "$@"; do
        if [[ $output != *"$expected"* ]]; then
            printf '%s did not report %s\n%s\n' "$scenario" "$expected" "$output" >&2
            exit 1
        fi
    done
    printf 'Passed %s\n' "$scenario"
}

check delayed_start 0 'com.adamessenmacher.oahu.jnismoke passed.'
# The process first appears after more than five seconds.
check slow_start 0 'com.adamessenmacher.oahu.jnismoke passed.'
# The marker's write fails twice, and the third starting point counts.
check busy_log 0 'com.adamessenmacher.oahu.jnismoke passed.'
# Every read holds an earlier run of the app before the starting point, here its FAIL, its process start and its kill,
# and its crash log. The run passes on this run's PASS, and its output shows none of them.
check uncleared_log 0 'com.adamessenmacher.oahu.jnismoke passed.'
# The app logs nothing in this run: the earlier run's PASS before the starting point must not pass it.
SMOKE_TIMEOUT_SECONDS=3 check stale_pass 1 'com.adamessenmacher.oahu.jnismoke did not log PASS within 3 seconds.' \
    'main diagnostics' 'crash diagnostics'
# The main log has wrapped and dropped the marker, so this run's PASS is not taken: what is left may be partial.
check lost_marker 1 'The main log no longer holds the marker set before the launch' 'main diagnostics' 'crash diagnostics'
# The marker's own read never shows it, so no starting point is set.
check mark_not_read 1 'Could not set a starting point in the logs before launch.'
# A starting point stamped before an earlier run's PASS, as after the clock stepped back, is set again.
check stale_first_clear 0 'com.adamessenmacher.oahu.jnismoke passed.'
# A starting point stamped before an earlier run's activity manager entry for the app is set again, so a failure report
# gives only this run's.
check stale_kill 0 'com.adamessenmacher.oahu.jnismoke passed.'
check stale_component 0 'com.adamessenmacher.oahu.jnismoke passed.'
# Every starting point is stamped before the earlier run's PASS.
check stale_log 1 'Could not set a starting point in the logs before launch.'
# The scan from the starting point fails every time, with an earlier run's PASS in it: the run must not pass on it.
check scan_error 1 'Could not set a starting point in the logs before launch.'
# A scan that fails once is repeated from a new starting point.
check scan_error_once 0 'com.adamessenmacher.oahu.jnismoke passed.'
check failed_process_check 0 'com.adamessenmacher.oahu.jnismoke passed.'
check late_result 0 'com.adamessenmacher.oahu.jnismoke passed.'
check stalled_poll 0 'com.adamessenmacher.oahu.jnismoke passed.'
check missing_activity 1 'The activity com.adamessenmacher.oahu.jnismoke/.ProbeActivity did not start.' 'Error: Activity class does not exist.'
check failed_launch 1 'The activity com.adamessenmacher.oahu.jnismoke/.ProbeActivity did not start.' 'adb: device offline'
check failed_probe 1 'FAIL example failure'
check crash 1 'The process of com.adamessenmacher.oahu.jnismoke exited without logging PASS or FAIL.' 'main diagnostics' 'crash diagnostics'
# Seen by its am_proc_bound entry and by pidof, then gone.
check crash_after_bound 1 'The process of com.adamessenmacher.oahu.jnismoke exited without logging PASS or FAIL.' 'main diagnostics' 'crash diagnostics'
# The process attaches and dies before any pidof sample names it. The run ends well before its deadline.
SMOKE_TIMEOUT_SECONDS=10 check early_crash 1 'The process of com.adamessenmacher.oahu.jnismoke exited without logging PASS or FAIL.' \
    'main diagnostics' 'crash diagnostics'
# The process starts between a pidof sample and the next event read, and passes.
check bound_slow_start 0 'com.adamessenmacher.oahu.jnismoke passed.'
# The process has attached but pidof cannot name it yet. It is alive under the entry's ID and passes.
check pre_initialized 0 'com.adamessenmacher.oahu.jnismoke passed.'
# An event read fails after the process's ID is known, while pidof still cannot name it.
check bound_read_fails 0 'com.adamessenmacher.oahu.jnismoke passed.'
# The second event read stalls, and the main log read still finds the PASS logged after the first poll.
SMOKE_TIMEOUT_SECONDS=4 check stalled_event_read 0 'com.adamessenmacher.oahu.jnismoke passed.'
# Without the event log, pidof alone still reports a crash.
check events_unavailable 1 'The process of com.adamessenmacher.oahu.jnismoke exited without logging PASS or FAIL.' 'main diagnostics'
# A failed or stalled liveness check says nothing, and pidof, which cannot name the process, is not asked.
check liveness_fails 0 'com.adamessenmacher.oahu.jnismoke passed.'
check liveness_stalls 0 'com.adamessenmacher.oahu.jnismoke passed.'
check pidof_stalls 0 'com.adamessenmacher.oahu.jnismoke passed.'
# The process exits after logging PASS, which the read after the evidence finds.
check bound_exit_after_pass 0 'com.adamessenmacher.oahu.jnismoke passed.'
# A PASS first logged after the deadline does not count, even when a read could still return it.
SMOKE_TIMEOUT_SECONDS=3 check result_after_deadline 1 'com.adamessenmacher.oahu.jnismoke did not log PASS within 3 seconds.'
SMOKE_TIMEOUT_SECONDS=3 check other_process 1 'com.adamessenmacher.oahu.jnismoke did not log PASS within 3 seconds.'
SMOKE_TIMEOUT_SECONDS=3 check remote_process 1 'com.adamessenmacher.oahu.jnismoke did not log PASS within 3 seconds.'
check stalled_diagnostics 1 'The process of com.adamessenmacher.oahu.jnismoke exited without logging PASS or FAIL.' 'main diagnostics' 'crash diagnostics'
SMOKE_TIMEOUT_SECONDS=3 check never_started 1 'com.adamessenmacher.oahu.jnismoke did not log PASS within 3 seconds.' 'main diagnostics' 'crash diagnostics'
SMOKE_TIMEOUT_SECONDS=3 check no_result 1 'com.adamessenmacher.oahu.jnismoke did not log PASS within 3 seconds.' 'main diagnostics' 'crash diagnostics'
# An entry under another tag names no process start: its ID, gone from /proc, is not the app's process, and the
# run times out.
SMOKE_TIMEOUT_SECONDS=3 check other_tag 1 'com.adamessenmacher.oahu.jnismoke did not log PASS within 3 seconds.'
# The events are read again for the report; a failed or stalled read leaves the failure as reported.
check events_report_fails 1 'The process of com.adamessenmacher.oahu.jnismoke exited without logging PASS or FAIL.' 'main diagnostics' 'crash diagnostics'
check events_report_stalls 1 'The process of com.adamessenmacher.oahu.jnismoke exited without logging PASS or FAIL.' 'main diagnostics' 'crash diagnostics'
SMOKE_TIMEOUT_SECONDS=3 check many_events 1 'com.adamessenmacher.oahu.jnismoke did not log PASS within 3 seconds.'
SMOKE_TIMEOUT_SECONDS=3 check no_events 1 'com.adamessenmacher.oahu.jnismoke did not log PASS within 3 seconds.' \
    'The activity manager logged no events for com.adamessenmacher.oahu.jnismoke since the launch.'

runner_args=("${registration_app[@]}")
check registration 0 'com.adamessenmacher.oahu.registrationprobe passed.'
check registration_failed 1 'FAIL example failure'
check registration_crash 1 'The process of com.adamessenmacher.oahu.registrationprobe exited without logging PASS registered ItemViewModel or FAIL.' \
    'main diagnostics' 'crash diagnostics'
SMOKE_TIMEOUT_SECONDS=3 check registration_default_pass 1 \
    'com.adamessenmacher.oahu.registrationprobe did not log PASS registered ItemViewModel within 3 seconds.'

runner_args=(com.adamessenmacher.oahu.registrationprobe .Main OahuRegistration --PASS)
check dash_pass 0 'com.adamessenmacher.oahu.registrationprobe passed.'

runner_args=(com.adamessenmacher.oahu.registrationprobe .Main)
check wrong_arguments 2 'Usage: run-smoke.sh [--ends-the-process] APK [PACKAGE ACTIVITY LOG_TAG PASS_LINE [AM_START_ARGUMENT...]]'
# Each refused before any adb call, so the empty log read that an empty pass line would match never happens.
runner_args=(com.adamessenmacher.oahu.registrationprobe .Main OahuRegistration '')
check empty_pass_line 2 'Usage: run-smoke.sh [--ends-the-process] APK [PACKAGE ACTIVITY LOG_TAG PASS_LINE [AM_START_ARGUMENT...]]'
runner_args=(com.adamessenmacher.oahu.registrationprobe .Main OahuRegistration $'\nPASS registered ItemViewModel')
check split_pass_line 2 'Usage: run-smoke.sh [--ends-the-process] APK [PACKAGE ACTIVITY LOG_TAG PASS_LINE [AM_START_ARGUMENT...]]'
runner_args=('' .Main OahuRegistration 'PASS registered ItemViewModel')
check empty_package 2 'Usage: run-smoke.sh [--ends-the-process] APK [PACKAGE ACTIVITY LOG_TAG PASS_LINE [AM_START_ARGUMENT...]]'
runner_args=(com.adamessenmacher.oahu.registrationprobe .Main '' 'PASS registered ItemViewModel')
check empty_tag 2 'Usage: run-smoke.sh [--ends-the-process] APK [PACKAGE ACTIVITY LOG_TAG PASS_LINE [AM_START_ARGUMENT...]]'

# An app run that must end the process with the runtime's line, as the smoke app's foreign-run mode does.
end_line="OahuPort.run reached AdamE.Oahu.Android.Smoke.ProbeActivity+OtherPort. Only the exporter's port may receive run."
runner_option=(--ends-the-process)
runner_args=("${smoke_app[@]}" "$end_line" --es oahu_mode foreign-run)
start_args='--es oahu_mode foreign-run'
check ends_expected 0 'com.adamessenmacher.oahu.jnismoke ended the process with the expected line.'
# The read of the whole main log after the process ended no longer holds the marker.
check ends_lost_marker 1 'The main log no longer holds the marker set before the launch' 'main diagnostics'
# Another crash, whose line is not the expected one.
check ends_other_line 1 "The process of com.adamessenmacher.oahu.jnismoke exited without logging $end_line." 'main diagnostics'
check ends_reports 1 'com.adamessenmacher.oahu.jnismoke logged under OahuJniSmoke instead of ending the process.'
# The process the event log names is gone from /proc while pidof still names it, as when it dies inside OnCreate.
check ends_bound 0 'com.adamessenmacher.oahu.jnismoke ended the process with the expected line.'
# Seen and alive at the deadline.
SMOKE_TIMEOUT_SECONDS=3 check ends_never 1 "com.adamessenmacher.oahu.jnismoke did not end the process with $end_line within 3 seconds."
# Never seen.
SMOKE_TIMEOUT_SECONDS=3 check ends_never_started 1 \
    "com.adamessenmacher.oahu.jnismoke did not end the process with $end_line within 3 seconds."
# A line with backslashes, which must reach the scan from the starting point unchanged.
backslash_line='Ended in C:\temp\new with \n'
runner_args=("${smoke_app[@]}" "$backslash_line" --es oahu_mode foreign-run)
check ends_backslash 0 'com.adamessenmacher.oahu.jnismoke ended the process with the expected line.'
# The mode has no default app or line.
runner_args=()
start_args=''
check ends_without_line 2 'Usage: run-smoke.sh [--ends-the-process] APK'
