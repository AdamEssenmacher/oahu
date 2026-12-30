#!/usr/bin/env bash
# Isolated simulator only. No Xcode output, device identifiers or unified logs leave the runner.
set -euo pipefail
mode=$1
work=$(mktemp -d)
id=
# shellcheck disable=SC2329
cleanup() {
    if [[ -n $id ]]; then
        xcrun simctl shutdown "$id" >/dev/null 2>&1 || true
        xcrun simctl delete "$id" >/dev/null 2>&1
    fi
    rm -rf -- "$work"
}
trap cleanup EXIT
probe=tests/experiment/lifecycle.py
python3 -B "$probe" "$mode" > "$work/plan"
cases=()
while read -r name; do
    cases+=("-only-testing:ReferenceAppTests/ReferenceAppTests/$name")
done < "$work/plan"
[[ ${#cases[@]} -gt 0 ]]
runtime=com.apple.CoreSimulator.SimRuntime.iOS-27-2
echo "TRACE $mode iPhone 18 Pro Max iOS 27.2"
xcodebuild -version
ditto -x -k artifacts/ReferenceApp.zip "$work"
id=$(xcrun simctl create "Reference diagnostics" "iPhone 18 Pro Max" "$runtime")
xcrun simctl boot "$id" > "$work/boot.log" 2>&1
status=0
PROBE_SIMULATOR="$id" bash tests/ios/ReferenceApp/run.sh "$work/ReferenceApp.app" "${cases[@]}" > "$work/xctest.log" 2>&1 || status=$?
echo "TRACE test-exit $status"
# Capture only after the original test exits. The parser keeps labels and timing only.
pred='((process == "runningboardd" OR process == "SpringBoard" OR process == "testmanagerd" OR process == "ReportCrash" OR process == "watchdogd" OR process == "launchd_sim" OR process == "extensionkitservice" OR process == "sharingd" OR process == "pkd" OR process == "pluginkitd") AND (eventMessage CONTAINS[c] "com.adamessenmacher.oahu.referenceapp" OR eventMessage CONTAINS "ReferenceApp" OR eventMessage CONTAINS "ShareExtension")) OR process == "ReferenceApp" OR process == "ShareExtension"'
trace=0
xcrun simctl spawn "$id" log show --style compact --info --timezone UTC --last 65m --predicate "$pred" 2>"$work/system.err" |
    python3 -B "$probe" "$mode" "$work/xctest.log" || trace=$?
echo "TRACE analysis-exit $trace"
if (( status )); then exit "$status"; fi
exit "$trace"
