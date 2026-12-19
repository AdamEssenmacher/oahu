#!/usr/bin/env bash
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
app=$1
shift
id=${PROBE_SIMULATOR:-}
# CI installs in a separate step so a failed install remains eligible for retry.
if [[ $app == --installed && -z $id ]]; then
    echo '--installed requires PROBE_SIMULATOR' >&2
    exit 2
fi
created=
work=$(mktemp -d)
cleanup() {
    local status=$? cleanup_status=0
    if [[ -n $created ]]; then
        bash "$here/../run-probe.sh" --delete-simulator "$created" || cleanup_status=$?
    fi
    rm -rf -- "$work" || cleanup_status=$?
    # Keep the original test failure if cleanup also failed.
    if (( status == 0 )); then exit "$cleanup_status"; fi
}
trap cleanup EXIT
echo "Temporary Xcode workspace (removed on exit) $work"
if [[ -z $id ]]; then
    id=$(bash "$here/../run-probe.sh" --start-simulator)
    created=$id
fi
if [[ $app != --installed ]]; then
    xcrun simctl bootstatus "$id" -b
    xcrun simctl install "$id" "$app"
fi
xcodebuild test -project "$here/ReferenceAppTests.xcodeproj" -scheme ReferenceAppTests \
    -destination "platform=iOS Simulator,id=$id" -derivedDataPath "$work/DerivedData" -parallel-testing-enabled NO "$@"
