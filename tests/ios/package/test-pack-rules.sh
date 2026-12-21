#!/usr/bin/env bash
set -uo pipefail

# The XCFrameworks the iOS package's pack accepts and the ones it refuses: PackSwiftRuntime in AdamE.Oahu.iOS.csproj,
# run alone on stand-in XCFrameworks, so no xcodebuild runs. Each stand-in has the files the target reads, an
# Info.plist for each framework and a binary and an Info.plist for each slice, stamped with one version. Needs the iOS
# workload, as any build of the project does.
project="$(cd "$(dirname "$0")/../../.." && pwd)/src/ios/AdamE.Oahu.iOS/AdamE.Oahu.iOS.csproj"
# The work folder is the one mktemp made, or the script stops: without -e a failed mktemp would leave it empty, and the
# trap removes only that folder, by the path mktemp gave. The temporary folder's trailing slash is dropped, so the
# paths the pack's messages give are the ones written here.
temporary=${TMPDIR:-/tmp}
work=$(mktemp -d "${temporary%/}/oahu-pack-rules.XXXXXX") || exit 1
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
frameworks() {
    local folder=$work/$1 version=${2:-1.2.3} module slice
    for module in OahuRuntime OahuSwiftUI; do
        mkdir -p "$folder/$module.xcframework"
        plist "$folder/$module.xcframework/Info.plist" "$version" "$version"
        for slice in ios-arm64 ios-arm64_x86_64-simulator; do
            mkdir -p "$folder/$module.xcframework/$slice/$module.framework"
            echo binary > "$folder/$module.xcframework/$slice/$module.framework/$module"
            plist "$folder/$module.xcframework/$slice/$module.framework/Info.plist" "$version" "$version"
        done
    done
    echo "$folder"
}

# The props the pack writes, which give AdamE.Oahu.iOS's targets the package's version, in an intermediate folder here.
readonly version_props=$work/obj/buildTransitive/AdamE.Oahu.iOS.Version.props

check() {
    local expected=$1 pattern=$2 what=$3 folder=$4
    shift 4
    local output actual
    rm -f -- "$version_props"
    if output=$(dotnet msbuild "$project" -t:PackSwiftRuntime "-p:OahuXCFrameworksFolder=$folder" "-p:IntermediateOutputPath=$work/obj/" "$@" -nologo -v:q 2>&1); then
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

# The version an accepted pack gives AdamE.Oahu.iOS's targets: as NuGet names the package, with three numbers and the
# prerelease label, without build metadata, which NuGet leaves out of the package's identity.
gives() {
    local version=$1 what=$2
    if grep -qxF "<_OahuIosVersion>$version</_OahuIosVersion>" "$version_props" 2>/dev/null; then
        echo "gives $version: $what"
    else
        echo "::error::Expected $what to give the targets the version $version, but its props are: $(cat "$version_props" 2>&1)"
        status=1
    fi
}

whole=$(frameworks whole)
check accepted '' 'whole frameworks at 1.2.3' "$whole" -p:PackageVersion=1.2.3
gives 1.2.3 'the package version 1.2.3'
check accepted '' 'whole frameworks at 1.2.3-preview.1+abc' "$whole" -p:PackageVersion=1.2.3-preview.1+abc
gives 1.2.3-preview.1 'the package version 1.2.3-preview.1+abc'
check accepted '' 'whole frameworks at Version 1.2.3+abc' "$whole" -p:Version=1.2.3+abc
gives 1.2.3 'the Version 1.2.3+abc'

check refused 'OahuXCFrameworksFolder is not set' 'no folder' ''

# A version of fewer than three numbers is the three NuGet makes of it, in the bundles too; a fourth number has no place
# in a bundle version, and a leading zero NuGet would drop.
two=$(frameworks two 1.2.0)
check accepted '' 'frameworks at 1.2.0 for the package version 1.2' "$two" -p:PackageVersion=1.2
gives 1.2.0 'the package version 1.2'
check accepted '' 'frameworks at 1.2.0 for the package version 1.2.0' "$two" -p:PackageVersion=1.2.0
gives 1.2.0 'the package version 1.2.0'
check accepted '' 'frameworks at 1.0.0 for the package version 1-preview.1' "$(frameworks one 1.0.0)" -p:PackageVersion=1-preview.1
gives 1.0.0-preview.1 'the package version 1-preview.1'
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
    OahuRuntime.xcframework/ios-arm64_x86_64-simulator/OahuRuntime.framework/OahuRuntime \
    OahuRuntime.xcframework/ios-arm64/OahuRuntime.framework/OahuRuntime \
    OahuSwiftUI.xcframework/ios-arm64_x86_64-simulator/OahuSwiftUI.framework/Info.plist \
    OahuSwiftUI.xcframework/ios-arm64/OahuSwiftUI.framework/OahuSwiftUI; do
    partial=$(frameworks "partial-${file//\//-}")
    rm "$partial/$file"
    check refused "lacks $partial/$file." "frameworks without $file" "$partial" -p:PackageVersion=1.2.3
done

other=$(frameworks other-build)
plist "$other/OahuSwiftUI.xcframework/ios-arm64/OahuSwiftUI.framework/Info.plist" 1.2.3 8.8.8
check refused "have the bundle versions 1.2.3;8.8.8" 'a framework whose CFBundleVersion differs' "$other" -p:PackageVersion=1.2.3

other=$(frameworks other-short)
plist "$other/OahuRuntime.xcframework/ios-arm64_x86_64-simulator/OahuRuntime.framework/Info.plist" 0.0.0 1.2.3
check refused 'needs 1.2.3' 'a framework whose CFBundleShortVersionString differs' "$other" -p:PackageVersion=1.2.3

exit $status
