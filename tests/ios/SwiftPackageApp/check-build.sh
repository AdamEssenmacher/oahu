#!/usr/bin/env bash
set -Eeuo pipefail

# Builds the Swift package app for the simulator, as an app that references AdamE.Oahu.Build is built, and checks the
# Swift build's steps, each on the build before it:
# 1. cold: the app embeds its Swift package's framework and the runtime's two, and links all three;
# 2. incremental: only the app's C# changed, so the Swift archive is skipped and the framework is not rewritten, and
#    the app, linked again, still embeds and links the three;
# 3. a runtime framework's slice changed in place, its Info.plist not: the framework is built again;
# 4. a renamed contract: the framework is built again, with the new provider class and without the old one;
# 5. a generation error: the build fails with the generator's error, runs no xcodebuild and leaves the framework;
# 6. a Swift compile error: the build fails with the error at its file and line;
# and last builds the app as it is checked in, for the simulator run.
#
# Usage: check-build.sh RUNTIME_FOLDER COPY_FOLDER. RUNTIME_FOLDER is build-xcframeworks.sh's output. COPY_FOLDER must
# not exist: the script copies the app, the checkout's build settings and the runtime into it, and builds and edits only
# that copy, so it writes nothing of the checkout but the build output of the checkout's projects the app references.
# The copy stays, with each step's log in its logs folder, and the app it last builds is
# COPY_FOLDER/SwiftPackageApp/App/bin/Release/net11.0-ios/iossimulator-arm64/SwiftPackageApp.app.
if (( $# != 2 )) || [[ ! -d $1 ]]; then
    echo 'Usage: check-build.sh RUNTIME_FOLDER COPY_FOLDER' >&2
    exit 2
fi
if [[ -e $2 ]]; then
    echo "check-build.sh: $2 exists, and the script copies the app into a folder of its own." >&2
    exit 2
fi
here=$(cd "$(dirname "$0")" && pwd)
repository=$(cd "$here/../../.." && pwd)
mkdir -p "$2/logs"
copy=$(cd "$2" && pwd)
runtime=$copy/runtime
app=$copy/SwiftPackageApp/App
work=$app/obj/Release/net11.0-ios/iossimulator-arm64/oahu/swift
framework=$work/Screens.xcframework
bundle=$app/bin/Release/net11.0-ios/iossimulator-arm64/SwiftPackageApp.app
screens=$app/Screens/Sources/Screens
screen=$screens/CounterViewModelScreen.swift
log=

# The step's log, printed when the step fails, as a failure on CI shows nothing else.
show_log() {
    if [[ -n $log && -f $log ]]; then
        echo "check-build.sh: the log of the step, $log:" >&2
        cat "$log" >&2
    fi
}
fail() {
    show_log
    echo "check-build.sh: $*" >&2
    exit 1
}
trap 'status=$?; show_log; echo "check-build.sh: a command failed at line $LINENO with $status." >&2; exit $status' ERR

step() {
    echo "== $1"
    log=$copy/logs/$2.log
}

# Makes the copy's sources the checkout's again, each changed file written now, so that the build sees it changed;
# what the build writes stays.
sync_sources() {
    rsync -rl --checksum --delete --exclude bin/ --exclude obj/ --exclude .oahu/ --exclude Generated/ \
        "$here/" "$copy/SwiftPackageApp/"
}

build() {
    (cd "$copy" && dotnet build "$app" -c Release -r iossimulator-arm64 "-p:OahuSwiftRuntimeFolder=$runtime" \
        "-p:OahuRepository=$repository/" -v:n "$@") > "$log" 2>&1
}

# The provider classes the framework's binary declares to the Objective-C runtime.
providers() {
    nm "$framework"/ios-*-simulator/Screens.framework/Screens | grep -oE 'OBJC_CLASS_\$_OAHU[A-Za-z]+ScreenProvider' | sort -u
}

embedded() {
    local links
    links=$(otool -L "$bundle/SwiftPackageApp")
    for module in Screens OahuRuntime OahuSwiftUI; do
        [[ -f $bundle/Frameworks/$module.framework/$module ]] || fail "The app does not embed $module.framework."
        [[ $links == *"@rpath/$module.framework/$module "* ]] || fail "The app does not link $module."
    done
}

# The checkout's settings of a build, beside the app as they are above it in the checkout: the SDK, the package source,
# and the properties and code style of every project.
for file in global.json NuGet.config Directory.Build.props Directory.Packages.props .editorconfig; do
    cp "$repository/$file" "$copy/$file"
done
mkdir -p "$copy/SwiftPackageApp"
sync_sources
cp -R "$1/." "$runtime"

step '1. A cold build' cold
build || fail 'The cold build failed.'
embedded
identifier=$(plutil -extract CFBundleIdentifier raw "$bundle/Frameworks/Screens.framework/Info.plist")
[[ $identifier == com.adamessenmacher.oahu.swiftpackageapp.Screens ]] || fail "Screens.framework's bundle identifier is $identifier."
ls "$bundle/Frameworks"
otool -L "$bundle/SwiftPackageApp" | grep -E 'Screens|Oahu'
[[ $(providers) == 'OBJC_CLASS_$_OAHUCounterViewModelScreenProvider' ]] || fail "The framework's providers are $(providers)."

step '2. An incremental build' incremental
built=$(stat -f %m "$framework/Info.plist")
linked=$(stat -f %m "$bundle/SwiftPackageApp")
sleep 1
printf '\n' >> "$app/Main.cs"
build || fail 'The incremental build failed.'
grep -qF 'Skipping target "_OahuArchiveSwiftPackage" because all output files are up-to-date' "$log" ||
    fail 'The incremental build archived the Swift package again.'
[[ $(stat -f %m "$framework/Info.plist") == "$built" ]] || fail 'The incremental build rewrote the framework.'
[[ $(stat -f %m "$bundle/SwiftPackageApp") != "$linked" ]] || fail 'The incremental build did not link the app again.'
embedded
sync_sources

step "3. A runtime framework's slice changed in place" slice
built=$(stat -f %m "$framework/Info.plist")
sleep 1
touch "$runtime"/OahuRuntime.xcframework/ios-*-simulator/OahuRuntime.framework/Modules/OahuRuntime.swiftmodule/arm64-apple-ios-simulator.swiftinterface
build || fail "The build after the slice's change failed."
if grep -qF 'Skipping target "_OahuArchiveSwiftPackage"' "$log"; then
    fail "The build after the slice's change did not archive the Swift package again."
fi
[[ $(stat -f %m "$framework/Info.plist") != "$built" ]] || fail "The build after the slice's change left the framework."

step '4. A renamed contract' rename
sed -i '' 's/CounterViewModel/TallyViewModel/g' "$copy/SwiftPackageApp/Contracts/Contract.cs" "$app/Main.cs" "$screen"
mv "$screen" "$screens/TallyViewModelScreen.swift"
build || fail 'The build after the rename failed.'
[[ $(providers) == 'OBJC_CLASS_$_OAHUTallyViewModelScreenProvider' ]] || fail "After the rename, the framework's providers are $(providers)."
[[ ! -e $screens/Generated/CounterViewModel.swift ]] || fail 'The rename left CounterViewModel.swift.'
sync_sources
[[ -f $screen && ! -e $screens/TallyViewModelScreen.swift ]] || fail "The copy's sources are not the checkout's again."

step '5. A generation error' generation
log=$copy/logs/generation-before.log
build || fail 'The build after undoing the rename failed.'
log=$copy/logs/generation.log
built=$(stat -f %m "$framework/Info.plist")
rm -f "$work/xcodebuild.log"
if build -p:OahuSwiftModule=SwiftUI -p:OahuSwiftGeneratedFolder=Screens/Sources/Screens/Generated; then
    fail 'The build with a module name the generator refuses succeeded.'
fi
grep -m 1 -E 'oahu-native : error OAHU300:' "$log" || fail "The build gave no error of the generator's."
[[ ! -e $work/xcodebuild.log ]] || fail 'The build ran xcodebuild after a generation error.'
[[ ! -e $work/SwiftUI.xcframework ]] || fail 'The build made an XCFramework after a generation error.'
[[ $(stat -f %m "$framework/Info.plist") == "$built" ]] || fail 'The build changed the framework after a generation error.'

step '6. A Swift compile error' swift
printf '\nlet notANumber: Int = "text"\n' >> "$screen"
line=$(wc -l < "$screen" | tr -d ' ')
if build; then
    fail 'The build with a Swift error succeeded.'
fi
grep -m 1 -E "^ *$screen\($line,[0-9]+\): error : " "$log" ||
    fail 'The Swift error is not an error at its file and line.'
grep -m 1 -E 'error OAHU223: xcodebuild could not build the Swift package' "$log" ||
    fail 'The build gave no error that names the log.'
sync_sources

step 'The app as it is checked in' last
build || fail 'The last build failed.'
[[ $(providers) == 'OBJC_CLASS_$_OAHUCounterViewModelScreenProvider' ]] || fail "The last build's providers are $(providers)."
embedded
echo "check-build.sh: every step passed. The app is $bundle."
