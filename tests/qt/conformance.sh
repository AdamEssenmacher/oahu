#!/usr/bin/env bash
set -euo pipefail
cd -P "$(dirname "$0")/../.."

export QT_QPA_PLATFORM=${QT_QPA_PLATFORM:-offscreen}
export QT_QUICK_BACKEND=${QT_QUICK_BACKEND:-software}
export CMAKE_BUILD_PARALLEL_LEVEL=${CMAKE_BUILD_PARALLEL_LEVEL:-3}

app=tests/qt/Conformance
work="$PWD/artifacts/qt/Conformance"
case ${1:-Debug} in
    Debug)
        build="$work/Debug"
        dotnet build "$app" -c Debug -p:OahuQtBuildDirectory="$build"
        executable="$app/bin/Debug/net11.0/Conformance"
        ;;
    Release)
        build="$work/Release"
        dotnet publish "$app" -c Release -p:OahuQtBuildDirectory="$build" -o "$work/app"
        executable="$work/app/Conformance"
        ;;
    *) echo 'Usage: bash tests/qt/conformance.sh [Debug|Release]' >&2; exit 2 ;;
esac

cmake --build "$build" --target wire-vectors sessions
cmake --build "$build" --target all_qmllint 2>&1 | tee "$build/qmllint.log"
if grep -iE '^(warning|error):' "$build/qmllint.log"; then
    exit 1
fi

"$build/wire-vectors" tests/conformance/wire-format/vectors.json
"$build/sessions" tests/conformance/sessions/*.json
timeout 30 "$executable"
