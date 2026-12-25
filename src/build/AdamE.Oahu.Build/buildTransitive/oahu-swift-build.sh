#!/bin/bash
# Builds the app's Swift package into <module>.xcframework, for AdamE.Oahu.Build.Swift.targets: one xcodebuild archive
# of the package's dynamic library product for the one platform and architecture given, then an XCFramework of it.
#
# Usage: oahu-swift-build.sh PACKAGE MODULE PLATFORM ARCH CONFIGURATION MINIMUM_OS WORK BUNDLE_ID SHORT_VERSION
#                            VERSION
#
# PLATFORM is the SDK's name, iphoneos, iphonesimulator or macosx, and any other is a failure. It alone
# decides xcodebuild's destination. MINIMUM_OS is the platform's lowest version that the framework runs on.
#
# Everything goes in WORK: xcodebuild's derived data and package cache, the archive, the log, xcodebuild.log, and the
# XCFramework, which replaces the one there only once it is made. When the archive fails, it prints each error that
# names a file, once, in the form MSBuild reads as an error with its file, line and column, and xcodebuild's own
# errors as text; nothing else of the log. The framework's bundle identifier and versions are set from the app's.
#
# The framework holds, in its resource folder, every resource bundle the archive built for the platform: one for each
# target with resources that is linked into it, the package's own and those of the packages it depends on. The
# Bundle.module that SwiftPM generates looks there, and the app embeds and signs them with the framework. The folder is
# an iOS framework's root, and a Mac framework's Versions/A/Resources: codesign refuses a bundle at the root of a Mac
# framework, which holds only links and Versions. A tool that the package's build runs is built for the Mac too, so on
# macOS the bundle of a tool with resources is among these, and nothing reads it there.
#
# Errors are not left to set -e: each command that can fail is checked where it runs, and says what failed, so that
# any failure is a nonzero exit, which the targets make OAHU223.
set -uo pipefail
if (( $# != 10 )); then
    echo 'Usage: oahu-swift-build.sh PACKAGE MODULE PLATFORM ARCH CONFIGURATION MINIMUM_OS WORK BUNDLE_ID SHORT_VERSION VERSION' >&2
    exit 2
fi
package=$1 module=$2 platform=$3 arch=$4 configuration=$5 minimum_os=$6 work=$7 bundle_id=$8 short_version=$9 version=${10}
log=$work/xcodebuild.log
archive=$work/archive.xcarchive

fail() {
    echo "  $1"
    exit "$2"
}

# What differs between the platforms:
# - destination: xcodebuild's destination;
# - products_folder: the build's folder of products, which has no platform in its name on macOS;
# - deployment_setting: the build setting that takes MINIMUM_OS;
# - resources: a framework's resource folder within it, which holds its Info.plist too;
# - bundle_plist: a resource bundle's Info.plist within it.
case $platform in
    iphoneos | iphonesimulator)
        destination='generic/platform=iOS'
        [[ $platform == iphonesimulator ]] && destination='generic/platform=iOS Simulator'
        products_folder=$configuration-$platform deployment_setting=IPHONEOS_DEPLOYMENT_TARGET
        resources='' bundle_plist=Info.plist
        ;;
    macosx)
        destination='generic/platform=macOS'
        products_folder=$configuration deployment_setting=MACOSX_DEPLOYMENT_TARGET
        resources=Versions/A/Resources/ bundle_plist=Contents/Info.plist
        ;;
    *) fail "The platform '$platform' is not one this script builds for: iphoneos, iphonesimulator or macosx." 2 ;;
esac

