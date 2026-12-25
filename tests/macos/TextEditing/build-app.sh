#!/usr/bin/env bash
set -euo pipefail

# Builds the text-editing harness as an app, OUTPUT/TextEditing.app, signed ad hoc. SwiftPM builds an executable and
# two dynamic libraries; the app is a bundle around them, because AppKit reads an app's identity and settings there and
# tests/macos/run-smoke.sh runs a bundle. The build directory is OUTPUT/build.
#
# Usage: build-app.sh OUTPUT
if (( $# != 1 )) || [[ -z $1 ]]; then
    echo 'Usage: build-app.sh OUTPUT' >&2
    exit 2
fi
package=$(cd "$(dirname "$0")" && pwd)
mkdir -p "$1"
output=$(cd "$1" && pwd)

build=(swift build --package-path "$package" --scratch-path "$output/build" -c release -Xswiftc -warnings-as-errors)
"${build[@]}"
binaries=$("${build[@]}" --show-bin-path)

app="$output/TextEditing.app"
rm -rf "$app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Frameworks"
cp "$binaries/TextEditing" "$app/Contents/MacOS/"
cp "$binaries/libOahuRuntime.dylib" "$binaries/libOahuSwiftUI.dylib" "$app/Contents/Frameworks/"
install_name_tool -add_rpath @executable_path/../Frameworks "$app/Contents/MacOS/TextEditing"
cat > "$app/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleExecutable</key><string>TextEditing</string>
    <key>CFBundleIdentifier</key><string>com.adamessenmacher.oahu.textediting.macos</string>
    <key>CFBundleName</key><string>TextEditing</string>
    <key>CFBundlePackageType</key><string>APPL</string>
    <key>CFBundleShortVersionString</key><string>1.0</string>
    <key>CFBundleVersion</key><string>1</string>
    <key>LSMinimumSystemVersion</key><string>14.0</string>
    <key>LSUIElement</key><true/>
    <key>NSPrincipalClass</key><string>NSApplication</string>
</dict>
</plist>
PLIST
codesign --force --sign - "$app/Contents/Frameworks/"*.dylib
codesign --force --sign - "$app"
echo "Built $app"
