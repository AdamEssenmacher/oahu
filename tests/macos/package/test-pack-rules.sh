#!/usr/bin/env bash
set -uo pipefail

# The XCFrameworks the macOS package's pack accepts and the ones it refuses, and the archives it makes of them:
# PackSwiftRuntime in AdamE.Oahu.macOS.csproj, run alone on stand-in XCFrameworks, so no xcodebuild runs. Each stand-in
# has an Info.plist and one slice, whose framework is a versioned bundle with its links, stamped with one version. Runs on
# a Mac and needs the macOS workload, as any build of the project does. The checks are the iOS pack's, from the file both
# projects import, so this is a copy of tests/ios/package/test-pack-rules.sh with what macOS has of its own.
project="$(cd "$(dirname "$0")/../../.." && pwd)/src/macos/AdamE.Oahu.macOS/AdamE.Oahu.macOS.csproj"
# The work folder is the one mktemp made, or the script stops: without -e a failed mktemp would leave it empty, and the
# trap removes only that folder, by the path mktemp gave. The temporary folder's trailing slash is dropped, so the
# paths the pack's messages give are the ones written here.
temporary=${TMPDIR:-/tmp}
work=$(mktemp -d "${temporary%/}/oahu-mac-pack-rules.XXXXXX") || exit 1
[[ -n $work && -d $work ]] || exit 1
readonly work
trap 'rm -rf -- "$work"' EXIT
status=0

plist() {
    cat > "$1" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
	<key>CFBundleShortVersionString</key>
	<string>$2</string>
	<key>CFBundleVersion</key>
	<string>$3</string>
</dict>
</plist>
EOF
}

# A stand-in folder of both XCFrameworks, stamped with the version given, or 1.2.3.
slice=macos-arm64_x86_64
frameworks() {
    local folder=$work/$1 version=${2:-1.2.3} module framework
    for module in OahuRuntime OahuSwiftUI; do
        framework=$folder/$module.xcframework/$slice/$module.framework
        mkdir -p "$framework/Versions/A/Resources"
        plist "$folder/$module.xcframework/Info.plist" "$version" "$version"
        echo binary > "$framework/Versions/A/$module"
        plist "$framework/Versions/A/Resources/Info.plist" "$version" "$version"
        ln -s A "$framework/Versions/Current"
        ln -s "Versions/Current/$module" "$framework/$module"
        ln -s Versions/Current/Resources "$framework/Resources"
    done
    echo "$folder"
}

check() {
    local expected=$1 pattern=$2 what=$3 folder=$4
    shift 4
    local output actual
    if output=$(dotnet msbuild "$project" -t:PackSwiftRuntime "-p:OahuXCFrameworksFolder=$folder" "$@" -nologo -v:q 2>&1); then
        actual=accepted
    elif grep -qF -- "$pattern" <<< "$output"; then
        actual=refused
    else
        # A failure for another reason, such as a missing workload, is neither.
        actual="failed: $output"
    fi
    if [[ $actual == "$expected" ]]; then
        echo "$actual: $what"
    else
        echo "::error::Expected $what to be $expected, but it was $actual."
        status=1
    fi
}

whole=$(frameworks whole)
check accepted '' 'whole frameworks at 1.2.3' "$whole" -p:PackageVersion=1.2.3
check accepted '' 'whole frameworks at 1.2.3-preview.1+abc' "$whole" -p:PackageVersion=1.2.3-preview.1+abc
check accepted '' 'whole frameworks at Version 1.2.3+abc' "$whole" -p:Version=1.2.3+abc

check refused 'OahuXCFrameworksFolder is not set' 'no folder' ''

# A version of fewer than three numbers is the three NuGet makes of it, in the bundles too; a fourth number has no place
# in a bundle version, and a leading zero NuGet would drop.
check accepted '' 'frameworks at 1.2.0 for the package version 1.2' "$(frameworks two 1.2.0)" -p:PackageVersion=1.2
check accepted '' 'frameworks at 1.0.0 for the package version 1-preview.1' "$(frameworks one 1.0.0)" -p:PackageVersion=1-preview.1
check refused "this package's version 1.2 needs 1.2.0" 'frameworks at 1.2 for the package version 1.2' \
    "$(frameworks short 1.2)" -p:PackageVersion=1.2
