#!/usr/bin/env bash
set -euo pipefail
cd -P "$(dirname "$0")/../.."

app=tests/gtk/Conformance
configuration=${1:-Debug}
work="$PWD/artifacts/gtk/Conformance/$configuration"
mkdir -p "$work"
case "$configuration" in
    Debug)
        dotnet build "$app" -c Debug
        output="$app/bin/Debug/net11.0"
        native="$app/obj/Debug/net11.0/gtk/build"
        ;;
    Release)
        case $(uname -m) in
            aarch64) rid=linux-arm64 ;;
            x86_64) rid=linux-x64 ;;
            *) echo 'Expected Arm64 or x64 Linux' >&2; exit 2 ;;
        esac
        output="$work/app"
        dotnet publish "$app" -c Release -o "$output"
        native="$app/obj/Release/net11.0/$rid/gtk/build"
        ;;
    *) echo 'Usage: bash tests/gtk/conformance.sh [Debug|Release]' >&2; exit 2 ;;
esac

export G_DEBUG=fatal-warnings
ulimit -c 0
cmp "$native/liboahu-gtk.so" "$output/liboahu-gtk.so"
"$native/vectors" tests/conformance/wire-format/vectors.json
"$native/sessions" tests/conformance/sessions/*.json
timeout 30 "$output/Conformance"
