#!/usr/bin/env bash
# Run the text-editing UI tests on the simulator with the identifier $1. The app is TextEditing.
#
# With "true" as $2, a run whose only failures are time-outs of the simulator runs the failed tests once more, and
# that second run decides. On the newest hosted iOS an app launch, an app quit or a query of the screen at times takes
# minutes, on a different test each time. Three messages of XCUITest count, each seen there: the app did not launch in
# time, did not quit, or a query was not answered in time. Any other failure is left as it is: a failed check, a test
# that crashed, or a test runner that broke off. A hang of the app itself can give the same messages, so a run that
# used this carries a warning naming the tests, and a test that hangs both times fails.
set -euo pipefail
udid=$1 retry=${2:-false}
cd "$(dirname "$0")"
work=$(mktemp -d)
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

# The names of the failed tests, if each of them failed by a time-out alone; otherwise nothing. xcodebuild's own list
# of failing tests has to hold the same names as the time-outs, so a test that crashed, which has no message, or a
# line this does not know keeps the run as it is.
timed_out() {
    local log=$1 test='-\[TextEditingUITests\.TextEditingUITests (test[A-Za-z0-9_]+)\]'
    local launch='Failed to launch <.*>.*: Timed out while launching application'
    local quit='Failed to terminate com\.adamessenmacher\.oahu\.tests\.TextEditing:[0-9]+: '
    local query='Failed to get matching snapshots?: Timed out while evaluating UI query'
    grep -E 'error: -\[' "$log" > "$work/errors" || return 0
    if grep -Evq "error: $test : ($launch|$quit|$query)" "$work/errors" ||
        grep -Eq 'encountered an error \(|^Restarting after unexpected exit' "$log"; then return 0; fi
    sed -E "s/^.*error: $test : .*$/\1/" "$work/errors" | sort -u > "$work/timed-out"
    awk '/^Failing tests:$/ { on = 1; next } on && /^[[:space:]]*$/ { exit } on { print $1 }' "$log" |
        sed -E 's/^TextEditingUITests\.(.*)\(\)$/\1/' | sort -u > "$work/failing"
    if cmp -s "$work/timed-out" "$work/failing"; then cat "$work/timed-out"; fi
}

status=0
run "$work/first.log" '[1-9][0-9]*' || status=$?
if [[ $status != 0 && $retry == true ]]; then
    again=()
    while read -r name; do again+=("$name"); done < <(timed_out "$work/first.log")
    if (( ${#again[@]} > 0 )); then
        echo "::warning title=Timed-out tests run once more::${again[*]}; search the log for 'error: -['."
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
