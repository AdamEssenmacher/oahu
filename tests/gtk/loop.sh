#!/usr/bin/env bash
set -euo pipefail
cd -P "$(dirname "$0")/../.."

app=tests/gtk/Loop
configuration=${1:-Debug}
work="$PWD/artifacts/gtk/Loop/$configuration"
case "$configuration" in
    Debug)
        dotnet build "$app" -c Debug
        executable="$app/bin/Debug/net11.0/Loop"
        ;;
    Release)
        dotnet publish "$app" -c Release -o "$work/app"
        executable="$work/app/Loop"
        ;;
    *) echo 'Usage: bash tests/gtk/loop.sh [Debug|Release]' >&2; exit 2 ;;
esac

mkdir -p "$work"
ulimit -c 0
export G_DEBUG=fatal-warnings
for mode in loop workers exit-race startup; do
    timeout 30 "$executable" "--$mode"
done

# Each fault must reach the handler on the originating thread and end the process.
for mode in fault late-fault callback-fault; do
    status=0
    log="$work/$mode.log"
    timeout 30 "$executable" "--$mode" >"$log" 2>&1 || status=$?
    if [[ $status != 134 ]] || ! grep -Fxq "EXPECTED GLib --$mode" "$log" ||
       ! grep -Fq 'An Oahu fault ended the app:' "$log"; then
        cat "$log" >&2
        exit 1
    fi
    echo "PASS GLib $mode ($status)"
done
