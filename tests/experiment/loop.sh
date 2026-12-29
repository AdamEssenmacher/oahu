#!/usr/bin/env bash
# Experiment, not for main: run the reference app's whole suite twice, with the recording versions of the move and
# share tests in the places of the real ones, and keep the video, screenshots, log and samples of what fails.
# loop.sh APP OUTPUT new|image [SUITES] [XCODEBUILD ARGUMENT...]
# "new" makes a simulator for each suite, as the candidate's job does. "image" uses the hosted image's own, as the
# iOS host job does; on any other machine that simulator could be someone's.
set -uo pipefail
app=$1 out=$2 kind=$3 suites=${4:-2}
shift $(($# < 4 ? $# : 4))
if [[ $kind == image && -z ${GITHUB_ACTIONS:-} ]]; then
    echo 'Only a hosted runner has a simulator that is nobody'"'"'s.' >&2
    exit 2
fi
work=$(mktemp -d)
mkdir -p "$out"
id=
created=
cleanup() {
    if [[ -n $id ]]; then xcrun simctl shutdown "$id"; fi
    if [[ -n $created ]]; then xcrun simctl delete "$created"; fi
    id='' created=''
}
trap cleanup EXIT
runtime=$(xcrun simctl list runtimes --json | python3 -c '
import json, sys
found = [r for r in json.load(sys.stdin)["runtimes"] if r["isAvailable"] and r["platform"] == "iOS"
         and r["identifier"].endswith("iOS-" + r["version"].replace(".", "-"))]
print(max(found, key=lambda r: tuple(map(int, r["version"].split("."))))["identifier"])')
echo "$runtime, $(xcodebuild -version | head -1), simulator: $kind" | tee "$out/summary.txt"
xcodebuild build-for-testing -quiet -project tests/ios/ReferenceApp/ReferenceAppTests.xcodeproj \
    -scheme ReferenceAppTests -destination 'generic/platform=iOS Simulator' -derivedDataPath "$work/dd" || exit 1
run=$(ls "$work"/dd/Build/Products/*.xctestrun)

for ((i = 1; i <= suites; i++)); do
    if [[ $kind == image ]]; then
        id=$(bash tests/ios/run-probe.sh --find-simulator) || exit 1
    else
        id=$(xcrun simctl create "Experiment" "iPhone 18 Pro Max" "$runtime") || exit 1
        created=$id
    fi
    xcrun simctl bootstatus "$id" -b > /dev/null
    xcrun simctl install "$id" "$app"
    dir="$out/suite-$i"
    log="$dir/suite.log"
    mkdir -p "$dir"
    : > "$log"
    (
        stuck=0 failed=0
        while sleep 1; do
            pid=$(pgrep -f "$id/.*ShareExtension.appex/" | head -1)
            echo "$(date -u +%H:%M:%S) extension ${pid:-none}"
            count=$(grep -c 'PROBE .* STUCK [0-9]* s' "$log")
            if ((count > stuck)); then
                stuck=$count
                [[ -z $pid ]] || sample "$pid" 2 -file "$dir/extension-$count.sample.txt" > /dev/null 2>&1
            fi
            # The system's log of the last minutes, once the test has said its result.
            count=$(grep -cE 'RESULT .*(WRONG|STUCK|NO CELL)' "$log")
            if ((count > failed)); then
                failed=$count
                xcrun simctl spawn "$id" log show --style compact --info --last 4m 2> /dev/null \
                    | gzip > "$dir/system-$count.log.gz"
            fi
        done
    ) > "$dir/extension.txt" &
    watcher=$!
    status=0
    xcodebuild test-without-building -xctestrun "$run" -destination "id=$id" -parallel-testing-enabled NO \
        -resultBundlePath "$work/$i.xcresult" "$@" > "$log" 2>&1 || status=$?
    # A log still being written when the last test ends is let finish.
    sleep 20
    kill "$watcher"
    wait "$watcher" 2> /dev/null
    {
        echo "suite $i status $status load $(sysctl -n vm.loadavg) passed $(grep -c "' passed (" "$log")"
        grep -oE 'RESULT .*' "$log"
        grep -E "^Test Case .*' failed \(|encountered an error" "$log"
    } | cut -c1-250 | tee -a "$out/summary.txt"
    if ((status != 0)); then
        xcrun xcresulttool export attachments --path "$work/$i.xcresult" \
            --output-path "$dir/shots" > /dev/null
    fi
    cleanup
done
echo "finished after $((SECONDS / 60)) minutes" | tee -a "$out/summary.txt"
