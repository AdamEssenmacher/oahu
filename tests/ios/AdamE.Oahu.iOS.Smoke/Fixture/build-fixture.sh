#!/usr/bin/env bash
set -euo pipefail

# Builds OahuSmokeFixture.xcframework, for the iOS simulator on Apple silicon and for devices, from the Swift
# runtime's sources and the fixture in one module, so the fixture can use the runtime's internal API.
if (( $# != 1 )) || [[ -z $1 ]]; then
    echo 'Usage: build-fixture.sh OUTPUT_DIRECTORY' >&2
    exit 2
fi
output=$1
here=$(cd "$(dirname "$0")" && pwd)
runtime="$here/../../../../src/swift/OahuRuntime/Sources/OahuRuntime"
name=OahuSmokeFixture
work="$output/slices"
rm -rf "$work" "$output/$name.xcframework"
mkdir -p "$work"

build_slice() {
    local sdk=$1 target=$2 platform=$3
    local framework="$work/$sdk/$name.framework"
    mkdir -p "$framework"
    xcrun --sdk "$sdk" swiftc -emit-library -module-name "$name" -swift-version 6 -O \
        -target "$target" \
        -Xlinker -install_name -Xlinker "@rpath/$name.framework/$name" \
        -o "$framework/$name" \
        "$runtime"/*.swift "$here/SmokeFixture.swift"
    cat > "$framework/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleExecutable</key><string>$name</string>
    <key>CFBundleIdentifier</key><string>com.adamessenmacher.oahu.smokefixture</string>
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

build_slice iphonesimulator arm64-apple-ios17.0-simulator iPhoneSimulator
build_slice iphoneos arm64-apple-ios17.0 iPhoneOS
xcodebuild -create-xcframework \
    -framework "$work/iphonesimulator/$name.framework" \
    -framework "$work/iphoneos/$name.framework" \
    -output "$output/$name.xcframework" > /dev/null
rm -rf "$work"
