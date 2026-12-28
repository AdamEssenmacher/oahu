#!/usr/bin/env bash
# Run the text-editing UI tests on the simulator with the identifier $1. The app is TextEditing.
#
# With "true" as $2, a run whose only failures are time-outs runs those tests once more, and that second run decides.
# tests/ci/timed-out-tests.sh says which they are and why. A warning names them, also when they pass.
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

status=0
run "$work/first.log" '[1-9][0-9]*' || status=$?
if [[ $status != 0 && $retry == true ]]; then
    again=()
    while read -r name; do again+=("$name"); done < <(
        bash ../../ci/timed-out-tests.sh "$work/first.log" com.adamessenmacher.oahu.tests.TextEditing TextEditingUITests)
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
