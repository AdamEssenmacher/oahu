#!/usr/bin/env bash
set -uo pipefail

# Tests run-smoke.sh without building anything: the arguments it refuses, and what it says of a stand-in app, a bundle
# whose executable is a shell script that prints and ends as its argument names. A stand-in for the `log` command reads
# what that app "logged" from a file, because a script cannot write to the unified log under a subsystem.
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
stop='Module/File.swift:12: Fatal error: Stand-in.'
# Adds an entry to the stand-in's log: a process ID, a subsystem, a category and a message.
log() { jq -nc --arg pid "$1" --arg subsystem "$2" --arg category "$3" --arg message "$4" \
    '{processID: ($pid | tonumber), subsystem: $subsystem, category: $category, eventMessage: $message}' >> "$STAND_IN_LOG"; }
oahu=com.adamessenmacher.oahu
case $3 in
    pass) echo 'PASS one check'; echo "$line" ;;
    longer) echo "$line and more"; echo "Not $line" ;;
    twice) echo "$line"; echo "$line" ;;
    fail) echo 'FAIL one check'; echo "$line" ;;
    silent) ;;
    status) echo "$line"; exit 3 ;;
    signal) echo "$line"; kill -ABRT $$ ;;
    silent-signal) kill -ABRT $$ ;;
    hang) echo "$line"; echo $$ > "$STAND_IN_PID"; exec sleep 120 ;;
    stop) echo 'Before.'; log $$ $oahu stop "$stop"; echo "$stop"; kill -ABRT $$ ;;
    stop-exits) log $$ $oahu stop "$stop"; echo "$stop"; exit 134 ;;
    stop-twice) log $$ $oahu stop "$stop"; echo "$stop"; echo "$stop"; kill -ABRT $$ ;;
    stop-unprinted) log $$ $oahu stop "$stop"; kill -ABRT $$ ;;
    stop-bare) log $$ $oahu stop "${stop#*: }"; echo "${stop#*: }"; kill -ABRT $$ ;;
    stop-printed-bare) log $$ $oahu stop "$stop"; echo "${stop#*: }"; kill -ABRT $$ ;;
    stop-logged-bare) log $$ $oahu stop "${stop#*: }"; echo "$stop"; kill -ABRT $$ ;;
    stop-unlogged) echo "$stop"; kill -ABRT $$ ;;
    stop-elsewhere)
        log 1 $oahu stop "$stop"
        log $$ com.example stop "$stop"
        log $$ $oahu other "$stop"
        log $$ $oahu stop "${stop/12/13}"
        log $$ $oahu stop "$stop And more."
        echo "$stop"
        kill -ABRT $$ ;;
esac
STANDIN
# The stand-in for `log`: it prints the entries the predicate selects, and the count, as `log show --style ndjson` does.
# STAND_IN_LOG_MODE makes it find nothing in the first six reads, find nothing in a first read that takes
# longer than the wait of the runs that use it, fail or not end.
cat > "$work/log" <<'STANDIN'
#!/usr/bin/env bash
echo read >> "$STAND_IN_READS"
if [[ "$1 $2 $4 $5 $6" != 'show --start --style ndjson --predicate' ]] ||
    [[ ! $3 =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}\ [0-9]{2}:[0-9]{2}:[0-9]{2}[+-][0-9]{4}$ ]] ||
    [[ ! $7 =~ ^processID\ ==\ ([0-9]+)\ AND\ subsystem\ ==\ \"([a-z.]+)\"\ AND\ category\ ==\ \"([a-z]+)\"$ ]]; then
    echo "The stand-in for log does not know: $*" >&2
    exit 64
fi
case ${STAND_IN_LOG_MODE-} in
    late) if (( $(wc -l < "$STAND_IN_READS") < 7 )); then echo '{"count":0,"finished":1}'; exit; fi ;;
    slow) if (( $(wc -l < "$STAND_IN_READS") < 2 )); then sleep 3; echo '{"count":0,"finished":1}'; exit; fi ;;
    fail) echo 'log: Stand-in failure.' >&2; exit 77 ;;
    # Twice the limit of the run that uses it, so a read with a longer limit than the app's ends and fails the case.
    hang) echo $$ > "$STAND_IN_PID"; exec sleep 30 ;;
