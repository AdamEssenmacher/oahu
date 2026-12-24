#!/usr/bin/env bash
set -euo pipefail

# Builds OahuSmokeFixture.xcframework for the Mac, one slice of arm64 and x86_64, against the Swift runtime's two
# XCFrameworks in RUNTIME_FOLDER, as `build-xcframeworks.sh FOLDER VERSION macos` builds them. The sources are the iOS
# smoke app's, except its PlacementWindow.swift, which uses UIKit, and MacScreens.swift, beside this script. As there,
# the fixture compiles from the runtime's module interfaces, the private ones, which carry its `OahuTesting` SPI, and
# links its binaries. A Mac framework is a versioned bundle, so this one is too.
#
# Usage: build-fixture.sh RUNTIME_FOLDER OUTPUT_DIRECTORY. OUTPUT_DIRECTORY gets OahuSmokeFixture.xcframework,
# replacing one already there; the build's own work goes in a new directory, removed when the run ends.
if (( $# != 2 )) || [[ -z $1 || -z $2 ]]; then
    echo 'Usage: build-fixture.sh RUNTIME_FOLDER OUTPUT_DIRECTORY' >&2
    exit 2
fi
runtime=$(cd "$1" && pwd)
slice=macos-arm64_x86_64
for module in OahuRuntime OahuSwiftUI; do
    if [[ ! -d $runtime/$module.xcframework/$slice ]]; then
        echo "build-fixture.sh: $runtime has no $module.xcframework with a slice $slice. Build it with src/swift/build-xcframeworks.sh FOLDER VERSION macos." >&2
        exit 1
    fi
done
mkdir -p "$2"
output=$(cd "$2" && pwd)
here=$(cd "$(dirname "$0")" && pwd)
shared=$(cd "$here/../../../ios/AdamE.Oahu.iOS.Smoke/Fixture" && pwd)
name=OahuSmokeFixture
work=$(mktemp -d "${TMPDIR:-/tmp}/oahu-smoke-fixture.XXXXXX")
trap 'rm -rf -- "$work"' EXIT

framework="$work/$name.framework"
mkdir -p "$framework/Versions/A/Resources"
for architecture in arm64 x86_64; do
    xcrun --sdk macosx swiftc -emit-library -module-name "$name" -swift-version 6 -O \
        -target "$architecture-apple-macos14.0" \
        -F "$runtime/OahuRuntime.xcframework/$slice" -F "$runtime/OahuSwiftUI.xcframework/$slice" \
        -framework OahuRuntime -framework OahuSwiftUI \
        -module-cache-path "$work/module-cache" \
        -Xlinker -install_name -Xlinker "@rpath/$name.framework/Versions/A/$name" \
        -o "$work/$name-$architecture" \
        "$shared/SmokeFixture.swift" "$shared/SmokeScreens.swift" "$here"/*.swift
done
lipo -create "$work/$name-arm64" "$work/$name-x86_64" -output "$framework/Versions/A/$name"
cat > "$framework/Versions/A/Resources/Info.plist" <<PLIST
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
    <key>CFBundleSupportedPlatforms</key><array><string>MacOSX</string></array>
    <key>LSMinimumSystemVersion</key><string>14.0</string>
</dict>
</plist>
PLIST
ln -s A "$framework/Versions/Current"
ln -s "Versions/Current/$name" "$framework/$name"
ln -s Versions/Current/Resources "$framework/Resources"
rm -rf "${output:?}/$name.xcframework"
xcodebuild -create-xcframework -framework "$framework" -output "$output/$name.xcframework" > /dev/null
