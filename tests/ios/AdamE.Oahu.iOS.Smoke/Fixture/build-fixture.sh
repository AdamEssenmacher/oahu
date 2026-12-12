#!/usr/bin/env bash
set -euo pipefail

# Builds three XCFrameworks, for the iOS simulator on Apple silicon and for devices, laid out as an app's are: the Swift
# runtime, Oahu's SwiftUI library over it, and the fixture over both. The runtime is built for testing, so the fixture
# can use its internal API through @testable import.
if (( $# != 1 )) || [[ -z $1 ]]; then
    echo 'Usage: build-fixture.sh OUTPUT_DIRECTORY' >&2
    exit 2
fi
output=$1
here=$(cd "$(dirname "$0")" && pwd)
swift="$here/../../../../src/swift"
work="$output/slices"
frameworks=(OahuRuntime OahuSwiftUI OahuSmokeFixture)
rm -rf "$work"
for name in "${frameworks[@]}"; do
    rm -rf "${output:?}/$name.xcframework"
done
mkdir -p "$work"

# Builds one framework of one slice: its library, its module for the frameworks after it, and its Info.plist. The
# frameworks it links come after the sources, by name.
build_framework() {
    local sdk=$1 target=$2 platform=$3 name=$4 flags=$5
    shift 5
    local sources=() links=()
    while (( $# )) && [[ $1 != -- ]]; do sources+=("$1"); shift; done
    if (( $# )); then shift; links=("$@"); fi
    local slice="$work/$sdk"
    local framework="$slice/$name.framework"
    local linked=()
    for link in "${links[@]+"${links[@]}"}"; do
        linked+=(-Xlinker "$slice/$link.framework/$link")
    done
    mkdir -p "$framework" "$slice/modules"
    # shellcheck disable=SC2086 # The flags are words of their own.
    xcrun --sdk "$sdk" swiftc -emit-library -emit-module -module-name "$name" -swift-version 6 -O $flags \
        -target "$target" -I "$slice/modules" \
        -emit-module-path "$slice/modules/$name.swiftmodule" \
        -Xlinker -install_name -Xlinker "@rpath/$name.framework/$name" \
        "${linked[@]+"${linked[@]}"}" \
        -o "$framework/$name" \
        "${sources[@]}"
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

build_slice() {
    local sdk=$1 target=$2 platform=$3
    build_framework "$sdk" "$target" "$platform" OahuRuntime "-enable-testing" \
        "$swift"/OahuRuntime/Sources/OahuRuntime/*.swift
    build_framework "$sdk" "$target" "$platform" OahuSwiftUI "" \
        "$swift"/OahuSwiftUI/Sources/OahuSwiftUI/*.swift -- OahuRuntime
    build_framework "$sdk" "$target" "$platform" OahuSmokeFixture "" \
        "$here"/*.swift -- OahuRuntime OahuSwiftUI
}

build_slice iphonesimulator arm64-apple-ios17.0-simulator iPhoneSimulator
build_slice iphoneos arm64-apple-ios17.0 iPhoneOS
for name in "${frameworks[@]}"; do
    xcodebuild -create-xcframework \
        -framework "$work/iphonesimulator/$name.framework" \
        -framework "$work/iphoneos/$name.framework" \
        -output "$output/$name.xcframework" > /dev/null
done
rm -rf "$work"