esac
jq -c --argjson pid "${BASH_REMATCH[1]}" --arg subsystem "${BASH_REMATCH[2]}" --arg category "${BASH_REMATCH[3]}" \
    'select(.processID == $pid and .subsystem == $subsystem and .category == $category)' "$STAND_IN_LOG"
echo '{"count":1,"finished":1}'
STANDIN
chmod +x "$app/Contents/MacOS/stand-in" "$work/log"
# Only the runs that name these have them.
unset KILLED_AFTER STAND_IN_LOG_MODE SMOKE_TIMEOUT_SECONDS SMOKE_LOG_WAIT_SECONDS
export STAND_IN_PID="$work/pid" STAND_IN_LOG="$work/entries" STAND_IN_READS="$work/reads" SMOKE_LOG_COMMAND="$work/log"

# Runs the runner with the arguments after the first three, and expects the exit status and, in its output, the text.
expect() {
    local name=$1 status=$2 text=$3 output actual=0
    shift 3
    : > "$STAND_IN_LOG"
    : > "$STAND_IN_READS"
    output=$(bash "$script" "$@" 2>&1) || actual=$?
    if (( actual == status )) && grep -qF -- "$text" <<< "$output"; then
        passed=$((passed + 1))
    else
        failed=$((failed + 1))
        printf 'FAILED %s: exit status %s, expected %s and "%s" in:\n%s\n' "$name" "$actual" "$status" "$text" "$output" >&2
    fi
}

# As expect, for an app or a log read that never ends: the runner must also have killed it. Only these runs have a short
# limit, so a busy machine fails no other.
expect_killed() {
    rm -f "$STAND_IN_PID"
    SMOKE_TIMEOUT_SECONDS=${KILLED_AFTER:-5} expect "$@"
    if [[ -s $STAND_IN_PID ]] && kill -0 "$(< "$STAND_IN_PID")" 2> /dev/null; then
        echo "FAILED $1: what never ends still runs." >&2
        failed=$((failed + 1))
        kill -KILL "$(< "$STAND_IN_PID")"
    fi
}

line='PASS stand-in'
usage='Usage: run-smoke.sh '
expect 'no arguments' 2 "$usage"
expect 'no pass line' 2 "$usage" "$app"
expect 'no pass line for an end by a signal' 2 "$usage" --ends-the-process "$app"
expect 'an empty app' 2 "$usage" '' "$line" pass
expect 'an empty pass line' 2 "$usage" "$app" '' pass
expect 'a pass line with a line break' 2 "$usage" "$app" "$line"$'\n' pass
expect 'an app that is not there' 2 "No app bundle at $work/None.app." "$work/None.app" "$line" pass

# Each would leave the app without a limit, or is not a plain number. The app would pass if it were run.
for limit in 0 0.5 typo -1 +5 ' 5' '5 ' 007 1000000 4294967296; do
    SMOKE_TIMEOUT_SECONDS=$limit expect "the limit '$limit'" 2 \
        "SMOKE_TIMEOUT_SECONDS must be a whole number of seconds from 1 to 999999; it is '$limit'." "$app" "$line" pass
done
SMOKE_TIMEOUT_SECONDS='' expect 'an empty limit, which is the default' 0 'StandIn.app passed (exit 0).' "$app" "$line" pass
SMOKE_TIMEOUT_SECONDS=999999 expect 'the longest limit' 0 'StandIn.app passed (exit 0).' "$app" "$line" pass
for wait in 0 0.5 typo 1000000; do
    SMOKE_LOG_WAIT_SECONDS=$wait expect "the wait '$wait'" 2 \
        "SMOKE_LOG_WAIT_SECONDS must be a whole number of seconds from 1 to 999999; it is '$wait'." "$app" "$line" pass
done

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

# Expects how often the last run read the log: exactly COUNT times, or at least COUNT times for COUNT+.
expect_reads() {
    local reads
    reads=$(wc -l < "$STAND_IN_READS")
    if (( reads == ${2%+} )) || { [[ $2 == *+ ]] && (( reads > ${2%+} )); }; then
        passed=$((passed + 1))
    else
        failed=$((failed + 1))
        echo "FAILED $1: the runner read the log $((reads)) times, expected $2." >&2
    fi
}

