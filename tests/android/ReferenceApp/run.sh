#!/usr/bin/env bash
# Build a standalone copy and leave the sample open on the selected emulator.
set -euo pipefail
if [[ ($# != 1 && $# != 3) || ! $1 =~ ^emulator-[0-9]+$ ]]; then
    echo 'Usage: run.sh emulator-PORT [FEED VERSION]' >&2
    exit 2
fi
export ANDROID_SERIAL=$1
case "$(adb shell getprop ro.product.cpu.abi | tr -d '\r')" in
    arm64-v8a) rid=android-arm64 ;;
    x86_64) rid=android-x64 ;;
    *) echo 'Start an arm64 or x86_64 Android emulator first.' >&2; exit 1 ;;
esac
repo=$(cd "$(dirname "$0")/../../.." && pwd)
work=$(mktemp -d)
echo "Reference app workspace: $work"
version=${3:-0.0.0-local}
if [[ $# == 3 ]]; then
    feed=$(cd "$2" && pwd)
else
    feed="$work/feed"
    cd "$repo"
    for project in core/AdamE.Oahu build/AdamE.Oahu.Build android/AdamE.Oahu.Android; do
        dotnet pack "src/$project" -c Release -o "$feed" "-p:Version=$version"
    done
fi
cd "$repo/samples/ReferenceApp"
mkdir "$work/candidate"
for name in AdamE.Oahu AdamE.Oahu.Build AdamE.Oahu.Android; do
    cp "$feed/$name.$version.nupkg" "$work/candidate/"
done
rsync -a --exclude bin/ --exclude obj/ --exclude generated/ --exclude build/ --exclude .gradle/ \
    --exclude .kotlin/ --exclude local.properties --exclude oahu.local.properties \
    Android Shared Contracts Directory.Build.props "$work/app/"
cd "$work/app"
cat >NuGet.config <<'XML'
<configuration>
  <packageSources>
    <clear />
    <add key="candidate" value="../candidate" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="candidate"><package pattern="AdamE.Oahu*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
XML
export NUGET_PACKAGES="$work/packages"
dotnet build Android -c Release -r "$rid" "-p:OahuVersion=$version"
for name in AdamE.Oahu AdamE.Oahu.Build AdamE.Oahu.Android; do
    file="$name.$version.nupkg"
    cmp "$feed/$file" "$NUGET_PACKAGES/$(echo "$name/$version/$file" | tr '[:upper:]' '[:lower:]')"
done
package=com.adamessenmacher.referenceapp
adb install -r "Android/bin/Release/net11.0-android/$rid/$package-Signed.apk"
activity=$(adb shell cmd package resolve-activity --brief "$package" | tail -1 | tr -d '\r')
[[ $activity == "$package/"* ]] || { echo "No launcher for $package" >&2; exit 1; }
adb shell am start -W -n "$activity"
