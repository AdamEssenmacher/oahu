#!/usr/bin/env bash
set -euo pipefail

# Builds the Swift package app for the simulator, as an app that references AdamE.Oahu.Build is built, and checks the
# Swift build's steps, each on the build before it:
# 1. cold: the app embeds its Swift package's framework and the runtime's two, and links all three;
# 2. incremental: only the app's C# changed, so the Swift archive is skipped and the framework is not rewritten, and
#    the app, linked again, still embeds and links the three;
# 3. a renamed contract: the framework is built again, with the new provider class and without the old one;
# 4. a generation error: the build fails with the generator's error, runs no xcodebuild and leaves the framework;
# 5. a Swift compile error: the build fails with the error at its file and line;
# and last builds the app as it is checked in, for the simulator run.
# Usage: check-build.sh RUNTIME_FOLDER, the folder of build-xcframeworks.sh's output. The edits it makes to the app's
# sources for steps 3 and 5 are undone when it ends.
if (( $# != 1 )) || [[ ! -d $1 ]]; then
    echo 'Usage: check-build.sh RUNTIME_FOLDER' >&2
    exit 2
fi
runtime=$(cd "$1" && pwd)
here=$(cd "$(dirname "$0")" && pwd)
app=$here/App
work=$app/obj/Release/net11.0-ios/iossimulator-arm64/oahu/swift
framework=$work/Screens.xcframework
bundle=$app/bin/Release/net11.0-ios/iossimulator-arm64/SwiftPackageApp.app
screen=$app/Screens/Sources/Screens/CounterViewModelScreen.swift
edited=("$here/Contracts/Contract.cs" "$app/Main.cs" "$screen")
saved=$(mktemp -d "${TMPDIR:-/tmp}/oahu-swift-package-app.XXXXXX")
for file in "${edited[@]}"; do
    cp "$file" "$saved/$(basename "$file")"
done
restore() {
    for file in "${edited[@]}"; do
        cp "$saved/$(basename "$file")" "$file"
    done
    rm -f "$app/Screens/Sources/Screens/TallyViewModelScreen.swift"
}
trap 'restore; rm -rf "$saved"' EXIT

fail() {
    echo "check-build.sh: $*" >&2
    exit 1
}

build() {
    dotnet build "$app" -c Release -r iossimulator-arm64 "-p:OahuSwiftRuntimeFolder=$runtime" -v:n "$@"
}

# The provider classes the framework's binary declares to the Objective-C runtime.
providers() {
    nm "$framework"/ios-*-simulator/Screens.framework/Screens | grep -oE 'OBJC_CLASS_\$_OAHU[A-Za-z]+ScreenProvider' | sort -u
}

echo '== 1. A cold build'
rm -rf "$app/bin" "$app/obj"
build > "$saved/cold.log" 2>&1 || { cat "$saved/cold.log"; fail 'The cold build failed.'; }
embedded() {
    local links
    links=$(otool -L "$bundle/SwiftPackageApp")
    for module in Screens OahuRuntime OahuSwiftUI; do
        [[ -f $bundle/Frameworks/$module.framework/$module ]] || fail "The app does not embed $module.framework."
        [[ $links == *"@rpath/$module.framework/$module "* ]] || fail "The app does not link $module."
    done
}
embedded
identifier=$(plutil -extract CFBundleIdentifier raw "$bundle/Frameworks/Screens.framework/Info.plist")
[[ $identifier == com.adamessenmacher.oahu.swiftpackageapp.Screens ]] || fail "Screens.framework's bundle identifier is $identifier."
ls "$bundle/Frameworks"
otool -L "$bundle/SwiftPackageApp" | grep -E 'Screens|Oahu'
[[ $(providers) == 'OBJC_CLASS_$_OAHUCounterViewModelScreenProvider' ]] || fail "The framework's providers are $(providers)."

echo '== 2. An incremental build'
built=$(stat -f %m "$framework/Info.plist")
linked=$(stat -f %m "$bundle/SwiftPackageApp")
sleep 1
printf '\n' >> "$app/Main.cs"
build > "$saved/incremental.log" 2>&1 || { cat "$saved/incremental.log"; fail 'The incremental build failed.'; }
grep -F 'Skipping target "_OahuArchiveSwiftPackage" because all output files are up-to-date' "$saved/incremental.log" ||
    { cat "$saved/incremental.log"; fail 'The incremental build archived the Swift package again.'; }
[[ $(stat -f %m "$framework/Info.plist") == "$built" ]] || fail 'The incremental build rewrote the framework.'
[[ $(stat -f %m "$bundle/SwiftPackageApp") != "$linked" ]] || fail 'The incremental build did not link the app again.'
embedded
restore

echo '== 3. A renamed contract'
sed -i '' 's/CounterViewModel/TallyViewModel/g' "${edited[@]}"
mv "$screen" "$app/Screens/Sources/Screens/TallyViewModelScreen.swift"
build > "$saved/rename.log" 2>&1 || { cat "$saved/rename.log"; fail 'The build after the rename failed.'; }
[[ $(providers) == 'OBJC_CLASS_$_OAHUTallyViewModelScreenProvider' ]] || fail "After the rename, the framework's providers are $(providers)."
[[ ! -e $app/Screens/Sources/Screens/Generated/CounterViewModel.swift ]] || fail 'The rename left CounterViewModel.swift.'
restore
for file in "${edited[@]}"; do
    [[ -f $file ]] || fail "$file was not restored."
done

echo '== 4. A generation error'
build > "$saved/back.log" 2>&1 || { cat "$saved/back.log"; fail 'The build after undoing the rename failed.'; }
built=$(stat -f %m "$framework/Info.plist")
rm -f "$work/xcodebuild.log"
if build -p:OahuSwiftModule=SwiftUI -p:OahuSwiftGeneratedFolder=Screens/Sources/Screens/Generated > "$saved/generation.log" 2>&1; then
    fail 'The build with a module name the generator refuses succeeded.'
fi
grep -E 'oahu-native : error OAHU300:' "$saved/generation.log"
[[ ! -e $work/xcodebuild.log ]] || fail 'The build ran xcodebuild after a generation error.'
[[ ! -e $work/SwiftUI.xcframework ]] || fail 'The build made an XCFramework after a generation error.'
[[ $(stat -f %m "$framework/Info.plist") == "$built" ]] || fail 'The build changed the framework after a generation error.'

echo '== 5. A Swift compile error'
printf '\nlet notANumber: Int = "text"\n' >> "$screen"
line=$(wc -l < "$screen" | tr -d ' ')
if build > "$saved/swift.log" 2>&1; then
    fail 'The build with a Swift error succeeded.'
fi
grep -E "^ *$screen\($line,[0-9]+\): error : " "$saved/swift.log" | head -n 1 ||
    { cat "$saved/swift.log"; fail 'The Swift error is not an error at its file and line.'; }
grep -E 'error OAHU223: xcodebuild could not build the Swift package' "$saved/swift.log" | head -n 1 ||
    fail 'The build gave no error that names the log.'
restore

echo '== The app as it is checked in'
build > /dev/null 2>&1 || fail 'The last build failed.'
[[ $(providers) == 'OBJC_CLASS_$_OAHUCounterViewModelScreenProvider' ]] || fail "The last build's providers are $(providers)."
echo 'check-build.sh: every step passed.'
