#!/usr/bin/env bash
set -Eeuo pipefail

# Builds the macOS Swift package app for one architecture, as an app that references AdamE.Oahu.Build is built, and
# checks the Swift build's steps, each on the build before it:
# 1. cold: the app embeds its Swift package's framework and the runtime's two, and links all three, and the package's
#    resource bundle is in its framework, with the compiled asset catalog, the localized string and the plain file;
# 2. incremental: only the app's C# changed, so the Swift archive is skipped, neither the framework nor the app's copy
#    of it is replaced, and the app holds the new C#;
#    then a linked Swift file changes outside the package: both copies of the binary change, once;
# 3. a resource changed: the framework is built again, and the app holds the new file;
# 4. a resource removed, archived in a build that then fails before the SDK copies the frameworks: the next build,
#    to an app in another folder with the same intermediate folder, archives nothing, and that app does not hold it;
#    then the build to the first app again, and neither does it;
# 5. a runtime framework's slice changed in place, a module interface and the binary behind its links, the binary with
#    its old date: the framework is built again, and the app holds the new binary;
# 6. a renamed contract: the framework is built again, with the new provider class and without the old one;
# 7. a generation error: the build fails with the generator's error, runs no xcodebuild and leaves the framework;
# 8. a Swift compile error: the build fails with the error at its file and line;
# and last builds the app as it is checked in, for the run.
# After each build that succeeds, the app's three frameworks are checked: each is a versioned bundle with its links and
# holds the app's architecture alone, the app links all three, and codesign accepts the app and all it embeds. After
# the cold build, the build with only the C# changed, the build with a changed resource and the last one, the package's
# resource bundle is checked too: it is in the app once, in its framework's Versions/A/Resources, with the compiled
# asset catalog, the localized string and the plain file.
#
# It is a copy of tests/ios/SwiftPackageApp/check-build.sh, whose steps for both architectures at once and whose build
# from the packed packages it does not have.
#
# Usage: check-build.sh RUNTIME_FOLDER COPY_FOLDER RUNTIME_IDENTIFIER. RUNTIME_FOLDER is the output of
# build-xcframeworks.sh for macos. COPY_FOLDER must not exist: the script copies the app, what it takes from the iOS
# app, the checkout's build settings and the runtime into it, and builds and edits only that copy, so it writes nothing
# of the checkout but the build output of the checkout's projects the app references. RUNTIME_IDENTIFIER is osx-arm64
# or osx-x64. The copy stays, with each step's log in its logs folder, and the app it last builds is
# COPY_FOLDER/tests/macos/SwiftPackageApp/App/bin/Release/net11.0-macos/RUNTIME_IDENTIFIER/SwiftPackageApp.app.
usage='Usage: check-build.sh RUNTIME_FOLDER COPY_FOLDER osx-arm64|osx-x64'
if (( $# != 3 )) || [[ ! -d $1 ]]; then
    echo "$usage" >&2
    exit 2
fi
identifier=$3
case $identifier in
    osx-arm64) architecture=arm64 ;;
    osx-x64) architecture=x86_64 ;;
    *)
        echo "$usage" >&2
        exit 2
        ;;
esac
if [[ -e $2 ]]; then
    echo "check-build.sh: $2 exists, and the script copies the app into a folder of its own." >&2
    exit 2
