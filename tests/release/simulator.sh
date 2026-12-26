#!/usr/bin/env bash
# Run one archived simulator bundle. CI keeps the test names and outcomes and, when the
# run fails, the first line of each XCTest failure and the lines that say the test runner
# itself failed or restarted. In those lines an absolute path is cut down to its file name
# and a UUID, the form of a simulator's identifier, becomes <UUID>. The path rule also
# shortens a URL to its scheme and last segment. The rest of the log and the Xcode result
# bundle are deleted.
set -euo pipefail
device=$1 runtime=$2 app=$3
mkdir -p artifacts
created=
work=$(mktemp -d)
cleanup() {
    local status=$? cleanup_status=0
    if [[ -n $created ]]; then
        xcrun simctl shutdown "$created" || true
        xcrun simctl delete "$created" || cleanup_status=$?
    fi
    rm -rf -- "$work" || cleanup_status=$?
    # A cleanup error must not replace the original runner failure.
    if (( status == 0 )); then exit "$cleanup_status"; fi
}
trap cleanup EXIT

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
created=$id
xcrun simctl boot "$id"
echo "$model $runtime_id" > artifacts/results.txt
status=0
PROBE_SIMULATOR="$id" bash tests/ios/ReferenceApp/run.sh "$app" ${cases[@]+"${cases[@]}"} > "$work/run.log" 2>&1 || status=$?
grep -E "^Test Case .* (passed|failed|skipped) \\(|Executed [0-9]+ tests?" "$work/run.log" >> artifacts/results.txt || true
if (( status != 0 )); then
    LC_ALL=C sed -nE \
        -e '/^(\/.*|<unknown>):[0-9]+: error: -\[[^]]+\] : /b keep' \
        -e '/^[[:space:]].* encountered an error \(/b keep' \
        -e '/^Restarting after unexpected exit, crash, or test timeout/b keep' \
        -e d \
        -e ':keep' \
        -e 's#(^|[^[:alnum:]._/-])/([^[:space:]/]*/)+#\1#g' \
        -e 's/[[:xdigit:]]{8}(-[[:xdigit:]]{4}){3}-[[:xdigit:]]{12}/<UUID>/g' \
        -e p "$work/run.log" >> artifacts/results.txt || true
fi
cat artifacts/results.txt
# XCTest can print every pass before returning an error. Check its status explicitly.
if (( status != 0 )); then exit "$status"; fi
passed=$(grep -c '^Test Case .* passed (' artifacts/results.txt || true)
if [[ $count -le 0 || $passed != "$count" ]]; then
    echo "Expected $count passing simulator tests, found $passed" >&2
    exit 1
fi
