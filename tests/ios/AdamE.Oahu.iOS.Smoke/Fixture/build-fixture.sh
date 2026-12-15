#!/usr/bin/env bash
set -euo pipefail

# Builds OahuSmokeFixture.xcframework, for the iOS simulator on Apple silicon and for devices, against the Swift
# runtime's two XCFrameworks in RUNTIME_FOLDER, as build-xcframeworks.sh builds them and the AdamE.Oahu.iOS package
# ships them: the fixture compiles from their module interfaces, the private ones, which carry the runtime's
# `OahuTesting` SPI, and links their binaries, so the smoke app runs against the frameworks an app gets.
#
# Usage: build-fixture.sh RUNTIME_FOLDER OUTPUT_DIRECTORY. OUTPUT_DIRECTORY gets OahuSmokeFixture.xcframework,
# replacing one already there; the build's own work goes in a new directory, removed when the run ends.
if (( $# != 2 )) || [[ -z $1 || -z $2 ]]; then
    echo 'Usage: build-fixture.sh RUNTIME_FOLDER OUTPUT_DIRECTORY' >&2
    exit 2
fi
runtime=$(cd "$1" && pwd)
for module in OahuRuntime OahuSwiftUI; do
    if [[ ! -f $runtime/$module.xcframework/Info.plist ]]; then
        echo "build-fixture.sh: $runtime has no $module.xcframework. Build it with src/swift/build-xcframeworks.sh." >&2
        exit 1
    fi
done
mkdir -p "$2"
output=$(cd "$2" && pwd)
here=$(cd "$(dirname "$0")" && pwd)
name=OahuSmokeFixture
work=$(mktemp -d "${TMPDIR:-/tmp}/oahu-smoke-fixture.XXXXXX")
trap 'rm -rf -- "$work"' EXIT

# Builds the fixture for one slice of the runtime's XCFrameworks: its library and its Info.plist.
build_slice() {
    local sdk=$1 target=$2 platform=$3 slice=$4
    local framework="$work/$sdk/$name.framework"
    mkdir -p "$framework"
    xcrun --sdk "$sdk" swiftc -emit-library -module-name "$name" -swift-version 6 -O -target "$target" \
        -F "$runtime/OahuRuntime.xcframework/$slice" -F "$runtime/OahuSwiftUI.xcframework/$slice" \
        -framework OahuRuntime -framework OahuSwiftUI \
        -module-cache-path "$work/module-cache" \
        -Xlinker -install_name -Xlinker "@rpath/$name.framework/$name" \
        -o "$framework/$name" \
        "$here"/*.swift
    cat > "$framework/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleExecutable</key><string>$name</string>
    <key>CFBundleIdentifier</key><string>com.adamessenmacher.oahu.smoke.$name</string>
    <key>CFBundleName</key><string>$name</string>
    <key>CFBundlePackageType</key><string>FMWK</string>
    <key>CFBundleShortVersionString</key><string>1.0</string>
    <key>CFBundleVersion</key><string>1</string>
    <key>CFBundleSupportedPlatforms</key><array><string>$platform</string></array>
    <key>MinimumOSVersion</key><string>17.0</string>
</dict>
</plist>
PLIST
}

build_slice iphonesimulator arm64-apple-ios17.0-simulator iPhoneSimulator ios-arm64_x86_64-simulator
build_slice iphoneos arm64-apple-ios17.0 iPhoneOS ios-arm64
rm -rf "${output:?}/$name.xcframework"
xcodebuild -create-xcframework \
    -framework "$work/iphonesimulator/$name.framework" \
    -framework "$work/iphoneos/$name.framework" \
    -output "$output/$name.xcframework" > /dev/null
