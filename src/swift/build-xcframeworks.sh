#!/usr/bin/env bash
set -euo pipefail

# Builds OahuRuntime.xcframework and OahuSwiftUI.xcframework into OUTPUT_DIR, for devices (arm64) and for the
# simulator (arm64 and x86_64), with library evolution, module interfaces and dSYMs, from the two Swift packages.
#
# One `xcodebuild archive` of OahuSwiftUI's dynamic library for each destination builds both frameworks in one build
# graph, so the SwiftUI framework is linked against the very runtime framework shipped beside it. Xcode leaves the
# module interfaces out of an archived package framework, so each is copied into the framework's Modules folder: the
# public and private interfaces and the documentation, and no binary module, which only the compiler that wrote it
# reads, and no package interface, which no client of a binary framework uses.
#
# The bundle identifiers are AdamE.Oahu.OahuRuntime and AdamE.Oahu.OahuSwiftUI, and the version is the NuGet package
# version, read from MSBuild's Version property, so Directory.Build.props stays its one source. A bundle version holds
# only numbers, so a prerelease suffix is left out of it. The frameworks are not signed: the app signs what it embeds.
#
# The build then checks the result, and fails naming what is wrong:
# - every slice holds the interface of each module for each of its architectures;
# - OahuSwiftUI loads the runtime from @rpath/OahuRuntime.framework/OahuRuntime, imports from it, and exports no
#   runtime symbol, so an app that links both has one runtime;
# - no file of a framework names a home folder, so nothing of the build machine ships;
# - a client compiled from the interfaces alone, for every slice and architecture, builds and links.
#
# Usage: build-xcframeworks.sh OUTPUT_DIR
# OUTPUT_DIR gets OahuRuntime.xcframework and OahuSwiftUI.xcframework, replacing any already there. The build's own
# work goes in a new directory, removed when the run ends.
if (( $# != 1 )) || [[ -z $1 ]]; then
    echo 'Usage: build-xcframeworks.sh OUTPUT_DIR' >&2
    exit 2
fi
root=$(cd "$(dirname "$0")/../.." && pwd)
mkdir -p "$1"
output=$(cd "$1" && pwd)
work=$(mktemp -d "${TMPDIR:-/tmp}/oahu-xcframeworks.XXXXXX")
trap 'rm -rf "$work"' EXIT

fail() {
    echo "build-xcframeworks.sh: $*" >&2
    exit 1
}

modules=(OahuRuntime OahuSwiftUI)

version=$(dotnet msbuild "$root/src/core/AdamE.Oahu/AdamE.Oahu.csproj" -getProperty:Version)
bundle_version=${version%%[-+]*}
[[ $bundle_version =~ ^[0-9]+(\.[0-9]+){0,2}$ ]] || fail "The package version $version has no numeric version for a bundle."

# name:destination:sdk folder
destinations=(
    'device:generic/platform=iOS:iphoneos'
    'simulator:generic/platform=iOS Simulator:iphonesimulator'
)

for entry in "${destinations[@]}"; do
    IFS=: read -r name destination sdk <<< "$entry"
    # A derived data folder of its own: each archive replaces the archive intermediates the interfaces are copied from.
    (cd "$root/src/swift/OahuSwiftUI" && xcodebuild archive -quiet -scheme OahuSwiftUI -destination "$destination" \
        -archivePath "$work/$name" -derivedDataPath "$work/derived-$name" \
        SKIP_INSTALL=NO BUILD_LIBRARY_FOR_DISTRIBUTION=YES CODE_SIGNING_ALLOWED=NO)
    built="$work/derived-$name/Build/Intermediates.noindex/ArchiveIntermediates/OahuSwiftUI/BuildProductsPath/Release-$sdk"
    for module in "${modules[@]}"; do
        framework="$work/$name.xcarchive/Products/usr/local/lib/$module.framework"
        [[ -f $framework/$module ]] || fail "The $name archive has no $module.framework."
        [[ -d $built/$module.swiftmodule ]] || fail "The $name build has no $module.swiftmodule to take the interfaces from."
        target="$framework/Modules/$module.swiftmodule"
        mkdir -p "$target"
        find "$built/$module.swiftmodule" -maxdepth 1 -type f \( -name '*.swiftdoc' -o -name '*.swiftinterface' \) \
            ! -name '*.package.swiftinterface' -exec cp {} "$target/" \;
        plist="$framework/Info.plist"
        plutil -replace CFBundleIdentifier -string "AdamE.Oahu.$module" "$plist"
        plutil -replace CFBundleShortVersionString -string "$bundle_version" "$plist"
        plutil -replace CFBundleVersion -string "$bundle_version" "$plist"
    done
done

for module in "${modules[@]}"; do
    rm -rf "${output:?}/$module.xcframework"
    arguments=()
    for entry in "${destinations[@]}"; do
        name=${entry%%:*}
        arguments+=(-framework "$work/$name.xcarchive/Products/usr/local/lib/$module.framework")
        arguments+=(-debug-symbols "$work/$name.xcarchive/dSYMs/$module.framework.dSYM")
    done
    xcodebuild -create-xcframework "${arguments[@]}" -output "$output/$module.xcframework" > /dev/null
done

# The interface-only client: it names a type of each module, so each module's interface is read and its library linked.
cat > "$work/client.swift" <<'SWIFT'
import OahuRuntime
import OahuSwiftUI
import SwiftUI

@MainActor func makeScreen() -> OahuScreen {
    OahuScreen(onClose: {}) { EmptyView() }
}

print(OahuKey.self, OahuMounts.self)
SWIFT

checked=0
for slice in "$output/OahuRuntime.xcframework"/ios-*; do
    library=$(basename "$slice")
    case $library in
        *-simulator) sdk=iphonesimulator; suffix=-simulator ;;
        *) sdk=iphoneos; suffix= ;;
    esac
    runtime="$output/OahuRuntime.xcframework/$library"
    swiftui="$output/OahuSwiftUI.xcframework/$library"
    [[ -d $swiftui ]] || fail "OahuSwiftUI.xcframework has no $library slice."
    for module in "${modules[@]}"; do
        framework="$output/$module.xcframework/$library/$module.framework"
        if found=$(grep -rl '/Users/' "$framework"); then
            fail "$library/$module.framework names a home folder in: $found"
        fi
        if find "$framework/Modules" -name '*.swiftmodule' -type f | grep -q .; then
            fail "$library/$module.framework ships a binary module."
        fi
        if find "$framework/Modules" -name '*.package.swiftinterface' | grep -q .; then
            fail "$library/$module.framework ships a package interface."
        fi
    done
    binary="$swiftui/OahuSwiftUI.framework/OahuSwiftUI"
    # The libraries it loads, from its load commands: otool -L would also list its own install name.
    loads=$(otool -l "$binary" | awk '$1 == "cmd" { load = ($2 == "LC_LOAD_DYLIB") } load && $1 == "name" { print $2 }')
    grep -qx '@rpath/OahuRuntime.framework/OahuRuntime' <<< "$loads" ||
        fail "$library: OahuSwiftUI does not load the runtime from @rpath/OahuRuntime.framework/OahuRuntime."
    for arch in $(lipo -archs "$binary"); do
        for module in "${modules[@]}"; do
            interface="$output/$module.xcframework/$library/$module.framework/Modules/$module.swiftmodule/$arch-apple-ios$suffix.swiftinterface"
            [[ -s $interface ]] || fail "$library/$module.framework has no interface for $arch."
        done
        imports=$(xcrun dyld_info -arch "$arch" -imports "$binary" | grep -c '(from OahuRuntime)' || true)
        (( imports > 0 )) || fail "$library ($arch): OahuSwiftUI imports nothing from OahuRuntime."
        exports=$(xcrun dyld_info -arch "$arch" -exports "$binary" | grep -c '11OahuRuntime' || true)
        (( exports == 0 )) || fail "$library ($arch): OahuSwiftUI exports $exports OahuRuntime symbols, so it holds a copy of the runtime."
        xcrun --sdk "$sdk" swiftc -swift-version 6 -target "$arch-apple-ios17.0$suffix" \
            -module-cache-path "$work/module-cache" -F "$runtime" -F "$swiftui" \
            "$work/client.swift" -o "$work/client-$library-$arch" ||
            fail "$library ($arch): a client compiled from the interfaces alone did not build."
        checked=$((checked + 1))
    done
done
(( checked > 0 )) || fail "No slice was checked."
echo "Built OahuRuntime.xcframework and OahuSwiftUI.xcframework $version in $output, and checked $checked architecture slices."