mkdir -p "$work" || fail "Could not make $work." 2
rm -rf "$archive" || fail "Could not remove the earlier archive, $archive." 2
# The archive's products for its configuration and platform, where it builds each resource bundle, as a link to the
# bundle in its intermediate folder. Both are removed first, each by its own path in WORK, so that the folder holds only
# the bundles this archive builds, which xcodebuild builds again, and none of a target that has no resources now. A link
# is removed and never followed, so nothing it names is.
intermediates=$work/DerivedData/Build/Intermediates.noindex/ArchiveIntermediates/$module
products=$intermediates/BuildProductsPath/$products_folder
shopt -s nullglob
for bundle in "$products"/*.bundle "$intermediates/IntermediateBuildFilesPath/UninstalledProducts/$platform"/*.bundle; do
    rm -rf "$bundle" || fail "Could not remove the earlier resource bundle, $bundle." 2
done
cd "$package" || fail "Could not enter the package's folder, $package." 2
# SwiftPM keeps what each Package.swift evaluated to, for its text and the environment, and not for the files it looks
# at. So a manifest that sets a flag when a file exists would keep the last archive's answer after that file came or
# went. This runs only when an input changed, so a value of its own in the environment has each archive evaluate anew.
OAHU_SWIFT_ARCHIVE="$(date +%s)-$$-$RANDOM"
export OAHU_SWIFT_ARCHIVE
xcodebuild archive -scheme "$module" -destination "$destination" -configuration "$configuration" \
    -archivePath "$archive" -derivedDataPath "$work/DerivedData" -clonedSourcePackagesDirPath "$work/SourcePackages" \
    "ARCHS=$arch" ONLY_ACTIVE_ARCH=NO SKIP_INSTALL=NO CODE_SIGNING_ALLOWED=NO "$deployment_setting=$minimum_os" \
    > "$log" 2>&1
status=$?
if (( status != 0 )); then
    sed -nE 's/^(\/[^:]+):([0-9]+):([0-9]+): error: (.*)$/\1(\2,\3): error : \4/p' "$log" | awk '!seen[$0]++'
    sed -nE 's/^xcodebuild: error: (.*)$/  xcodebuild reported: \1/p' "$log" | awk '!seen[$0]++'
    exit "$status"
fi

framework=$archive/Products/usr/local/lib/$module.framework
plist=$framework/${resources}Info.plist
if [[ ! -f $plist ]]; then
    fail "The archive holds no $module.framework: the package needs a dynamic library product named $module." 3
fi
plutil -replace CFBundleIdentifier -string "$bundle_id" "$plist" ||
    fail "Could not set the framework's bundle identifier." 4
if [[ -n $short_version ]]; then
    plutil -replace CFBundleShortVersionString -string "$short_version" "$plist" ||
        fail "Could not set the framework's short version." 4
fi
if [[ -n $version ]]; then
    plutil -replace CFBundleVersion -string "$version" "$plist" || fail "Could not set the framework's version." 4
fi
# As XML, whose bytes follow from its contents alone: the SDK merges the apps of a build for several runtime
# identifiers, and refuses a file that differs between them, as two binary property lists of the same contents can.
# Each resource bundle's Info.plist is written as XML too.
plutil -convert xml1 "$plist" || fail "Could not write the framework's Info.plist as XML." 4
for bundle in "$products"/*.bundle; do
    name=${bundle##*/}
    copy=$framework/$resources$name
    cp -RH "$bundle" "$copy" || fail "Could not copy the resource bundle $name into the framework." 4
    if [[ -f $copy/$bundle_plist ]]; then
        plutil -convert xml1 "$copy/$bundle_plist" || fail "Could not write $name's Info.plist as XML." 4
    fi
done

staged=$work/staged/$module.xcframework
rm -rf "$work/staged" || fail "Could not remove the earlier staging folder, $work/staged." 5
arguments=(-framework "$framework")
if [[ -d $archive/dSYMs/$module.framework.dSYM ]]; then
    arguments+=(-debug-symbols "$archive/dSYMs/$module.framework.dSYM")
fi
xcodebuild -create-xcframework "${arguments[@]}" -output "$staged" >> "$log" 2>&1 || fail "xcodebuild could not make $module.xcframework." 5
rm -rf "${work:?}/$module.xcframework" || fail "Could not remove the earlier $work/$module.xcframework." 6
mv "$staged" "$work/$module.xcframework" || fail "Could not move $staged to $work/$module.xcframework." 6
# The XCFramework is in place: a staging folder left behind is removed by the next run.
rm -rf "$work/staged" || true
