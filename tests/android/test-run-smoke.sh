#!/usr/bin/env bash
set -euo pipefail

runner="$(dirname "$0")/run-smoke.sh"
test_dir=$(mktemp -d)
trap 'rm -rf "$test_dir"' EXIT
export PATH="$test_dir:$PATH"
mkdir "$test_dir/tmp"
export POLL_COUNT_FILE="$test_dir/polls"
export MARK_TAG_FILE="$test_dir/mark-tag"
export SNAPSHOT_COUNT_FILE="$test_dir/snapshots"
export SETTLE_FILE="$test_dir/settle"
export LATE_COUNT_FILE="$test_dir/late"
export STOP_COUNT_FILE="$test_dir/stops"
export STARTED_FILE="$test_dir/started"
export LAUNCH_FILE="$test_dir/launched"
export REPORTED_FILE="$test_dir/reported"

# The device's entries, as logcat -v epoch prints them: "seconds.millis pid tid P tag: message". as-entries makes
# entries of the messages on stdin, under a tag, from a time on; as-epoch-events rewrites the stand-in's event lines,
# written as "MM-DD HH:MM:SS.mmm P/tag( PID): message", to entries from a time on.
cat > "$test_dir/as-entries" <<'SH'
#!/usr/bin/env bash
awk -v tag="$1" -v from="$2" '{ printf "%14.3f %5d %5d I %s: %s\n", from + (NR - 1) / 1000, 1234, 1234, tag, $0 }'
SH
cat > "$test_dir/as-epoch-events" <<'SH'
#!/usr/bin/env bash
awk -v from="$1" '
    /^---/ { print; next }
    {
        at = index($0, "): ")
        header = substr($0, 1, at)
        slash = index(header, "/")
        paren = index(header, "(")
        tag = substr(header, slash + 1, paren - slash - 1)
        sub(/ +$/, "", tag)
        pid = substr(header, paren + 1, at - paren - 1) + 0
        seconds = substr($0, 13, 6) + 0
        printf "%14.3f %5d %5d %s %-8s: %s\n", from + seconds, pid, pid, substr(header, slash - 1, 1), tag, substr($0, at + 3)
    }'
SH
chmod +x "$test_dir/as-entries" "$test_dir/as-epoch-events"

cat > "$test_dir/adb" <<'ADB'
#!/usr/bin/env bash
set -euo pipefail

read -r polls < "$POLL_COUNT_FILE"
read -r started < "$STARTED_FILE"
read -r mark_tag < "$MARK_TAG_FILE" || mark_tag=
read -r late < "$LATE_COUNT_FILE"
# This run's entries are stamped from 2000 on and its marker at 1500, after an earlier run's at 1000. A clock that
# stepped back after the launch stamps this run's entries at 500, before the earlier run's and the marker; one that
# stepped back before it stamps the marker at 600 and the entries from 650 on. No time decides what is this run's.
now=2000 marked=1500
case "$SMOKE_CASE" in
    clock_back_after_launch) now=500 ;;
    clock_back_before_launch) now=650 marked=600 ;;
