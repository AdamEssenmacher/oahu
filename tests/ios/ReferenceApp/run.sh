#!/usr/bin/env bash
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
work=$(mktemp -d)
app=$1
shift
id=${PROBE_SIMULATOR:-}
if [[ -z $id ]]; then
    id=$(bash "$here/../run-probe.sh" --start-simulator)
    trap 'bash "$here/../run-probe.sh" --delete-simulator "$id"' EXIT
fi
xcrun simctl bootstatus "$id" -b
xcrun simctl install "$id" "$app"
xcodebuild test -project "$here/ReferenceAppTests.xcodeproj" -scheme ReferenceAppTests \
    -destination "platform=iOS Simulator,id=$id" -derivedDataPath "$work/DerivedData" -parallel-testing-enabled NO "$@"
