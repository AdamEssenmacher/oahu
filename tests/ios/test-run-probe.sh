#!/usr/bin/env bash
# Checks the time limits run-probe.sh takes and refuses, on Linux too: a stand-in for xcrun records each call, so no
# simulator is touched.
set -euo pipefail
script="$(cd "$(dirname "$0")" && pwd)/run-probe.sh"
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT
mkdir "$fixture/App.app"
export PATH="$fixture:$PATH" CALLS="$fixture/calls"
export PROBE_SIMULATOR=00000000-0000-0000-0000-000000000000
unset PROBE_TIMEOUT_SECONDS

# A launch prints the pass line and ends, or, for the app argument stall, does not end within any limit used here.
cat > "$fixture/xcrun" <<'SH'
#!/usr/bin/env bash
echo "$*" >> "$CALLS"
if [[ $2 == launch ]]; then
    if [[ ${*: -1} == stall ]]; then exec sleep 120; fi
    echo 'PASS stand-in'
fi
SH
chmod +x "$fixture/xcrun"

passed=0 failed=0
# Expects the runner's exit status, a line of its output, and whether it called xcrun: yes or no.
expect() {
    local name=$1 status=$2 line=$3 called=$4 actual=0 calls=no
    shift 4
    : > "$CALLS"
    bash "$script" "$fixture/App.app" example.app 'PASS stand-in' "$@" > "$fixture/output" 2>&1 || actual=$?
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

echo "$passed passed, $failed failed."
(( failed == 0 ))