esac
# An earlier run of the app in each log: its result, the runtime's line, its marker under that run's tag, its
# diagnostics, its process start and kill, and its crash. Every read holds them, and a runner that counts them fails.
# In empty_first_read the logs hold nothing before the launch. The earlier process's late entries, in the late cases,
# are in every read once they have arrived: in late_pass a PASS, in late_died an am_proc_died, in late_end_line the
# runtime's line, and in never_settles a new PASS before each settle read.
earlier_main() {
    [[ $SMOKE_CASE != empty_first_read ]] || return 0
    local i
    for (( i = 1; i <= late; i++ )); do
        case "$SMOKE_CASE" in
            late_pass|never_settles) printf '%14.3f %5d %5d I %s: %s\n' "1000.5$i" 77 77 "$EXPECT_TAG" PASS ;;
            late_end_line) printf '%14.3f %5d %5d E DOTNET  : %s\n' "1000.5$i" 77 77 "$EXPECT_END_LINE" ;;
        esac
    done
    printf '%14.3f %5d %5d I %s: %s\n' 1000.000 77 77 "$EXPECT_TAG" PASS
    [[ $SMOKE_CASE != uncleared_log ]] || printf '%14.3f %5d %5d I %s: %s\n' 1000.001 77 77 "$EXPECT_TAG" 'FAIL from an earlier run'
    [[ -z $EXPECT_END_LINE ]] || printf '%14.3f %5d %5d E DOTNET  : %s\n' 1000.002 77 77 "$EXPECT_END_LINE"
    printf '%14.3f %5d %5d I OahuMark0123456789ab: start\n' 1000.003 70 70
    printf '%14.3f %5d %5d I Diag    : earlier run diagnostics\n' 1000.004 77 77
}
earlier_events() {
    [[ $SMOKE_CASE != empty_first_read ]] || return 0
    (( late == 0 )) || [[ $SMOKE_CASE != late_died ]] ||
        printf '%14.3f %5d %5d I am_proc_died: [0,77,%s]\n' 1000.600 600 600 "$EXPECT_PACKAGE"
    printf '%14.3f %5d %5d I am_proc_bound: [0,77,%s]\n' 1000.000 600 600 "$EXPECT_PACKAGE"
    printf '%14.3f %5d %5d I am_kill : [0,77,%s,0,earlier run]\n' 1000.100 600 600 "$EXPECT_PACKAGE"
}
earlier_crash() { [[ $SMOKE_CASE != empty_first_read ]] || return 0; printf '%14.3f %5d %5d F libc    : earlier run crash\n' 1000.000 77 77; }
# The lines of the earlier run's main log under the tags of a read filtered with -s.
earlier_main_under() { earlier_main | awk -v tag="$1" -v other="$2" '{ t = $5; sub(/:$/, "", t) } t == tag || t == other'; }
marker() { printf '%14.3f %5d %5d I %s: start\n' "$marked" 2516 2516 "$mark_tag"; }
# Only the app the runner was asked for answers, so a call that names another fails the case.
case "$*" in
    "install -r $EXPECT_APK"|"shell am force-stop $EXPECT_PACKAGE")
        ;;
    # Whether the package still has a process after the force-stop.
    "shell pidof $EXPECT_PACKAGE || echo none")
        read -r stops < "$STOP_COUNT_FILE"
        echo "$((stops + 1))" > "$STOP_COUNT_FILE"
        case "$SMOKE_CASE:$stops" in
            still_running:*|slow_stop:0|slow_stop:1) echo 1234 ;;
            *) echo none ;;
        esac
        ;;
    # The read of every log before the launch, which fails twice while the log is busy, and the settle read after
    # the marker, before which the earlier process's late entries arrive in the late cases.
    'logcat -b main -b events -b crash -d -v epoch')
        if [[ -s $SETTLE_FILE ]]; then
            : > "$SETTLE_FILE"
            case "$SMOKE_CASE:$late" in
                late_pass:0|late_died:0|late_end_line:0|never_settles:*) late=$((late + 1)); echo "$late" > "$LATE_COUNT_FILE" ;;
            esac
        else
            read -r snapshots < "$SNAPSHOT_COUNT_FILE"
            echo "$((snapshots + 1))" > "$SNAPSHOT_COUNT_FILE"
            case "$SMOKE_CASE:$snapshots" in
                busy_log:0|busy_log:1|unreadable_log:*)
                    echo 'logcat: failed to read the log' >&2
                    exit 1
                    ;;
            esac
            : > "$MARK_TAG_FILE"
            mark_tag=
        fi
        # A first read of zero bytes in empty_first_read: no entry and no buffer heading.
        if [[ $SMOKE_CASE != empty_first_read || -n $mark_tag ]]; then
            echo '--------- beginning of main'
            earlier_main
            [[ -z $mark_tag ]] || marker
            echo '--------- beginning of events'
            earlier_events
            echo '--------- beginning of crash'
            earlier_crash
        fi
        ;;
    # The marker, under a tag of the run's own, which neither the app's tag nor a fixed one is.
    "shell log -t $mark_tag start"|shell\ log\ -t\ *\ start)
        if ! [[ $# == 5 && $4 =~ ^OahuMark[0-9a-f]{12}$ && $4 != "$EXPECT_TAG" ]]; then
            echo "Not a marker of the run's own: $*" >&2
            exit 2
        fi
        printf '%s\n' "$4" > "$MARK_TAG_FILE"
        echo 1 > "$SETTLE_FILE"
        ;;
    "shell am start -n $EXPECT_PACKAGE/$EXPECT_ACTIVITY${EXPECT_START_ARGS:+ $EXPECT_START_ARGS}")
        [[ -n $mark_tag ]] || { echo 'Launched before the marker was written.' >&2; exit 2; }
        # The runner's read of the logs before the launch, in its temporary folder, goes missing.
        [[ $SMOKE_CASE != snapshot_lost* ]] || rm -f "$TMPDIR"/oahu-smoke-logs.*
        perl -MTime::HiRes=time -e 'printf "%d\n", time * 1000' > "$LAUNCH_FILE"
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
    "logcat -b events -d -v epoch")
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
        # A stalled read near the deadline must leave time to read the main log. The stand-in itself stalls, so the
        # runner's bound on the call ends it.
        [[ $SMOKE_CASE:$polls != stalled_event_read:1 ]] || exec sleep 20
        echo '--------- beginning of events'
        earlier_events
        # Entries the report leaves out: another app's, one of an app whose name starts with the package's, the app's own
        # lifecycle callbacks, a tag outside the activity manager's that names the package, and a line that is not an
        # entry. logcat pads a tag shorter than eight characters with spaces, as in "am_kill :".
        {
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
            bound_read_fails:2:*|events_unavailable:*|snapshot_lost_events_down:*)
                echo 'adb: device offline' >&2
                exit 1
                ;;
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
        } | as-epoch-events "$now"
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
            ends_expected:0|ends_lost_marker:0|ends_backslash:0|ends_other_line:0|late_end_line:0|ends_reports:*|ends_never:*|ends_bound:*) echo 1234 ;;
            ends_expected:*|ends_lost_marker:*|ends_backslash:*|ends_other_line:*|late_end_line:*|ends_never_started:*) echo gone ;;
            delayed_start:0|slow_start:[0-6]|late_result:1|late_result:2|crash:1|crash_after_bound:1|registration_crash:1|stalled_diagnostics:1|never_started:*|early_crash:*|other_process:*|remote_process:*|pre_initialized:*|bound_read_fails:*|events_unavailable:1|liveness_fails:*|liveness_stalls:*) echo gone ;;
            *) echo 1234 ;;
        esac
        ;;
    "logcat -b main -d -v epoch -s $EXPECT_TAG:I $mark_tag:I")
        echo "$((polls + 1))" > "$POLL_COUNT_FILE"
        # The earlier run's entries under the two tags, and the marker, unless the log has wrapped and dropped it.
        earlier_main_under "$EXPECT_TAG" "$mark_tag"
        [[ $SMOKE_CASE == lost_marker ]] || marker
        # A stall, and a PASS first logged five seconds after launch, two seconds past the deadline, which a read
        # waits for: a read the runner bounds by the deadline ends first, and one started after the deadline would
        # get it. The stand-in itself waits, so the runner's bound on the call ends it.
        case "$SMOKE_CASE:$polls" in
            stalled_poll:0) exec sleep 20 ;;
            result_after_deadline:*)
                read -r launched < "$LAUNCH_FILE"
                perl -MTime::HiRes=time,sleep -e 'my $wait = $ARGV[0] / 1000 + 5 - time; sleep $wait if $wait > 0' "$launched"
                ;;
        esac
        {
        case "$SMOKE_CASE:$polls" in
            delayed_start:1|uncleared_log:1|lost_marker:*|slow_start:7|bound_slow_start:4|pre_initialized:3|bound_read_fails:3|liveness_fails:2|liveness_stalls:1|pidof_stalls:1|bound_exit_after_pass:0|failed_process_check:2|late_result:2|stalled_poll:1|busy_log:0|slow_stop:0|clock_back_after_launch:1|clock_back_before_launch:1|tag_like_marker:1|empty_first_read:1) echo PASS ;;
            # Only an entry that is exactly PASS counts.
            no_result:*) echo PASSED ;;
            late_result:1) exit 1 ;;
            # PASS from the first poll on.
            stalled_event_read:[1-9]) echo PASS ;;
            result_after_deadline:*) echo PASS ;;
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
        } | as-entries "$EXPECT_TAG" "$now"
        ;;
    # The whole main log: in the ends cases to find the line the runtime logs as the process ends, and for a report.
    'logcat -b main -d -v epoch')
        echo '--------- beginning of main'
        earlier_main
        [[ $SMOKE_CASE == ends_lost_marker ]] || marker
        {
            echo 'Process terminated.'
            if [[ $SMOKE_CASE == ends_expected || $SMOKE_CASE == ends_lost_marker || $SMOKE_CASE == ends_backslash || $SMOKE_CASE == ends_bound || $SMOKE_CASE == clock_back_ends ]]; then
                echo "$EXPECT_END_LINE"
                echo '   at System.Environment.FailFast(System.String)'
            fi
        } | as-entries DOTNET "$now"
        printf 'main diagnostics\n' | as-entries Diag "$now"
        if [[ $SMOKE_CASE == stalled_diagnostics ]]; then
            exec sleep 20
        fi
        ;;
    'logcat -b crash -d -v epoch')
        touch "$REPORTED_FILE"
        echo '--------- beginning of crash'
        earlier_crash
        printf 'crash diagnostics\n' | as-entries libc "$now"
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

