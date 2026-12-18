#!/usr/bin/env bash
set -euo pipefail

here=$(cd "$(dirname "$0")" && pwd)
repo=$(cd "$here/../../.." && pwd)
work=$(mktemp -d)
echo "Reference app workspace: $work"
cd "$repo"
python3 "$here/check_guides.py"
version=${2:-0.0.0-local}
if [[ $# == 0 ]]; then
    feed=$work/feed
    bash src/swift/build-xcframeworks.sh "$work/xc" "$version"
    for project in core/AdamE.Oahu build/AdamE.Oahu.Build ios/AdamE.Oahu.iOS; do
        dotnet pack "src/$project" -c Release -o "$feed" "-p:PackageVersion=$version" "-p:OahuXCFrameworksFolder=$work/xc"
    done
elif [[ $# == 2 ]]; then
    feed=$(cd "$1" && pwd)
else
    echo 'Usage: check.sh [ABSOLUTE_FEED_DIRECTORY VERSION]' >&2
    exit 2
fi

rsync -r --exclude bin/ --exclude obj/ --exclude Generated/ --exclude .oahu/ --exclude .swiftpm/ \
    --exclude .build/ samples/ReferenceApp/ "$work/app/"
cd "$work/app"
export NUGET_PACKAGES="$work/packages"
cat > NuGet.config <<'XML'
<configuration>
  <packageSources>
    <clear />
    <add key="candidate" value="../feed-source" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="candidate"><package pattern="AdamE.Oahu*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
XML
mkdir "$work/feed-source"
for name in AdamE.Oahu AdamE.Oahu.Build AdamE.Oahu.iOS; do
    cp "$feed/$name.$version.nupkg" "$work/feed-source/"
done

cp "$repo/tests/ReferenceApp/ContractChecks.cs" .
dotnet run --file ContractChecks.cs -c Debug "-p:OahuVersion=$version"
dotnet build iOS -c Release -r iossimulator-arm64 "-p:OahuVersion=$version"
dotnet publish iOS -c Release -r ios-arm64 "-p:OahuVersion=$version" -p:EnableCodeSigning=false -p:BuildIpa=false
[[ -s iOS/obj/Release/net11.0-ios/ios-arm64/native/ReferenceApp.o ]] || {
    echo "Missing Native AOT output for ReferenceApp" >&2
    exit 1
}
for name in AdamE.Oahu AdamE.Oahu.Build AdamE.Oahu.iOS; do
    file="$name.$version.nupkg"
    cmp "$feed/$file" "$NUGET_PACKAGES/$(echo "$name/$version/$file" | tr '[:upper:]' '[:lower:]')"
done
output="$work/app/iOS/bin/Release/net11.0-ios"
for rid in iossimulator-arm64 ios-arm64; do
    for name in Screens OahuRuntime OahuSwiftUI; do
        binary="$output/$rid/ReferenceApp.app/Frameworks/$name.framework/$name"
        [[ -s $binary ]] || { echo "Missing $binary" >&2; exit 1; }
    done
done

id=${PROBE_SIMULATOR:-}
if [[ -z $id ]]; then
    id=$(bash "$here/../run-probe.sh" --start-simulator)
    trap 'bash "$here/../run-probe.sh" --delete-simulator "$id"' EXIT
fi
xcrun simctl bootstatus "$id" -b
xcrun simctl install "$id" "$output/iossimulator-arm64/ReferenceApp.app"
xcodebuild test -project "$here/ReferenceAppTests.xcodeproj" -scheme ReferenceAppTests \
    -destination "platform=iOS Simulator,id=$id" -derivedDataPath "$work/DerivedData" -parallel-testing-enabled NO
