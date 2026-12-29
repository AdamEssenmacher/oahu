#!/usr/bin/env bash
# Experiment, not for main: drag rows for some minutes in Oahu's list and in a plain SwiftUI one by turns, and keep
# what the app wrote down about each drop, with the video of a run that went wrong.
# moves.sh APP OUTPUT MINUTES [suite]
# With "suite", the tests that come before the move test in a whole suite run first, on the same simulator.
set -uo pipefail
app=$1 out=$2 minutes=$3 before=${4:-}
work=$(mktemp -d)
mkdir -p "$out"
id=
cleanup() {
    [[ -z $id ]] || { xcrun simctl shutdown "$id"; xcrun simctl delete "$id"; }
}
trap cleanup EXIT
runtime=$(xcrun simctl list runtimes --json | python3 -c '
import json, sys
found = [r for r in json.load(sys.stdin)["runtimes"] if r["isAvailable"] and r["platform"] == "iOS"
         and r["identifier"].endswith("iOS-" + r["version"].replace(".", "-"))]
print(max(found, key=lambda r: tuple(map(int, r["version"].split("."))))["identifier"])')
echo "$runtime, $(xcodebuild -version | head -1), $minutes minutes ${before:-alone}" | tee "$out/summary.txt"
xcodebuild build-for-testing -quiet -project tests/ios/ReferenceApp/ReferenceAppTests.xcodeproj \
    -scheme ReferenceAppTests -destination 'generic/platform=iOS Simulator' -derivedDataPath "$work/dd" || exit 1
run=$(ls "$work"/dd/Build/Products/*.xctestrun)
id=$(xcrun simctl create "Experiment" "iPhone 18 Pro Max" "$runtime") || exit 1
xcrun simctl bootstatus "$id" -b > /dev/null
xcrun simctl install "$id" "$app"

only=()
if [[ -n $before ]]; then
    while read -r name; do
        only+=("-only-testing:ReferenceAppTests/ReferenceAppTests/$name")
    done < <(grep -oE 'func test[A-Za-z]+' tests/ios/ReferenceApp/ReferenceAppTests.swift | cut -c6- | LC_ALL=C sort \
        | awk '$0 < "testMoveLoop"')
fi
only+=("-only-testing:ReferenceAppTests/ReferenceAppTests/testMoveLoop")
echo "${#only[@]} tests" | tee -a "$out/summary.txt"
status=0
TEST_RUNNER_MOVE_MINUTES=$minutes xcodebuild test-without-building -xctestrun "$run" -destination "id=$id" \
    -parallel-testing-enabled NO -resultBundlePath "$work/run.xcresult" "${only[@]}" > "$out/test.log" 2>&1 || status=$?
cp "$(xcrun simctl get_app_container "$id" com.adamessenmacher.oahu.referenceapp data)/Documents/move.log" "$out/"
{
    echo "status $status load $(sysctl -n vm.loadavg)"
    grep -oE 'RESULT .*' "$out/test.log" | awk '{ n[$2 " " $4]++ } END { for (k in n) print k, n[k] }' | sort
    grep -E 'RESULT .*(WRONG|NO HANDLES)' "$out/test.log"
    grep -E "^Test Case .*' failed \(|error:" "$out/test.log"
} | cut -c1-260 | tee -a "$out/summary.txt"
if grep -qE 'RESULT .*WRONG' "$out/test.log"; then
    xcrun xcresulttool export attachments --path "$work/run.xcresult" --output-path "$work/shots" \
        --test-id 'ReferenceAppTests/testMoveLoop()' > /dev/null
    mkdir "$out/shots"
    cp "$work/shots/manifest.json" "$work"/shots/*.png "$work"/shots/*.mp4 "$out/shots/"
fi
echo "finished after $((SECONDS / 60)) minutes" | tee -a "$out/summary.txt"
