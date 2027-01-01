#!/usr/bin/env bash
set -euo pipefail

# Runs a Mac app that prints a result line and exits, and checks what it printed and how it ended.
# It runs the app's executable itself, not through `open`, so the output and the exit status are the app's own. An app
# built for x86_64 alone runs under Rosetta on Apple silicon. With --architecture, arm64 or x86_64, the app runs as that
# one, by arch: so a universal app, which runs as the Mac's own otherwise, runs under Rosetta on Apple silicon.
# The app passes if it exits with 0, prints PASS_LINE as a whole line exactly once, and prints no line starting with
# FAIL. Arguments after the pass line are passed to the app.
# With --ends-the-process, PASS_LINE is what the app prints as it ends the process on purpose, such as a fail-fast
# message: a signal must then have ended the app, as an abort does, and an exit with any status fails.
usage='Usage: run-smoke.sh [--ends-the-process] [--architecture arm64|x86_64] APP PASS_LINE [APP_ARGUMENT...]'
ends_the_process=
if [[ ${1-} == --ends-the-process ]]; then
    ends_the_process=1
    shift
fi
launch=()
if [[ ${1-} == --architecture ]]; then
    if [[ ${2-} != arm64 && ${2-} != x86_64 ]]; then
        echo "$usage" >&2
        exit 2
    fi
    launch=(arch "-$2")
    shift 2
fi
# An empty pass line, or one with a line break, which grep reads as several patterns, could match output in which
# the app printed nothing.
if (( $# < 2 )) || [[ -z $1 || -z $2 || $2 == *$'\n'* ]]; then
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
# "signal NUMBER" or "timeout".
bounded() {
    local limit=$1
    shift
    perl -e '
        my ($limit, $ended) = (shift, shift);
        sub ended { open my $file, ">", $ended or die "Could not write $ended: $!\n"; print $file "@_\n"; close $file }
        my $pid = fork // die "Could not fork: $!\n";
        if (!$pid) { exec { $ARGV[0] } @ARGV or die "Could not run $ARGV[0]: $!\n" }
        $SIG{ALRM} = sub { kill "KILL", $pid; waitpid $pid, 0; ended("timeout"); exit };
        alarm $limit;
        waitpid $pid, 0;
        ended($? & 127 ? "signal " . ($? & 127) : "exit " . ($? >> 8));
    ' "$limit" "$work/ended" "$@"
}

# After a run that crashed, as the ones with --ends-the-process do, AppKit can ask whether to reopen the app's windows
# and wait for the answer; the argument turns that off.
launch+=("$app/Contents/MacOS/$executable")
bounded "$timeout" "${launch[@]}" -ApplePersistenceIgnoreState YES "$@" > "$work/output.txt" 2>&1
cat "$work/output.txt"
ended=$(< "$work/ended")

if [[ $ended == timeout ]]; then
    echo "$name did not end within $timeout seconds." >&2
    exit 1
fi
if grep -q '^FAIL' "$work/output.txt"; then
    echo "$name reported a failure ($ended)." >&2
    exit 1
fi
count=$(grep -cFx -e "$pass_line" "$work/output.txt" || true)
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
echo "$name passed ($ended)."
