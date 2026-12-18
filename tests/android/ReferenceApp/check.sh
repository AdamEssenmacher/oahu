#!/usr/bin/env bash
# A selected emulator only. The resize case changes the virtual display temporarily.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
[[ $# == 1 || $# == 3 ]] && [[ $1 =~ ^emulator-[0-9]+$ ]] || {
    echo "Usage: check.sh emulator-PORT [FEED VERSION]" >&2
    exit 2
}
python3 "$here/../../ios/ReferenceApp/check_guides.py"
bash "$here/run.sh" "$@"
case "$(adb -s "$1" shell getprop ro.build.version.sdk | tr -d '\r')" in
    28)
        bash "$here/reader/install.sh" "$1"
        trap 'adb -s "$1" uninstall com.adamessenmacher.testreader' EXIT
        export OAHU_API28_READER=1
        checks=( "$here"/check_{counter,editing,task_links,planner_journey}.py )
        ;;
    *) checks=( "$here"/check_*.py ) ;;
esac
# With REFERENCE_EVIDENCE naming a folder, a failed check leaves a folder of its own name there:
#   output.txt       what the check printed
#   last-screen.xml  the last accessibility tree the check read, so what it saw when it gave up
#   logcat.txt       the device's log from the start of the check
#   after.png        the screen once the check ended, after any display setting it restores
# A check that passes leaves none. Collecting never changes a check's result.
serial=$1
evidence=${REFERENCE_EVIDENCE:-}
if [[ -n $evidence ]]; then
    mkdir -p "$evidence"
    # A long check's first lines must still be in the log when it fails.
    adb -s "$serial" logcat -G 16M || true
fi
run_check() {
    local kept started status
    if [[ -z $evidence ]]; then
        python3 "$1" "$serial"
        return
    fi
    kept="$evidence/$(basename "$1" .py)"
    rm -rf "$kept"
    mkdir -p "$kept"
    started=$(adb -s "$serial" shell "date '+%m-%d %H:%M:%S.000'" | tr -d '\r')
    REFERENCE_LAST_SCREEN="$kept/last-screen.xml" PYTHONUNBUFFERED=1 python3 "$1" "$serial" 2>&1 | tee "$kept/output.txt"
    status=${PIPESTATUS[0]}
    if (( status == 0 )); then
        rm -rf "$kept"
        return 0
    fi
    # The whole log when the device did not give the time or does not take it.
    { [[ $started =~ ^[0-9]{2}-[0-9]{2}\ [0-9:.]+$ ]] && adb -s "$serial" logcat -d -T "$started" > "$kept/logcat.txt" 2>&1; } ||
        adb -s "$serial" logcat -d > "$kept/logcat.txt" 2>&1 || true
    adb -s "$serial" exec-out screencap -p > "$kept/after.png" 2>/dev/null || true
    [[ -s $kept/after.png ]] || rm -f "$kept/after.png"
    echo "Kept the evidence of ${1##*/} in $kept"
    return "$status"
}
failed=()
for check in "${checks[@]}"; do
    echo "Running ${check##*/}"
    if run_check "$check"; then
        result=PASS
    else
        result=FAIL
        failed+=("${check##*/}")
    fi
    if [[ -n ${REFERENCE_RESULTS:-} ]]; then
        echo "$result ${check##*/}" >> "$REFERENCE_RESULTS"
    fi
done
if (( ${#failed[@]} )); then
    echo "Failed: ${failed[*]}" >&2
    exit 1
fi
echo "Passed ${#checks[@]} Android reference checks"
