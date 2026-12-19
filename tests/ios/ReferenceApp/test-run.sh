#!/usr/bin/env bash
# Exercise the runner on Linux too, without launching Xcode or touching a real simulator.
set -euo pipefail
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT
mkdir "$fixture/ReferenceApp"
cp "$(dirname "$0")/run.sh" "$fixture/ReferenceApp/"
export PATH="$fixture:$PATH" WORKSPACE="$fixture/work space" LOG="$fixture/calls"

cat > "$fixture/mktemp" <<'SH'
#!/usr/bin/env bash
mkdir "$WORKSPACE" || exit 1
echo "$WORKSPACE"
SH
cat > "$fixture/run-probe.sh" <<'SH'
case "$1" in
    --start-simulator)
        echo start >> "$LOG"
        [[ $FAIL != start ]] || exit 12
        echo created ;;
    --delete-simulator)
        echo "delete $2" >> "$LOG"
        [[ $FAIL != delete && $FAIL != both ]] || exit 13 ;;
esac
SH
cat > "$fixture/xcrun" <<'SH'
#!/usr/bin/env bash
if [[ $FAIL == preinstalled ]]; then exit 15; fi
if [[ $2 == install && $FAIL == install ]]; then exit 14; fi
SH
cat > "$fixture/xcodebuild" <<'SH'
#!/usr/bin/env bash
set -eu
while [[ $1 != -derivedDataPath ]]; do shift; done
[[ $2 == "$WORKSPACE/DerivedData" ]]
mkdir -p "$2"
echo build >> "$LOG"
[[ $FAIL != test && $FAIL != both ]] || exit 65
SH
chmod +x "$fixture/mktemp" "$fixture/xcrun" "$fixture/xcodebuild"

check_run() {
    local status=0
    : > "$LOG"
    PROBE_SIMULATOR=$1 FAIL=$2 bash "$fixture/ReferenceApp/run.sh" "${5:-App.app}" > "$fixture/output" || status=$?
    if [[ $status != "$3" || $(cat "$LOG") != "$4" || -e $WORKSPACE ]]; then
        echo "Unexpected cleanup for simulator '$1', failure '$2', status $status" >&2
        cat "$fixture/output" "$LOG" >&2
        exit 1
    fi
}

check_run shared success 0 build
check_run shared install 14 ''
check_run shared preinstalled 0 build --installed
check_run '' preinstalled 2 '' --installed
check_run shared test 65 build
check_run '' start 12 start
check_run '' install 14 $'start\ndelete created'
check_run '' success 0 $'start\nbuild\ndelete created'
check_run '' test 65 $'start\nbuild\ndelete created'
check_run '' delete 13 $'start\nbuild\ndelete created'
check_run '' both 65 $'start\nbuild\ndelete created'
echo "Reference app runner cleanup passed."
