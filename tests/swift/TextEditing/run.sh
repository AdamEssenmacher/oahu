#!/usr/bin/env bash
# Run the text-editing UI tests on the simulator with the identifier $1. The app is TextEditing.
#
# With "true" as $2, a run whose only failures are time-outs runs those tests once more, and that second run decides.
# On the newest hosted iOS an app launch, an app quit or a query of the screen at times takes more than a minute, not
# always in the same test. Three messages of XCUITest count, each seen there: the app did not launch in time, did not
# quit, or a query was not answered in time. Any other failure keeps the run as it is: a failed check, a test that
# crashed, or a test runner that broke off.
#
# A hang of the app itself gives the same messages, so the second run repeats what hung, and a hang that comes back
# fails. An app that did not quit was left running by an earlier test, or by an earlier launch of the same test, so the
# test that launched it runs again too. What passes the second time is only marked, by a warning that names the tests:
# a hang that comes and goes, or a failed check whose message was still reading the screen when a query timed out.
set -euo pipefail
udid=$1 retry=${2:-false}
cd "$(dirname "$0")"
work=$(mktemp -d "${TMPDIR:-/tmp}/text-editing.XXXXXX")
trap 'rm -rf -- "$work"' EXIT

# xcodebuild's exit status decides, with its "** TEST SUCCEEDED **" line, and the summary must count the tests: $2 of
# them, a pattern, so that a run that finds none fails. Expected failures (XCTExpectFailure, the plain field before
# iOS 18) do not fail the run, and the summary's failure count leaves them out.
run() {
    local log=$1 count=$2
    shift 2
    xcodebuild test -scheme TextEditing -destination "platform=iOS Simulator,id=$udid" "$@" 2>&1 | tee "$log" &&
        grep -q '^\*\* TEST SUCCEEDED \*\*' "$log" &&
        grep -Eq "Executed $count tests?, with" "$log"
}

# The names of the tests to run once more, or nothing. Each failed test has to have failed by a time-out alone, and
# xcodebuild's own list of failing tests has to hold the same names, so a test that crashed, which has no message, or
# a line this does not know keeps the run as it is. So does an app that did not quit when no launch before says whose
# it was. Not every test launches the app, so the launches in the log say it, not the order of the tests.
timed_out() {
    local log=$1 app='com\.adamessenmacher\.oahu\.tests\.TextEditing'
    local test='-\[TextEditingUITests\.TextEditingUITests (test[A-Za-z0-9_]+)\]'
    local launch='Failed to launch <.*>.*: Timed out while launching application'
    local quit="Failed to terminate $app:[0-9]+: Failed to terminate $app:0$"
    local query='Failed to get matching snapshots?: Timed out while evaluating UI query'
    if grep -Eq '^Testing failed:|encountered an error|Restarting after unexpected exit' "$log" ||
        ! grep -E 'error: -\[' "$log" > "$work/errors" ||
        grep -Evq "error: $test : ($launch|$quit|$query)" "$work/errors"; then return 0; fi
    sed -E "s/^.*error: $test : .*$/\1/" "$work/errors" | sort -u > "$work/timed-out"
    awk '/^Failing tests:$/ { on = 1; next } on && /^[[:space:]]*$/ { exit } on { print $1 }' "$log" |
        sed -E 's/^TextEditingUITests\.(.*)\(\)$/\1/' | sort -u > "$work/failing"
    if ! cmp -s "$work/timed-out" "$work/failing"; then return 0; fi
    sed -nE "s/^.*error: $test : $quit/\1/p" "$work/errors" > "$work/not-quit"
    sed -nE -e "s/^.*Test Case '$test' started\..*$/\1/p" -e "s/^ +t = +[0-9.]+s +Launch $app$/launch/p" "$log" \
        > "$work/launches"
    if ! awk 'FILENAME == ARGV[1] { quit[$0]; next }
        $0 != "launch" { test = $0; next }
        { left[test] = last; last = test }
        END { for (test in quit) if (left[test] == "") exit 1; else print left[test] }' \
        "$work/not-quit" "$work/launches" > "$work/left"; then return 0; fi
    sort -u "$work/left" "$work/timed-out"
}

status=0
run "$work/first.log" '[1-9][0-9]*' || status=$?
if [[ $status != 0 && $retry == true ]]; then
    again=()
    while read -r name; do again+=("$name"); done < <(timed_out "$work/first.log")
    if (( ${#again[@]} > 0 )); then
        echo "::warning title=Tests run once more after a time-out::${again[*]}; search the log for 'error: -['."
        status=0
        run "$work/second.log" "${#again[@]}" "${again[@]/#/-only-testing:TextEditingUITests/TextEditingUITests/}" ||
            status=$?
    fi
fi
if (( status != 0 )); then exit "$status"; fi

# A test types again the keys UIKit never received and passes, so a run that did so is marked: whether the simulator
# dropped them or the keyboard discarded them as an answer replaced the text is not known.
if retyped=$(cat "$work"/*.log | grep -c 'UIKit received [0-9]* of the keys of'); then
    echo "::warning title=Typed keys did not reach UIKit::The text-editing tests typed keys again $retyped times;" \
        "search the log for 'UIKit received'."
fi
