#!/usr/bin/env bash
set -euo pipefail
cd -P "$(dirname "$0")/../.."

export QT_QPA_PLATFORM=${QT_QPA_PLATFORM:-offscreen}
export QT_QUICK_BACKEND=${QT_QUICK_BACKEND:-software}
export CMAKE_BUILD_PARALLEL_LEVEL=${CMAKE_BUILD_PARALLEL_LEVEL:-3}

app=tests/qt/Editing
work="$PWD/artifacts/qt/Editing"
configuration=${1:-Debug}
build="$work/$configuration"
case $configuration in
    Debug)
        dotnet build "$app" -c Debug -p:OahuQtBuildDirectory="$build"
        executable="$app/bin/Debug/net11.0/Editing"
        ;;
    Release)
        dotnet publish "$app" -c Release -p:OahuQtBuildDirectory="$build" -o "$work/app"
        executable="$work/app/Editing"
        ;;
    *) echo 'Usage: bash tests/qt/editing.sh [Debug|Release]' >&2; exit 2 ;;
esac

cmake --build "$build" --target all_qmllint 2>&1 | tee "$build/qmllint.log"
if grep -iE '^(warning|error):' "$build/qmllint.log"; then
    exit 1
fi
timeout 45 "$executable" --check
