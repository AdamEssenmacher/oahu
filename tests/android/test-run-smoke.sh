#!/usr/bin/env bash
set -euo pipefail

runner="$(dirname "$0")/run-smoke.sh"
test_dir=$(mktemp -d)
trap 'rm -rf "$test_dir"' EXIT
export PATH="$test_dir:$PATH"
export POLL_COUNT_FILE="$test_dir/polls"

cat > "$test_dir/adb" <<'ADB'
#!/usr/bin/env bash
set -euo pipefail

read -r polls < "$POLL_COUNT_FILE"
case "$*" in
    'install -r smoke.apk'|'shell am force-stop '*|'logcat -b main -c')
        ;;
    'shell am start -n '*)
        case "$SMOKE_CASE" in
            missing_activity)
                echo 'Starting: Intent'
                echo 'Error: Activity class does not exist.' >&2
                ;;
            failed_launch)
                echo 'adb: device offline' >&2
                exit 1
                ;;
        esac
        ;;
    'shell pidof '*)
        case "$SMOKE_CASE:$polls" in
            slow_startup_poll:0)
                sleep 3
                echo gone
                ;;
            delayed_start:0|late_result:1|late_result:2|crash:1|stalled_diagnostics:1|never_started:*) echo gone ;;
            *) echo 1234 ;;
        esac
        ;;
    'logcat -b main -d -v raw -s OahuJniSmoke:I')
        echo "$((polls + 1))" > "$POLL_COUNT_FILE"
        case "$SMOKE_CASE:$polls" in
            delayed_start:1|late_result:2|stalled_poll:1|slow_startup_poll:1) echo PASS ;;
            # Both ADB calls finish in time, but together they cross the startup grace period.
            slow_startup_poll:0) sleep 3 ;;
            late_result:1) exit 1 ;;
            stalled_poll:0) exec sleep 20 ;;
            missing_activity:0) echo 'FAIL log polling started after a rejected launch' ;;
            failed_probe:0) echo 'FAIL example failure' ;;
        esac
        ;;
    'logcat -b main -d')
        echo 'main diagnostics'
        if [[ $SMOKE_CASE == stalled_diagnostics ]]; then
            exec sleep 20
        fi
        ;;
    'logcat -b crash -d') echo 'crash diagnostics' ;;
    *)
        echo "Unexpected adb arguments: $*" >&2
        exit 2
        ;;
esac
ADB
chmod +x "$test_dir/adb"

check() {
    local scenario=$1 expected_status=$2 output status=0
    shift 2
    echo 0 > "$POLL_COUNT_FILE"
    # Bound the test itself in case the runner stops enforcing an adb timeout.
    output=$(SMOKE_CASE="$scenario" perl -e 'alarm 15; exec @ARGV or die $!' bash "$runner" smoke.apk 2>&1) || status=$?
    if [[ $status != "$expected_status" ]]; then
        printf '%s returned %s (expected %s)\n%s\n' "$scenario" "$status" "$expected_status" "$output" >&2
        exit 1
    fi
    local expected
    for expected in "$@"; do
        if [[ $output != *"$expected"* ]]; then
            printf '%s did not report %s\n%s\n' "$scenario" "$expected" "$output" >&2
            exit 1
        fi
    done
    printf 'Passed %s\n' "$scenario"
}

check delayed_start 0 'Oahu JNI smoke passed.'
check slow_startup_poll 0 'Oahu JNI smoke passed.'
check late_result 0 'Oahu JNI smoke passed.'
check stalled_poll 0 'Oahu JNI smoke passed.'
check missing_activity 1 'The smoke activity did not start.' 'Error: Activity class does not exist.'
check failed_launch 1 'The smoke activity did not start.' 'adb: device offline'
check failed_probe 1 'FAIL example failure'
check crash 1 'The smoke process is missing and did not log PASS or FAIL.' 'main diagnostics' 'crash diagnostics'
check stalled_diagnostics 1 'The smoke process is missing and did not log PASS or FAIL.' 'main diagnostics' 'crash diagnostics'
check never_started 1 'The smoke process is missing and did not log PASS or FAIL.' 'main diagnostics' 'crash diagnostics'
