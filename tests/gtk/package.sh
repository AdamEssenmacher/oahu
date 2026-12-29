#!/usr/bin/env bash
# Restore a clean consumer outside the repository, using only the local Oahu packages.
set -euo pipefail
cd -P "$(dirname "$0")/../.."

root=$(mktemp -d /tmp/oahu-gtk.XXXXXXXX)
trap 'rm -rf -- "$root"' EXIT
work="$root/first screen"
mkdir -p "$work/App" "$work/Shared" "$work/feed"
version=${2:-0.0.0-local}
case $# in
    0) bash tests/gtk/pack.sh "$work/feed" "$version" ;;
    2)
        for name in AdamE.Oahu AdamE.Oahu.Build AdamE.Oahu.Gtk; do
            cp "$1/$name.$version.nupkg" "$work/feed/"
        done ;;
    *) echo 'Usage: bash tests/gtk/package.sh [FEED VERSION]' >&2; exit 2 ;;
esac
cp global.json samples/GtkCounter/{Directory.Packages.props,NuGet.config} "$work/"
cp samples/GtkCounter/App/{*.csproj,*.cs,*.vala,meson.build,meson.options} "$work/App/"
cp samples/GtkCounter/Shared/{*.csproj,*.cs} "$work/Shared/"
cd "$work"
# Keep the Native AOT toolchain's package paths free of spaces.
export OahuVersion="$version" NUGET_PACKAGES="$root/packages"
ulimit -c 0
case $(uname -m) in
    x86_64) rid=linux-x64 ;;
    aarch64) rid=linux-arm64 ;;
    *) echo 'Expected Linux x64 or Arm64' >&2; exit 2 ;;
esac

check() {
    local native="$1/gtk" app=$2 name key
    for name in AdamE.Oahu AdamE.Oahu.Build AdamE.Oahu.Gtk; do
        key=${name,,}
        cmp "feed/$name.$version.nupkg" "$NUGET_PACKAGES/$key/${version,,}/$key.${version,,}.nupkg"
    done
    grep -Fxq "$NUGET_PACKAGES/adame.oahu.gtk/${version,,}/OahuGtk/model.vala" "$native/models.txt"
    test -s "$native/generated/CounterViewModel.vala"
    cmp "$native/build/liboahu-gtk.so" "$app/liboahu-gtk.so"
    ldd "$app/liboahu-gtk.so" > libraries.log
    grep -Fq 'libgtk-4.so' libraries.log
    if grep -E 'libadwaita|not found' libraries.log; then exit 1; fi
    G_DEBUG=fatal-warnings OAHU_GTK_CHECK=1 timeout 45 "$app/App" 2>&1 | tee run.log
    grep -Fxq 'PASS GTK counter 41 -> 42 -> 41' run.log
}

dotnet build App -c Debug
dotnet msbuild App/App.csproj -t:OahuCheckNative -v:minimal
check App/obj/Debug/net11.0 App/bin/Debug/net11.0
echo "PASS $rid packaged GTK Debug"
dotnet publish App -c Release -o "$work/publish"
mkdir isolated
cp publish/App publish/liboahu-gtk.so isolated/
check "App/obj/Release/net11.0/$rid" isolated
echo "PASS $rid packaged GTK Native AOT"

sed -i '/Include="AdamE.Oahu.Build"/d' App/App.csproj
if dotnet build App -c Debug > missing.log 2>&1; then
    echo 'Build succeeded without the generator' >&2
    exit 1
fi
grep -Fq 'Reference AdamE.Oahu.Build directly' missing.log
echo "PASS missing build package diagnosed"
