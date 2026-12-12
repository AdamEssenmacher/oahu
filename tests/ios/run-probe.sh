#!/usr/bin/env bash
set -euo pipefail

# Runs an iOS simulator app that prints a result line to stdout and exits, on a simulator of its own.
# The app prints a line starting with FAIL for a failure. Arguments after the pass line are passed to the app.
# With --ends-the-process, the pass line is what the app prints as it ends the process on purpose, such as a
# fail-fast message, so simctl's exit status is not read; the app must still end within the time limit.
usage='Usage: run-probe.sh [--ends-the-process] APP BUNDLE_ID PASS_LINE [APP_ARGUMENT...]'
ends_the_process=
if [[ ${1-} == --ends-the-process ]]; then
    ends_the_process=1
    shift
fi
# An empty pass line, or one with a line break, which grep reads as several patterns, could match output in which
# the app printed nothing.
if (( $# < 3 )) || [[ -z $1 || -z $2 || -z $3 || $3 == *$'\n'* ]]; then
    echo "$usage" >&2
    exit 2
fi
app=$1 bundle_id=$2 pass_line=$3
shift 3
if [[ ! -d $app ]]; then
    echo "No app bundle at $app." >&2
    exit 2
fi

# Runs a command and kills it once the limit passes. simctl forwards the signals it receives to the app, so a
# plain alarm, whose signal simctl would pass on, may not end it; the kill cannot be caught.
bounded() {
    local limit=$1
    shift
    perl -e '
        my $limit = shift;
        my $pid = fork // die "Could not fork: $!\n";
        if (!$pid) { exec @ARGV or die "Could not run $ARGV[0]: $!\n" }
        $SIG{ALRM} = sub { kill "KILL", $pid; waitpid $pid, 0; print STDERR "@ARGV[0..2] did not finish within $limit seconds.\n"; exit 124 };
        alarm $limit;
        waitpid $pid, 0;
        exit($? & 127 ? 128 + ($? & 127) : $? >> 8);
    ' "$limit" "$@"
}

# The runtime that came with the selected Xcode: the one whose version is that of its simulator SDK. Another
# installed runtime may be a beta or a device-specific one, so the choice does not depend on what else is there.
sdk_version=$(xcrun --sdk iphonesimulator --show-sdk-version)
if [[ ! $sdk_version =~ ^([0-9]+)\.([0-9]+) ]]; then
    echo "Unexpected iOS simulator SDK version '$sdk_version'." >&2
    exit 1
fi
runtime="com.apple.CoreSimulator.SimRuntime.iOS-${BASH_REMATCH[1]}-${BASH_REMATCH[2]}"
runtimes=$(xcrun simctl list runtimes -j)
# Xcode lists the device types newest first; the first iPhone is the newest one the runtime supports.
device_type=$(jq -r --arg id "$runtime" \
    'first(.runtimes[] | select(.identifier == $id and .isAvailable) | .supportedDeviceTypes[] | select(.productFamily == "iPhone") | .identifier) // empty' \
    <<< "$runtimes")
if [[ -z $device_type ]]; then
    echo "No available iOS $sdk_version simulator runtime ($runtime) with an iPhone device type. Installed runtimes:" >&2
    jq -r '.runtimes[] | "  \(.identifier) \(.version) available=\(.isAvailable)"' <<< "$runtimes" >&2
    exit 1
fi

work=$(mktemp -d)
device=
cleanup() {
    if [[ -n $device ]]; then
        bounded 60 xcrun simctl shutdown "$device" > /dev/null 2>&1 || true
        bounded 60 xcrun simctl delete "$device" || echo "Could not delete the simulator $device." >&2
    fi
    rm -rf "$work"
}
# Set before the simulator exists, so a failure to create it still removes the work directory.
trap cleanup EXIT
# A simulator of this run's own: nothing installed or printed by an earlier run is on it, and it is deleted after.
device=$(xcrun simctl create "oahu-probe-$$" "$device_type" "$runtime")
echo "Simulator $device: $device_type on $runtime."

if ! bounded 300 xcrun simctl bootstatus "$device" -b > "$work/boot.txt" 2>&1; then
    cat "$work/boot.txt" >&2
    echo "The simulator did not boot." >&2
    exit 1
fi
# The first install on a simulator just booted did not finish in two minutes on a hosted runner, so it has
# longer here and one more try: whether it was slow or stuck there is not known.
if ! bounded 300 xcrun simctl install "$device" "$app"; then
    echo "Installing again." >&2
    bounded 300 xcrun simctl install "$device" "$app"
fi

# The console carries the app's own stdout and stderr for this launch only, and simctl returns when the app
# exits. Output after the launch limit is not read.
timeout=${PROBE_TIMEOUT_SECONDS:-300}
status=0
bounded "$timeout" xcrun simctl launch --console-pty "$device" "$bundle_id" "$@" > "$work/console.txt" 2>&1 || status=$?
# The pseudo-terminal ends each line with a carriage return. .NET for iOS writes the console through NSLog,
# which puts the time, the process name and its process and thread IDs before each line. The time may end in
# a UTC offset, such as -0800.
tr -d '\r' < "$work/console.txt"
lines=$(tr -d '\r' < "$work/console.txt" |
    sed -E 's/^[0-9]{4}-[0-9]{2}-[0-9]{2} [0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]+([+-][0-9]{4})? [^[]+\[[0-9]+:[0-9a-f]+\] //')

if grep -q '^FAIL' <<< "$lines"; then
    echo "$bundle_id reported a failure." >&2
    exit 1
fi
if ! grep -qFx -e "$pass_line" <<< "$lines"; then
    if (( status == 124 )); then
        echo "$bundle_id did not print $pass_line within $timeout seconds." >&2
    else
        echo "$bundle_id ended without printing $pass_line (simctl exit status $status)." >&2
    fi
    exit 1
fi
if (( status == 124 )); then
    echo "$bundle_id printed $pass_line, but did not end within $timeout seconds." >&2
    exit 1
fi
if (( status != 0 )) && [[ -z $ends_the_process ]]; then
    echo "$bundle_id printed $pass_line, but simctl exited with status $status." >&2
    exit 1
fi
echo "$bundle_id passed."
