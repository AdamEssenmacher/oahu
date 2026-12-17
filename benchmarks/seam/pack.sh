#!/usr/bin/env bash
set -euo pipefail

# Packs the checkout's packages for the benchmark apps, which install them as an app does: AdamE.Oahu,
# AdamE.Oahu.Build, AdamE.Oahu.iOS, with the Swift runtime's XCFrameworks, and AdamE.Oahu.Android, with the Kotlin
# runtime's Maven repository. They go to .work/packages beside this script, at the checkout's version, with a
# NuGet.config that names that folder as a source. The apps restore into .work/nuget, a packages folder of their own,
# so no other cache serves these packages; the folder's copies of them are deleted here, so a pack is what the next
# build installs.
#
# Usage: pack.sh [ios|android]... With no argument it packs for both.
here=$(cd "$(dirname "$0")" && pwd -P)
repository=$(cd "$here/../.." && pwd -P)
work=$here/.work
platforms=("$@")
(( ${#platforms[@]} > 0 )) || platforms=(ios android)
for platform in "${platforms[@]}"; do
    case $platform in
        ios|android) ;;
        *) echo 'Usage: pack.sh [ios|android]...' >&2; exit 2 ;;
    esac
done

mkdir -p "$work/packages" "$work/nuget"
find "$work/nuget" -maxdepth 1 -iname 'adame.oahu*' -exec rm -rf {} +
cat > "$work/NuGet.config" <<CONFIG
<?xml version="1.0" encoding="utf-8"?>
<configuration>
    <packageSources>
        <clear />
        <add key="oahu" value="$work/packages" />
        <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
    </packageSources>
    <packageSourceMapping>
        <packageSource key="oahu">
            <package pattern="AdamE.Oahu" />
            <package pattern="AdamE.Oahu.*" />
        </packageSource>
        <packageSource key="nuget.org">
            <package pattern="*" />
        </packageSource>
    </packageSourceMapping>
</configuration>
CONFIG

cd "$repository"
for project in src/core/AdamE.Oahu/AdamE.Oahu.csproj src/build/AdamE.Oahu.Build/AdamE.Oahu.Build.csproj; do
    dotnet pack "$project" -c Release -o "$work/packages"
done
for platform in "${platforms[@]}"; do
    if [[ $platform == ios ]]; then
        rm -rf "$work/xcframeworks"
        bash src/swift/build-xcframeworks.sh "$work/xcframeworks"
        dotnet pack src/ios/AdamE.Oahu.iOS/AdamE.Oahu.iOS.csproj -c Release \
            "-p:OahuXCFrameworksFolder=$work/xcframeworks" -o "$work/packages"
    else
        java=${JAVA_HOME:-$(/usr/libexec/java_home -v 21)}
        JAVA_HOME=$java dotnet pack src/android/AdamE.Oahu.Android/AdamE.Oahu.Android.csproj -c Release \
            "-p:JavaSdkDirectory=$java" -o "$work/packages"
    fi
done
ls "$work/packages"
