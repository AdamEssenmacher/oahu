#!/usr/bin/env bash
set -uo pipefail

# Tests run-smoke.sh without building anything: the arguments it refuses, and what it says of a stand-in app, a bundle
# whose executable is a shell script that prints and ends as its argument names. On Apple silicon it needs Rosetta.
#
# Usage: test-run-smoke.sh
if (( $# > 0 )); then
    echo 'Usage: test-run-smoke.sh' >&2
    exit 2
fi
script="$(cd "$(dirname "$0")" && pwd)/run-smoke.sh"
work=$(mktemp -d "${TMPDIR:-/tmp}/oahu-test-run-smoke.XXXXXX") || exit 1
trap 'rm -rf "$work"' EXIT
passed=0 failed=0

app="$work/StandIn.app"
mkdir -p "$app/Contents/MacOS"
cat > "$app/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleExecutable</key><string>stand-in</string>
</dict>
</plist>
PLIST
cat > "$app/Contents/MacOS/stand-in" <<'STANDIN'
#!/usr/bin/env bash
if [[ "$1 $2" != '-ApplePersistenceIgnoreState YES' ]]; then
    echo "FAIL the runner did not turn off AppKit's question about windows"
    exit 1
fi
line='PASS stand-in'
case $3 in
    pass) echo 'PASS one check'; echo "$line" ;;
    longer) echo "$line and more"; echo "Not $line" ;;
    twice) echo "$line"; echo "$line" ;;
    fail) echo 'FAIL one check'; echo "$line" ;;
    silent) ;;
    status) echo "$line"; exit 3 ;;
    signal) echo "$line"; kill -ABRT $$ ;;
    silent-signal) kill -ABRT $$ ;;
    machine) echo "$line, $(uname -m)" ;;
    hang) echo "$line"; echo $$ > "$STAND_IN_PID"; exec sleep 120 ;;
esac
STANDIN
chmod +x "$app/Contents/MacOS/stand-in"
export STAND_IN_PID="$work/pid"

# Runs the runner with the arguments after the first three, and expects the exit status and, in its output, the text.
expect() {
    local name=$1 status=$2 text=$3 output actual=0
    shift 3
    output=$(bash "$script" "$@" 2>&1) || actual=$?
    if (( actual == status )) && grep -qF -- "$text" <<< "$output"; then
        passed=$((passed + 1))
    else
        failed=$((failed + 1))
        printf 'FAILED %s: exit status %s, expected %s and "%s" in:\n%s\n' "$name" "$actual" "$status" "$text" "$output" >&2
    fi
}

# As expect, for an app that never ends: the runner must also have killed it. Only these runs have a short limit, so a
# busy machine fails no other.
expect_killed() {
    rm -f "$STAND_IN_PID"
    SMOKE_TIMEOUT_SECONDS=5 expect "$@"
    if [[ -s $STAND_IN_PID ]] && kill -0 "$(< "$STAND_IN_PID")" 2> /dev/null; then
        echo "FAILED $1: the app still runs." >&2
        failed=$((failed + 1))
        kill -KILL "$(< "$STAND_IN_PID")"
    fi
}

line='PASS stand-in'
usage='Usage: run-smoke.sh '
if ! arch -x86_64 /usr/bin/true; then
    echo 'test-run-smoke.sh: this Mac runs no x86_64 program, as Rosetta is not installed.' >&2
    exit 1
fi

expect 'no arguments' 2 "$usage"
expect 'no pass line' 2 "$usage" "$app"
expect 'no pass line for an end by a signal' 2 "$usage" --ends-the-process "$app"
expect 'an empty app' 2 "$usage" '' "$line" pass
expect 'an empty pass line' 2 "$usage" "$app" '' pass
expect 'a pass line with a line break' 2 "$usage" "$app" "$line"$'\n' pass
expect 'an app that is not there' 2 "No app bundle at $work/None.app." "$work/None.app" "$line" pass
expect 'no architecture' 2 "$usage" --architecture
expect 'an unknown architecture' 2 "$usage" --architecture x64 "$app" "$line" pass

# Each would leave the app without a limit, or is not a plain number. The app would pass if it were run.
for limit in 0 0.5 typo -1 +5 ' 5' '5 ' 007 1000000 4294967296; do
    SMOKE_TIMEOUT_SECONDS=$limit expect "the limit '$limit'" 2 \
        "SMOKE_TIMEOUT_SECONDS must be a whole number of seconds from 1 to 999999; it is '$limit'." "$app" "$line" pass
done
SMOKE_TIMEOUT_SECONDS='' expect 'an empty limit, which is the default' 0 'StandIn.app passed (exit 0).' "$app" "$line" pass
SMOKE_TIMEOUT_SECONDS=999999 expect 'the longest limit' 0 'StandIn.app passed (exit 0).' "$app" "$line" pass

expect 'the line once' 0 'StandIn.app passed (exit 0).' "$app" "$line" pass
expect 'the line inside longer lines' 1 "printed the line '$line' 0 times, not once (exit 0)." "$app" "$line" longer
expect 'the line twice' 1 "printed the line '$line' 2 times, not once (exit 0)." "$app" "$line" twice
expect 'no line' 1 "printed the line '$line' 0 times, not once (exit 0)." "$app" "$line" silent
expect 'a failure and the line' 1 'reported a failure (exit 0).' "$app" "$line" fail
expect 'the line and another exit status' 1 'did not exit with 0 (exit 3).' "$app" "$line" status
expect 'the line and a signal' 1 'did not exit with 0 (signal 6).' "$app" "$line" signal
expect_killed 'the line and no end' 1 'did not end within 5 seconds.' "$app" "$line" hang

expect 'an end by a signal' 0 'StandIn.app passed (signal 6).' --ends-the-process "$app" "$line" signal
expect 'an exit with 0 for an end by a signal' 1 'no signal ended it (exit 0).' --ends-the-process "$app" "$line" pass
expect 'another exit status for an end by a signal' 1 'no signal ended it (exit 3).' --ends-the-process "$app" "$line" status
expect 'a signal without the line' 1 "printed the line '$line' 0 times, not once (signal 6)." --ends-the-process "$app" "$line" silent-signal
expect_killed 'no end for an end by a signal' 1 'did not end within 5 seconds.' --ends-the-process "$app" "$line" hang

# The stand-in names the machine it runs as, which for x86_64 on Apple silicon is Rosetta's.
machine=$(uname -m)
expect 'no architecture asked for' 0 'StandIn.app passed (exit 0).' "$app" "$line, $machine" machine
expect 'the architecture x86_64' 0 'StandIn.app passed (exit 0).' --architecture x86_64 "$app" "$line, x86_64" machine
if [[ $machine == arm64 ]]; then
    expect 'the architecture arm64' 0 'StandIn.app passed (exit 0).' --architecture arm64 "$app" "$line, arm64" machine
fi
expect 'an end by a signal, as x86_64' 0 'StandIn.app passed (signal 6).' --ends-the-process --architecture x86_64 "$app" "$line" signal

echo "$passed passed, $failed failed."
(( failed == 0 ))
