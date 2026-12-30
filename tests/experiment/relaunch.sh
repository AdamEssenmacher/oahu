#!/usr/bin/env bash
# Use the original test unmodified. Read only the new simulator's isolated fixture, after XCTest exits.
set -euo pipefail
app=$1
work=$(mktemp -d)
id=
# shellcheck disable=SC2329 # Called by the EXIT trap.
cleanup() {
    if [[ -n $id ]]; then
        xcrun simctl shutdown "$id" || true
        xcrun simctl delete "$id"
        id=
    fi
}
trap cleanup EXIT
status=0
for trial in 1 2 3; do
    echo "Trial $trial"
    id=$(xcrun simctl create "Preview iPhone" "iPhone 15 Pro Max" com.apple.CoreSimulator.SimRuntime.iOS-17-5)
    xcrun simctl boot "$id"
    xcrun simctl bootstatus "$id" -b > /dev/null
    xcrun simctl install "$id" "$app"
    data=$(xcrun simctl get_app_container "$id" com.adamessenmacher.oahu.referenceapp data)
    result=0
    log=$work/$trial.log
    PROBE_SIMULATOR="$id" python3 -B tests/experiment/mark_default.py "$data" "$log" || result=$?
    if ! python3 -B tests/experiment/inspect_relaunch.py "$log" "$data"; then status=1; fi
    echo "Test exit $result"
    if [[ $result != 0 ]]; then status=1; fi
    cleanup
done
exit "$status"
