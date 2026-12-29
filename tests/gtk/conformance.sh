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
        generated="$app/obj/Debug/net11.0/vala"
        ;;
    Release)
        case $(uname -m) in
            aarch64) rid=linux-arm64 ;;
            x86_64) rid=linux-x64 ;;
            *) echo 'Expected Arm64 or x64 Linux' >&2; exit 2 ;;
        esac
        output="$work/app"
        dotnet publish "$app" -c Release -o "$output"
        generated="$app/obj/Release/net11.0/$rid/vala"
        ;;
    *) echo 'Usage: bash tests/gtk/conformance.sh [Debug|Release]' >&2; exit 2 ;;
esac

# Compile the same generated code against the recording port and the live exporter.
export G_DEBUG=fatal-warnings
ulimit -c 0
compiler=(valac --fatal-warnings --pkg gio-2.0 -d "$work" -X -Wno-discarded-qualifiers)
if [[ "$configuration" == Release ]]; then compiler+=(-X -O2); fi
model=(src/gtk/OahuGtk/*.vala "$generated"/*.vala)
"${compiler[@]}" --pkg json-glib-1.0 -o vectors src/gtk/OahuGtk/wire.vala "$app"/{fixtures,vectors}.vala
"$work/vectors" tests/conformance/wire-format/vectors.json
"${compiler[@]}" --pkg json-glib-1.0 -o sessions "${model[@]}" "$app"/{fixtures,sessions}.vala
"$work/sessions" tests/conformance/sessions/*.json
"${compiler[@]}" --library=oahu-gtk -X -fPIC -X -shared -o liboahu-gtk.so "${model[@]}" "$app/screens.vala"
cp "$work/liboahu-gtk.so" "$output/"
timeout 30 "$output/Conformance"
