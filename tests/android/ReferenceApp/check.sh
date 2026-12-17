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
failed=()
for check in "${checks[@]}"; do
    echo "Running ${check##*/}"
    if python3 "$check" "$1"; then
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
