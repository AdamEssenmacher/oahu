#!/usr/bin/env bash
set -euo pipefail
cd -P "$(dirname "$0")/../.."

configuration=${1:-Debug}
case "$configuration" in
    Debug|Release) ;;
    *) echo 'Usage: bash tests/qt/planner.sh [Debug|Release] [--run]' >&2; exit 2 ;;
esac
case "${2:-}" in
    ''|--run) ;;
    *) exit 2 ;;
esac

export CMAKE_BUILD_PARALLEL_LEVEL=${CMAKE_BUILD_PARALLEL_LEVEL:-3}
app=samples/ReferenceApp/KDE
work="$PWD/artifacts/qt/Planner"

# Keep the cached host, generator and core in sync after source edits.
fingerprint=$(
    find Directory.Build.props Directory.Packages.props global.json src/core/AdamE.Oahu src/analyzers/AdamE.Oahu.Analyzers \
        src/qt src/hosts src/build \
        \( -name bin -o -name obj \) -prune -o -type f -print0 |
        sort -z | xargs -0 sha256sum | sha256sum
)
version="0.0.0-kde-g${fingerprint:0:16}"
# moc embeds the absolute paths of headers in the restored Qt package.
build="$work/$version/$configuration"
bash tests/qt/pack.sh "$work/feed" "$version"
options=(-c "$configuration" -p:OahuVersion="$version"
    -p:RestoreConfigFile="$PWD/$app/NuGet.config" -p:OahuQtBuildDirectory="$build")
if [[ $configuration == Release ]]; then
    dotnet publish "$app" "${options[@]}" -o "$work/app"
    executable="$work/app/OahuPlanner"
else
    dotnet build "$app" "${options[@]}"
    executable="$app/bin/Debug/net11.0/OahuPlanner"
fi

if [[ ${2:-} == --run ]]; then
    exec "$executable"
fi

cmake --build "$build" --target all_qmllint 2>&1 | tee "$build/qmllint.log"
if grep -iE '^(warning|error):' "$build/qmllint.log"; then
    exit 1
fi

export QT_QPA_PLATFORM=${QT_QPA_PLATFORM:-offscreen}
export QT_QUICK_BACKEND=${QT_QUICK_BACKEND:-software}
export QT_FORCE_STDERR_LOGGING=1
data=$(mktemp -d)
trap 'rm -rf -- "$data"' EXIT
export XDG_DATA_HOME="$data"
fixture=$(tr -d - < /proc/sys/kernel/random/uuid)
check() {
    timeout 45 "$executable" --check "$1" "$fixture" 2>&1 | tee "$build/$1.log"
    if grep -E 'qrc:/qt/qml/OahuPlanner/|TypeError:|ReferenceError:' "$build/$1.log"; then
        exit 1
    fi
}

check complete
test -s "$data/oahu/planner/test-$fixture.json"
check reopen
check verify
check edit
check recover
backup=("$data"/oahu/planner/test-invalid-"$fixture".json.*.bak)
[[ ${#backup[@]} == 1 && $(cat "${backup[0]}") == '{' ]]
