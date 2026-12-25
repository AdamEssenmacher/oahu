#!/usr/bin/env bash
set -euo pipefail

# Runs an iOS simulator app that prints a result line to stdout and exits.
# It runs on a simulator of its own, which it creates and deletes, unless PROBE_SIMULATOR names one: then it runs
# there, after removing any app with the same bundle ID, and leaves the simulator as it is. A fresh simulator's
# first boot takes minutes on a hosted runner, so a job with several launches starts one simulator and shares it:
#   run-probe.sh --start-simulator         creates a simulator, starts its boot without waiting, prints its ID
#   run-probe.sh --delete-simulator ID     shuts that simulator down and deletes it
#   run-probe.sh --find-simulator          prints the ID of an iPhone simulator the machine already has, or fails
# --find-simulator is for a hosted runner, whose simulators are nobody's: a launch removes the app from the
# simulator it runs on. An image's own simulator booted in well under the minutes a fresh one took there.
# The app prints a line starting with FAIL for a failure. Arguments after the pass line are passed to the app.
# With --ends-the-process, the pass line is what the app prints as it ends the process on purpose, such as a
# fail-fast message, so simctl's exit status is not read; the app must still end within the time limit.
# With --logs-its-stop, which includes --ends-the-process, that line is a stop of Oahu's Swift, and the simulator's
# unified log must hold it too, from this launch, under the subsystem and category such a stop is logged with.
usage='Usage: run-probe.sh [--ends-the-process | --logs-its-stop] APP BUNDLE_ID PASS_LINE [APP_ARGUMENT...]
       run-probe.sh --start-simulator
       run-probe.sh --delete-simulator ID
       run-probe.sh --find-simulator'