fi
here=$(cd "$(dirname "$0")" && pwd)
repository=$(cd "$here/../../.." && pwd)
ios=$repository/tests/ios/SwiftPackageApp
given=$(cd "$1" && pwd)
mkdir -p "$2/logs"
# The copy's physical path, with every link followed. The restore writes each of the checkout's projects as a path
# relative to the app's folder as the build was given it, and the system reads that path's .. from the real folder.
# Given through a link to a folder at another depth, as /tmp and mktemp's folder are on a Mac, the build does not
# find the checkout's projects, MSB3202.
copy=$(cd "$2" && pwd -P)
runtime=$copy/runtime
# The app and the iOS app's contracts are in the copy where they are in the checkout, so the app's reference to the
# contracts is the same in both.
app=$copy/tests/macos/SwiftPackageApp/App
contracts=$copy/tests/ios/SwiftPackageApp/Contracts
work=$app/obj/Release/net11.0-macos/$identifier/oahu/swift
framework=$work/Screens.xcframework
slice=$framework/macos-$architecture/Screens.framework
bundle=$app/bin/Release/net11.0-macos/$identifier/SwiftPackageApp.app
screens=$app/Screens/Sources/Screens
screen=$screens/CounterViewModelScreen.swift
note=$screens/Resources/note.txt
note_text='A plain file of the package'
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
# what the build writes stays. The package's resources are a link to the iOS app's in the checkout, and files of the
# package itself in the copy, as an app has them.
sync_folder() {
    mkdir -p "$2"
    rsync -rl --checksum --delete --exclude bin/ --exclude obj/ --exclude .oahu/ --exclude Generated/ "${@:3}" "$1/" "$2/"
}
sync_sources() {
    sync_folder "$here" "$copy/tests/macos/SwiftPackageApp" --exclude /App/Screens/Sources/Screens/Resources
    sync_folder "$ios/App/Screens/Sources/Screens/Resources" "$screens/Resources"
    sync_folder "$ios/Contracts" "$contracts"
}

# The app of a build that succeeded, until embedded has checked it. The next build fails while there is one, and so does
# the end of the script, so that a check follows each build that succeeds, as the header says.
unchecked=
require_checked() {
    [[ -z $unchecked ]] || fail "$unchecked was built, and what it embeds was not checked."
}

