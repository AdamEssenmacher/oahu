#!/usr/bin/env bash
# Run one archived simulator bundle. CI keeps the test names and outcomes and, when the
# run fails, the first line of each XCTest failure and the lines that say the test runner
# itself failed or restarted. In those lines an absolute path is cut down to its file name
# and a UUID, the form of a simulator's identifier, becomes <UUID>. The path rule also
# shortens a URL to its scheme and last segment. The rest of the log and the Xcode result
# bundle are deleted.
#
# On the newest iOS a run whose only failures are time-outs of the simulator runs those tests
# once more, and that second run decides. tests/ci/timed-out-tests.sh says which they are. A
# warning and a line in the results name them, also when they pass.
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

# Run the tests with the arguments of run.sh and add what is kept of their log, $1, to the results.
run() {
    local log=$1 status=0
    shift
    # A job timeout may kill this script before it can summarize the log. Stream
    # only recognized XCTest events. Progress lines never count as passes.
    PROBE_SIMULATOR="$id" bash tests/ios/ReferenceApp/run.sh "$@" 2>&1 |
        tee "$log" | python3 -u -c '
import re, sys
with open("tests/ios/ReferenceApp/ReferenceAppTests.swift", "rb") as source:
    names = set(re.findall(rb"\bfunc\s+(test\w+)\(", source.read()))
event = re.compile(rb"Test Case \x27-\[ReferenceAppTests\.ReferenceAppTests (test\w+)\]\x27 "
                   rb"(started|(?:passed|failed|skipped) \([0-9.]+ seconds\))\.\r?\n")
for line in sys.stdin.buffer:
    match = event.fullmatch(line)
    if match and match[1] in names:
        print("Progress", match[1].decode("ascii"), match[2].split()[0].decode("ascii"))
' | tee -a artifacts/results.txt || status=$?
    grep -E "^Test Case .* (passed|failed|skipped) \\(|Executed [0-9]+ tests?" "$log" >> artifacts/results.txt || true
    if (( status != 0 )); then
        LC_ALL=C sed -nE \
            -e '/^(\/.*|<unknown>):[0-9]+: error: -\[[^]]+\] : /b keep' \
            -e '/^[[:space:]].* encountered an error \(/b keep' \
            -e '/^Restarting after unexpected exit, crash, or test timeout/b keep' \
            -e d \
            -e ':keep' \
            -e 's#(^|[^[:alnum:]._/-])/([^[:space:]/]*/)+#\1#g' \
            -e 's/[[:xdigit:]]{8}(-[[:xdigit:]]{4}){3}-[[:xdigit:]]{12}/<UUID>/g' \
            -e p "$log" >> artifacts/results.txt || true
    fi
    return "$status"
}

status=0
again=()
run "$work/run.log" "$app" ${cases[@]+"${cases[@]}"} || status=$?
if [[ $status != 0 && $runtime == newest ]]; then
    while read -r name; do again+=("$name"); done < <(bash "$(dirname "$0")/../ci/timed-out-tests.sh" \
        "$work/run.log" com.adamessenmacher.oahu.referenceapp ReferenceAppTests restarts)
    if (( ${#again[@]} > 0 )); then
        echo "Run once more after a time-out: ${again[*]}" >> artifacts/results.txt
        echo "::warning title=Tests run once more after a time-out::$device: ${again[*]}"
        status=0
        # The app stays installed, so that one that did not quit is not replaced first.
        run "$work/again.log" --installed "${again[@]/#/-only-testing:ReferenceAppTests/ReferenceAppTests/}" || status=$?
    fi
fi
# The live progress lines have already appeared in the job log.
sed '/^Progress /d' artifacts/results.txt
# XCTest can print every pass before returning an error. Check its status explicitly.
if (( status != 0 )); then exit "$status"; fi
# A test run once more may have passed before, so each name counts once, and the second run has to pass its own tests.
passed_in() { sed -nE 's/^Test Case (.*) passed \(.*/\1/p' "$1" | sort -u; }
passed=$(passed_in artifacts/results.txt | wc -l | tr -d ' ')
if [[ $count -le 0 || $passed != "$count" ]]; then
    echo "Expected $count passing simulator tests, found $passed" >&2
    exit 1
fi
if (( ${#again[@]} > 0 )); then
    expected=$(printf "'-[ReferenceAppTests.ReferenceAppTests %s]'\n" "${again[@]}" | sort -u)
    if [[ $(passed_in "$work/again.log") != "$expected" ]]; then
        echo "The second run did not pass exactly ${again[*]}" >&2
        exit 1
    fi
fi