# An activity manager entry as the stand-in prints it, with the tag padded as logcat pads it.
event() { printf '%14.3f %5d %5d I %-8s: %s' "$1" 600 600 "$2" "$3"; }

check() {
    local scenario=$1 expected_status=$2 output status=0 apk=smoke.apk app=("${smoke_app[@]}") events_error= now=2000
    shift 2
    case "$scenario" in
        clock_back_after_launch) now=500 ;;
        clock_back_before_launch) now=650 ;;
    esac
    if (( ${#runner_args[@]} )); then
        apk=app.apk
        app=("${runner_args[@]}")
    fi
    echo 0 > "$POLL_COUNT_FILE"
    echo 0 > "$SNAPSHOT_COUNT_FILE"
    echo 0 > "$STOP_COUNT_FILE"
    : > "$MARK_TAG_FILE"
    : > "$SETTLE_FILE"
    echo 0 > "$LATE_COUNT_FILE"
    echo 0 > "$STARTED_FILE"
    rm -f "$REPORTED_FILE"
    # Bound the test itself in case the runner stops enforcing an adb timeout.
    output=$(SMOKE_CASE="$scenario" EXPECT_APK="$apk" EXPECT_PACKAGE="${app[0]}" EXPECT_ACTIVITY="${app[1]}" \
        EXPECT_TAG="${app[2]-}" EXPECT_END_LINE="${app[3]-}" EXPECT_START_ARGS="$start_args" \
        TMPDIR="$test_dir/tmp" perl -e 'alarm 15; exec @ARGV or die $!' bash "$runner" ${runner_option[@]+"${runner_option[@]}"} "$apk" \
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
                [[ $output == *"at most the last 30:"$'\n'"$(event 2001.103 'am_kill ' "[0,2003,${app[0]},0,extra 3]")"$'\n'* &&
                    $output == *"[0,2032,${app[0]},0,extra 32]"* && $output != *'extra 2]'* && $output != *'simulated anr'* ]] ||
                    events_error='did not print exactly the last 30 events'
                ;;
            *)
                [[ $output == *"The activity manager's events for ${app[0]} since the launch, at most the last 30:"$'\n'"$(event "$((now)).400" am_proc_start "[0,1234,10073,${app[0]},activity,${app[0]}/.Main]")"$'\n'"$(event "$now.500" 'am_kill ' "[0,1234,${app[0]},0,simulated reason]")"$'\n'"$(event "$now.520" am_restart_activity "[0,123,45,${app[0]}/.Main]")"$'\n'"$(event "$now.550" 'am_anr  ' "[0,1235,${app[0]}:remote,0,simulated anr]")"* ]] ||
                    events_error="did not print the activity manager's events for the package"
                ;;
        esac
        [[ $output != *'com.example.other'* && $output != *"${app[0]}.other"* && $output != *am_on_resume_called* && $output != *sysui_action* && $output != *'beginning of events'* ]] ||
            events_error='printed an event the report leaves out'
    elif [[ $output == *'activity manager'* ]]; then
        events_error='printed the activity manager events without a failure report'
    fi
    # A lost read before the launch ends the run as that, and not as some other failure.
    if [[ $scenario == snapshot_lost* && $output == *'no longer holds the marker'* ]]; then
        events_error='took a lost read before the launch for a wrapped log'
    fi
    # An earlier run's entry, read before the launch, is never in the output.
    [[ $output != *'earlier run'* && $output != *'[0,77,'* && $output != *OahuMark0123456789ab* ]] ||
        events_error='printed an entry read before the launch'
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
# The read of the logs before the launch fails twice, and the third counts.
check busy_log 0 'com.adamessenmacher.oahu.jnismoke passed.'
# The package's process outlives the force-stop for two samples, and the logs are read once it has none.
check slow_stop 0 'com.adamessenmacher.oahu.jnismoke passed.'
check still_running 1 'The process of com.adamessenmacher.oahu.jnismoke did not end after the force-stop.'
# The clock stepped back after the launch: this run's entries are stamped before the earlier run's and the marker.
check clock_back_after_launch 0 'com.adamessenmacher.oahu.jnismoke passed.'
# The clock stepped back before the launch: the marker and this run's entries are stamped before the earlier run's.
check clock_back_before_launch 0 'com.adamessenmacher.oahu.jnismoke passed.'
# The logs hold nothing before the launch: an empty first read leaves every later line this run's.
check empty_first_read 0 'com.adamessenmacher.oahu.jnismoke passed.'
# The read before the launch goes missing after the launch, with an earlier PASS in every read: the run fails, and
# does not take every entry for this run's.
check snapshot_lost 1 "could not be read again, so this run's entries cannot be told from earlier ones."
# The same with every event read failing, so the main log's read is the first to find the loss.
check snapshot_lost_events_down 1 "could not be read again, so this run's entries cannot be told from earlier ones."
# The earlier process's PASS arrives after the first read: the settle read finds it, the first read and the marker
# are taken again, and this run, which logs nothing, times out.
SMOKE_TIMEOUT_SECONDS=3 check late_pass 1 'com.adamessenmacher.oahu.jnismoke did not log PASS within 3 seconds.'
# Its am_proc_died arrives after the first read, and the failure report does not show it.
SMOKE_TIMEOUT_SECONDS=3 check late_died 1 'com.adamessenmacher.oahu.jnismoke did not log PASS within 3 seconds.'
# A new PASS arrives before every settle read.
check never_settles 1 "Could not tell this run's entries before launch: the app's earlier process was still logging."
# No read before the launch succeeds: the message names the read, not the earlier process.
check unreadable_log 1 'Could not read the logs and write the marker before launch.' 'logcat: failed to read the log'
# Every read holds an earlier run of the app, which the read before the launch also holds, here its FAIL, its process start and its kill,
# and its crash log. The run passes on this run's PASS, and its output shows none of them.
check uncleared_log 0 'com.adamessenmacher.oahu.jnismoke passed.'
# The app logs nothing in this run: the earlier run's PASS must not pass it.
SMOKE_TIMEOUT_SECONDS=3 check stale_pass 1 'com.adamessenmacher.oahu.jnismoke did not log PASS within 3 seconds.' \
    'main diagnostics' 'crash diagnostics'
# The main log has wrapped and dropped the marker, so this run's PASS is not taken: what is left may be partial.
check lost_marker 1 'The main log no longer holds the marker set before the launch' 'main diagnostics' 'crash diagnostics'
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
# An app whose tag is the earlier run's marker tag: the run's marker has its own, and the earlier PASS under it is
# not this run's.
runner_args=(com.adamessenmacher.oahu.registrationprobe .Main OahuMark0123456789ab PASS)
SMOKE_TIMEOUT_SECONDS=3 check tag_like_marker 0 'com.adamessenmacher.oahu.registrationprobe passed.'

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
# The line is the marker's own message, start: the marker, this run's own, is no late entry of the earlier process.
runner_args=("${smoke_app[@]}" start --es oahu_mode foreign-run)
check ends_expected 0 'com.adamessenmacher.oahu.jnismoke ended the process with the expected line.'
runner_args=("${smoke_app[@]}" "$end_line" --es oahu_mode foreign-run)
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
# A line with backslashes, which must reach the check unchanged, as must the earlier run's same line, which is not this run's.
backslash_line='Ended in C:\temp\new with \n'
runner_args=("${smoke_app[@]}" "$backslash_line" --es oahu_mode foreign-run)
check ends_backslash 0 'com.adamessenmacher.oahu.jnismoke ended the process with the expected line.'
# The runtime's line of the earlier process arrives after the first read, and this run's process ends without it.
check late_end_line 1 "The process of com.adamessenmacher.oahu.jnismoke exited without logging $backslash_line." 'main diagnostics'
# The mode has no default app or line.
runner_args=()
start_args=''
check ends_without_line 2 'Usage: run-smoke.sh [--ends-the-process] APK'
