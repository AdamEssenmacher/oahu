#!/usr/bin/env bash
set -euo pipefail

# Runs a Mac app that prints a result line and exits, and checks what it printed and how it ended.
# It runs the app's executable itself, not through `open`, so the output and the exit status are the app's own. An app
# built for x86_64 alone runs under Rosetta on Apple silicon.
# The app passes if it exits with 0, prints PASS_LINE as a whole line exactly once, and prints no line starting with
# FAIL. Arguments after the pass line are passed to the app.
# With --ends-the-process, PASS_LINE is what the app prints as it ends the process on purpose, such as a fail-fast
# message: a signal must then have ended the app, as an abort does, and an exit with any status fails.
# With --logs-its-stop, which includes --ends-the-process, that line is a stop of Oahu's Swift. PASS_LINE then leaves
# out the source file and line Swift puts before "Fatal error:", and the Mac's unified log must hold the line as the app
# printed it, from this launch's process, under the subsystem and category such a stop is logged with.
usage='Usage: run-smoke.sh [--ends-the-process | --logs-its-stop] APP PASS_LINE [APP_ARGUMENT...]'
ends_the_process=
logs_its_stop=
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
esac
# An empty pass line, or one with a line break, which grep reads as several patterns, could match output in which
# the app printed nothing. A second option, or one that does not exist, is not an app.
if (( $# < 2 )) || [[ -z $1 || $1 == --* || -z $2 || $2 == *$'\n'* ]]; then
    echo "$usage" >&2
    exit 2
fi
# Perl's alarm, which holds the limit below, sets none for 0, 0.5, a word or more than 100,000,000 seconds, and the
# app would then run without a limit.
timeout=${SMOKE_TIMEOUT_SECONDS:-300}
if [[ ! $timeout =~ ^[1-9][0-9]{0,5}$ ]]; then
    echo "SMOKE_TIMEOUT_SECONDS must be a whole number of seconds from 1 to 999999; it is '$timeout'." >&2
    exit 2
fi
# How long a stop's entry has to reach the unified log. The runner's test shortens it.
log_wait=${SMOKE_LOG_WAIT_SECONDS:-30}
if [[ ! $log_wait =~ ^[1-9][0-9]{0,5}$ ]]; then
    echo "SMOKE_LOG_WAIT_SECONDS must be a whole number of seconds from 1 to 999999; it is '$log_wait'." >&2
    exit 2
fi
# What reads the unified log. The runner's test names a stand-in, because a script cannot write to the log under a
# subsystem. The full path, because zsh has a builtin of this name.
log_command=${SMOKE_LOG_COMMAND:-/usr/bin/log}
app=$1 pass_line=$2
shift 2
if [[ ! -d $app ]]; then
    echo "No app bundle at $app." >&2
    exit 2
fi
name=$(basename "$app")
executable=$(plutil -extract CFBundleExecutable raw -o - "$app/Contents/Info.plist")

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

# Runs a command and kills it once the limit passes. It writes how the command ended to $work/ended: "exit STATUS",
# "signal NUMBER" or "timeout", and the command's process ID to $work/pid.
bounded() {
    local limit=$1
    shift
    perl -e '
        my ($limit, $work) = (shift, shift);
        sub record { my ($name, $text) = @_; open my $file, ">", "$work/$name" or die "Could not write $work/$name: $!\n"; print $file "$text\n"; close $file }
        sub ended { record("ended", @_) }
        my $pid = fork // die "Could not fork: $!\n";
        if (!$pid) { exec { $ARGV[0] } @ARGV or die "Could not run $ARGV[0]: $!\n" }
        record("pid", $pid);
        $SIG{ALRM} = sub { kill "KILL", $pid; waitpid $pid, 0; ended("timeout"); exit };
        alarm $limit;
        waitpid $pid, 0;
        ended($? & 127 ? "signal " . ($? & 127) : "exit " . ($? >> 8));
    ' "$limit" "$work" "$@"
}

started=$(date '+%Y-%m-%d %H:%M:%S%z')
# After a run that crashed, as the ones with --ends-the-process do, AppKit can ask whether to reopen the app's windows
# and wait for the answer; the argument turns that off.
bounded "$timeout" "$app/Contents/MacOS/$executable" -ApplePersistenceIgnoreState YES "$@" > "$work/output.txt" 2>&1
cat "$work/output.txt"
ended=$(< "$work/ended")
pid=$(< "$work/pid")
# A line number changes with any edit above the stop, so a pass line does not name one.
if [[ -n $logs_its_stop ]]; then
    sed -E 's/^[^ :]+\.swift:[0-9]+: (Fatal error: )/\1/' "$work/output.txt" > "$work/lines.txt"
else
    cp "$work/output.txt" "$work/lines.txt"
fi

if [[ $ended == timeout ]]; then
    echo "$name did not end within $timeout seconds." >&2
    exit 1
fi
if grep -q '^FAIL' "$work/output.txt"; then
    echo "$name reported a failure ($ended)." >&2
    exit 1
fi
count=$(grep -cFx -e "$pass_line" "$work/lines.txt" || true)
if (( count != 1 )); then
    echo "$name printed the line '$pass_line' $count times, not once ($ended)." >&2
    exit 1
fi
if [[ -n $ends_the_process ]]; then
    if [[ $ended != signal\ * ]]; then
        echo "$name printed the line, but no signal ended it ($ended)." >&2
        exit 1
    fi
elif [[ $ended != 'exit 0' ]]; then
    echo "$name printed the line, but did not exit with 0 ($ended)." >&2
    exit 1
fi
if [[ -n $logs_its_stop ]]; then
    number=$(grep -nFx -e "$pass_line" "$work/lines.txt" | cut -d: -f1)
    stop=$(sed -n "${number}p" "$work/output.txt")
    # The pass line also matches a line that never had a file and a line number.
    if [[ ! $stop =~ ^[^\ :]+\.swift:[0-9]+:\  ]]; then
        echo "$name printed the line and ended ($ended), but without the source file and line number a stop of Swift starts with: '$stop'." >&2
        exit 1
    fi
    # The app hands the entry to the log daemon and does not wait for it, so the entry may not be in the log yet when
    # the app has ended. A read without it is therefore repeated for a while; a read that fails, or whose output is not
    # JSON, is not. One read can take longer than the whole wait, so the wait is over only when a read that started after
    # it has not found the entry. The start time leaves out an earlier process that had the same ID.
    reads=0
    log_deadline=$((SECONDS + log_wait))
    while true; do
        read_started=$SECONDS
        reads=$((reads + 1))
        bounded "$timeout" "$log_command" show --start "$started" --style ndjson \
            --predicate "processID == $pid AND subsystem == \"com.adamessenmacher.oahu\" AND category == \"stop\"" \
            > "$work/log.txt" 2> "$work/log-errors.txt"
        log_ended=$(< "$work/ended")
        if [[ $log_ended != 'exit 0' ]]; then
            cat "$work/log-errors.txt" >&2
            echo "$name ended as it should, but the unified log could not be read ($log_ended, with a limit of $timeout seconds)." >&2
            exit 1
        fi
        # The last line counts the entries and is not one.
        logged=$(jq -r --arg stop "$stop" 'select(.eventMessage == $stop) | "yes"' "$work/log.txt")
        if [[ -n $logged ]]; then
            break
        fi
        if (( read_started >= log_deadline )); then
            echo "$name printed the line and ended ($ended), but after $log_wait seconds the unified log has no entry '$stop' from process $pid under the subsystem com.adamessenmacher.oahu and the category stop. It has:" >&2
            cat "$work/log.txt" >&2
            exit 1
        fi
        sleep 1
    done
    echo "The unified log has the line from process $pid (reads: $reads)."
fi
echo "$name passed ($ended)."
