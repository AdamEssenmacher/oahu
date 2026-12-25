#!/usr/bin/env bash
# Checks the time limits run-probe.sh takes and refuses, and how it reads a stop from the unified log, on Linux too: a
# stand-in for xcrun records each call, so no simulator is touched.
set -euo pipefail
script="$(cd "$(dirname "$0")" && pwd)/run-probe.sh"
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT
mkdir "$fixture/App.app"
export PATH="$fixture:$PATH"
export PROBE_SIMULATOR=00000000-0000-0000-0000-000000000000
unset PROBE_TIMEOUT_SECONDS

# A launch prints its process ID and the pass line and ends, or, for the app argument stall, does not end within any
# limit used here. A read of the unified log gives what LOG says: the stop's entry, only from the third read on, another
# stop's entry, a failure, first an entry that is cut short and then the whole one, or first nothing, after longer than
# the runner's whole wait, and then the entry. It gives an entry only to a read that asks for the launch's process.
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
        slow) if (( $(grep -c '^simctl spawn' "$CALLS") < 2 )); then sleep 32; message=; fi ;;
        truncated) if (( $(grep -c '^simctl spawn' "$CALLS") < 2 )); then echo '{"eventMessage":"PASS sta'; exit; fi ;;
        fails) echo 'log: no store' >&2; exit 1 ;;
    esac
    if [[ -n $message && $* == *'processID == 4242 AND '* ]]; then echo "{\"eventMessage\":\"$message\"}"; fi
    echo '{"count":1,"finished":1}'
fi
SH
chmod +x "$fixture/xcrun"

passed=0 failed=0
# Runs the runner and keeps its exit status, its output and the calls of xcrun in the folder RUN. OPTION, when set, goes
# before the app.
run() {
    local run=$1 actual=0
    shift
    mkdir -p "$run"
    : > "$run/calls"
    CALLS="$run/calls" bash "$script" ${OPTION:+"$OPTION"} "$fixture/App.app" example.app 'PASS stand-in' "$@" \
        > "$run/output" 2>&1 || actual=$?
    echo "$actual" > "$run/status"
}
# Expects of the run in the folder RUN its exit status, a line of its output, and whether it called xcrun: yes or no.
judge() {
    local run=$1 name=$2 status=$3 line=$4 called=$5 actual calls=no
    actual=$(< "$run/status")
    if [[ -s $run/calls ]]; then calls=yes; fi
    if [[ $actual == "$status" && $calls == "$called" ]] && grep -qFx -e "$line" "$run/output"; then
        passed=$((passed + 1))
    else
        failed=$((failed + 1))
        echo "FAILED $name: exit status $actual, expected $status; called xcrun: $calls, expected $called; expected the line '$line' in:" >&2
        cat "$run/output" >&2
    fi
}
# Runs the runner and judges it.
expect() {
    local name=$1 status=$2 line=$3 called=$4
    shift 4
    run "$fixture/last" "$@"
    judge "$fixture/last" "$name" "$status" "$line" "$called"
}

# The app would pass if it were launched, so a value that is let through fails its case and does not stall it.
for limit in 0.5 typo 0 -3 '' +5 ' 5' '5 ' 007 1000000 4294967296; do
    PROBE_TIMEOUT_SECONDS=$limit expect "the limit '$limit'" 2 \
        "PROBE_TIMEOUT_SECONDS must be a whole number of seconds from 1 to 999999; it is '$limit'." no
done
expect 'no limit given' 0 'example.app passed.' yes
PROBE_TIMEOUT_SECONDS=999999 expect 'the longest limit' 0 'example.app passed.' yes
PROBE_TIMEOUT_SECONDS=1 expect 'a stalled launch' 1 'example.app did not print PASS stand-in within 1 seconds.' yes stall

# Expects how many times the last run, or the one in the folder RUN, read the unified log: exactly COUNT times, or at
# least that many with a plus sign.
expect_reads() {
    local name=$1 count=$2 run=${3-$fixture/last} reads
    reads=$(grep -c '^simctl spawn' "$run/calls" || true)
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
# These two take the whole time the runner waits for an entry, so they run side by side.
LOG=slow run "$fixture/slow" &
LOG=other expect 'a log with another stop only' 1 \
    'example.app ended with PASS stand-in, but after 30 seconds the unified log has no such entry from process 4242:' yes
expect_reads 'a log with another stop only' 2+
wait
judge "$fixture/slow" 'a first read longer than the wait' 0 "The unified log has the stop's message." yes
expect_reads 'a first read longer than the wait' 2 "$fixture/slow"

echo "$passed passed, $failed failed."
(( failed == 0 ))
