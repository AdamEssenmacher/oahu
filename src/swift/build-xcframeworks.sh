#!/usr/bin/env bash
set -euo pipefail

# Builds OahuRuntime.xcframework and OahuSwiftUI.xcframework into OUTPUT_DIR, for devices (arm64) and for the
# simulator (arm64 and x86_64), with library evolution, module interfaces and dSYMs, from the two Swift packages,
# restricted to the API that app extensions may use.
#
# One `xcodebuild archive` of OahuSwiftUI's dynamic library for each destination builds both frameworks in one build
# graph, so the SwiftUI framework is linked against the very runtime framework shipped beside it. Xcode leaves the
# module interfaces out of an archived package framework, so each is copied into the framework's Modules folder: the
# public and private interfaces and the documentation, and no binary module, which only the compiler that wrote it
# reads, and no package interface, which no client of a binary framework uses.
#
# The bundle identifiers are AdamE.Oahu.OahuRuntime and AdamE.Oahu.OahuSwiftUI, and the version is the version of the
# AdamE.Oahu.iOS package that ships them: VERSION when it is given, as a pack with another version gives it, or else
# MSBuild's PackageVersion property, which the package's pack checks the frameworks against and which is Version unless
# set, so Directory.Build.props stays its one source. A bundle version holds only numbers, so a prerelease suffix and
# build metadata are left out of it, and it has three, as NuGet's form of the version has. Each framework's Info.plist is written as XML, so that the package's pack, on any
# system, can read the version and refuse frameworks stamped with another. The frameworks are not signed: the app signs
# what it embeds.
#
# The compilers write the checkout into the debug information as /oahu, so the dSYMs do not name it. The build's work
# folder is left as it is, a new folder under the temporary folder: dsymutil reads the precompiled modules there by the
# paths the debug information gives, to copy their types into the dSYMs.
#
# The build then checks the result, and fails naming what is wrong:
# - each XCFramework has exactly a device slice of arm64 and a simulator slice of arm64 and x86_64;
# - every slice holds the interface of each module for each of those architectures;
# - for each architecture, OahuSwiftUI loads the runtime from @rpath/OahuRuntime.framework/OahuRuntime, imports from
#   it, and exports no symbol that OahuRuntime exports, so an app that links both has one runtime;
# - no file of either XCFramework, its dSYMs included, names the checkout or the home folder, so nothing of the build
#   machine ships. The dSYMs name the work folder, so a temporary folder inside the home folder fails the build;
# - each binary, for each architecture, is marked APP_EXTENSION_SAFE in its header;
# - a client compiled from the interfaces alone, for every slice and architecture, builds and links.
#
# Usage: build-xcframeworks.sh OUTPUT_DIR [VERSION]
# OUTPUT_DIR gets OahuRuntime.xcframework and OahuSwiftUI.xcframework, replacing any already there. The build's own
# work goes in a new directory, removed when the run ends.
if (( $# < 1 || $# > 2 )) || [[ -z $1 ]]; then
    echo 'Usage: build-xcframeworks.sh OUTPUT_DIR [VERSION]' >&2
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

if (( $# == 2 )); then
    version=$2
else
    version=$(dotnet msbuild "$root/src/core/AdamE.Oahu/AdamE.Oahu.csproj" -getProperty:PackageVersion)
fi
# The numeric part, in three numbers, as NuGet writes the package's version: 1.2 is 1.2.0, and 1 is 1.0.0. A bundle
# version holds at most three numbers, so a fourth, which NuGet keeps unless it is 0, is refused, as the pack refuses it.
bundle_version=${version%%[-+]*}
number='(0|[1-9][0-9]*)'
[[ $bundle_version =~ ^$number(\.$number){0,2}$ ]] ||
    fail "The package version $version has no numeric version for a bundle: one to three numbers, without leading zeros."
while [[ $bundle_version != *.*.* ]]; do
    bundle_version+=.0
done

# name:destination:sdk folder
destinations=(
    'device:generic/platform=iOS:iphoneos'
    'simulator:generic/platform=iOS Simulator:iphonesimulator'
)

# Both frameworks are built for app extensions, and that one build is what apps use too. APPLICATION_EXTENSION_API_ONLY
# compiles with -application-extension, so a use of an API unavailable in extensions, such as UIApplication.shared, is
# an error, and links with -application_extension, which marks each binary APP_EXTENSION_SAFE. The check of each binary's
# header below is what catches an unmarked one: Xcode 27.2's linker says nothing when an extension links it. Xcode links
# a package's dynamic library with swiftc, and hands it that setting's linker argument for clang,
# -fapplication-extension, which swiftc refuses, so the link is clang's.

# The checkout as the debug information names it, as named and as resolved through any link.
maps=("$root=/oahu" "$(cd "$root" && pwd -P)=/oahu")
# shellcheck disable=SC2016 # $(inherited) is Xcode's, for xcodebuild to expand.
swift_flags='$(inherited)'
# shellcheck disable=SC2016
c_flags='$(inherited)'
for map in "${maps[@]}"; do
    [[ $map != *'"'* ]] || fail "The path in $map holds a double quote, which a build setting cannot."
    swift_flags+=" -file-prefix-map \"$map\""
    c_flags+=" \"-ffile-prefix-map=$map\""
done

for entry in "${destinations[@]}"; do
    IFS=: read -r name destination sdk <<< "$entry"
    # A derived data folder of its own: each archive replaces the archive intermediates the interfaces are copied from.
    (cd "$root/src/swift/OahuSwiftUI" && xcodebuild archive -quiet -scheme OahuSwiftUI -destination "$destination" \
        -archivePath "$work/$name" -derivedDataPath "$work/derived-$name" \
        SKIP_INSTALL=NO BUILD_LIBRARY_FOR_DISTRIBUTION=YES CODE_SIGNING_ALLOWED=NO \
        APPLICATION_EXTENSION_API_ONLY=YES LINKER_DRIVER=clang \
        "OTHER_SWIFT_FLAGS=$swift_flags" "OTHER_CFLAGS=$c_flags")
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
        plutil -convert xml1 "$plist"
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

# The slices each XCFramework must have, and the architectures of each: library suffix, SDK, architectures.
expected=(
    ':iphoneos:arm64'
    '-simulator:iphonesimulator:arm64 x86_64'
)
for module in "${modules[@]}"; do
    xcframework="$output/$module.xcframework"
    for entry in "${expected[@]}"; do
        IFS=: read -r suffix sdk archs <<< "$entry"
        kind=${suffix:+simulator}
        kind=${kind:-device}
        # The slice's folder names its architectures, so it is found by its platform alone.
        matches=()
        for slice in "$xcframework"/ios-*; do
            library=$(basename "$slice")
            if [[ -n $suffix && $library == *"$suffix" ]] || [[ -z $suffix && $library != *-simulator ]]; then
                matches+=("$library")
            fi
        done
        (( ${#matches[@]} == 1 )) || fail "$module.xcframework has ${#matches[@]} $kind slices, not 1."
        binary="$xcframework/${matches[0]}/$module.framework/$module"
        [[ -f $binary ]] || fail "$module.xcframework has no $kind binary."
        built_archs=" $(lipo -archs "$binary") "
        for arch in $archs; do
            [[ $built_archs == *" $arch "* ]] || fail "$module.xcframework has no $kind $arch slice."
        done
        for arch in $built_archs; do
            [[ " $archs " == *" $arch "* ]] || fail "$module.xcframework has an unexpected $kind $arch slice."
        done
    done
    slices=("$xcframework"/ios-*)
    (( ${#slices[@]} == ${#expected[@]} )) || fail "$module.xcframework has ${#slices[@]} slices, not ${#expected[@]}."
    # Nothing of the build machine, in any file, dSYMs included: the checkout and the home folder, as named and as
    # resolved, and any other home folder.
    folders=("$root" "$(cd "$root" && pwd -P)" /Users/)
    if [[ -n ${HOME:-} && $HOME != / ]]; then
        folders+=("$HOME")
        [[ ! -d $HOME ]] || folders+=("$(cd "$HOME" && pwd -P)")
    fi
    for folder in "${folders[@]}"; do
        if found=$(grep -rlaF -- "$folder" "$xcframework"); then
            fail "$module.xcframework names $folder in: $found"
        fi
    done
done

# The symbols a binary exports for one architecture, one to a line, sorted. A failed or empty listing fails the build,
# as it would otherwise count as no symbol.
exports_of() {
    local listing
    listing=$(xcrun dyld_info -arch "$2" -exports "$1") || fail "dyld_info could not list the exports of $1 ($2)."
    listing=$(awk '$1 ~ /^0x/ { print $2 }' <<< "$listing" | sort -u)
    [[ -n $listing ]] || fail "dyld_info listed no exports of $1 ($2)."
    printf '%s\n' "$listing"
}

# The public declarations of the OahuTesting SPI's file, each of which the private interfaces must mark.
spi_declarations=$(grep -cE '^[[:space:]]*public[[:space:]]' "$root/src/swift/OahuRuntime/Sources/OahuRuntime/OahuTestingSPI.swift" || true)
checked=0
for entry in "${expected[@]}"; do
    IFS=: read -r suffix sdk archs <<< "$entry"
    for slice in "$output/OahuRuntime.xcframework"/ios-*; do
        library=$(basename "$slice")
        if [[ -n $suffix && $library == *"$suffix" ]] || [[ -z $suffix && $library != *-simulator ]]; then
            break
        fi
    done
    runtime="$output/OahuRuntime.xcframework/$library"
    swiftui="$output/OahuSwiftUI.xcframework/$library"
    [[ -d $swiftui ]] || fail "OahuSwiftUI.xcframework has no $library slice."
    for module in "${modules[@]}"; do
        framework="$output/$module.xcframework/$library/$module.framework"
        if find "$framework/Modules" -name '*.swiftmodule' -type f | grep -q .; then
            fail "$library/$module.framework ships a binary module."
        fi
        if find "$framework/Modules" -name '*.package.swiftinterface' | grep -q .; then
            fail "$library/$module.framework ships a package interface."
        fi
    done
    binary="$swiftui/OahuSwiftUI.framework/OahuSwiftUI"
    runtime_binary="$runtime/OahuRuntime.framework/OahuRuntime"
    for arch in $archs; do
        for module in "${modules[@]}"; do
            interface="$output/$module.xcframework/$library/$module.framework/Modules/$module.swiftmodule/$arch-apple-ios$suffix.swiftinterface"
            [[ -s $interface ]] || fail "$library/$module.framework has no interface for $arch."
        done
        # The OahuTesting SPI, which the iOS host's smoke fixture imports, is in the private interface and never in the
        # public one. A declaration of OahuTestingSPI.swift that lost its @_spi(OahuTesting) would ship as public API
        # under its own name, which the public interface need not mention the SPI by, so the private interface must
        # mark as many declarations with it as that file declares public.
        interface="$runtime/OahuRuntime.framework/Modules/OahuRuntime.swiftmodule/$arch-apple-ios$suffix"
        if grep -q OahuTesting "$interface.swiftinterface"; then
            fail "$library ($arch): the public interface of OahuRuntime names the OahuTesting SPI."
        fi
        marked=$(grep -c '@_spi(OahuTesting)' "$interface.private.swiftinterface" || true)
        if (( marked == 0 || marked != spi_declarations )); then
            fail "$library ($arch): the private interface of OahuRuntime marks $marked declarations with @_spi(OahuTesting), and OahuTestingSPI.swift declares $spi_declarations public: each must be in the SPI."
        fi
        # Each binary is marked safe for app extensions, as the linker marks it only when it was linked for them.
        for module in "${modules[@]}"; do
            header=$(otool -arch "$arch" -hv "$output/$module.xcframework/$library/$module.framework/$module") ||
                fail "$library ($arch): otool could not read the header of $module."
            tail -n 1 <<< "$header" | grep -qw APP_EXTENSION_SAFE ||
                fail "$library ($arch): $module is not marked APP_EXTENSION_SAFE: it was not linked for app extensions."
        done
        # The libraries it loads, from this architecture's load commands: otool -L would also list its own install name.
        loads=$(otool -arch "$arch" -l "$binary") || fail "$library ($arch): otool could not read OahuSwiftUI."
        loads=$(awk '$1 == "cmd" { load = ($2 == "LC_LOAD_DYLIB") } load && $1 == "name" { print $2 }' <<< "$loads")
        grep -qx '@rpath/OahuRuntime.framework/OahuRuntime' <<< "$loads" ||
            fail "$library ($arch): OahuSwiftUI does not load the runtime from @rpath/OahuRuntime.framework/OahuRuntime."
        imports=$(xcrun dyld_info -arch "$arch" -imports "$binary") ||
            fail "$library ($arch): dyld_info could not list the imports of OahuSwiftUI."
        grep -q '(from OahuRuntime)' <<< "$imports" || fail "$library ($arch): OahuSwiftUI imports nothing from OahuRuntime."
        # A symbol both export is a copy of the runtime's. OahuSwiftUI may export its own symbols in the runtime's
        # namespace, such as an extension of a runtime type, so the name alone does not tell.
        runtime_exports=$(exports_of "$runtime_binary" "$arch")
        swiftui_exports=$(exports_of "$binary" "$arch")
        copied=$(comm -12 <(printf '%s\n' "$runtime_exports") <(printf '%s\n' "$swiftui_exports"))
        [[ -z $copied ]] || fail "$library ($arch): OahuSwiftUI exports $(wc -l <<< "$copied" | tr -d ' ') of OahuRuntime's symbols, so it holds a copy of the runtime, such as $(head -n 1 <<< "$copied")."
        xcrun --sdk "$sdk" swiftc -swift-version 6 -warnings-as-errors -target "$arch-apple-ios17.0$suffix" \
            -module-cache-path "$work/module-cache" -F "$runtime" -F "$swiftui" \
            "$work/client.swift" -o "$work/client-$library-$arch" ||
            fail "$library ($arch): a client compiled from the interfaces alone did not build."
        checked=$((checked + 1))
    done
done
(( checked > 0 )) || fail "No slice was checked."
echo "Built OahuRuntime.xcframework and OahuSwiftUI.xcframework $version in $output, and checked $checked architecture slices."
