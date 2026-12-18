#!/usr/bin/env bash
# Run one archived simulator bundle. Keep just test names and outcomes in CI.
set -euo pipefail
device=$1 runtime=$2 app=$3
mkdir -p artifacts
work=$(mktemp -d)
if [[ $runtime == 17.5 && -n ${GITHUB_ACTIONS:-} ]]; then
    sudo xcode-select -s /Applications/Xcode_26.3.app/Contents/Developer
    xcrun simctl list runtimes
    for attempt in 1 2 3; do
        if xcodebuild -downloadPlatform iOS -buildVersion 17.5; then break; fi
        if [[ $attempt == 3 ]]; then exit 1; fi
        sleep 15
    done
fi
runtime_id=$(xcrun simctl list runtimes --json | python3 -c '
import json, sys
matches = [r for r in json.load(sys.stdin)["runtimes"]
           if r["isAvailable"] and r["platform"] == "iOS" and sys.argv[1] in ("newest", r["version"])
           and r["identifier"].endswith("iOS-" + r["version"].replace(".", "-"))]
if not matches:
    sys.exit("Missing iOS runtime " + sys.argv[1])
print(max(matches, key=lambda r: tuple(map(int, r["version"].split("."))))["identifier"])
' "$runtime")
cases=()
if [[ $device == iPad ]]; then
    model="iPad Pro 13-inch (M5)"
    for name in WorkspaceSelection WorkspaceDrawer AdaptiveEditorAndSession AdaptiveInbox TaskLinksAndBack TaskLinkDuringSheetAndAfterDeletion; do
        cases+=("-only-testing:ReferenceAppTests/ReferenceAppTests/test$name")
    done
    count=${#cases[@]}
else
    # testRenameAcrossSizeClasses requires a regular-width landscape sidebar.
    model="iPhone 15 Pro Max"
    if [[ $runtime == newest ]]; then model="iPhone 18 Pro Max"; fi
    count=$(grep -c 'func test' tests/ios/ReferenceApp/ReferenceAppTests.swift)
fi
id=$(xcrun simctl create "Preview $device" "$model" "$runtime_id")
trap 'xcrun simctl shutdown "$id" || true; xcrun simctl delete "$id"' EXIT
xcrun simctl boot "$id"
echo "$model $runtime_id" > artifacts/results.txt
status=0
PROBE_SIMULATOR="$id" bash tests/ios/ReferenceApp/run.sh "$app" ${cases[@]+"${cases[@]}"} > "$work/run.log" 2>&1 || status=$?
grep -E "^Test Case .* (passed|failed|skipped) \\(|Executed [0-9]+ tests?" "$work/run.log" >> artifacts/results.txt || true
cat artifacts/results.txt
[[ $status == 0 && $count -gt 0 ]]
[[ $(grep -c '^Test Case .* passed (' artifacts/results.txt) == "$count" ]]