# Builds the first app, or the one that -p:AppBundleDir names.
build() {
    local argument
    require_checked
    (cd "$copy" && dotnet build "$app" -c Release -r "$identifier" "-p:OahuSwiftRuntimeFolder=$runtime" \
        "-p:OahuRepository=$repository/" -v:n "$@") > "$log" 2>&1 || return
    unchecked=$bundle
    for argument; do
        [[ $argument != -p:AppBundleDir=* ]] || unchecked=${argument#-p:AppBundleDir=}
    done
}

# Checks what the app at $1, or the first app, embeds and links, and its signature.
embedded() {
    local holder=${1:-$bundle} links archs module embedded_framework file
    archs=$(lipo -archs "$holder/Contents/MacOS/SwiftPackageApp")
    [[ $archs == "$architecture" ]] || fail "$holder is for $archs, not $architecture."
    links=$(otool -L "$holder/Contents/MacOS/SwiftPackageApp")
    for module in Screens OahuRuntime OahuSwiftUI; do
        embedded_framework=$holder/Contents/Frameworks/$module.framework
        [[ -f $embedded_framework/Versions/A/$module && ! -L $embedded_framework/Versions/A ]] ||
            fail "$holder does not embed $module.framework as a versioned bundle."
        [[ $(readlink "$embedded_framework/Versions/Current") == A ]] ||
            fail "$embedded_framework/Versions/Current is not a link to A."
        for file in "$module" Resources; do
            [[ $(readlink "$embedded_framework/$file") == "Versions/Current/$file" ]] ||
                fail "$embedded_framework/$file is not a link to Versions/Current/$file."
        done
        file=$(find "$embedded_framework" -mindepth 1 -maxdepth 1 ! -name Versions ! -type l)
        [[ -z $file ]] || fail "$embedded_framework's root holds what is not a link: $file."
        archs=$(lipo -archs "$embedded_framework/Versions/A/$module")
        [[ $archs == "$architecture" ]] || fail "$holder embeds $module.framework for $archs, not $architecture."
        [[ $links == *"@rpath/$module.framework/Versions/A/$module "* ]] || fail "$holder does not link $module."
    done
    codesign --verify --deep --strict "$holder" >&2 || fail "codesign refuses $holder."
    [[ $unchecked != "$holder" ]] || unchecked=
}

# Checks that the first app holds the package's resource bundle once, in the resource folder of the package's
# framework, where Bundle.module finds it: the compiled asset catalog, the localized string, the plain file with the
# text $1, and the bundle's Info.plist as XML.
resources() {
    local holder=$bundle/Contents/Frameworks/Screens.framework/Versions/A/Resources/Screens_Screens.bundle
    local folder=$holder/Contents/Resources greeting found
    found=$(find "$bundle" -name Screens_Screens.bundle)
    [[ $found == "$holder" ]] || fail "The app holds the package bundle at '$found', not once at $holder."
    [[ -f $folder/Assets.car ]] || fail "The app's package bundle holds no compiled asset catalog."
    greeting=$(plutil -extract greeting raw -o - "$folder/en.lproj/Localizable.strings") ||
        fail "The app's package bundle holds no localized greeting."
    [[ $greeting == 'Hello from the package' ]] || fail "The app's package bundle's greeting is $greeting."
    [[ -f $folder/note.txt && $(< "$folder/note.txt") == "$1" ]] || fail "The app's package bundle does not hold note.txt with $1."
    [[ $(head -c 5 "$holder/Contents/Info.plist") == '<?xml' ]] || fail "The app's package bundle's Info.plist is not XML."
}

# The provider classes the framework's binary declares to the Objective-C runtime.
providers() {
    nm "$slice/Screens" | grep -oE 'OBJC_CLASS_\$_OAHU[A-Za-z]+ScreenProvider' | sort -u
}

skipped() {
    grep -qF "Skipping target \"$1\" because all output files are up-to-date" "$log"
}

# The checkout's settings of a build, above the app as they are in the checkout: the SDK, the package source, and the
# properties and code style of every project.
for file in global.json NuGet.config Directory.Build.props Directory.Packages.props .editorconfig; do
    cp "$repository/$file" "$copy/$file"
done
sync_sources
cp -R "$given/." "$runtime"

step "1. A cold build for $identifier" cold
build || fail 'The cold build failed.'
embedded
name=$(plutil -extract CFBundleIdentifier raw "$bundle/Contents/Frameworks/Screens.framework/Resources/Info.plist")
[[ $name == com.adamessenmacher.oahu.macosswiftpackageapp.Screens ]] || fail "Screens.framework's bundle identifier is $name."
ls "$bundle/Contents/Frameworks"
otool -L "$bundle/Contents/MacOS/SwiftPackageApp" | grep -E 'Screens|Oahu'
[[ $(providers) == 'OBJC_CLASS_$_OAHUCounterViewModelScreenProvider' ]] || fail "The framework's providers are $(providers)."
resources "$note_text"
find "$bundle/Contents/Frameworks/Screens.framework/Versions/A/Resources/Screens_Screens.bundle" -type f | sed "s|^$bundle/||"

step '2. An incremental build' incremental
built=$(stat -f %m "$framework/Info.plist")
copied=$(stat -f %B "$bundle/Contents/Frameworks/Screens.framework")
assembly=$(shasum -a 256 < "$bundle/Contents/MonoBundle/SwiftPackageApp.dll")
sleep 1
printf '\n' >> "$app/Main.cs"
build || fail 'The incremental build failed.'
skipped _OahuArchiveSwiftPackage || fail 'The incremental build archived the Swift package again.'
skipped _OahuRemoveEmbeddedSwiftFramework || fail "The incremental build removed the app's copy of the framework."
[[ $(stat -f %m "$framework/Info.plist") == "$built" ]] || fail 'The incremental build rewrote the framework.'
[[ $(stat -f %B "$bundle/Contents/Frameworks/Screens.framework") == "$copied" ]] ||
    fail "The incremental build replaced the app's copy of the framework."
[[ $(shasum -a 256 < "$bundle/Contents/MonoBundle/SwiftPackageApp.dll") != "$assembly" ]] ||
    fail "The incremental build left the app's assembly."
embedded
resources "$note_text"
sync_sources

# Only the target changes. Check the compiled value both before and after the SDK embeds the framework.
linked_value() {
    local binary
    for binary in "$slice/Screens" "$bundle/Contents/Frameworks/Screens.framework/Screens"; do
        grep -aFq "OahuLinkedSourceVersion$1" "$binary" || fail "$binary does not contain linked version $1."
    done
    embedded
}

step '2a. Add a linked Swift source' link
shared=$copy/Shared.swift
printf 'public func linkedVersion() -> String { "OahuLinkedSourceVersionAlpha" }\n' > "$shared"
ln -s "$shared" "$screens/Shared.swift"
build || fail 'The build with a linked source failed.'
linked_value Alpha

step '2b. Edit the target of the link' link-edit
printf 'public func linkedVersion() -> String { "OahuLinkedSourceVersionBravo" }\n' > "$shared"
build || fail 'The build after editing the linked source failed.'
linked_value Bravo

step '2c. Rebuild with the linked source unchanged' link-unchanged
build || fail 'The unchanged build with a linked source failed.'
skipped _OahuArchiveSwiftPackage || fail 'The unchanged linked source caused another archive.'
embedded

step '2d. Remove the linked source' link-remove
sync_sources
build || fail 'The build after removing the linked source failed.'
if grep -aFq OahuLinkedSourceVersion "$bundle/Contents/Frameworks/Screens.framework/Screens"; then
    fail 'The embedded framework still contains the removed source.'
fi
embedded

# The archive runs again for a resource, as for any file of the package, and the app holds the new bundle.
step '3. A resource changed' resource
built=$(stat -f %m "$framework/Info.plist")
sleep 1
printf 'A changed plain file\n' > "$note"
build || fail 'The build after a resource changed failed.'
[[ $(stat -f %m "$framework/Info.plist") != "$built" ]] || fail 'The build after a resource changed left the framework.'
embedded
resources 'A changed plain file'

# First in a build that archives and then fails before the SDK copies the frameworks into the app, so that a later
# build, which archives nothing, is the one that must remove the app's earlier copy. The next is to another app, so
# that the build to the first one after it must still remove that app's copy.
step '4. A resource removed' resource-removed
rm "$note"
log=$copy/logs/resource-removed-failed.log
cat > "$copy/fail-after-archive.targets" <<'XML'
<Project>
    <Target Name="FailAfterArchive" AfterTargets="OahuBuildSwiftPackage">
        <Error Text="A failure after the archive, before the SDK copies the frameworks." />
    </Target>
</Project>
XML
if build "-p:CustomAfterMicrosoftCommonTargets=$copy/fail-after-archive.targets"; then
    fail 'The build made to fail after the archive succeeded.'
fi
grep -qF 'A failure after the archive, before the SDK copies the frameworks.' "$log" || fail 'The build failed before the archive.'
in_framework=Versions/A/Resources/Screens_Screens.bundle/Contents/Resources
[[ -f $slice/$in_framework/Assets.car && ! -e $slice/$in_framework/note.txt ]] ||
    fail 'The failed build did not archive the package without note.txt.'
[[ -f $bundle/Contents/Frameworks/Screens.framework/$in_framework/note.txt ]] ||
    fail "The failed build changed the app's copy of the framework, so the next builds show nothing of its removal."
log=$copy/logs/resource-removed-other.log
other=$copy/other/SwiftPackageApp.app
build "-p:AppBundleDir=$other" || fail 'The build to another app after a resource was removed failed.'
skipped _OahuArchiveSwiftPackage || fail 'The build after the failed one archived the Swift package again.'
embedded "$other"
log=$copy/logs/resource-removed.log
build || fail 'The build after a resource was removed failed.'
skipped _OahuArchiveSwiftPackage || fail 'The build after the one to another app archived the Swift package again.'
embedded
for holder in "$other" "$bundle"; do
    folder=$holder/Contents/Frameworks/Screens.framework/$in_framework
    [[ -f $folder/Assets.car && ! -e $folder/note.txt ]] ||
        fail "After note.txt was removed, $folder still holds it, or is not the package's bundle."
done
sync_sources

# The SDK compares the date of the link at the framework's root, and not of the binary behind it, so a binary replaced
# in place is copied only by the host's targets. The new one names another SDK version, which the app's copy keeps when
# the SDK thins and signs it.
step "5. A runtime framework's slice changed in place" slice
built=$(stat -f %m "$framework/Info.plist")
versions=macos-arm64_x86_64/OahuRuntime.framework/Versions/A
binary=$runtime/OahuRuntime.xcframework/$versions/OahuRuntime
sdk_version() {
    vtool -show-build "$bundle/Contents/Frameworks/OahuRuntime.framework/OahuRuntime" | awk '$1 == "sdk" { print $2 }'
}
[[ $(sdk_version) != 14.9 ]] || fail "The app's OahuRuntime already names the SDK version 14.9."
sleep 1
vtool -set-build-version macos 14.0 14.9 -replace -output "$copy/OahuRuntime" "$binary" 2> "$copy/logs/vtool.log"
touch -r "$binary" "$copy/OahuRuntime"
cp -p "$copy/OahuRuntime" "$binary"
touch "$runtime/OahuRuntime.xcframework/$versions/Modules/OahuRuntime.swiftmodule/arm64-apple-macos.swiftinterface"
build || fail "The build after the slice's change failed."
if grep -qF 'Skipping target "_OahuArchiveSwiftPackage"' "$log"; then
    fail "The build after the slice's change did not archive the Swift package again."
fi
[[ $(stat -f %m "$framework/Info.plist") != "$built" ]] || fail "The build after the slice's change left the framework."
[[ $(sdk_version) == 14.9 ]] || fail "The app's OahuRuntime is not the slice's new binary: it names the SDK version $(sdk_version)."
embedded
cp -p "$given/OahuRuntime.xcframework/$versions/OahuRuntime" "$binary"

step '6. A renamed contract' rename
sed -i '' 's/CounterViewModel/TallyViewModel/g' "$contracts/Contract.cs" "$app/Main.cs" "$screen"
mv "$screen" "$screens/TallyViewModelScreen.swift"
build || fail 'The build after the rename failed.'
[[ $(providers) == 'OBJC_CLASS_$_OAHUTallyViewModelScreenProvider' ]] || fail "After the rename, the framework's providers are $(providers)."
[[ ! -e $screens/Generated/CounterViewModel.swift ]] || fail 'The rename left CounterViewModel.swift.'
embedded
sync_sources
[[ -f $screen && ! -e $screens/TallyViewModelScreen.swift ]] || fail "The copy's sources are not the checkout's again."

step '7. A generation error' generation
log=$copy/logs/generation-before.log
build || fail 'The build after undoing the rename failed.'
embedded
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

step '8. A Swift compile error' swift
printf '\nlet notANumber: Int = "text"\n' >> "$screen"
line=$(wc -l < "$screen" | tr -d ' ')
if build; then
    fail 'The build with a Swift error succeeded.'
fi
# The file's path is text, not a pattern: the copy's folder may hold what a pattern reads, as $.
grep -F "$screen($line," "$log" | grep -E '^ *[^ ].*\([0-9]+,[0-9]+\): error : ' ||
    fail 'The Swift error is not an error at its file and line.'
grep -m 1 -E 'error OAHU223: xcodebuild could not build the Swift package' "$log" ||
    fail 'The build gave no error that names the log.'
sync_sources

step 'The app as it is checked in' last
build || fail 'The last build failed.'
[[ $(providers) == 'OBJC_CLASS_$_OAHUCounterViewModelScreenProvider' ]] || fail "The last build's providers are $(providers)."
[[ $(sdk_version) != 14.9 ]] || fail "The app's OahuRuntime is still the one step 5 changed."
embedded
resources "$note_text"
require_checked
echo "check-build.sh: every step passed. The app is $bundle."
