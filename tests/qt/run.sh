#!/usr/bin/env bash
set -euo pipefail
cd -P "$(dirname "$0")/../.."

configuration=${1:-Debug}
case "$configuration" in
    Debug|Release) ;;
    *) echo 'Usage: bash tests/qt/run.sh [Debug|Release] [--run]' >&2; exit 2 ;;
esac
case "${2:-}" in
    ''|--run) ;;
    *) exit 2 ;;
esac

app=tests/qt/Counter
work="$PWD/artifacts/qt/$configuration"
export CMAKE_BUILD_PARALLEL_LEVEL=${CMAKE_BUILD_PARALLEL_LEVEL:-3}
options=(-c "$configuration" -p:OahuQtBuildDirectory="$work/build")
if [[ $configuration == Release ]]; then
    executable="$work/app/Counter"
    dotnet publish "$app" "${options[@]}" -o "$work/app"
else
    executable="$app/bin/Debug/net11.0/Counter"
    dotnet build "$app" "${options[@]}"
fi
if [[ ${2:-} == --run ]]; then
    exec "$executable"
fi

cmake --build "$work/build" --target native-counter integer-vectors all_qmllint
"$work/build/integer-vectors" tests/conformance/wire-format/vectors.json
ulimit -c 0
timeout 45 "$work/build/native-counter" --check
for mode in loop mismatch failed-open check; do
    timeout 45 "$executable" "--$mode"
done

for mode in fault late-fault; do
    status=0
    log="$work/$mode.log"
    timeout 30 "$executable" "--$mode" >"$log" 2>&1 || status=$?
    if [[ $status != 134 ]] || ! grep -Fxq 'EXPECTED Qt worker fault' "$log" ||
       ! grep -Fq 'An Oahu fault ended the app:' "$log"; then
        cat "$log" >&2
        exit 1
    fi
    echo "PASS Qt $mode ($status)"
done
