#!/usr/bin/env bash
# A selected emulator only. The resize case changes the virtual display temporarily.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
[[ $# == 1 || $# == 3 ]] && [[ $1 =~ ^emulator-[0-9]+$ ]] || {
    echo "Usage: check.sh emulator-PORT [FEED VERSION]" >&2
    exit 2
}
python3 "$here/../../ios/ReferenceApp/check_guides.py"
OAHU_CHECK_PREVIEWS=1 bash "$here/run.sh" "$@"
case "$(adb -s "$1" shell getprop ro.build.version.sdk | tr -d '\r')" in
    28)
        bash "$here/reader/install.sh" "$1"
        trap 'adb -s "$1" uninstall com.adamessenmacher.testreader' EXIT
        export OAHU_API28_READER=1
        checks=( "$here"/check_{counter,editing,task_links,planner_journey}.py )
        ;;
    *)
        # A later check could fail before restarting the app and capture a
        # revealed form. Keep password last even if the device refuses cleanup.
        checks=()
        for check in "$here"/check_*.py; do
            [[ ${check##*/} == check_password.py ]] || checks+=("$check")
        done
        checks+=("$here/check_password.py")
        ;;
esac
# With REFERENCE_EVIDENCE naming a folder, a failed check leaves a folder of its own name there:
#   output.txt       what the check printed
#   last-screen.xml  the last accessibility tree the check read, so what it saw when it gave up
#   logcat.txt       the device's log from the start of the check
#   after.png        the screen once the check ended, after any display setting it restores
# A passed check and the password check leave none. Collecting never changes a check's result.
serial=$1
evidence=${REFERENCE_EVIDENCE:-}
# Bound diagnostic calls and cleanup so an unresponsive device cannot prevent recording a result.
evidence_adb() {
    python3 -c '
import subprocess, sys
try:
    sys.exit(subprocess.run(sys.argv[2:], timeout=float(sys.argv[1])).returncode)
except subprocess.TimeoutExpired:
    print("adb %s took longer than %s s" % (" ".join(sys.argv[5:]), sys.argv[1]), file=sys.stderr)
    sys.exit(124)
' "${REFERENCE_EVIDENCE_TIMEOUT:-30}" adb -s "$serial" "$@"
}
if [[ -n $evidence ]] && ! mkdir -p "$evidence"; then
    echo "Could not make the evidence folder $evidence; the checks run without keeping evidence." >&2
    evidence=
fi
if [[ -n $evidence ]]; then
    # A long check's first lines must still be in the log when it fails.
    evidence_adb logcat -G 16M || true
fi
run_check() {
    local kept started status
    # A failed visibility check can leave a revealed password on screen.
    # Keep its status and safe assertions only, even if a previous run left files.
    if [[ ${1##*/} == check_password.py ]]; then
        if [[ -n $evidence ]]; then
            rm -rf -- "$evidence/check_password" || echo "Could not clear earlier password evidence" >&2
        fi
        REFERENCE_LAST_SCREEN='' python3 "$1" "$serial"
        status=$?
        if (( status != 0 )); then
            evidence_adb shell am force-stop com.adamessenmacher.referenceapp ||
                echo "Could not close the password form" >&2
        fi
        return "$status"
    fi
    if [[ -z $evidence ]]; then
        python3 "$1" "$serial"
        return
    fi
    kept="$evidence/$(basename "$1" .py)"
    # A folder that cannot be cleared or made keeps nothing of this check, which still runs.
    if ! { rm -rf "$kept" && mkdir -p "$kept"; }; then
        echo "Could not make $kept; ${1##*/} runs without keeping evidence." >&2
        python3 "$1" "$serial"
        return
    fi
    started=$(evidence_adb shell "date '+%m-%d %H:%M:%S.000'" | tr -d '\r')
    REFERENCE_LAST_SCREEN="$kept/last-screen.xml" PYTHONUNBUFFERED=1 python3 "$1" "$serial" 2>&1 | tee "$kept/output.txt"
    status=${PIPESTATUS[0]}
    if (( status == 0 )); then
        rm -rf "$kept"
        return 0
    fi
    # The whole log when the device did not give the time or does not take it.
    { [[ $started =~ ^[0-9]{2}-[0-9]{2}\ [0-9:.]+$ ]] && evidence_adb logcat -d -T "$started" > "$kept/logcat.txt" 2>&1; } ||
        evidence_adb logcat -d > "$kept/logcat.txt" 2>&1 || true
    # A capture that failed or stopped part way keeps no picture rather than an unreadable one.
    { evidence_adb exec-out screencap -p > "$kept/after.png" 2>/dev/null && [[ -s $kept/after.png ]]; } ||
        rm -f "$kept/after.png"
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
