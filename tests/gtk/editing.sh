#!/usr/bin/env bash
set -euo pipefail
cd -P "$(dirname "$0")/../.."

app=tests/gtk/Editing
case "${1:-Debug}" in
    Debug)
        dotnet build "$app" -c Debug
        output="$app/bin/Debug/net11.0"
        ;;
    Release)
        output="$PWD/artifacts/gtk/Editing/Release/app"
        dotnet publish "$app" -c Release -o "$output"
        ;;
    *) echo 'Expected Debug or Release' >&2; exit 2 ;;
esac

case "${2:-}" in
    --run) exec "$output/Editing" ;;
    '') ulimit -c 0
        G_DEBUG=fatal-warnings timeout 45 "$output/Editing" --check ;;
    *) echo 'Usage: bash tests/gtk/editing.sh [Debug|Release] [--run]' >&2; exit 2 ;;
esac
