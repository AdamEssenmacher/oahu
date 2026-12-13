#!/bin/bash
# Builds the app's Swift package into <module>.xcframework, for AdamE.Oahu.Build.Swift.targets: one xcodebuild archive
# of the package's dynamic library product for the one destination and architecture given, then an XCFramework of it.
#
# Usage: oahu-swift-build.sh PACKAGE MODULE DESTINATION ARCH CONFIGURATION IOS WORK BUNDLE_ID SHORT_VERSION VERSION
#
# Everything goes in WORK: xcodebuild's derived data and package cache, the archive, the log, xcodebuild.log, and the
# XCFramework, which replaces the one there only once it is made. When the archive fails, it prints each error that
# names a file, once, in the form MSBuild reads as an error with its file, line and column, and xcodebuild's own
# errors as text; nothing else of the log. The framework's bundle identifier and versions are set from the app's.
set -uo pipefail
if (( $# != 10 )); then
    echo 'Usage: oahu-swift-build.sh PACKAGE MODULE DESTINATION ARCH CONFIGURATION IOS WORK BUNDLE_ID SHORT_VERSION VERSION' >&2
    exit 2
fi
package=$1 module=$2 destination=$3 arch=$4 configuration=$5 ios=$6 work=$7 bundle_id=$8 short_version=$9 version=${10}
log=$work/xcodebuild.log
archive=$work/archive.xcarchive

mkdir -p "$work"
rm -rf "$archive"
cd "$package" || exit 2
xcodebuild archive -scheme "$module" -destination "$destination" -configuration "$configuration" \
    -archivePath "$archive" -derivedDataPath "$work/DerivedData" -clonedSourcePackagesDirPath "$work/SourcePackages" \
    "ARCHS=$arch" ONLY_ACTIVE_ARCH=NO SKIP_INSTALL=NO CODE_SIGNING_ALLOWED=NO "IPHONEOS_DEPLOYMENT_TARGET=$ios" \
    > "$log" 2>&1
status=$?
if (( status != 0 )); then
    sed -nE 's/^(\/[^:]+):([0-9]+):([0-9]+): error: (.*)$/\1(\2,\3): error : \4/p' "$log" | awk '!seen[$0]++'
    sed -nE 's/^xcodebuild: error: (.*)$/  xcodebuild reported: \1/p' "$log" | awk '!seen[$0]++'
    exit "$status"
fi

framework=$archive/Products/usr/local/lib/$module.framework
if [[ ! -f $framework/Info.plist ]]; then
    echo "  The archive holds no $module.framework: the package needs a dynamic library product named $module."
    exit 3
fi
plutil -replace CFBundleIdentifier -string "$bundle_id" "$framework/Info.plist" || exit 4
if [[ -n $short_version ]]; then
    plutil -replace CFBundleShortVersionString -string "$short_version" "$framework/Info.plist" || exit 4
fi
if [[ -n $version ]]; then
    plutil -replace CFBundleVersion -string "$version" "$framework/Info.plist" || exit 4
fi

staged=$work/staged/$module.xcframework
rm -rf "$work/staged"
arguments=(-framework "$framework")
if [[ -d $archive/dSYMs/$module.framework.dSYM ]]; then
    arguments+=(-debug-symbols "$archive/dSYMs/$module.framework.dSYM")
fi
xcodebuild -create-xcframework "${arguments[@]}" -output "$staged" >> "$log" 2>&1 || exit 5
rm -rf "${work:?}/$module.xcframework"
mv "$staged" "$work/$module.xcframework"
rm -rf "$work/staged"
