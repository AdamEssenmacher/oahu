#!/usr/bin/env bash
# Print the names of the UI tests to run once more after the failed xcodebuild run whose output is the file $1, one a
# line, or nothing. $2 is the bundle identifier of the app under test, $3 the name of the test target and of its class.
#
# On the newest hosted iOS an app launch, an app quit or a query of the screen at times takes more than a minute, not
# always in the same test. Three messages of XCUITest count, each seen there: the app did not launch in time, did not
# quit, or a query was not answered in time. Any other failure prints nothing: a failed check, a test that crashed, or
# a test runner that broke off.
#
# With "restarts" as $4, the test runner may have started again right after a test that timed out. The reference app's
# runner does so after every failed test, whatever failed. After anything else a restart prints nothing.
#
# A hang of the app itself gives the same messages, so the second run repeats what hung, and a hang that comes back
# fails. An app that did not quit may have been left running by an earlier test, so the test that launched it runs
# again too. What passes the second time has to be marked by the caller: it can be a hang that comes and goes, or a
# failed check whose message was still reading the screen when a query timed out.
set -euo pipefail
log=$1 app=${2//./\\.} suite=$3 restarts=${4:-}
work=$(mktemp -d "${TMPDIR:-/tmp}/timed-out.XXXXXX")
trap 'rm -rf -- "$work"' EXIT

test="-\\[$suite\\.$suite (test[A-Za-z0-9_]+)\\]"
launch='Failed to launch <.*>.*: Timed out while launching application'
quit="Failed to terminate $app:[0-9]+: Failed to terminate $app:0$"
query='Failed to get matching snapshots?: Timed out while evaluating UI query'
if grep -Eq '^Testing failed:|encountered an error' "$log" ||
    ! grep -E 'error: -\[' "$log" > "$work/errors" ||
    grep -Evq "error: $test : ($launch|$quit|$query)" "$work/errors"; then exit 0; fi
sed -E "s/^.*error: $test : .*$/\1/" "$work/errors" | sort -u > "$work/timed-out"

# Each restart has to follow the end of a test that timed out, with no other test or restart between them.
sed -nE -e "s/^.*Test Case '$test' failed \(.*$/\1/p" -e "s/^.*Test Case '.*' started.*$/-/p" \
    -e 's/^.*Restarting after unexpected exit.*$/restart/p' "$log" > "$work/ends"
if ! awk -v allowed="$restarts" 'FILENAME == ARGV[1] { timed[$0]; next }
    $0 != "restart" { ended = $0; next }
    allowed != "restarts" || !(ended in timed) { exit 1 }
    { ended = "-" }' "$work/timed-out" "$work/ends"; then exit 0; fi

# xcodebuild's own list of failing tests has to hold the same names, so a test that crashed, which has no message, or
# a line this does not know refuses the run. Other output can come between the list's heading and its names.
awk -v name="^[[:space:]]+$suite[.]" '/^Failing tests:$/ { on = list = 1; next }
    on && /^[[:space:]]*$/ { on = 0 } on || (list && $0 ~ name) { print $1 }' "$log" |
    sed -E "s/^$suite\.(.*)\(\)$/\1/" | sort -u > "$work/failing"
if ! cmp -s "$work/timed-out" "$work/failing"; then exit 0; fi

# Whose app did not quit: a launch first quits the app of the launch before it, which may be another test's, and a
# test that quits the app itself, a step of its own and so indented less, quits that of the last launch. Not every
# test launches the app, so the steps in the log say it, not the order of the tests. Without such a launch, nothing.
sed -nE "s/^.*error: $test : $quit/\1/p" "$work/errors" > "$work/not-quit"
sed -nE -e "s/^.*Test Case '$test' started\..*$/\1/p" -e "s/^ +t = +[0-9.]+s +Launch $app$/launch/p" \
    -e "s/^ +t = +[0-9.]+s Terminate $app:[0-9]+$/quit/p" "$log" > "$work/steps"
if ! awk 'FILENAME == ARGV[1] { failed[$0]; next }
    $0 != "launch" && $0 != "quit" { test = $0; next }
    { left[test] = last }
    $0 == "launch" { last = test }
    END { for (test in failed) if (left[test] == "") exit 1; else print left[test] }' \
    "$work/not-quit" "$work/steps" > "$work/left"; then exit 0; fi
sort -u "$work/left" "$work/timed-out"
