#!/usr/bin/env bash
# Build a consumer with only the starter files and the three NuGet packages.
set -euo pipefail
cd -P "$(dirname "$0")/../.."

# Check spaces in the source path. The .NET 11 Native AOT linker also consumes
# paths inside the NuGet cache as unquoted arguments, so keep that cache separate.
root=$(mktemp -d /tmp/oahu-qt.XXXXXXXX)
trap 'rm -rf -- "$root"' EXIT
work="$root/first screen"
mkdir "$work"
version=${2:-0.0.0-local}
case $# in
    0) bash tests/qt/pack.sh "$work/feed" "$version" ;;
    2)
        mkdir "$work/feed"
        for name in AdamE.Oahu AdamE.Oahu.Build AdamE.Oahu.Qt; do
            cp "$1/$name.$version.nupkg" "$work/feed/"
        done ;;
    *) echo 'Usage: bash tests/qt/package.sh [FEED VERSION]' >&2; exit 2 ;;
esac
mkdir "$work/App" "$work/Shared"
cp global.json samples/QtCounter/{Directory.Packages.props,NuGet.config} "$work/"
cp samples/QtCounter/App/{*.csproj,*.cs,*.qml,*.cpp,CMakeLists.txt} "$work/App/"
cp samples/QtCounter/Shared/{*.csproj,*.cs} "$work/Shared/"
cd "$work"
export OahuVersion="$version" NUGET_PACKAGES="$root/packages"
export CMAKE_BUILD_PARALLEL_LEVEL=${CMAKE_BUILD_PARALLEL_LEVEL:-3}
export QT_QPA_PLATFORM=${QT_QPA_PLATFORM:-offscreen}
export QT_QUICK_BACKEND=${QT_QUICK_BACKEND:-software}
export QT_QUICK_CONTROLS_STYLE=Basic QT_FORCE_STDERR_LOGGING=1 QT_LOGGING_RULES="qml.info=true"
case $(uname -m) in
    x86_64) rid=linux-x64 ;;
    aarch64) rid=linux-arm64 ;;
    *) echo 'Expected Linux x64 or Arm64' >&2; exit 2 ;;
esac

check() {
    local build="$1/qt/build" app=$2 name key
    for name in AdamE.Oahu AdamE.Oahu.Build AdamE.Oahu.Qt; do
        key=${name,,}
        cmp "feed/$name.$version.nupkg" "$NUGET_PACKAGES/$key/${version,,}/$key.${version,,}.nupkg"
    done
    grep -Fx "OAHU_QT_RUNTIME:PATH=$NUGET_PACKAGES/adame.oahu.qt/${version,,}/OahuQt" "$build/CMakeCache.txt"
    test -s "$1/qt/generated/CounterViewModel.h"
    cmp "$build/liboahu-qt.so" "$app/liboahu-qt.so"
    cmake --build "$build" --target all_qmllint 2>&1 | tee lint.log
    if grep -iE '^(warning|error):' lint.log; then exit 1; fi
    timeout 45 "$app/App" --check 2>&1 | tee run.log
    grep -Fq 'Counter 41 42 41' run.log
    if grep -E 'qrc:/qt/qml/FirstScreen/|TypeError:|ReferenceError:' run.log; then exit 1; fi
}

dotnet build App -c Debug
dotnet msbuild App/App.csproj -t:OahuCheckNative -v:minimal
check App/obj/Debug/net11.0 App/bin/Debug/net11.0
echo "PASS $rid packaged Qt Quick Debug"
dotnet publish App -c Release -o "$work/publish"
mkdir isolated
cp publish/App publish/liboahu-qt.so isolated/
check "App/obj/Release/net11.0/$rid" isolated
echo "PASS $rid packaged Qt Quick Native AOT"

# A missing generator must fail at build time, before a desktop app is launched.
sed -i '/Include="AdamE.Oahu.Build"/d' App/App.csproj
if dotnet build App -c Debug > missing.log 2>&1; then
    echo 'Build succeeded without the generator' >&2
    exit 1
fi
grep -F 'Add a direct PackageReference to AdamE.Oahu.Build' missing.log >/dev/null
echo "PASS missing build package diagnosed"
