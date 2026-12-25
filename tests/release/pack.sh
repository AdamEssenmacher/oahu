#!/usr/bin/env bash
# Each job writes one disjoint part of the feed.
set -euo pipefail
# A checkout reached through a symbolic link packs a package without its dependency on the core.
cd -P .
kind=$1 version=$2 sha=$3 out=$4
[[ $(git rev-parse HEAD) == "$sha" ]]
mkdir -p "$out/feed"
out=$(cd "$out" && pwd)
dotnet --info > "$out/$kind.txt"
args=(-c Release -o "$out/feed" "-p:Version=$version" "-p:PackageVersion=$version" "-p:RepositoryCommit=$sha")
case "$kind" in
    shared)
        for project in core/AdamE.Oahu build/AdamE.Oahu.Build testing/AdamE.Oahu.Testing; do
            dotnet pack "src/$project" "${args[@]}"
        done ;;
    ios)
        xcodebuild -version >> "$out/$kind.txt"
        bash src/swift/build-xcframeworks.sh "$out/xc" "$version"
        dotnet pack src/ios/AdamE.Oahu.iOS "${args[@]}" "-p:OahuXCFrameworksFolder=$out/xc"
        ;;
    android)
        "$JAVA_HOME/bin/java" -version >> "$out/$kind.txt" 2>&1
        grep '^distributionUrl=' src/android/gradle/wrapper/gradle-wrapper.properties >> "$out/$kind.txt"
        dotnet pack src/android/AdamE.Oahu.Android "${args[@]}" "-p:JavaSdkDirectory=$JAVA_HOME"
        ;;
    *) exit 2 ;;
esac
