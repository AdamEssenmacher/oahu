#!/usr/bin/env bash
# Checks the time limits run-probe.sh takes and refuses, and how it reads a stop from the unified log, on Linux too: a
# stand-in for xcrun records each call, so no simulator is touched.
set -euo pipefail
script="$(cd "$(dirname "$0")" && pwd)/run-probe.sh"
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT
mkdir "$fixture/App.app"
export PATH="$fixture:$PATH" CALLS="$fixture/calls"
export PROBE_SIMULATOR=00000000-0000-0000-0000-000000000000
unset PROBE_TIMEOUT_SECONDS

# A launch prints its process ID and the pass line and ends, or, for the app argument stall, does not end within any
# limit used here. A read of the unified log gives what LOG says: the stop's entry, only from the third read on, another
# stop's entry, a failure, or first an entry that is cut short and then the whole one. It gives an entry only to a read
# that asks for the launch's process.
cat > "$fixture/xcrun" <<'SH'
#!/usr/bin/env bash
echo "$*" >> "$CALLS"
if [[ $2 == launch ]]; then
    if [[ ${*: -1} == stall ]]; then exec sleep 120; fi
    echo 'example.app: 4242'
    echo 'PASS stand-in'
elif [[ $2 == spawn ]]; then
    message='PASS stand-in'
    case ${LOG-} in
        late) if (( $(grep -c '^simctl spawn' "$CALLS") < 3 )); then message=; fi ;;
        other) message='PASS stand-in, but another' ;;
        truncated) if (( $(grep -c '^simctl spawn' "$CALLS") < 2 )); then echo '{"eventMessage":"PASS sta'; exit; fi ;;
        fails) echo 'log: no store' >&2; exit 1 ;;
    esac
    if [[ -n $message && $* == *'processID == 4242 AND '* ]]; then echo "{\"eventMessage\":\"$message\"}"; fi
    echo '{"count":1,"finished":1}'
fi
SH
chmod +x "$fixture/xcrun"

passed=0 failed=0
# Expects the runner's exit status, a line of its output, and whether it called xcrun: yes or no. OPTION, when set, goes
# before the app.
expect() {
    local name=$1 status=$2 line=$3 called=$4 actual=0 calls=no
    shift 4
    : > "$CALLS"
    bash "$script" ${OPTION:+"$OPTION"} "$fixture/App.app" example.app 'PASS stand-in' "$@" > "$fixture/output" 2>&1 || actual=$?
    if [[ -s $CALLS ]]; then calls=yes; fi
    if [[ $actual == "$status" && $calls == "$called" ]] && grep -qFx -e "$line" "$fixture/output"; then
        passed=$((passed + 1))
    else
        failed=$((failed + 1))
        echo "FAILED $name: exit status $actual, expected $status; called xcrun: $calls, expected $called; expected the line '$line' in:" >&2
        cat "$fixture/output" >&2
    fi
}

# The app would pass if it were launched, so a value that is let through fails its case and does not stall it.
for limit in 0.5 typo 0 -3 '' +5 ' 5' '5 ' 007 1000000 4294967296; do
    PROBE_TIMEOUT_SECONDS=$limit expect "the limit '$limit'" 2 \
        "PROBE_TIMEOUT_SECONDS must be a whole number of seconds from 1 to 999999; it is '$limit'." no
done
expect 'no limit given' 0 'example.app passed.' yes
PROBE_TIMEOUT_SECONDS=999999 expect 'the longest limit' 0 'example.app passed.' yes
PROBE_TIMEOUT_SECONDS=1 expect 'a stalled launch' 1 'example.app did not print PASS stand-in within 1 seconds.' yes stall

# Expects how many times the last run read the unified log: exactly COUNT times, or at least that many with a plus sign.
expect_reads() {
    local name=$1 count=$2 reads
    reads=$(grep -c '^simctl spawn' "$CALLS" || true)
    if [[ $reads == "$count" ]] || [[ $count == *+ ]] && (( reads >= ${count%+} )); then
        passed=$((passed + 1))
    else
        failed=$((failed + 1))
        echo "FAILED $name: the unified log was read $reads times, expected $count." >&2
    fi
}

export OPTION=--logs-its-stop
LOG=there expect 'a stop in the log' 0 "The unified log has the stop's message." yes
expect_reads 'a stop in the log' 1
LOG=late expect 'a stop that reaches the log late' 0 "The unified log has the stop's message." yes
expect_reads 'a stop that reaches the log late' 3
LOG=fails expect 'a log that cannot be read' 1 "Could not read the simulator's unified log." yes
expect_reads 'a log that cannot be read' 1
LOG=truncated expect 'a log that cannot be parsed' 1 "The simulator's unified log could not be parsed:" yes
expect_reads 'a log that cannot be parsed' 1
# This one takes the whole time the runner waits for an entry.
LOG=other expect 'a log with another stop only' 1 \
    'example.app ended with PASS stand-in, but after 30 seconds the unified log has no such entry from process 4242:' yes
expect_reads 'a log with another stop only' 2+

echo "$passed passed, $failed failed."
(( failed == 0 ))
