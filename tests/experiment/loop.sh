#!/usr/bin/env bash
# Experiment, not for main: run the move and share probes on new simulators until the time is up, and keep XCTest's
# video and screenshots, the simulator's log and a sample of the extension's process for the runs that fail.
# loop.sh APP OUTPUT MINUTES [ROUNDS]
set -uo pipefail
app=$1 out=$2 minutes=$3 rounds=${4:-99}
work=$(mktemp -d)
mkdir -p "$out"
id=
cleanup() {
    if [[ -n $id ]]; then
        xcrun simctl shutdown "$id"
        xcrun simctl delete "$id"
    fi
}
trap cleanup EXIT
runtime=$(xcrun simctl list runtimes --json | python3 -c '
import json, sys
found = [r for r in json.load(sys.stdin)["runtimes"] if r["isAvailable"] and r["platform"] == "iOS"
         and r["identifier"].endswith("iOS-" + r["version"].replace(".", "-"))]
print(max(found, key=lambda r: tuple(map(int, r["version"].split("."))))["identifier"])')
echo "$runtime, $(xcodebuild -version | head -1)" | tee "$out/summary.txt"
xcodebuild build-for-testing -quiet -project tests/ios/ReferenceApp/ReferenceAppTests.xcodeproj \
    -scheme ReferenceAppTests -destination 'generic/platform=iOS Simulator' -derivedDataPath "$work/dd" || exit 1
run=$(ls "$work"/dd/Build/Products/*.xctestrun)

probe() { # NAME TEST
    local name=$1 log="$work/$1.log" result="$work/$1.xcresult" status=0 watcher start
    start=$(date '+%Y-%m-%d %H:%M:%S')
    : > "$log"
    (
        done_with=0
        while sleep 1; do
            pid=$(pgrep -f "$id/.*ShareExtension.appex/" | head -1)
            echo "$(date -u +%H:%M:%S) extension ${pid:-none}"
            count=$(grep -c 'PROBE .* STUCK [0-9]* s' "$log")
            if (( count > done_with )); then
                done_with=$count
                [[ -z $pid ]] || sample "$pid" 2 -file "$work/$name.sample-$count.txt" > /dev/null 2>&1
            fi
        done
    ) > "$work/$name.process.txt" &
    watcher=$!
    xcodebuild test-without-building -xctestrun "$run" -destination "id=$id" -resultBundlePath "$result" \
        "-only-testing:ReferenceAppTests/ReferenceAppTests/$2" > "$log" 2>&1 || status=$?
    kill "$watcher"
    wait "$watcher" 2> /dev/null
    local line
    line=$(grep -o 'RESULT .*' "$log" | tail -1)
    echo "$name status $status load $(sysctl -n vm.loadavg) ${line:-no result: $(grep -E 'error|encountered' "$log" | head -1 | cut -c1-200)}" \
        | tee -a "$out/summary.txt"
    if (( status != 0 )); then
        mkdir -p "$out/$name"
        mv "$work/$name".* "$out/$name/"
        xcrun xcresulttool export attachments --path "$out/$name/$name.xcresult" --output-path "$out/$name/shots" > /dev/null
        rm -r -- "${out:?}/${name:?}/${name:?}.xcresult"
        xcrun simctl spawn "$id" log show --style compact --info --start "$start" 2> /dev/null | gzip > "$out/$name/system.log.gz"
    else
        cp "$log" "$out/$name.passed.log"
        cp "$work/$name.process.txt" "$out/$name.passed.process.txt"
    fi
}

for ((i = 1; i <= rounds && SECONDS < minutes * 60; i++)); do
    id=$(xcrun simctl create "Experiment" "iPhone 18 Pro Max" "$runtime") || exit 1
    xcrun simctl boot "$id"
    xcrun simctl bootstatus "$id" -b > /dev/null
    xcrun simctl install "$id" "$app"
    probe "$i-move-1" testProbeMove
    probe "$i-share-cold" testProbeShare
    probe "$i-move-2" testProbeMove
    probe "$i-share-warm" testProbeShare
    cleanup
    id=
done
echo "finished after $((SECONDS / 60)) minutes" | tee -a "$out/summary.txt"
