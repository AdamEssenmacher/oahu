#!/usr/bin/env bash
set -euo pipefail

here=$(cd "$(dirname "$0")" && pwd)
# A checkout reached through a symbolic link packs a package without its dependency on the core.
repo=$(cd "$here/../../.." && pwd -P)
work=$(mktemp -d)
work=$(cd "$work" && pwd -P)
echo "Reference app workspace: $work"
cd "$repo"
python3 "$here/check_guides.py"
# XCUIApplication.open can wait for the animation to finish. Exercise overlapping requests
# with the sample's navigation code and a completion we can deliver at a precise point.
swiftc -emit-library -static -emit-module -module-name OahuRuntime \
    -emit-module-path "$work/OahuRuntime.swiftmodule" -o "$work/libOahuRuntime.a" \
    src/swift/OahuRuntime/Sources/OahuRuntime/OahuKey.swift
swiftc -I "$work" -L "$work" -lOahuRuntime -o "$work/check-navigation" \
    samples/ReferenceApp/iOS/Screens/Sources/Screens/ProjectNavigation.swift "$here/CheckNavigation.swift"
"$work/check-navigation"
version=${2:-0.0.0-local}
if [[ $# == 0 ]]; then
    feed=$work/feed
    bash src/swift/build-xcframeworks.sh "$work/xc" "$version"
    for project in core/AdamE.Oahu testing/AdamE.Oahu.Testing build/AdamE.Oahu.Build ios/AdamE.Oahu.iOS; do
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
for name in AdamE.Oahu AdamE.Oahu.Testing AdamE.Oahu.Build AdamE.Oahu.iOS; do
    cp "$feed/$name.$version.nupkg" "$work/feed-source/"
done

# The copy remains editable in Debug, with preview capture either on or off.
bash "$repo/tests/ReferenceApp/check-previews.sh" ios "$work/app" "$version"

cp "$repo/tests/ReferenceApp/ContractChecks.cs" .
dotnet run --file ContractChecks.cs -c Debug "-p:OahuVersion=$version"
# Oahu's nested Xcode archives write Swift diagnostics to their own logs. Enforce the
# policy in the compiler for both the app and the share extension.
export XCODE_XCCONFIG_FILE="$work/consumer.xcconfig"
echo 'SWIFT_TREAT_WARNINGS_AS_ERRORS = YES' > "$XCODE_XCCONFIG_FILE"
bash "$repo/tests/consumer/strict-dotnet.sh" build iOS -c Release -r iossimulator-arm64 "-p:OahuVersion=$version"
bash "$repo/tests/consumer/strict-dotnet.sh" publish iOS -c Release -r ios-arm64 "-p:OahuVersion=$version" -p:EnableCodeSigning=false -p:BuildIpa=false
[[ -s iOS/obj/Release/net11.0-ios/ios-arm64/native/ReferenceApp.o ]] || {
    echo "Missing Native AOT output for ReferenceApp" >&2
    exit 1
}
[[ -s ShareExtension/obj/Release/net11.0-ios/ios-arm64/native/ShareExtension.o ]] || {
    echo "Missing Native AOT output for ShareExtension" >&2
    exit 1
}
for name in AdamE.Oahu AdamE.Oahu.Testing AdamE.Oahu.Build AdamE.Oahu.iOS; do
    file="$name.$version.nupkg"
    cmp "$feed/$file" "$NUGET_PACKAGES/$(echo "$name/$version/$file" | tr '[:upper:]' '[:lower:]')"
done
output="$work/app/iOS/bin/Release/net11.0-ios"
for rid in iossimulator-arm64 ios-arm64; do
    # The app embeds the frameworks of its share extension's package too.
    for name in Screens ShareScreens OahuRuntime OahuSwiftUI; do
        binary="$output/$rid/ReferenceApp.app/Frameworks/$name.framework/$name"
        [[ -s $binary ]] || { echo "Missing $binary" >&2; exit 1; }
    done
    extension="$output/$rid/ReferenceApp.app/PlugIns/ShareExtension.appex/ShareExtension"
    [[ -s $extension ]] || { echo "Missing $extension" >&2; exit 1; }
done

sim="$output/iossimulator-arm64/ReferenceApp.app"
if [[ -n ${REFERENCE_ARCHIVE:-} ]]; then
    ditto -c -k --keepParent "$sim" "$REFERENCE_ARCHIVE"
else
    bash "$here/run.sh" "$sim"
fi
