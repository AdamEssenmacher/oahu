#!/usr/bin/env bash
set -uo pipefail

# Tests src/swift/build-xcframeworks.sh without building anything: the arguments it refuses, and, given a folder it
# wrote for macOS, that its checks accept that pair of XCFrameworks and refuse a copy of it damaged in one way,
# naming the damage.
#
# The script has no way to check a folder without building it, so the damaged copies reach its checks through a
# stand-in xcodebuild, first on the path: `archive` gives back the frameworks of the folder, for the script to stamp,
# and `-create-xcframework` writes the damaged copy. Every other tool the checks use is the real one.
#
# Usage: test-build-xcframeworks.sh [MACOS_FOLDER]
# MACOS_FOLDER is what `build-xcframeworks.sh MACOS_FOLDER VERSION macos` wrote, for any version. It is only read.
if (( $# > 1 )); then
    echo 'Usage: test-build-xcframeworks.sh [MACOS_FOLDER]' >&2
    exit 2
fi
script="$(cd "$(dirname "$0")/../.." && pwd)/src/swift/build-xcframeworks.sh"
work=$(mktemp -d "${TMPDIR:-/tmp}/oahu-test-xcframeworks.XXXXXX") || exit 1
trap 'rm -rf "$work"' EXIT
passed=0 failed=0

# Runs the script with the arguments after the first three, and expects the exit status and, in its output, the text.
expect() {
    local name=$1 status=$2 text=$3 output actual=0
    shift 3
    output=$(bash "$script" "$@" 2>&1) || actual=$?
    if (( actual == status )) && grep -qF -- "$text" <<< "$output"; then
        passed=$((passed + 1))
    else
        failed=$((failed + 1))
        printf 'FAILED %s: exit status %s, expected %s and "%s" in:\n%s\n' "$name" "$actual" "$status" "$text" "$output" >&2
    fi
}

expect 'an unknown platform' 2 "The platform 'tvos' is not one the script builds for: it is ios or macos." "$work/none" 1.2.3 tvos
expect 'an empty platform' 2 "it is ios or macos." "$work/none" 1.2.3 ''
expect 'no folder' 2 'Usage: '
expect 'a fourth argument' 2 'Usage: ' "$work/none" 1.2.3 macos more
[[ ! -e $work/none ]] || { echo 'FAILED: a refused argument left an output folder.' >&2; failed=$((failed + 1)); }
expect 'a fourth number for iOS' 1 'The package version 1.2.3.4 has no numeric version' "$work/out" 1.2.3.4
expect 'a fourth number for macOS' 1 'The package version 1.2.3.4 has no numeric version' "$work/out" 1.2.3.4 macos
expect 'a leading zero for macOS' 1 'The package version 1.02 has no numeric version' "$work/out" 1.02 macos

if (( $# == 1 )); then
    BUILT=$(cd "$1" && pwd) || exit 1
    export BUILT DAMAGED="$work/damaged"
    slice=macos-arm64_x86_64
    mkdir "$work/bin"
    cat > "$work/bin/xcodebuild" <<'STANDIN'
#!/usr/bin/env bash
set -euo pipefail
command=$1
while (( $# > 0 )); do
    case $1 in
        -archivePath) archive=$2 ;;
        -derivedDataPath) derived=$2 ;;
        -output) output=$2 ;;
    esac
    shift
done
if [[ $command == -create-xcframework ]]; then
    cp -R "$DAMAGED/$(basename "$output")" "$output"
    exit
fi
for module in OahuRuntime OahuSwiftUI; do
    lib="$archive.xcarchive/Products/usr/local/lib"
    products="$derived/Build/Intermediates.noindex/ArchiveIntermediates/OahuSwiftUI/BuildProductsPath/Release"
    mkdir -p "$lib" "$products"
    cp -R "$BUILT/$module.xcframework/macos-arm64_x86_64/$module.framework" "$lib/"
    cp -R "$lib/$module.framework/Versions/A/Modules/$module.swiftmodule" "$products/"
done
STANDIN
    chmod +x "$work/bin/xcodebuild"
    export PATH="$work/bin:$PATH"

    # Expects the script to fail with the text after the command, the arguments after the first two, has damaged a copy
    # of the folder. The copy is stamped 1.2.3, as the script would stamp it. runtime and swiftui are its frameworks.
    refuses() {
        local name=$1 text=$2 module key
        shift 2
        rm -rf "$DAMAGED"
        cp -R "$BUILT" "$DAMAGED"
        runtime="$DAMAGED/OahuRuntime.xcframework/$slice/OahuRuntime.framework"
        swiftui="$DAMAGED/OahuSwiftUI.xcframework/$slice/OahuSwiftUI.framework"
        for module in "$runtime" "$swiftui"; do
            for key in CFBundleShortVersionString CFBundleVersion; do
                plutil -replace "$key" -string 1.2.3 "$module/Versions/A/Resources/Info.plist"
            done
        done
        if ! "$@"; then
            echo "FAILED $name: the copy could not be damaged." >&2
            failed=$((failed + 1))
            return
        fi
        expect "$name" "$expected_status" "$text" "$work/out" 1.2.3 macos
    }

    drop_architecture() { lipo "$1" -remove x86_64 -output "$1"; }
    copy_over_link() { local target; target=$(cd "$(dirname "$1")" && cd "$(dirname "$(readlink "$1")")" && pwd)/$(basename "$(readlink "$1")"); rm "$1" && cp -R "$target" "$1"; }
    absolute_link() { local target; target=$(cd "$1" && pwd -P); rm "$1" && ln -s "$target" "$1"; }
    older_macos() { xcrun vtool -arch x86_64 -set-build-version macos 13.0 14.0 -replace -output "$1" "$1" 2> /dev/null; }
    # Clears MH_APP_EXTENSION_SAFE in the header of the arm64 binary.
    unmark() {
        lipo "$1" -thin arm64 -output "$work/thin" &&
            python3 -c 'import struct, sys
with open(sys.argv[1], "r+b") as file:
    file.seek(24); flags = struct.unpack("<I", file.read(4))[0]
    file.seek(24); file.write(struct.pack("<I", flags & ~0x02000000))' "$work/thin" &&
            lipo "$1" -replace arm64 "$work/thin" -output "$1"
    }
    other_install_name() {
        install_name_tool -change @rpath/OahuRuntime.framework/Versions/A/OahuRuntime \
            @rpath/OahuRuntime.framework/OahuRuntime "$1" 2> /dev/null
    }
    unmark_spi() { sed -i '' '1,/@_spi(OahuTesting)/s/@_spi(OahuTesting) *//' "$1"; }
    # Puts in place of OahuSwiftUI a library that loads the runtime, and exports a symbol the runtime also exports
    # (copy) or imports nothing from it (nothing).
    stand_in_swiftui() {
        local symbols copied imported
        symbols=$(xcrun dyld_info -arch arm64 -exports "$runtime/OahuRuntime" | awk '$1 ~ /^0x/ { print $2 }')
        copied=$(sed -n 1p <<< "$symbols") imported=$(sed -n 2p <<< "$symbols")
        if [[ $1 == copy ]]; then
            printf 'extern int imported __asm__("%s");\nint copied __asm__("%s") = 1;\nint *use(void) { return &imported; }\n' \
                "$imported" "$copied" > "$work/swiftui.c"
        else
            echo 'int own = 1;' > "$work/swiftui.c"
        fi
        xcrun --sdk macosx clang -dynamiclib -arch arm64 -arch x86_64 -mmacosx-version-min=14.0 -fapplication-extension \
            -F "$(dirname "$runtime")" -Wl,-needed_framework,OahuRuntime "$work/swiftui.c" -o "$swiftui/Versions/A/OahuSwiftUI"
    }

    # shellcheck disable=SC2034 # The damaging commands below use it.
    modules=Versions/A/Modules
    expected_status=0
    refuses 'the folder as it was built' 'and checked 2 architecture slices.' true
    expected_status=1
    # shellcheck disable=SC2016 # $runtime and $swiftui are the copy's, set when the command runs.
    {
        refuses 'a missing architecture' 'OahuRuntime.xcframework has no Mac x86_64 slice.' \
            eval 'drop_architecture "$runtime/Versions/A/OahuRuntime"'
        refuses 'another slice' 'OahuSwiftUI.xcframework holds more than the slice macos-arm64_x86_64' \
            eval 'mkdir "$DAMAGED/OahuSwiftUI.xcframework/ios-arm64"'
        refuses 'a copy in place of the binary link' 'OahuRuntime is not a link to Versions/Current/OahuRuntime.' \
            eval 'copy_over_link "$runtime/OahuRuntime"'
        refuses 'a copy in place of the current version' 'Versions/Current is not a link to A.' \
            eval 'copy_over_link "$swiftui/Versions/Current"'
        refuses 'an absolute link' 'Modules is not a link to Versions/Current/Modules.' eval 'absolute_link "$swiftui/Modules"'
        refuses 'a file beside the links' 'OahuRuntime.framework is not a versioned bundle: it also holds' \
            eval 'touch "$runtime/Info.plist"'
        refuses 'another version' 'has the CFBundleVersion 1.2.4, not 1.2.3.' \
            eval 'plutil -replace CFBundleVersion -string 1.2.4 "$swiftui/Resources/Info.plist"'
        refuses 'a binary property list' "Info.plist is missing or not XML." \
            eval 'plutil -convert binary1 "$runtime/Resources/Info.plist"'
        refuses 'a home folder in a dSYM' 'names /Users/ in:' \
            eval 'echo /Users/someone/oahu >> "$DAMAGED/OahuSwiftUI.xcframework/$slice/dSYMs/OahuSwiftUI.framework.dSYM/Contents/Info.plist"'
        refuses 'a binary module' 'OahuRuntime.framework ships a binary module.' \
            eval 'touch "$runtime/$modules/OahuRuntime.swiftmodule/arm64-apple-macos.swiftmodule"'
        refuses 'a package interface' 'OahuSwiftUI.framework ships a package interface.' \
            eval 'touch "$swiftui/$modules/OahuSwiftUI.swiftmodule/arm64-apple-macos.package.swiftinterface"'
        refuses 'a missing interface' 'OahuSwiftUI.framework has no interface for x86_64.' \
            eval 'rm "$swiftui/$modules/OahuSwiftUI.swiftmodule/x86_64-apple-macos.swiftinterface"'
        refuses 'the SPI in the public interface' 'the public interface of OahuRuntime names the OahuTesting SPI.' \
            eval 'echo "// OahuTesting" >> "$runtime/$modules/OahuRuntime.swiftmodule/arm64-apple-macos.swiftinterface"'
        refuses 'a declaration out of the SPI' 'each must be in the SPI.' \
            eval 'unmark_spi "$runtime/$modules/OahuRuntime.swiftmodule/arm64-apple-macos.private.swiftinterface"'
        refuses 'a binary not marked for extensions' '(arm64): OahuSwiftUI is not marked APP_EXTENSION_SAFE' \
            eval 'unmark "$swiftui/Versions/A/OahuSwiftUI"'
        refuses 'an older macOS for one architecture' '(x86_64): OahuRuntime is built for MACOS 13.0, not MACOS 14.0.' \
            eval 'older_macos "$runtime/Versions/A/OahuRuntime"'
        refuses 'another path of the runtime' 'does not load the runtime from @rpath/OahuRuntime.framework/Versions/A/OahuRuntime.' \
            eval 'other_install_name "$swiftui/Versions/A/OahuSwiftUI"'
        refuses 'a library that uses no runtime' 'OahuSwiftUI imports nothing from OahuRuntime.' stand_in_swiftui nothing
        refuses 'a copy of the runtime' 'so it holds a copy of the runtime' stand_in_swiftui copy
        # The compiler reads the private interface where there is one, so that is the one to break.
        refuses 'an interface that does not compile' '(x86_64): a client compiled from the interfaces alone did not build.' \
            eval 'echo "public func broken(" >> "$runtime/$modules/OahuRuntime.swiftmodule/x86_64-apple-macos.private.swiftinterface"'
    }
fi

echo "$passed passed, $failed failed."
(( failed == 0 ))
