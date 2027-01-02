#!/usr/bin/env bash
set -Eeuo pipefail

# Builds the Swift package app for the simulator, as an app that references AdamE.Oahu.Build is built, and checks the
# Swift build's steps, each on the build before it. First, with nothing built, no item that the SDKs' globs give the app
# is a file of the package's folder, but for the None items. Then:
# 1. cold: the app embeds its Swift package's framework and the runtime's two, and links all three, and the package's
#    resource bundle is in its framework, with the compiled asset catalog, the localized string and the plain file; the
#    package's image is in that catalog alone, and the app's own catalog holds the app's image alone;
# 2. incremental: only the app's C# changed, so the Swift archive is skipped and the framework is not rewritten, and
#    the app, linked again, still embeds and links the three;
#    then a linked Swift file changes outside the package: both copies of the binary change, once;
# 3. a resource changed: the framework is built again, and the app holds the new file;
# 4. a resource removed, archived in a build that then fails before the SDK copies the frameworks: the next build,
#    to an app in another folder with the same intermediate folder, archives nothing, and that app does not hold it;
#    then the build to the first app again, and neither does it;
# 5. a runtime framework's slice changed in place, its Info.plist not: the framework is built again;
# 6. a renamed contract: the framework is built again, with the new provider class and without the old one;
# 7. a generation error: the build fails with the generator's error, runs no xcodebuild and leaves the framework;
# 8. a Swift compile error: the build fails with the error at its file and line;
# 9. a cold build for both of the simulator's architectures at once: the generator runs once, each architecture's app
#    embeds the three frameworks of its own architecture and the resource bundle, and the merged app has both of each
#    and the string catalog's binary property lists, which the merge takes only when both apps' bytes are the same;
# 10. that build again with only the app's C# changed: neither architecture archives the Swift package again, and the
#     merged app keeps its copy of the framework;
# 11. that build again with a resource removed: neither architecture's app holds it, nor does the merged one;
# and last builds the app as it is checked in, for the simulator run: from the checkout, or, given PACKAGE_FOLDER, cold
# from the packed packages, as an app that installs them is built, with the generated Swift written again.
# Steps 1 to 11 build without ReadyToRun, which compiles .NET to native code again in each build that changes the C# and
# took most of the script's time, and which no check of theirs reads. The last build has it, as an app's own build does.
#
# Usage: check-build.sh RUNTIME_FOLDER COPY_FOLDER [PACKAGE_FOLDER]. RUNTIME_FOLDER is build-xcframeworks.sh's output.
# COPY_FOLDER must not exist: the script copies the app, the checkout's build settings and the runtime into it, and
# builds and edits only that copy, so it writes nothing of the checkout but the build output of the checkout's projects
# the app references. PACKAGE_FOLDER holds AdamE.Oahu, AdamE.Oahu.Build and AdamE.Oahu.iOS, packed at one version; the
# last build restores them from it alone, into a packages folder of the copy's own, so no other cache serves them.
# The copy stays, with each step's log in its logs folder, and the app it last builds is
# COPY_FOLDER/SwiftPackageApp/App/bin/Release/net11.0-ios/iossimulator-arm64/SwiftPackageApp.app.
if (( $# < 2 || $# > 3 )) || [[ ! -d $1 ]] || [[ $# == 3 && ! -d $3 ]]; then
    echo 'Usage: check-build.sh RUNTIME_FOLDER COPY_FOLDER [PACKAGE_FOLDER]' >&2
    exit 2
fi
if [[ -e $2 ]]; then
    echo "check-build.sh: $2 exists, and the script copies the app into a folder of its own." >&2
    exit 2
fi
packages=
if (( $# == 3 )); then
    packages=$(cd "$3" && pwd)
    # The packages' one version, from the iOS package's file name.
    shopt -s nullglob
    ios_packages=("$packages"/AdamE.Oahu.iOS.[0-9]*.nupkg)
    shopt -u nullglob
    if (( ${#ios_packages[@]} != 1 )); then
        echo "check-build.sh: $packages must hold one AdamE.Oahu.iOS package, and holds ${#ios_packages[@]}." >&2
        exit 2
    fi
    version=$(basename "${ios_packages[0]}" .nupkg)
    version=${version#AdamE.Oahu.iOS.}
    for id in AdamE.Oahu AdamE.Oahu.Build; do
        if [[ ! -f $packages/$id.$version.nupkg ]]; then
            echo "check-build.sh: $packages has no $id.$version.nupkg, the version of its AdamE.Oahu.iOS package." >&2
            exit 2
        fi
    done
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
note=$screens/Resources/note.txt
note_text='A plain file of the package'
ready_to_run=false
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
        "-p:OahuRepository=$repository/" "-p:PublishReadyToRun=$ready_to_run" -v:n "$@") > "$log" 2>&1
}

# A build for iossimulator-arm64 and iossimulator-x64 at once, which the SDK runs as one build for each and merges.
build_universal() {
    (cd "$copy" && dotnet build "$app" -c Release -p:UniversalSimulator=true "-p:OahuSwiftRuntimeFolder=$runtime" \
        "-p:OahuRepository=$repository/" "-p:PublishReadyToRun=$ready_to_run" -v:n "$@") > "$log" 2>&1
}

# Checks that the app at $1 embeds the three frameworks with the architectures $2, as lipo lists them, as its own
# executable has.
architectures() {
    local archs
    archs=$(lipo -archs "$1/SwiftPackageApp")
    [[ $archs == "$2" ]] || fail "$1 is for $archs, not $2."
    for module in Screens OahuRuntime OahuSwiftUI; do
        archs=$(lipo -archs "$1/Frameworks/$module.framework/$module")
        [[ $archs == "$2" ]] || fail "$1 embeds $module.framework for $archs, not $2."
    done
}

# The names of what the compiled asset catalog $1 holds, in one line.
images() {
    xcrun --sdk iphonesimulator assetutil --info "$1" | sed -n 's/^ *"Name" : "\(.*\)",*$/\1/p' | sort -u | paste -sd ' ' -
}

# Checks that the app at $1 holds the package's resource bundle in its framework, where Bundle.module finds it, and not
# in its own folder: the compiled asset catalog, the localized string, the plain file with the text $2, and the
# bundle's Info.plist as XML. The package's catalog holds its image alone.
resources() {
    local folder=$1/Frameworks/Screens.framework/Screens_Screens.bundle greeting
    [[ -f $folder/Assets.car ]] || fail "$1's package bundle holds no compiled asset catalog."
    [[ $(images "$folder/Assets.car") == Dot ]] || fail "$1's package bundle's catalog holds $(images "$folder/Assets.car"), not Dot alone."
    greeting=$(plutil -extract greeting raw -o - "$folder/en.lproj/Localizable.strings") ||
        fail "$1's package bundle holds no localized greeting."
    [[ $greeting == 'Hello from the package' ]] || fail "$1's package bundle's greeting is $greeting."
    [[ -f $folder/note.txt && $(< "$folder/note.txt") == "$2" ]] || fail "$1's package bundle does not hold note.txt with $2."
    [[ $(head -c 5 "$folder/Info.plist") == '<?xml' ]] || fail "$1's package bundle's Info.plist is not XML."
    [[ ! -e $1/Screens_Screens.bundle ]] || fail "$1 holds the package bundle in its own folder."
}

# Checks that the app at $1 has a compiled asset catalog of its own, which holds the app's image and none of the
# package's. The SDK keeps a compiled catalog it is no longer asked for, so this is of an app built from empty bin and obj
# folders. In a build for both architectures the SDK compiles the app's catalog into the merged app alone.
own_catalog() {
    [[ -f $1/Assets.car ]] || fail "$1 holds no compiled asset catalog of its own."
    [[ $(images "$1/Assets.car") == AppMark ]] || fail "$1's own catalog holds $(images "$1/Assets.car"), not AppMark alone."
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

step "The app's items, with nothing built" items
(cd "$copy" && dotnet msbuild "$app" -nologo "-p:OahuRepository=$repository/" -p:Configuration=Release \
    -p:RuntimeIdentifier=iossimulator-arm64 \
    -getItem:ImageAsset,InterfaceDefinition,AtlasTexture,CoreMLModel,Metal,SceneKitAsset,BundleResource,Content,Compile,EmbeddedResource) \
    > "$log" 2>&1 || fail "The app's project could not be read."
grep -qF '"Identity": "Assets.xcassets/AppMark.imageset/mark.png"' "$log" || fail "The app's own image is not one of its items."
if grep -qF '"Identity": "Screens/' "$log"; then
    fail "The app's items hold files of its Swift package's folder."
fi

step '1. A cold build' cold
build || fail 'The cold build failed.'
embedded
identifier=$(plutil -extract CFBundleIdentifier raw "$bundle/Frameworks/Screens.framework/Info.plist")
[[ $identifier == com.adamessenmacher.oahu.swiftpackageapp.Screens ]] || fail "Screens.framework's bundle identifier is $identifier."
ls "$bundle/Frameworks"
otool -L "$bundle/SwiftPackageApp" | grep -E 'Screens|Oahu'
[[ $(providers) == 'OBJC_CLASS_$_OAHUCounterViewModelScreenProvider' ]] || fail "The framework's providers are $(providers)."
resources "$bundle" "$note_text"
own_catalog "$bundle"
find "$bundle/Frameworks/Screens.framework/Screens_Screens.bundle" -type f | sed "s|^$bundle/||"

step '2. An incremental build' incremental
built=$(stat -f %m "$framework/Info.plist")
linked=$(stat -f %m "$bundle/SwiftPackageApp")
sleep 1
printf '\n' >> "$app/Main.cs"
build || fail 'The incremental build failed.'
grep -qF 'Skipping target "_OahuArchiveSwiftPackage" because all output files are up-to-date' "$log" ||
    fail 'The incremental build archived the Swift package again.'
grep -qF 'Skipping target "_OahuRemoveEmbeddedSwiftFramework" because all output files are up-to-date' "$log" ||
    fail "The incremental build removed the app's copy of the framework."
[[ $(stat -f %m "$framework/Info.plist") == "$built" ]] || fail 'The incremental build rewrote the framework.'
[[ $(stat -f %m "$bundle/SwiftPackageApp") != "$linked" ]] || fail 'The incremental build did not link the app again.'
embedded
sync_sources

# Only the target changes. Check the compiled value both before and after the SDK embeds the framework.
linked_value() {
    local binary
    for binary in "$framework"/ios-*-simulator/Screens.framework/Screens "$bundle/Frameworks/Screens.framework/Screens"; do
        grep -aFq "OahuLinkedSourceVersion$1" "$binary" || fail "$binary does not contain linked version $1."
    done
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
grep -qF 'Skipping target "_OahuArchiveSwiftPackage" because all output files are up-to-date' "$log" ||
    fail 'The unchanged linked source caused another archive.'

step '2d. Remove the linked source' link-remove
sync_sources
build || fail 'The build after removing the linked source failed.'
if grep -aFq OahuLinkedSourceVersion "$bundle/Frameworks/Screens.framework/Screens"; then
    fail 'The embedded framework still contains the removed source.'
fi

# The archive runs again for a resource, as for any file of the package, and the app holds the new bundle.
step '3. A resource changed' resource
built=$(stat -f %m "$framework/Info.plist")
sleep 1
printf 'A changed plain file\n' > "$note"
build || fail 'The build after a resource changed failed.'
[[ $(stat -f %m "$framework/Info.plist") != "$built" ]] || fail 'The build after a resource changed left the framework.'
resources "$bundle" 'A changed plain file'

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
archived=$(echo "$framework"/ios-*-simulator/Screens.framework)/Screens_Screens.bundle
[[ -d $archived && ! -e $archived/note.txt ]] || fail 'The failed build did not archive the package without note.txt.'
log=$copy/logs/resource-removed-other.log
other=$copy/other/SwiftPackageApp.app
build "-p:AppBundleDir=$other" || fail 'The build to another app after a resource was removed failed.'
grep -qF 'Skipping target "_OahuArchiveSwiftPackage" because all output files are up-to-date' "$log" ||
    fail 'The build after the failed one archived the Swift package again.'
log=$copy/logs/resource-removed.log
build || fail 'The build after a resource was removed failed.'
grep -qF 'Skipping target "_OahuArchiveSwiftPackage" because all output files are up-to-date' "$log" ||
    fail 'The build after the one to another app archived the Swift package again.'
for holder in "$framework"/ios-*-simulator/Screens.framework "$other/Frameworks/Screens.framework" "$bundle/Frameworks/Screens.framework"; do
    [[ -d $holder/Screens_Screens.bundle && ! -e $holder/Screens_Screens.bundle/note.txt ]] ||
        fail "After note.txt was removed, $holder still holds it, or holds no package bundle."
done
sync_sources

step "5. A runtime framework's slice changed in place" slice
built=$(stat -f %m "$framework/Info.plist")
sleep 1
touch "$runtime"/OahuRuntime.xcframework/ios-*-simulator/OahuRuntime.framework/Modules/OahuRuntime.swiftmodule/arm64-apple-ios-simulator.swiftinterface
build || fail "The build after the slice's change failed."
if grep -qF 'Skipping target "_OahuArchiveSwiftPackage"' "$log"; then
    fail "The build after the slice's change did not archive the Swift package again."
fi
[[ $(stat -f %m "$framework/Info.plist") != "$built" ]] || fail "The build after the slice's change left the framework."

step '6. A renamed contract' rename
sed -i '' 's/CounterViewModel/TallyViewModel/g' "$copy/SwiftPackageApp/Contracts/Contract.cs" "$app/Main.cs" "$screen"
mv "$screen" "$screens/TallyViewModelScreen.swift"
build || fail 'The build after the rename failed.'
[[ $(providers) == 'OBJC_CLASS_$_OAHUTallyViewModelScreenProvider' ]] || fail "After the rename, the framework's providers are $(providers)."
[[ ! -e $screens/Generated/CounterViewModel.swift ]] || fail 'The rename left CounterViewModel.swift.'
sync_sources
[[ -f $screen && ! -e $screens/TallyViewModelScreen.swift ]] || fail "The copy's sources are not the checkout's again."

step '7. A generation error' generation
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

step '9. A cold build for both simulator architectures' universal
rm -rf "$app/bin" "$app/obj"
build_universal || fail 'The build for both architectures failed.'
runs=$(grep -cE 'swift: [0-9]+ written, [0-9]+ deleted, [0-9]+ unchanged in ' "$log" || true)
[[ $runs == 1 ]] || fail "The generator ran $runs times, not once."
products=$app/bin/Release/net11.0-ios
architectures "$products/iossimulator-arm64/SwiftPackageApp.app" arm64
architectures "$products/iossimulator-x64/SwiftPackageApp.app" x86_64
architectures "$products/SwiftPackageApp.app" 'x86_64 arm64'
lipo -archs "$products/SwiftPackageApp.app/Frameworks/Screens.framework/Screens"
for each in iossimulator-arm64/SwiftPackageApp.app iossimulator-x64/SwiftPackageApp.app SwiftPackageApp.app; do
    resources "$products/$each" "$note_text"
done
own_catalog "$products/SwiftPackageApp.app"
# Xcode compiles the package's string catalog to binary property lists. The SDK merges a file only when its bytes are
# the same in both apps, so the merged app must hold both files, and still binary.
catalog=$products/SwiftPackageApp.app/Frameworks/Screens.framework/Screens_Screens.bundle/en.lproj
for file in Catalog.strings Catalog.stringsdict; do
    [[ -f $catalog/$file && $(head -c 8 "$catalog/$file") == bplist00 ]] ||
        fail "The merged app's package bundle does not hold $file as a binary property list."
done

step '10. That build again, with only the C# changed' universal-incremental
intermediate=$app/obj/Release/net11.0-ios
built_arm64=$(stat -f %m "$intermediate/iossimulator-arm64/oahu/swift/Screens.xcframework/Info.plist")
built_x64=$(stat -f %m "$intermediate/iossimulator-x64/oahu/swift/Screens.xcframework/Info.plist")
sleep 1
printf '\n' >> "$app/Main.cs"
build_universal || fail 'The incremental build for both architectures failed.'
skipped=$(grep -cF 'Skipping target "_OahuArchiveSwiftPackage" because all output files are up-to-date' "$log" || true)
[[ $skipped == 2 ]] || fail "The incremental build skipped the Swift archive in $skipped builds, not 2."
[[ $(stat -f %m "$intermediate/iossimulator-arm64/oahu/swift/Screens.xcframework/Info.plist") == "$built_arm64" &&
    $(stat -f %m "$intermediate/iossimulator-x64/oahu/swift/Screens.xcframework/Info.plist") == "$built_x64" ]] ||
    fail 'The incremental build rewrote a framework.'
grep -qF 'Skipping target "_OahuRemoveMergedSwiftFramework" because all output files are up-to-date' "$log" ||
    fail "The incremental build removed the merged app's copy of the framework."
architectures "$products/SwiftPackageApp.app" 'x86_64 arm64'
resources "$products/SwiftPackageApp.app" "$note_text"
sync_sources

step '11. A resource removed, for both architectures' universal-resource-removed
rm "$note"
build_universal || fail 'The build for both architectures after a resource was removed failed.'
architectures "$products/SwiftPackageApp.app" 'x86_64 arm64'
for each in iossimulator-arm64/SwiftPackageApp.app iossimulator-x64/SwiftPackageApp.app SwiftPackageApp.app; do
    holder=$products/$each/Frameworks/Screens.framework/Screens_Screens.bundle
    [[ -f $holder/Assets.car && ! -e $holder/note.txt ]] ||
        fail "After note.txt was removed, $holder still holds it, or is not the package's bundle."
done
sync_sources

ready_to_run=true
if [[ -z $packages ]]; then
    step 'The app as it is checked in' last
    build || fail 'The last build failed.'
else
    step "The app as it is checked in, cold from the packages $version" last
    # The copy's sources are the checkout's, and its build output and generated Swift are removed. The restore takes
    # Oahu's packages from the package folder only, and nuget.org the rest, into a folder of the copy's own.
    rm -rf "${app:?}/bin" "$app/obj" "$app/.oahu" "$screens/Generated" "$copy/SwiftPackageApp/Contracts/bin" \
        "$copy/SwiftPackageApp/Contracts/obj" "$copy/packages"
    # The folder's path in a double-quoted XML attribute, with & first so that no entity is escaped twice.
    source=$(printf '%s' "$packages" | sed -e 's/&/\&amp;/g' -e 's/</\&lt;/g' -e 's/>/\&gt;/g' -e 's/"/\&quot;/g')
    cat > "$copy/NuGet.config" <<XML
<?xml version="1.0" encoding="utf-8"?>
<configuration>
    <packageSources>
        <clear />
        <add key="oahu" value="$source" />
        <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
    </packageSources>
    <packageSourceMapping>
        <packageSource key="oahu">
            <package pattern="AdamE.Oahu" />
            <package pattern="AdamE.Oahu.*" />
        </packageSource>
        <packageSource key="nuget.org">
            <package pattern="*" />
        </packageSource>
    </packageSourceMapping>
</configuration>
XML
    listed=$(dotnet nuget list source --configfile "$copy/NuGet.config" --format short)
    grep -qxF "E $packages" <<< "$listed" || fail "NuGet reads the package folder from the copy's NuGet.config as: $listed"
    # The Screens archive writes Swift diagnostics to its own log. Treat warnings as errors in
    # the nested compiler for this cold package build alone.
    echo 'SWIFT_TREAT_WARNINGS_AS_ERRORS = YES' > "$copy/consumer.xcconfig"
    # OahuRepository names a folder that does not exist, so a path into the checkout that the switch fails to remove
    # resolves to nothing. A missing import fails the build; a missing project reference is only MSBuild's warning
    # MSB9008, and the build goes on, so any mention of the folder in the log fails the step.
    nowhere=$copy/no-checkout/
    (cd "$copy" && XCODE_XCCONFIG_FILE="$copy/consumer.xcconfig" \
        bash "$repository/tests/consumer/strict-dotnet.sh" build "$app" -c Release -r iossimulator-arm64 "-p:OahuPackageVersion=$version" \
        "-p:RestorePackagesPath=$copy/packages" "-p:OahuRepository=$nowhere" -v:n) > "$log" 2>&1 ||
        fail 'The last build, from the packages, failed.'
    if grep -qF "$nowhere" "$log"; then
        grep -m 3 -F "$nowhere" "$log" >&2
        fail "The build from the packages still refers to the checkout through OahuRepository."
    fi
    # Every Oahu assembly, target and framework came from the copy's packages folder, and nothing of the checkout's.
    # NuGet names a version's folder in lower case.
    folder_version=$(printf '%s' "$version" | tr '[:upper:]' '[:lower:]')
    for id in adame.oahu adame.oahu.build adame.oahu.ios; do
        [[ -d $copy/packages/$id/$folder_version ]] ||
            fail "The build did not restore $id $version into the copy's packages."
    done
    if grep -qF "$repository/src/" "$log"; then
        grep -m 3 -F "$repository/src/" "$log" >&2
        fail "The build from the packages used the checkout's sources."
    fi
    [[ -f $screens/Generated/CounterViewModel.swift ]] || fail "The packed generator wrote no CounterViewModel.swift."
fi
[[ $(providers) == 'OBJC_CLASS_$_OAHUCounterViewModelScreenProvider' ]] || fail "The last build's providers are $(providers)."
embedded
resources "$bundle" "$note_text"
own_catalog "$bundle"
echo "check-build.sh: every step passed. The app is $bundle."