ends_the_process=
logs_its_stop=
mode=run
case ${1-} in
    --ends-the-process)
        ends_the_process=1
        shift
        ;;
    --logs-its-stop)
        ends_the_process=1
        logs_its_stop=1
        shift
        ;;
    --start-simulator)
        if (( $# != 1 )); then
            echo "$usage" >&2
            exit 2
        fi
        mode=start
        ;;
    --find-simulator)
        if (( $# != 1 )); then
            echo "$usage" >&2
            exit 2
        fi
        mode='find'
        ;;
    --delete-simulator)
        if (( $# != 2 )) || [[ -z $2 ]]; then
            echo "$usage" >&2
            exit 2
        fi
        mode=delete
        ;;
esac
# An empty pass line, or one with a line break, which grep reads as several patterns, could match output in which
# the app printed nothing.
if [[ $mode == run ]]; then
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
    # Perl's alarm, which holds this limit below, sets none for 0, 0.5, a word or more than 100,000,000 seconds, and
    # a stalled launch would then never end. An empty value is refused too: only an unset one is the default.
    timeout=${PROBE_TIMEOUT_SECONDS-300}
    if [[ ! $timeout =~ ^[1-9][0-9]{0,5}$ ]]; then
        echo "PROBE_TIMEOUT_SECONDS must be a whole number of seconds from 1 to 999999; it is '$timeout'." >&2
        exit 2
    fi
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

# simctl reads words such as all and unavailable in place of an ID as every simulator of that kind, so anything
# that is not one simulator's ID is refused before it reaches simctl.
is_simulator_id() {
    [[ $1 =~ ^[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}$ ]]
}
delete_simulator() {
    if ! is_simulator_id "$1"; then
        echo "'$1' is not a simulator ID." >&2
        return 2
    fi
    bounded 60 xcrun simctl shutdown "$1" > /dev/null 2>&1 || true
    bounded 60 xcrun simctl delete "$1"
}
if [[ $mode == delete ]]; then
    delete_simulator "$2" || exit
    exit 0
fi

# Prints the runtime for the selected Xcode: the one of its simulator SDK's version, or, when the machine does not have
# it, the newest older one of the same major version. An image can have an Xcode before it has that Xcode's simulator
# runtime, and an app built with the newer SDK runs on the older runtime. A runtime newer than the SDK may be a beta, and
# one whose ID ends in more than its version is for one device, so neither is taken. After the runtime's ID and a space it
# prints the type of the newest iPhone that runtime supports: Xcode lists them newest first.
selected_runtime() {
    local sdk_version runtimes chosen
    sdk_version=$(xcrun --sdk iphonesimulator --show-sdk-version) || return 1
    if [[ ! $sdk_version =~ ^([0-9]+)\.([0-9]+) ]]; then
        echo "Unexpected iOS simulator SDK version '$sdk_version'." >&2
        return 1
    fi
    runtimes=$(xcrun simctl list runtimes -j) || return 1
    chosen=$(jq -r --argjson major "${BASH_REMATCH[1]}" --argjson minor "${BASH_REMATCH[2]}" '
        [.runtimes[]
            | select(.isAvailable)
            | .iphone = first(.supportedDeviceTypes[]? | select(.productFamily == "iPhone") | .identifier)
            | . + (.identifier | capture("SimRuntime\\.iOS-(?<major>[0-9]+)-(?<minor>[0-9]+)$") | map_values(tonumber))
            | select(.major == $major and .minor <= $minor)]
        | max_by(.minor) // empty
        | "\(.identifier) \(.iphone)"' <<< "$runtimes") || return 1
    if [[ -z $chosen ]]; then
        echo "No available iOS ${BASH_REMATCH[1]} simulator runtime with an iPhone, of version $sdk_version or older. Installed runtimes:" >&2
        jq -r '.runtimes[] | "  \(.identifier) \(.version) available=\(.isAvailable)"' <<< "$runtimes" >&2
        return 1
    fi
    if [[ ${chosen% *} != *.iOS-${BASH_REMATCH[1]}-${BASH_REMATCH[2]} ]]; then
        echo "No simulator runtime of the SDK's version, $sdk_version, so ${chosen% *} is used." >&2
    fi
    echo "$chosen"
}
if [[ $mode == find ]]; then
    runtime=$(selected_runtime) || exit 1
    runtime=${runtime% *}
    devices=$(xcrun simctl list devices available -j) || exit 1
    found=$(jq -r --arg id "$runtime" 'first(.devices[$id][]? | select(.name | startswith("iPhone")) | .udid) // empty' <<< "$devices") || exit 1
    if ! is_simulator_id "$found"; then
        echo "No available iPhone simulator on $runtime." >&2
        exit 1
    fi
    echo "Simulator $found, the machine's own, on $runtime." >&2
    echo "$found"
    exit 0
fi

# Creates a simulator and prints its ID. It is called in a command substitution, where a failed command does not
# end the script, so each step returns its own failure.
create_simulator() {
    local chosen runtime device_type created
    chosen=$(selected_runtime) || return 1
    runtime=${chosen% *}
    device_type=${chosen#* }
    created=$(xcrun simctl create "oahu-probe-$$" "$device_type" "$runtime") || return 1
    if ! is_simulator_id "$created"; then
        echo "simctl create printed '$created', which is not a simulator ID." >&2
        return 1
    fi
    echo "Simulator $created: $device_type on $runtime." >&2
    echo "$created"
}
if [[ $mode == start ]]; then
    device=$(create_simulator) || exit 1
    # The boot goes on after this returns; the launch that uses the simulator waits for it. Standard output carries
    # the ID alone.
    if ! bounded 120 xcrun simctl boot "$device" >&2; then
        delete_simulator "$device" || true
        echo "The simulator did not start to boot." >&2
        exit 1
    fi
    echo "$device"
    exit
fi

work=$(mktemp -d)
own_device=
cleanup() {
    if [[ -n $own_device ]]; then
        delete_simulator "$own_device" || echo "Could not delete the simulator $own_device." >&2
    fi
    rm -rf "$work"
}
# Set before the simulator exists, so a failure to create it still removes the work directory.
trap cleanup EXIT
if [[ -n ${PROBE_SIMULATOR-} ]]; then
    # A shared simulator: an earlier launch may have left this app on it, with its data, so it is removed first.
    # The console below carries this launch's output only.
    if ! is_simulator_id "$PROBE_SIMULATOR"; then
        echo "PROBE_SIMULATOR is '$PROBE_SIMULATOR', which is not a simulator ID." >&2
        exit 2
    fi
    device=$PROBE_SIMULATOR
    echo "Simulator $device, shared."
else
    # A simulator of this run's own: nothing installed or printed by an earlier run is on it, and it is deleted after.
    own_device=$(create_simulator) || exit 1
    device=$own_device
fi

# What the launch waits for before the app runs is timed, as it can be minutes on a hosted runner.
timed() {
    echo "$1 took $((SECONDS - started)) seconds."
    started=$SECONDS
}
started=$SECONDS
# A fresh simulator's first boot took between three and more than five minutes on a hosted runner.
if ! bounded 600 xcrun simctl bootstatus "$device" -b > "$work/boot.txt" 2>&1; then
    cat "$work/boot.txt" >&2
    echo "The simulator did not boot." >&2
    exit 1
fi
timed "The simulator's boot"
if [[ -z $own_device ]]; then
    bounded 60 xcrun simctl terminate "$device" "$bundle_id" > /dev/null 2>&1 || true
    # The first call that reaches a simulator's app installer after its boot is this one, and on a hosted runner
    # it did not finish in two minutes, though the launches after it took seconds. So it has what the install
    # below has: longer, and one more try.
    if ! bounded 300 xcrun simctl uninstall "$device" "$bundle_id"; then
        echo "Removing $bundle_id again." >&2
        if ! bounded 300 xcrun simctl uninstall "$device" "$bundle_id"; then
            echo "Could not remove $bundle_id from the shared simulator." >&2
            exit 1
        fi
    fi
    timed "Removing an earlier $bundle_id"
fi
# The first install on a simulator of the script's own, just booted, did not finish in two minutes on a hosted
# runner either, so it has longer here and one more try: whether it was slow or stuck there is not known.
if ! bounded 300 xcrun simctl install "$device" "$app"; then
    echo "Installing again." >&2
    bounded 300 xcrun simctl install "$device" "$app"
fi
timed "Installing $bundle_id"

# The console carries the app's own stdout and stderr for this launch only, and simctl returns when the app
# exits. Output after the launch limit is not read.
status=0
bounded "$timeout" xcrun simctl launch --console-pty "$device" "$bundle_id" "$@" > "$work/console.txt" 2>&1 || status=$?
# The pseudo-terminal ends each line with a carriage return. .NET for iOS writes the console through NSLog,
# which puts the time, the process name and its process and thread IDs before each line. The time may end in
# a UTC offset, such as -0800.
tr -d '\r' < "$work/console.txt"
# Swift puts the source file and line before the message it stops with, as in "Module/File.swift:12: Fatal error: ",
# which are removed too, so a pass line does not name a line number.
swift_location='s/^[^ :]+\.swift:[0-9]+: (Fatal error: )/\1/'
lines=$(tr -d '\r' < "$work/console.txt" |
    sed -E -e 's/^[0-9]{4}-[0-9]{2}-[0-9]{2} [0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]+([+-][0-9]{4})? [^[]+\[[0-9]+:[0-9a-f]+\] //' \
        -e "$swift_location")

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
if [[ -n $logs_its_stop ]]; then
    # simctl prints the app's process ID, by which this launch's entries are told from an earlier launch's on a shared
    # simulator.
    pid=$(sed -nE "s/^${bundle_id//./\\.}: ([0-9]+)\$/\1/p" <<< "$lines" | head -n 1)
    if [[ -z $pid ]]; then
        echo "simctl did not print the process ID of $bundle_id, so its log entries cannot be found." >&2
        exit 1
    fi
    # The app hands the entry to the log daemon and does not wait for it, so the entry may not be in the log yet when
    # the app has ended. A read without it is therefore repeated for a while; a read that fails, or whose
    # output is not JSON, is not. One read can take longer than the whole wait, so the wait is over only when a read that
    # started after it has not found the entry.
    log_wait=30
    log_deadline=$((SECONDS + log_wait))
    while true; do
        read_started=$SECONDS
        if ! bounded 120 xcrun simctl spawn "$device" log show --last 15m --style ndjson \
            --predicate "processID == $pid AND subsystem == \"com.adamessenmacher.oahu\" AND category == \"stop\"" \
            > "$work/log.txt" 2> "$work/log-errors.txt"; then
            cat "$work/log-errors.txt" >&2
            echo "Could not read the simulator's unified log." >&2
            exit 1
        fi
        if ! messages=$(jq -r '.eventMessage // empty' "$work/log.txt" | sed -E "$swift_location"); then
            echo "The simulator's unified log could not be parsed:" >&2
            cat "$work/log.txt" >&2
            exit 1
        fi
        if grep -qFx -e "$pass_line" <<< "$messages"; then
            break
        fi
        if (( read_started >= log_deadline )); then
            echo "$bundle_id ended with $pass_line, but after $log_wait seconds the unified log has no such entry from process $pid:" >&2
            cat "$work/log.txt" >&2
            exit 1
        fi
        sleep 1
    done
    echo "The unified log has the stop's message."
fi
echo "$bundle_id passed."