check refused 'has no numeric version' 'the package version 1.2.3.4' "$whole" -p:PackageVersion=1.2.3.4
check refused 'has no numeric version' 'the package version 1.2.3.0' "$whole" -p:PackageVersion=1.2.3.0
check refused 'has no numeric version' 'the package version 01.2.3' "$whole" -p:PackageVersion=01.2.3
check refused "have the bundle versions 1.2.3, and this package's version 1.2.4 needs 1.2.4" \
    'frameworks of another package version' "$whole" -p:PackageVersion=1.2.4
check refused "this package's version 2.0.0 needs 2.0.0" \
    'frameworks of another Version' "$whole" -p:Version=2.0.0

for file in OahuRuntime.xcframework/Info.plist \
    "OahuRuntime.xcframework/$slice/OahuRuntime.framework/Versions/A/OahuRuntime" \
    "OahuRuntime.xcframework/$slice/OahuRuntime.framework/Versions/A/Resources/Info.plist" \
    "OahuSwiftUI.xcframework/$slice/OahuSwiftUI.framework/Versions/A/OahuSwiftUI" \
    "OahuSwiftUI.xcframework/$slice/OahuSwiftUI.framework/Versions/A/Resources/Info.plist"; do
    partial=$(frameworks "partial-${file//\//-}")
    rm "$partial/$file"
    check refused "lacks $partial/$file." "frameworks without $file" "$partial" -p:PackageVersion=1.2.3
done

other=$(frameworks other-build)
plist "$other/OahuSwiftUI.xcframework/$slice/OahuSwiftUI.framework/Versions/A/Resources/Info.plist" 1.2.3 8.8.8
check refused "have the bundle versions 1.2.3;8.8.8" 'a framework whose CFBundleVersion differs' "$other" -p:PackageVersion=1.2.3

other=$(frameworks other-short)
plist "$other/OahuRuntime.xcframework/$slice/OahuRuntime.framework/Versions/A/Resources/Info.plist" 0.0.0 1.2.3
check refused 'needs 1.2.3' 'a framework whose CFBundleShortVersionString differs' "$other" -p:PackageVersion=1.2.3

# Each message's command builds the macOS pair.
check refused "src/swift/build-xcframeworks.sh $work/nowhere/ 1.2.3 macos." 'a folder that does not exist' "$work/nowhere" \
    -p:PackageVersion=1.2.3
check refused 'AdamE.Oahu.macOS can only be packed on a Mac' 'a pack that is not on a Mac' "$whole" -p:PackageVersion=1.2.3 \
    -p:_OahuPackHere=false

# The archives, made in a folder whose name holds what a shell reads as its own syntax and replaced by the next pack: each
# extracts to the XCFramework it was made of, links as links, and holds no file of extended attributes.
awkward=$(frameworks 'whole $name `echo t` & co')
echo one > "$awkward/OahuRuntime.xcframework/$slice/OahuRuntime.framework/Versions/A/OahuRuntime"
xattr -w com.example.oahu value "$awkward/OahuRuntime.xcframework/$slice/OahuRuntime.framework/Versions/A/OahuRuntime"
check accepted '' 'frameworks in a folder whose name is shell syntax' "$whole" -p:PackageVersion=1.2.3 "-p:IntermediateOutputPath=$work/obj & co/"
check accepted '' 'other frameworks after them' "$awkward" -p:PackageVersion=1.2.3 "-p:IntermediateOutputPath=$work/obj & co/"
for module in OahuRuntime OahuSwiftUI; do
    archive="$work/obj & co/xcframeworks/$module.xcframework.zip"
    unzip -q "$archive" -d "$work/extracted" || status=1
    # diff compares the links as links.
    if ! differences=$(diff -r --no-dereference "$awkward/$module.xcframework" "$work/extracted/$module.xcframework" 2>&1); then
        echo "::error::$module's archive is not the XCFramework it was made of. $differences"
        status=1
    elif unzip -Z1 "$archive" | grep -F '._'; then
        echo "::error::$module's archive holds files of extended attributes."
        status=1
    else
        echo "archived: $module.xcframework with its links"
    fi
done

exit $status
