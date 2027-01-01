#!/usr/bin/env bash
set -euo pipefail

# Builds OahuRuntime.xcframework and OahuSwiftUI.xcframework into OUTPUT_DIR, with library evolution, module interfaces
# and dSYMs, from the two Swift packages, restricted to the API that app extensions may use. PLATFORM says for what:
# ios, the default, for devices (arm64) and for the simulator (arm64 and x86_64), or macos, for the Mac (arm64 and
# x86_64 in one slice, macOS 14 and later). A pair of XCFrameworks holds one platform's slices, never both platforms'.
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
# A Mac framework is a versioned bundle: its files are in Versions/A, Versions/Current links to A, and the framework's
# folder holds links into Versions/Current. Xcode's has no Modules folder, so the script adds it with its link.
#
# The compilers write the checkout into the debug information as /oahu, so the dSYMs do not name it. The build's work
# folder is left as it is, a new folder under the temporary folder: dsymutil reads the precompiled modules there by the
# paths the debug information gives, to copy their types into the dSYMs.
#
# The build then checks the result, and fails naming what is wrong:
# - each XCFramework has exactly a device slice of arm64 and a simulator slice of arm64 and x86_64, or for macOS exactly
#   the slice macos-arm64_x86_64;
# - every slice holds the interface of each module for each of those architectures;
# - for each architecture, OahuSwiftUI loads the runtime from @rpath/OahuRuntime.framework/OahuRuntime, imports from
#   it, and exports no symbol that OahuRuntime exports, so an app that links both has one runtime. The Mac's path is
#   @rpath/OahuRuntime.framework/Versions/A/OahuRuntime;
# - no file of either XCFramework, its dSYMs included, names the checkout or the home folder, so nothing of the build
#   machine ships. The dSYMs name the work folder, so a temporary folder inside the home folder fails the build;
# - each binary, for each architecture, is marked APP_EXTENSION_SAFE in its header;
# - a client compiled from the interfaces alone, for every slice and architecture, builds and links;
# - for macOS alone, each framework is a versioned bundle with its relative links, its Info.plist is XML and holds the
#   identifier and version above, and each binary, for each architecture, is built for macOS 14.0. The iOS package's own
#   checks read the versions of the iOS frameworks.
#
# Usage: build-xcframeworks.sh OUTPUT_DIR [VERSION [PLATFORM]]
# OUTPUT_DIR gets OahuRuntime.xcframework and OahuSwiftUI.xcframework, replacing any already there, another platform's
# included. The build's own work goes in a new directory, removed when the run ends.
if (( $# < 1 || $# > 3 )) || [[ -z $1 ]]; then
    echo 'Usage: build-xcframeworks.sh OUTPUT_DIR [VERSION [PLATFORM]]' >&2
    exit 2
fi
platform=${3-ios}
if [[ $platform != ios && $platform != macos ]]; then
    echo "build-xcframeworks.sh: The platform '$platform' is not one the script builds for: it is ios or macos." >&2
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

if (( $# >= 2 )); then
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

# What differs between the platforms:
# - destinations: what to archive, as name:destination:the build's products folder;
# - expected: the slices each XCFramework must have, and the architectures of each: library suffix, SDK, architectures;
# - plain: what the messages call the slice without a suffix;
# - contents and resources: where a framework keeps its files, and its Info.plist;
# - settings: build settings of the platform's own.
if [[ $platform == ios ]]; then
    destinations=(
        'device:generic/platform=iOS:Release-iphoneos'
        'simulator:generic/platform=iOS Simulator:Release-iphonesimulator'
    )
    expected=(
        ':iphoneos:arm64'
        '-simulator:iphonesimulator:arm64 x86_64'
    )
    minimum=17.0 plain=device contents='' resources=''
    settings=()
else
    # xcodebuild warns that Mac Catalyst matches too, and takes the first, macOS. A Catalyst slice would be named ios-,
    # so the checks would find no Mac slice.
    destinations=('mac:generic/platform=macOS:Release')
    expected=(':macosx:arm64 x86_64')
    minimum=14.0 plain=Mac contents=Versions/A/ resources=Versions/A/Resources/
    settings=("MACOSX_DEPLOYMENT_TARGET=$minimum")
fi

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
    IFS=: read -r name destination products <<< "$entry"
    # A derived data folder of its own: each archive replaces the archive intermediates the interfaces are copied from.
    (cd "$root/src/swift/OahuSwiftUI" && xcodebuild archive -quiet -scheme OahuSwiftUI -destination "$destination" \
        -archivePath "$work/$name" -derivedDataPath "$work/derived-$name" \
        SKIP_INSTALL=NO BUILD_LIBRARY_FOR_DISTRIBUTION=YES CODE_SIGNING_ALLOWED=NO \
        APPLICATION_EXTENSION_API_ONLY=YES LINKER_DRIVER=clang ${settings[@]+"${settings[@]}"} \
        "OTHER_SWIFT_FLAGS=$swift_flags" "OTHER_CFLAGS=$c_flags")
    built="$work/derived-$name/Build/Intermediates.noindex/ArchiveIntermediates/OahuSwiftUI/BuildProductsPath/$products"
    for module in "${modules[@]}"; do
        framework="$work/$name.xcarchive/Products/usr/local/lib/$module.framework"
        [[ -f $framework/$module ]] || fail "The $name archive has no $module.framework."
        [[ -d $built/$module.swiftmodule ]] || fail "The $name build has no $module.swiftmodule to take the interfaces from."
        target="$framework/${contents}Modules/$module.swiftmodule"
        mkdir -p "$target"
        [[ -e $framework/Modules ]] || ln -s Versions/Current/Modules "$framework/Modules"
        find "$built/$module.swiftmodule" -maxdepth 1 -type f \( -name '*.swiftdoc' -o -name '*.swiftinterface' \) \
            ! -name '*.package.swiftinterface' -exec cp {} "$target/" \;
        plist="$framework/${resources}Info.plist"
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

# The Mac's own checks of one framework, by its module: the slice's folder, the versioned bundle and the stamp.
check_mac_framework() {
    local module=$1 slice=macos-arm64_x86_64 framework plist found entry name target
    found=$(find "$output/$module.xcframework" -mindepth 1 -maxdepth 1 ! -name Info.plist ! -name "$slice")
    [[ -z $found ]] || fail "$module.xcframework holds more than the slice $slice: $found"
    framework="$output/$module.xcframework/$slice/$module.framework"
    [[ -d $framework/Versions/A && ! -L $framework/Versions/A ]] || fail "$module.framework has no folder Versions/A."
    for entry in Versions/Current:A "$module:Versions/Current/$module" Resources:Versions/Current/Resources \
        Modules:Versions/Current/Modules; do
        name=${entry%%:*} target=${entry#*:}
        [[ -L $framework/$name && $(readlink "$framework/$name") == "$target" ]] ||
            fail "$module.framework is not a versioned bundle: $name is not a link to $target."
    done
    # codesign refuses a bundle with anything else in its root.
    found=$(find "$framework" -mindepth 1 -maxdepth 1 ! -name Versions ! -name "$module" ! -name Resources ! -name Modules)
    found+=$(find "$framework/Versions" -mindepth 1 -maxdepth 1 ! -name A ! -name Current)
    [[ -z $found ]] || fail "$module.framework is not a versioned bundle: it also holds $found"
    plist="$framework/${resources}Info.plist"
    [[ $(head -c 5 "$plist") == '<?xml' ]] || fail "$module.framework's Info.plist is missing or not XML."
    for entry in "CFBundleIdentifier:AdamE.Oahu.$module" "CFBundleShortVersionString:$bundle_version" \
        "CFBundleVersion:$bundle_version"; do
        name=${entry%%:*} target=${entry#*:}
        found=$(plutil -extract "$name" raw "$plist") || fail "$module.framework's Info.plist has no $name."
        [[ $found == "$target" ]] || fail "$module.framework's Info.plist has the $name $found, not $target."
    done
}

for module in "${modules[@]}"; do
    xcframework="$output/$module.xcframework"
    for entry in "${expected[@]}"; do
        IFS=: read -r suffix sdk archs <<< "$entry"
        kind=${suffix:+simulator}
        kind=${kind:-$plain}
        # The slice's folder names its architectures, so it is found by its platform alone.
        matches=()
        for slice in "$xcframework/$platform"-*; do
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
    slices=("$xcframework/$platform"-*)
    (( ${#slices[@]} == ${#expected[@]} )) || fail "$module.xcframework has ${#slices[@]} slices, not ${#expected[@]}."
    [[ $platform != macos ]] || check_mac_framework "$module"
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
    for slice in "$output/OahuRuntime.xcframework/$platform"-*; do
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
        if find "$framework/${contents}Modules" -name '*.swiftmodule' -type f | grep -q .; then
            fail "$library/$module.framework ships a binary module."
        fi
        if find "$framework/${contents}Modules" -name '*.package.swiftinterface' | grep -q .; then
            fail "$library/$module.framework ships a package interface."
        fi
    done
    binary="$swiftui/OahuSwiftUI.framework/OahuSwiftUI"
    runtime_binary="$runtime/OahuRuntime.framework/OahuRuntime"
    for arch in $archs; do
        for module in "${modules[@]}"; do
            interface="$output/$module.xcframework/$library/$module.framework/Modules/$module.swiftmodule/$arch-apple-$platform$suffix.swiftinterface"
            [[ -s $interface ]] || fail "$library/$module.framework has no interface for $arch."
        done
        # The OahuTesting SPI, which the iOS host's smoke fixture imports, is in the private interface and never in the
        # public one. A declaration of OahuTestingSPI.swift that lost its @_spi(OahuTesting) would ship as public API
        # under its own name, which the public interface need not mention the SPI by, so the private interface must
        # mark as many declarations with it as that file declares public.
        interface="$runtime/OahuRuntime.framework/Modules/OahuRuntime.swiftmodule/$arch-apple-$platform$suffix"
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
            if [[ $platform == macos ]]; then
                build=$(xcrun vtool -arch "$arch" -show-build "$output/$module.xcframework/$library/$module.framework/$module") ||
                    fail "$library ($arch): vtool could not read the build version of $module."
                build=$(awk '$1 == "platform" || $1 == "minos" { print $2 }' <<< "$build" | paste -sd ' ' -)
                [[ $build == "MACOS $minimum" ]] ||
                    fail "$library ($arch): $module is built for ${build:-no platform}, not MACOS $minimum."
            fi
        done
        # The libraries it loads, from this architecture's load commands: otool -L would also list its own install name.
        loads=$(otool -arch "$arch" -l "$binary") || fail "$library ($arch): otool could not read OahuSwiftUI."
        loads=$(awk '$1 == "cmd" { load = ($2 == "LC_LOAD_DYLIB") } load && $1 == "name" { print $2 }' <<< "$loads")
        install_name="@rpath/OahuRuntime.framework/${contents}OahuRuntime"
        grep -qxF "$install_name" <<< "$loads" ||
            fail "$library ($arch): OahuSwiftUI does not load the runtime from $install_name."
        imports=$(xcrun dyld_info -arch "$arch" -imports "$binary") ||
            fail "$library ($arch): dyld_info could not list the imports of OahuSwiftUI."
        grep -q '(from OahuRuntime)' <<< "$imports" || fail "$library ($arch): OahuSwiftUI imports nothing from OahuRuntime."
        # A symbol both export is a copy of the runtime's. OahuSwiftUI may export its own symbols in the runtime's
        # namespace, such as an extension of a runtime type, so the name alone does not tell.
        runtime_exports=$(exports_of "$runtime_binary" "$arch")
        swiftui_exports=$(exports_of "$binary" "$arch")
        copied=$(comm -12 <(printf '%s\n' "$runtime_exports") <(printf '%s\n' "$swiftui_exports"))
        [[ -z $copied ]] || fail "$library ($arch): OahuSwiftUI exports $(wc -l <<< "$copied" | tr -d ' ') of OahuRuntime's symbols, so it holds a copy of the runtime, such as $(head -n 1 <<< "$copied")."
        xcrun --sdk "$sdk" swiftc -swift-version 6 -warnings-as-errors -target "$arch-apple-$platform$minimum$suffix" \
            -module-cache-path "$work/module-cache" -F "$runtime" -F "$swiftui" \
            "$work/client.swift" -o "$work/client-$library-$arch" ||
            fail "$library ($arch): a client compiled from the interfaces alone did not build."
        checked=$((checked + 1))
    done
done
(( checked > 0 )) || fail "No slice was checked."
echo "Built OahuRuntime.xcframework and OahuSwiftUI.xcframework $version in $output, and checked $checked architecture slices."
