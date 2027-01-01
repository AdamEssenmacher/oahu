#!/usr/bin/env bash
set -Eeuo pipefail

# Builds the macOS Swift package app, as an app that references AdamE.Oahu.Build is built, and checks the Swift build's
# steps, each on the build before it. For one architecture, with osx-arm64 or osx-x64:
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
# For both architectures in one app, with universal, which names no runtime identifier to the build, so that the SDK's
# own default for a Release build applies: a build of the app for each architecture, and a merge of the two apps:
# 1. cold: the generator runs once and each architecture's Swift archive once, each of the two apps holds its own
#    architecture, and the merged app both, in its executable and in each framework;
# 2. incremental: only the app's C# changed, so neither architecture archives, and the merged app keeps its copy of the
#    package's framework and holds the new C#;
# 3. a resource removed: neither architecture's app nor the merged one holds it;
# and either way last builds the app as it is checked in, for the run.
# After each build that succeeds, the app's three frameworks are checked: each is a versioned bundle with its links and
# holds the app's architectures alone, the app links all three, and codesign accepts the app and all it embeds. After
# the cold build, the build with only the C# changed, the last one and, for one architecture, the build with a changed
# resource, the package's resource bundle is checked too: it is in the app once, in its framework's
# Versions/A/Resources, with the compiled asset catalog, the localized string and the plain file. With universal, the
# app is the merged one. After the same three builds the two apps it is merged from are checked as well, their
# frameworks for one architecture each and their resource bundle, but not a signature, as the SDK signs only the merged
# app.
#
# It is a copy of tests/ios/SwiftPackageApp/check-build.sh, whose build from the packed packages it does not have. The
# universal steps are a run of their own, in a copy of their own: after a build for each identifier alone, the SDK
# refuses to merge the apps left in the same folders, as each is signed.
#
# Usage: check-build.sh RUNTIME_FOLDER COPY_FOLDER BUILD. RUNTIME_FOLDER is the output of
# build-xcframeworks.sh for macos. COPY_FOLDER must not exist: the script copies the app, what it takes from the iOS
# app, the checkout's build settings and the runtime into it, and builds and edits only that copy, so it writes nothing
# of the checkout but the build output of the checkout's projects the app references. BUILD is osx-arm64, osx-x64 or
# universal. The copy stays, with each step's log in its logs folder, and the app it last builds is SwiftPackageApp.app
# in COPY_FOLDER/tests/macos/SwiftPackageApp/App/bin/Release/net11.0-macos, in the folder osx-arm64 or osx-x64 there
# for a build for one.
usage='Usage: check-build.sh RUNTIME_FOLDER COPY_FOLDER osx-arm64|osx-x64|universal'
if (( $# != 3 )) || [[ ! -d $1 ]]; then
    echo "$usage" >&2
    exit 2
fi
identifier=$3
# The architectures of the app, in lipo's order.
case $identifier in
    osx-arm64) architectures=arm64 ;;
    osx-x64) architectures=x86_64 ;;
    universal) architectures='x86_64 arm64' ;;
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
intermediate=$app/obj/Release/net11.0-macos
products=$app/bin/Release/net11.0-macos
if [[ $identifier == universal ]]; then
    bundle=$products/SwiftPackageApp.app
else
    work=$intermediate/$identifier/oahu/swift
    framework=$work/Screens.xcframework
    slice=$framework/macos-$architectures/Screens.framework
    bundle=$products/$identifier/SwiftPackageApp.app
fi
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

