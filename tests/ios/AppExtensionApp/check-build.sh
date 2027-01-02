#!/usr/bin/env bash
set -Eeuo pipefail

# Builds an app that embeds a share extension with its own Swift package, from the packed packages, for the simulator,
# and checks AdamE.Oahu.iOS's targets in the app's build, each step on the build before it:
# 1. cold: the app references no Oahu package, and its restore has AdamE.Oahu.iOS through the extension, so it has the
#    package's targets; the SDK puts the extension's Swift frameworks, its package's and the runtime's two, into the
#    app's Frameworks folder and none into the extension's; the extension's list of frameworks carries the metadata the
#    Swift build gave them; the package's resource bundle is in the app's copy of its framework;
# 2. incremental, with nothing changed: the SDK copies the extension's frameworks again, as it does on each build of an
#    app with an extension, and the app's copy of the package's framework is removed before it;
# 3. one of the two resources of the extension's package removed: the app's copy of the framework, and its signature,
#    do not hold it, and hold the other;
# 4. the extension's reference to AdamE.Oahu.iOS with PrivateAssets="all": OAHU265, in the extension's build;
# 5. the app with a Swift package of its own, and a reference to the extension that excludes none of its assets:
#    OAHU266, in the app's build, before anything is generated;
# 6. the same with the reference as it is checked in, where the package's module is the extension's: OAHU264, in the
#    app's build.
#
# Usage: check-build.sh PACKAGE_FOLDER COPY_FOLDER. PACKAGE_FOLDER holds AdamE.Oahu, AdamE.Oahu.Build and
# AdamE.Oahu.iOS, packed at one version; the builds restore them from it alone, into a packages folder of the copy's
# own, so no other cache serves them. COPY_FOLDER must not exist: the script copies the app and the checkout's build
# settings into it, and builds and edits only that copy. The copy stays, with each step's log in its logs folder.
if (( $# != 2 )) || [[ ! -d $1 ]]; then
    echo 'Usage: check-build.sh PACKAGE_FOLDER COPY_FOLDER' >&2
    exit 2
fi
if [[ -e $2 ]]; then
    echo "check-build.sh: $2 exists, and the script copies the app into a folder of its own." >&2
    exit 2
fi
packages=$(cd "$1" && pwd)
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
here=$(cd "$(dirname "$0")" && pwd)
repository=$(cd "$here/../../.." && pwd)
mkdir -p "$2/logs"
# The copy's physical path, with every link followed. Given through a link, as /tmp and mktemp's folder are on a Mac,
# the restore has the app at its path as written and the projects it references at their real paths, and leaves the
# references out, so the app builds without AdamE.Oahu.iOS's targets.
copy=$(cd "$2" && pwd -P)
app=$copy/AppExtensionApp/App
share=$copy/AppExtensionApp/Share
bundle=$app/bin/Debug/net11.0-ios/iossimulator-arm64/AppExtensionApp.app
framework=$bundle/Frameworks/ShareScreens.framework
note=$share/ShareScreens/Sources/ShareScreens/Resources/note.txt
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
# shellcheck disable=SC2154 # The trap sets status itself.
trap 'status=$?; show_log; echo "check-build.sh: a command failed at line $LINENO with $status." >&2; exit $status' ERR

step() {
    echo "== $1"
    log=$copy/logs/$2.log
}

# Makes the copy's sources the checkout's again, each changed file written now, so that the build sees it changed;
# what the build writes stays.
sync_sources() {
    rsync -rl --checksum --delete --exclude bin/ --exclude obj/ --exclude .oahu/ --exclude Generated/ \
        "$here/" "$copy/AppExtensionApp/"
}

# A build of the app, and of the extension with it, with no build node left running, so each loads the targets anew.
build() {
    (cd "$copy" && dotnet build "$app" -c Debug -r iossimulator-arm64 "-p:OahuPackageVersion=$version" \
        "-p:RestorePackagesPath=$copy/packages" -v:n -nodeReuse:false --disable-build-servers "$@") > "$log" 2>&1
}

# The app embeds the extension's three frameworks, and the extension embeds none.
embedded() {
    for module in ShareScreens OahuRuntime OahuSwiftUI; do
        [[ -f $bundle/Frameworks/$module.framework/$module ]] || fail "The app does not embed the extension's $module.framework."
    done
    [[ -d $bundle/PlugIns/ShareExtension.appex ]] || fail 'The app does not embed the extension.'
    [[ ! -e $bundle/PlugIns/ShareExtension.appex/Frameworks ]] || fail 'The extension embeds frameworks of its own.'
}

# The app's build removed its copy of the extension's package's framework before the SDK copied it in.
removed() {
    grep -qF "Removing directory \"bin/Debug/net11.0-ios/iossimulator-arm64/publish/../AppExtensionApp.app/Frameworks/ShareScreens.framework\"" "$log" ||
        fail "The app's build did not remove its copy of ShareScreens.framework before the copy."
}

# The checkout's settings of a build, beside the app as they are above it in the checkout: the SDK, the properties and
# code style of every project, and a NuGet.config that takes Oahu's packages from the package folder only, and
# nuget.org the rest.
for file in global.json Directory.Build.props Directory.Packages.props .editorconfig; do
    cp "$repository/$file" "$copy/$file"
done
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
mkdir -p "$copy/AppExtensionApp"
sync_sources

step '1. A cold build' cold
build || fail 'The cold build failed.'
embedded
grep -qi '"AdamE.Oahu.iOS/' "$app/obj/project.assets.json" ||
    fail "The app's restore does not have AdamE.Oahu.iOS through the extension."
items=$(find "$share/bin" -name native-frameworks.items)
[[ -n $items ]] || fail "The extension's build wrote no list of its frameworks."
for metadata in '<OahuSwiftFramework>module</OahuSwiftFramework>' '<OahuProject>ShareExtension</OahuProject>'; do
    grep -qF "$metadata" "$items" || fail "The extension's list of frameworks, $items, does not carry the Swift build's $metadata."
done
[[ -f $framework/ShareScreens_ShareScreens.bundle/note.txt ]] || fail "The app's copy of ShareScreens.framework does not hold note.txt."
ls "$bundle/Frameworks"

step '2. An incremental build with nothing changed' incremental
build || fail 'The incremental build failed.'
removed
grep -qF "ShareScreens.framework/ $bundle/Frameworks/ShareScreens.framework" "$log" ||
    fail "The SDK did not copy the extension's ShareScreens.framework again."
embedded
[[ -f $framework/ShareScreens_ShareScreens.bundle/note.txt ]] || fail "The app's copy of ShareScreens.framework lost note.txt."

step "3. A resource removed from the extension's package" resource
rm "$note"
build || fail 'The build after note.txt was removed failed.'
removed
embedded
[[ -f $framework/ShareScreens_ShareScreens.bundle/kept.txt && ! -e $framework/ShareScreens_ShareScreens.bundle/note.txt ]] ||
    fail "After note.txt was removed, the app's copy of ShareScreens.framework still holds it, or does not hold kept.txt."
signature=$framework/_CodeSignature/CodeResources
[[ -f $signature && -r $signature ]] || fail "The app's copy of ShareScreens.framework has no readable signature, $signature."
grep -qF 'kept.txt' "$signature" || fail "The signature of the app's copy of ShareScreens.framework does not list kept.txt."
# grep's status 1 alone says the file was read and does not hold the name; 2 is an error reading it.
listed=0
grep -qF 'note.txt' "$signature" || listed=$?
(( listed == 1 )) || fail "After note.txt was removed, the signature of the app's copy of ShareScreens.framework lists it, or grep could not read it ($listed)."
sync_sources

step "4. The extension's reference to AdamE.Oahu.iOS with PrivateAssets=\"all\"" private
! build -p:ShareIosPrivateAssets=all || fail 'The build with the private reference succeeded.'
grep -qF 'error OAHU265: The app extension ShareExtension references AdamE.Oahu.iOS with PrivateAssets="all"' "$log" ||
    fail 'The build with the private reference failed without OAHU265.'

step "5. The app with a Swift package and the extension's references" references
! build -p:AppSwiftPackage=true -p:ShareExcludeAssets=none || fail "The build with the extension's references succeeded."
grep -qF 'error OAHU266: AppExtensionApp references the app extension ../Share/ShareExtension.csproj without' "$log" ||
    fail "The build with the extension's references failed without OAHU266."
[[ ! -e $app/ShareScreens/Sources/ShareScreens/Generated ]] || fail 'The build with OAHU266 generated Swift.'

step '6. The app with a Swift package of the extension'"'"'s module' module
! build -p:AppSwiftPackage=true || fail 'The build with two packages of one module succeeded.'
grep -q 'error OAHU264: The Swift packages of .* have one module name, ShareScreens,' "$log" ||
    fail 'The build with two packages of one module failed without OAHU264.'
! grep -qF 'OAHU266' "$log" || fail 'The build with the reference as it is checked in reported OAHU266.'
grep -m 1 -F 'error OAHU264: ' "$log"
echo "check-build.sh: every step passed. The app is $bundle."