stop='Fatal error: Stand-in.'
expect 'both options' 2 "$usage" --ends-the-process --logs-its-stop "$app" "$stop" stop
expect 'both options, the other way round' 2 "$usage" --logs-its-stop --ends-the-process "$app" "$stop" stop
expect 'an option that does not exist' 2 "$usage" --logs-its-stops "$app" "$stop" stop
expect 'no pass line for a logged stop' 2 "$usage" --logs-its-stop "$app"
expect 'a logged stop' 0 'StandIn.app passed (signal 6).' --logs-its-stop "$app" "$stop" stop
expect_reads 'a logged stop' 1
# The default wait, which seven reads a second apart fit in.
SMOKE_LOG_WAIT_SECONDS='' STAND_IN_LOG_MODE=late expect 'an entry that is late' 0 'StandIn.app passed (signal 6).' --logs-its-stop "$app" "$stop" stop
expect_reads 'an entry that is late' 7
# The first read ends after the wait, so the second starts after it: the entry still counts then, and no third read
# looks for one that is not there.
SMOKE_LOG_WAIT_SECONDS=2 STAND_IN_LOG_MODE=slow expect 'a first read longer than the wait' 0 'StandIn.app passed (signal 6).' \
    --logs-its-stop "$app" "$stop" stop
expect_reads 'a first read longer than the wait' 2
SMOKE_LOG_WAIT_SECONDS=2 STAND_IN_LOG_MODE=slow expect 'a first read longer than the wait and no entry' 1 'after 2 seconds the unified log has no entry' \
    --logs-its-stop "$app" "$stop" stop-unlogged
expect_reads 'a first read longer than the wait and no entry' 2
expect 'a stop without the option, whose line has a file and a line number' 1 "printed the line '$stop' 0 times, not once (signal 6)." \
    --ends-the-process "$app" "$stop" stop
expect_reads 'a stop without the option' 0
SMOKE_LOG_WAIT_SECONDS=2 expect 'a stop that is not logged' 1 "after 2 seconds the unified log has no entry 'Module/File.swift:12: $stop' from process " \
    --logs-its-stop "$app" "$stop" stop-unlogged
expect_reads 'a stop that is not logged' 2+
SMOKE_LOG_WAIT_SECONDS=2 expect 'entries of another process, subsystem, category or message' 1 'after 2 seconds the unified log has no entry' \
    --logs-its-stop "$app" "$stop" stop-elsewhere
no_place="without the source file and line number a stop of Swift starts with: '$stop'."
expect 'a stop printed and logged without its file and line number' 1 "$no_place" --logs-its-stop "$app" "$stop" stop-bare
expect_reads 'a stop printed and logged without its file and line number' 0
expect 'a stop printed without its file and line number' 1 "$no_place" --logs-its-stop "$app" "$stop" stop-printed-bare
SMOKE_LOG_WAIT_SECONDS=2 expect 'a stop logged without its file and line number' 1 \
    "after 2 seconds the unified log has no entry 'Module/File.swift:12: $stop' from process " --logs-its-stop "$app" "$stop" stop-logged-bare
expect 'a logged stop that is not printed' 1 "printed the line '$stop' 0 times, not once (signal 6)." --logs-its-stop "$app" "$stop" stop-unprinted
expect 'a logged stop printed twice' 1 "printed the line '$stop' 2 times, not once (signal 6)." --logs-its-stop "$app" "$stop" stop-twice
expect 'a logged stop and an exit' 1 'no signal ended it (exit 134).' --logs-its-stop "$app" "$stop" stop-exits
SMOKE_TIMEOUT_SECONDS='' STAND_IN_LOG_MODE=fail expect 'a log that cannot be read' 1 'the unified log could not be read (exit 77, with a limit of 300 seconds).' \
    --logs-its-stop "$app" "$stop" stop
# The app must end within this limit too, so it is longer than the others.
KILLED_AFTER=15 STAND_IN_LOG_MODE=hang expect_killed 'a log read that does not end' 1 'the unified log could not be read (timeout, with a limit of 15 seconds).' \
    --logs-its-stop "$app" "$stop" stop

echo "$passed passed, $failed failed."
(( failed == 0 ))