options=(-c Release "-p:OahuSwiftRuntimeFolder=$runtime" "-p:OahuRepository=$repository/" -v:n)
[[ $identifier == universal ]] || options+=(-r "$identifier")
# Builds the first app, or the one that -p:AppBundleDir names.
build() {
    local argument
    require_checked
    (cd "$copy" && dotnet build "$app" "${options[@]}" "$@") > "$log" 2>&1 || return
    unchecked=$bundle
    for argument; do
        [[ $argument != -p:AppBundleDir=* ]] || unchecked=${argument#-p:AppBundleDir=}
    done
}

# Checks what the app at $1 embeds and links, each for the architectures $2, as lipo lists them, and no other.
frameworks() {
    local holder=$1 expected=$2 links archs architecture module embedded_framework file
    archs=$(lipo -archs "$holder/Contents/MacOS/SwiftPackageApp")
    [[ $archs == "$expected" ]] || fail "$holder is for $archs, not $expected."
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
        [[ $archs == "$expected" ]] || fail "$holder embeds $module.framework for $archs, not $expected."
        for architecture in $expected; do
            links=$(otool -arch "$architecture" -L "$holder/Contents/MacOS/SwiftPackageApp")
            [[ $links == *"@rpath/$module.framework/Versions/A/$module "* ]] ||
                fail "$holder does not link $module for $architecture."
        done
    done
}

# As frameworks, for the app at $1, or the app the script builds, and checks its signature too.
embedded() {
    local holder=${1:-$bundle}
    frameworks "$holder" "$architectures"
    codesign --verify --deep --strict "$holder" >&2 || fail "codesign refuses $holder."
    [[ $unchecked != "$holder" ]] || unchecked=
}

# Checks that the app at $2, or the app the script builds, holds the package's resource bundle once, in the resource
# folder of the package's framework, where Bundle.module finds it: the compiled asset catalog, the localized string, the
# two files Xcode compiles the string catalog to, the plain file with the text $1, and the bundle's Info.plist as XML.
resources() {
    local container=${2:-$bundle} holder folder greeting found
    holder=$container/Contents/Frameworks/Screens.framework/Versions/A/Resources/Screens_Screens.bundle
    folder=$holder/Contents/Resources
    found=$(find "$container" -name Screens_Screens.bundle)
    [[ $found == "$holder" ]] || fail "The app holds the package bundle at '$found', not once at $holder."
    [[ -f $folder/Assets.car ]] || fail "The app's package bundle holds no compiled asset catalog."
    greeting=$(plutil -extract greeting raw -o - "$folder/en.lproj/Localizable.strings") ||
        fail "The app's package bundle holds no localized greeting."
    [[ $greeting == 'Hello from the package' ]] || fail "The app's package bundle's greeting is $greeting."
    [[ $(plutil -extract alpha raw -o - "$folder/en.lproj/Catalog.strings") == Alpha &&
        $(plutil -extract count.value.other raw -o - "$folder/en.lproj/Catalog.stringsdict") == '%lld items' ]] ||
        fail "The app's package bundle does not hold the string catalog's Catalog.strings and Catalog.stringsdict."
    [[ -f $folder/note.txt && $(< "$folder/note.txt") == "$1" ]] || fail "The app's package bundle does not hold note.txt with $1."
    [[ $(head -c 5 "$holder/Contents/Info.plist") == '<?xml' ]] || fail "The app's package bundle's Info.plist is not XML."
}

# The provider classes the framework's binary declares to the Objective-C runtime.
providers() {
    nm "$slice/Screens" | grep -oE 'OBJC_CLASS_\$_OAHU[A-Za-z]+ScreenProvider' | sort -u
}

in_framework=Versions/A/Resources/Screens_Screens.bundle/Contents/Resources

# Checks that the app at $1 holds the package's resource bundle without note.txt.
note_removed() {
    local folder=$1/Contents/Frameworks/Screens.framework/$in_framework
    [[ -f $folder/Assets.car && ! -e $folder/note.txt ]] ||
        fail "After note.txt was removed, $folder still holds it, or is not the package's bundle."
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

# The steps of a universal build. Each architecture's app is not signed: the SDK signs the merged one alone.
check_universal() {
    local count each built_arm64 built_x64 copied assemblies changed
    step '1. A cold universal build' cold
    build || fail 'The cold build failed.'
    count=$(grep -cE 'swift: [0-9]+ written, [0-9]+ deleted, [0-9]+ unchanged in ' "$log" || true)
    [[ $count == 1 ]] || fail "The generator ran $count times, not once."
    # The command that archives, as the build logs it each time it runs it.
    count=$(grep -cF '/bin/bash "$OAHU_SCRIPT"' "$log" || true)
    [[ $count == 2 ]] || fail "The build archived the Swift package $count times, not once for each architecture."
    universal_apps "$note_text"
    lipo -archs "$bundle/Contents/Frameworks/Screens.framework/Screens"
    find "$bundle/Contents/Frameworks/Screens.framework/Versions/A/Resources/Screens_Screens.bundle" -type f | sed "s|^$bundle/||"

    step '2. That build again, with only the C# changed' incremental
    built_arm64=$(stat -f %m "$intermediate/osx-arm64/oahu/swift/Screens.xcframework/Info.plist")
    built_x64=$(stat -f %m "$intermediate/osx-x64/oahu/swift/Screens.xcframework/Info.plist")
    copied=$(stat -f %B "$bundle/Contents/Frameworks/Screens.framework")
    assemblies=$(app_assemblies)
    sleep 1
    printf '\n' >> "$app/Main.cs"
    build || fail 'The incremental build failed.'
    count=$(grep -cF 'Skipping target "_OahuArchiveSwiftPackage" because all output files are up-to-date' "$log" || true)
    [[ $count == 2 ]] || fail "The incremental build skipped the Swift archive in $count builds, not 2."
    [[ $(stat -f %m "$intermediate/osx-arm64/oahu/swift/Screens.xcframework/Info.plist") == "$built_arm64" &&
        $(stat -f %m "$intermediate/osx-x64/oahu/swift/Screens.xcframework/Info.plist") == "$built_x64" ]] ||
        fail 'The incremental build rewrote a framework.'
    skipped _OahuRemoveMergedSwiftFramework || fail "The incremental build removed the merged app's copy of the framework."
    [[ $(stat -f %B "$bundle/Contents/Frameworks/Screens.framework") == "$copied" ]] ||
        fail "The incremental build replaced the merged app's copy of the framework."
    changed=$(app_assemblies)
    for each in osx-arm64 osx-x64; do
        [[ $(grep -F "$each" <<< "$changed") != $(grep -F "$each" <<< "$assemblies") ]] ||
            fail "The incremental build left the merged app's assembly for $each."
    done
    universal_apps "$note_text"
    sync_sources

    step '3. A resource removed' resource-removed
    rm "$note"
    build || fail 'The build after a resource was removed failed.'
    embedded
    for each in "$products/osx-arm64/SwiftPackageApp.app" "$products/osx-x64/SwiftPackageApp.app" "$bundle"; do
        note_removed "$each"
    done
    sync_sources

    step 'The app as it is checked in' last
    build || fail 'The last build failed.'
    universal_apps "$note_text"
}

# Checks the merged app and the two it is merged from, with note.txt holding the text $1.
universal_apps() {
    local each
    frameworks "$products/osx-arm64/SwiftPackageApp.app" arm64
    frameworks "$products/osx-x64/SwiftPackageApp.app" x86_64
    embedded
    for each in "$products/osx-arm64/SwiftPackageApp.app" "$products/osx-x64/SwiftPackageApp.app" "$bundle"; do
        resources "$1" "$each"
    done
}

# The app's own assembly in the merged app, by its SHA-256: one for each architecture, as the two differ.
app_assemblies() {
    (cd "$bundle/Contents/MonoBundle/.xamarin" && shasum -a 256 osx-arm64/SwiftPackageApp.dll osx-x64/SwiftPackageApp.dll)
}

if [[ $identifier == universal ]]; then
    check_universal
    require_checked
    echo "check-build.sh: every step passed. The app is $bundle."
    exit
fi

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
    note_removed "$holder"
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
