#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
device=${1:?Pass the UDID of a dedicated iPhone simulator}
build=${2:-$(mktemp -d)}
echo "Results in $build"
xcodebuild test -project Probe.xcodeproj -scheme Probe -derivedDataPath "$build" \
    -destination "platform=iOS Simulator,id=$device" -parallel-testing-enabled NO
container=$(xcrun simctl get_app_container "$device" org.oahu.probe.swiftui data)
for trace in events swap reset; do
    echo "Trace for $trace"
    cat "$container/Documents/$trace.txt"
done
