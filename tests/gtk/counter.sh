#!/usr/bin/env bash
set -euo pipefail
cd -P "$(dirname "$0")/../.."

app=tests/gtk/Counter
configuration=${1:-Debug}
work="$PWD/artifacts/gtk/Counter/$configuration"
case "${2:-}" in
    ''|--run|--native) ;;
    *) echo 'Usage: bash tests/gtk/counter.sh [Debug|Release] [--run|--native]' >&2; exit 2 ;;
esac
case "$configuration" in
    Debug)
        dotnet build "$app" -c Debug
        dotnet msbuild "$app/Counter.csproj" -t:OahuCheckNative -v:minimal
        intermediate="$app/obj/Debug/net11.0"
        output="$app/bin/Debug/net11.0"
        ;;
    Release)
        case $(uname -m) in
            aarch64) rid=linux-arm64 ;;
            x86_64) rid=linux-x64 ;;
            *) echo 'Expected Arm64 or x64 Linux' >&2; exit 2 ;;
        esac
        output="$work/app"
        dotnet publish "$app" -c Release -o "$output"
        intermediate="$app/obj/Release/net11.0/$rid"
        ;;
    *) echo 'Expected Debug or Release' >&2; exit 2 ;;
esac

native="$intermediate/gtk/build"
case "${2:-}" in
    --run) exec "$output/Counter" ;;
    --native) exec "$native/native-counter" ;;
esac

ulimit -c 0
export G_DEBUG=fatal-warnings
cmp "$native/liboahu-gtk.so" "$output/liboahu-gtk.so"
"$native/wire-integers" tests/conformance/wire-format/vectors.json
if [[ -n ${OAHU_GTK_CAPTURE:-} ]]; then
    mkdir -p "$OAHU_GTK_CAPTURE/native" "$OAHU_GTK_CAPTURE/hosted"
    OAHU_GTK_CAPTURE="$OAHU_GTK_CAPTURE/native" timeout 30 "$native/native-counter" --check
    export OAHU_GTK_CAPTURE="$OAHU_GTK_CAPTURE/hosted"
else
    timeout 30 "$native/native-counter" --check
fi
for mode in mismatch failed-open exit check; do
    timeout 30 "$output/Counter" "--$mode"
done
