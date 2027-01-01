#!/usr/bin/env bash
# Pack one matching set of local candidates. A package built on one host can serve both Linux RIDs.
set -euo pipefail
cd -P "$(dirname "$0")/../.."

feed=${1:-"$PWD/artifacts/gtk/feed"}
version=${2:-0.0.0-local}
mkdir -p "$feed"
feed=$(cd -P "$feed" && pwd)
for project in core/AdamE.Oahu build/AdamE.Oahu.Build gtk/AdamE.Oahu.Gtk; do
    dotnet pack "src/$project" -c Release -o "$feed" -p:Version="$version" -p:PackageVersion="$version"
done
