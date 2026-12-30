#!/usr/bin/env bash
# One simulator, the same predecessors, and one drag per launch with selection enabled.
set -euo pipefail
app=$1 out=$2 first=$3 hold=$4
work=$(mktemp -d)
mkdir -p "$out"
id=
# shellcheck disable=SC2329 # Called by the EXIT trap.
cleanup() {
    if [[ -n $id ]]; then
        xcrun simctl shutdown "$id" || true
        xcrun simctl delete "$id"
    fi
}
trap cleanup EXIT
runtime=com.apple.CoreSimulator.SimRuntime.iOS-27-2
echo "$runtime, $(xcodebuild -version | head -1), first $first, hold ${hold}ms" | tee "$out/summary.txt"
xcodebuild build-for-testing -quiet -project tests/ios/ReferenceApp/ReferenceAppTests.xcodeproj \
    -scheme ReferenceAppTests -destination 'generic/platform=iOS Simulator' -derivedDataPath "$work/dd"
runs=("$work"/dd/Build/Products/*.xctestrun)
[[ -f ${runs[0]} ]]
id=$(xcrun simctl create "Experiment" "iPhone 18 Pro Max" "$runtime")
xcrun simctl bootstatus "$id" -b > /dev/null
xcrun simctl install "$id" "$app"

only=()
while read -r name; do
    only+=("-only-testing:ReferenceAppTests/ReferenceAppTests/$name")
done < <(grep -oE 'func test[A-Za-z]+' tests/ios/ReferenceApp/ReferenceAppTests.swift | cut -c6- | LC_ALL=C sort \
    | LC_ALL=C awk '$0 < "testMoveLoop"')
[[ ${#only[@]} == 14 ]]
only+=("-only-testing:ReferenceAppTests/ReferenceAppTests/testMoveLoop")
status=0
TEST_RUNNER_FIRST_LIST=$first TEST_RUNNER_HOLD_MS=$hold xcodebuild test-without-building -xctestrun "${runs[0]}" -destination "id=$id" \
    -parallel-testing-enabled NO -resultBundlePath "$work/run.xcresult" "${only[@]}" > "$out/test.log" 2>&1 || status=$?
documents="$(xcrun simctl get_app_container "$id" com.adamessenmacher.oahu.referenceapp data)/Documents"
cp "$documents"/{move,touch}.log "$out/" || status=1
# Query after both trials so that logging cannot change the timing of a first drag.
# Keep only named events on this disposable simulator. Device logs and recordings stay on the runner.
filter='(process == "launchd_sim")
    OR (process == "druid" AND subsystem == "com.apple.DragUI" AND category == "Dragging")
    OR (process == "ReferenceApp" AND subsystem == "com.apple.UIKit" AND category == "Dragging")
    OR (process == "backboardd" AND subsystem == "com.apple.BackBoard" AND category == "TouchEvents")'
if ! xcrun simctl spawn "$id" log show --style compact --info --timezone UTC --last 60m --predicate "$filter" \
        | python3 -B tests/experiment/drag_service.py > "$out/drag-service.log"; then
    echo "::error::Failed to extract simulator drag events"
    status=1
fi
{
    echo "status $status load $(sysctl -n vm.loadavg)"
    grep -E 'PROBE .* (RESULT|AFTER DONE)|^Test Case .* failed \(|error:' "$out/test.log" || true
    grep -E ' swift (plain|drop|call|model)| csharp move' "$out/move.log" || true
    grep -E 'Z (begin|touch (Began|Ended|Cancelled)|start|hold|before-terminal|after-terminal|post-release|late|no-terminal)' "$out/touch.log" || true
} | cut -c1-260 | tee -a "$out/summary.txt"
if ! grep -qE ' (begin-request|service-listening|session-added|detach-failed)([[:space:]]|$)' "$out/drag-service.log"; then
    echo "::error::No system drag service events collected"
    status=1
fi
[[ $(grep -c 'PROBE .* RESULT .* ok ' "$out/test.log") == 2 ]] || status=1
[[ $(grep -c 'Z post-release ' "$out/touch.log") == 2 ]] || status=1
exit "$status"
