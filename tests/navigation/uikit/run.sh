#!/bin/bash
set -euo pipefail

# Builds a disposable fixture against the checkout's actual SwiftUI mount sources.
cd "$(dirname "$0")"
device=${1:?Pass a booted iOS simulator UDID}
build=$(mktemp -d)
trap 'rm -rf "$build"' EXIT
app="$build/Probe.app"
mkdir "$app"
cat > "$app/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0"><dict>
    <key>CFBundleIdentifier</key><string>org.oahu.probe.uikit</string>
    <key>CFBundleExecutable</key><string>Probe</string>
    <key>CFBundleName</key><string>Probe</string>
    <key>CFBundlePackageType</key><string>APPL</string>
    <key>CFBundleVersion</key><string>1</string>
    <key>CFBundleShortVersionString</key><string>1.0</string>
    <key>UILaunchScreen</key><dict/>
    <key>UIApplicationSceneManifest</key>
    <dict><key>UIApplicationSupportsMultipleScenes</key><false/></dict>
</dict></plist>
PLIST

xcrun --sdk iphonesimulator swiftc -swift-version 6 \
    -sdk "$(xcrun --sdk iphonesimulator --show-sdk-path)" \
    -target "$(uname -m)-apple-ios17.0-simulator" -o "$app/Probe" \
    ../../../src/swift/OahuSwiftUI/Sources/OahuSwiftUI/*.swift Probe.swift
codesign -s - "$app"
xcrun simctl install "$device" "$app"
xcrun simctl launch --terminate-running-process "$device" org.oahu.probe.uikit
echo "Trace at $(xcrun simctl get_app_container "$device" org.oahu.probe.uikit data)/Documents/trace.txt"
