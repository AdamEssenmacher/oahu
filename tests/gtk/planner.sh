#!/usr/bin/env bash
set -euo pipefail
cd -P "$(dirname "$0")/../.."

configuration=${1:-Debug}
case "$configuration" in
    Debug|Release) ;;
    *) echo 'Usage: bash tests/gtk/planner.sh [Debug|Release] [--run]' >&2; exit 2 ;;
esac
case "${2:-}" in
    ''|--run) ;;
    *) exit 2 ;;
esac

app=samples/ReferenceApp/GNOME
work="$PWD/artifacts/gtk/Planner"

# Contracts and Shared consume the core package, just as in the mobile apps.
# Use a checkout-specific prerelease version to avoid a stale 0.0.0-local
# in the user's NuGet cache. The GTK host and generator build from source.
fingerprint=$(
    find Directory.Build.props Directory.Packages.props global.json src/core/AdamE.Oahu src/analyzers/AdamE.Oahu.Analyzers \
        \( -name bin -o -name obj \) -prune -o -type f -print0 |
        sort -z | xargs -0 sha256sum | sha256sum
)
version="0.0.0-gnome-g${fingerprint:0:16}"
dotnet pack src/core/AdamE.Oahu -c Release -o "$work/feed" -p:Version="$version"
options=(-c "$configuration" -p:OahuVersion="$version" -p:Version="$version"
    -p:RestoreConfigFile="$PWD/$app/NuGet.config")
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

ulimit -c 0
export G_DEBUG=fatal-warnings
data=$(mktemp -d)
trap 'rm -rf -- "$data"' EXIT
export XDG_DATA_HOME="$data"
fixture=$(tr -d - < /proc/sys/kernel/random/uuid)
if [[ -n ${OAHU_GTK_CAPTURE:-} ]]; then
    mkdir -p "$OAHU_GTK_CAPTURE"
fi
check() {
    timeout 45 "$executable" --check "$1" "$fixture"
}

check complete
test -s "$data/oahu/planner/test-$fixture.json"
check reopen
check verify
check edit
check edited
check recover
backup=("$data"/oahu/planner/test-invalid-"$fixture".json.*.bak)
[[ ${#backup[@]} == 1 ]]
printf '{' | cmp - "${backup[0]}"
check recovered
echo "PASS confirmed recovery kept the original bytes in one backup and survived restart"
