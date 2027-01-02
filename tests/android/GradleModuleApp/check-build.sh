#!/usr/bin/env bash
set -Eeuo pipefail

# Builds the Gradle module app for android-x64 from the packed packages, as an app that references AdamE.Oahu.Build and
# AdamE.Oahu.Android is built, with real Gradle, and checks the Gradle build's steps, each on the build before it:
# 1. cold, as a fresh clone is built: no obj or bin, an empty packages folder and no restore before a plain build of
#    the app; Gradle builds the module, and the APK holds the screen's class, the generated model's and, from the
#    debug source set, the preview catalog's, which the build captured from the app's preview project;
# 2. again with nothing changed: Gradle runs, and every task but the hand-back is up to date, the AAR and POM keep
#    their times, the DEX step is up to date, no capture runs, and the restore, now with the build package's targets
#    imported, is up to date and leaves the app's assets as the cold build wrote them; so does a plain restore after
#    one without the targets, in a copy of its own;
# 3. a changed screen: Gradle runs again, and the APK holds the change;
# 4. a renamed contract: the old model's file goes, the build fails on the screen that still names it, at its file,
#    and passes once the screen and the app's C# follow, with the new model and catalog in the APK and not the old;
#    the preview fixtures follow with the contract;
# 5. a generation error: the build fails with the generator's error, runs no Gradle and leaves the module's AAR;
# 6. a Kotlin error: the build fails with the error at its file, line and column, and with the error naming the log;
# 7. a Release build: Gradle builds the release variant, the APK holds the screen's class and no preview catalog, and
#    the generator rewrites no catalog;
# 8. a module that compiles no Kotlin, as com.android.library alone on the Android Gradle plugin 8: the build fails
#    with the init script's error, which names the plugin to apply;
# 9. a module with product flavors, which has no debug variant: the build fails with the init script's error, which
#    lists the variants it has;
# 10. Clean, then a build: Clean deletes the Gradle work folder, and the build runs Gradle and makes the APK again.
# The app it last builds is the copy as it is checked in, Debug, which an emulator can run. The Release APK of step 7,
# built from the copy as it is checked in, stays in place for CI's emulator to run.
#
# Usage: check-build.sh PACKAGE_FOLDER COPY_FOLDER. PACKAGE_FOLDER holds AdamE.Oahu, AdamE.Oahu.Build,
# AdamE.Oahu.Testing and AdamE.Oahu.Android, packed at one version; the builds restore them from it alone, into a packages folder of the
# copy's own, so no other cache serves them. COPY_FOLDER must not exist: the script copies the app, with the links of
# its wrapper and version catalog followed, and the checkout's build settings into it, and builds and edits only that
# copy, so it writes nothing of the checkout. The copy stays, with each step's log in its logs folder. JAVA_HOME, when
# set, is the JDK of the .NET build and of Gradle.
if (( $# != 2 )) || [[ ! -d $1 ]]; then
    echo 'Usage: check-build.sh PACKAGE_FOLDER COPY_FOLDER' >&2
    exit 2
fi
if [[ -e $2 ]]; then
    echo "check-build.sh: $2 exists, and the script copies the app into a folder of its own." >&2
    exit 2
fi
packages=$(cd "$1" && pwd)
# The packages' one version, from the Android package's file name.
shopt -s nullglob
android_packages=("$packages"/AdamE.Oahu.Android.[0-9]*.nupkg)
shopt -u nullglob
if (( ${#android_packages[@]} != 1 )); then
    echo "check-build.sh: $packages must hold one AdamE.Oahu.Android package, and holds ${#android_packages[@]}." >&2
    exit 2
fi
version=$(basename "${android_packages[0]}" .nupkg)
version=${version#AdamE.Oahu.Android.}
for id in AdamE.Oahu AdamE.Oahu.Build AdamE.Oahu.Testing; do
    if [[ ! -f $packages/$id.$version.nupkg ]]; then
        echo "check-build.sh: $packages has no $id.$version.nupkg, the version of its AdamE.Oahu.Android package." >&2
        exit 2
    fi
done
# Each sed, grep and sort below runs in the C locale, byte by byte: they read dexdump's output, which holds raw bytes,
# and the builds' logs, and in a UTF-8 locale macOS's sed stops at a byte that is no character. perl reads bytes
# whatever the locale. The builds keep the caller's.
# The checkout's physical path, as the copy's below: the build's logs give the paths it read with every link
# followed, and the check that the build used none of the checkout's sources looks for this one in them.
here=$(cd "$(dirname "$0")" && pwd -P)
repository=$(cd "$here/../../.." && pwd -P)
mkdir -p "$2/logs"
# The copy's physical path, with every link followed, as Gradle and the compiler give the paths in their messages,
# which the checks below look for.
copy=$(cd "$2" && pwd -P)
app=$copy/GradleModuleApp/App
kotlin=$app/Screens/src/main/kotlin
screens=$kotlin/com/example/gradlemoduleapp
screen=$screens/CounterViewModelScreen.kt
generated=$kotlin/generated/com/example/gradlemoduleapp
previews=$app/Screens/src/debug/kotlin/generated/com/example/gradlemoduleapp
fixtures=$copy/GradleModuleApp/Previews/CounterPreviews.cs
types=Lcom/example/gradlemoduleapp
log=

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

# The Gradle work folder and the APK of a configuration's build.
work() { printf '%s' "$app/obj/$1/net11.0-android/android-x64/oahu/gradle"; }
apk() { printf '%s' "$app/bin/$1/net11.0-android/android-x64/com.adamessenmacher.oahu.gradlemoduleapp-Signed.apk"; }

# Whether the APK of a configuration's build holds the text, as a string of its code. grep reads all of unzip's output,
# as a grep that stopped at the first match would fail the pipe.
holds() {
    unzip -p "$(apk "$1")" 'classes*.dex' | LC_ALL=C grep -acF -- "$2" > /dev/null
}

# The Android SDK's dexdump, of its newest build tools.
sdk=${ANDROID_HOME:-${ANDROID_SDK_ROOT:-$HOME/Library/Android/sdk}}
shopt -s nullglob
dexdumps=("$sdk"/build-tools/*/dexdump)
shopt -u nullglob
if (( ${#dexdumps[@]} == 0 )); then
    echo "check-build.sh: there is no dexdump in $sdk/build-tools; set ANDROID_HOME to the Android SDK." >&2
    exit 2
fi
dexdump=$(printf '%s\n' "${dexdumps[@]}" | LC_ALL=C sort -V | tail -n 1)

# The classes that the DEX files of the APK of a configuration's build define, one descriptor a line, as
# Lcom/example/A;, read once after its build into a file that defines then searches. A descriptor's text alone is also
# in each signature that names the class, so the class definitions are read. An APK with no DEX file, or one that
# unzip or dexdump cannot read, fails the run, so no class is ever taken as absent from a file that was not read.
read_classes() {
    local dex=$copy/dex list=$copy/classes-$1.txt
    rm -rf "$dex" "$list"
    mkdir -p "$dex"
    unzip -q -o "$(apk "$1")" 'classes*.dex' -d "$dex" || fail "Could not unzip the DEX files of the $1 APK."
    shopt -s nullglob
    local files=("$dex"/classes*.dex)
    shopt -u nullglob
    (( ${#files[@]} )) || fail "The $1 APK has no DEX file."
    local file dump
    for file in "${files[@]}"; do
        dump=$("$dexdump" "$file") || fail "dexdump could not read $file of the $1 APK."
        printf '%s\n' "$dump" | LC_ALL=C sed -n "s/^  Class descriptor  : '\(.*\)'\$/\1/p" >> "$list"
    done
    [[ -s $list ]] || fail "dexdump listed no class in the $1 APK."
}
defines() {
    [[ -f $copy/classes-$1.txt ]] || fail "The classes of the $1 APK were not read."
    LC_ALL=C grep -qxF -- "$2" "$copy/classes-$1.txt"
}

# Makes the copy's sources the checkout's again, each changed file written now, so that the build sees it changed;
# what the builds write stays. Gradle's dependency verification is src/android's, with the Oahu group trusted: its
# artifacts are the packages' own, packed in this run, which src/android's build makes as its own projects.
sync_sources() {
    # A failure here is no step's, so the last step's log is not shown for it.
    log=
    # The links followed first, into a folder of plain files, as rsync's --checksum does not follow them on macOS.
    rm -rf "$copy/checkout"
    cp -RL "$here" "$copy/checkout"
    rsync -r --checksum --delete --exclude bin/ --exclude obj/ --exclude generated/ --exclude oahu.local.properties \
        --exclude build/ --exclude .gradle/ --exclude .kotlin/ --exclude verification-metadata.xml \
        "$copy/checkout/" "$copy/GradleModuleApp/"
    python3 - "$repository/src/android/gradle/verification-metadata.xml" "$app/gradle/verification-metadata.xml" <<'PY'
import sys
text = open(sys.argv[1], encoding="utf-8").read()
trust = '<trusted-artifacts>\n         <trust group="com.adamessenmacher.oahu"/>'
assert text.count("<trusted-artifacts>") == 1
open(sys.argv[2], "w", encoding="utf-8").write(text.replace("<trusted-artifacts>", trust))
PY
}

java=()
[[ -n ${JAVA_HOME-} ]] && java=("-p:JavaSdkDirectory=$JAVA_HOME")
build() {
    local configuration=$1
    shift
    # The Release APK runs on the emulator. Leave the diagnostic and incremental Debug cases unchanged.
    local command=(dotnet)
    if [[ $configuration == Release ]]; then
        command=(bash "$repository/tests/consumer/strict-dotnet.sh")
    fi
    (cd "$copy" && "${command[@]}" build "$app" -c "$configuration" -r android-x64 "-p:OahuPackageVersion=$version" \
        "-p:RestorePackagesPath=$copy/packages" ${java[@]+"${java[@]}"} -v:n "$@") > "$log" 2>&1
}
ran_gradle() { LC_ALL=C grep -qF 'GradleModuleApp: Gradle builds :Screens' "$log"; }

# The checkout's settings of a build, beside the app as they are above it in the checkout, and a NuGet.config whose
# Oahu packages come from the package folder alone.
for file in global.json Directory.Build.props Directory.Packages.props .editorconfig; do
    cp "$repository/$file" "$copy/$file"
done
# The folder's path in a double-quoted XML attribute, with & first so that no entity is escaped twice.
source=$(printf '%s' "$packages" | LC_ALL=C sed -e 's/&/\&amp;/g' -e 's/</\&lt;/g' -e 's/>/\&gt;/g' -e 's/"/\&quot;/g')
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
mkdir -p "$copy/GradleModuleApp"
sync_sources

step "1. A cold build from the packages $version" cold
build Debug || fail 'The cold build failed.'
ran_gradle || fail 'The cold build ran no Gradle.'
folder_version=$(printf '%s' "$version" | tr '[:upper:]' '[:lower:]')
for id in adame.oahu adame.oahu.build adame.oahu.android adame.oahu.testing; do
    [[ -d $copy/packages/$id/$folder_version ]] || fail "The build did not restore $id $version into the copy's packages."
done
if LC_ALL=C grep -qF "$repository/src/" "$log"; then
    LC_ALL=C grep -m 3 -F "$repository/src/" "$log" >&2
    fail "The build from the packages used the checkout's sources."
fi
[[ -f $generated/CounterViewModel.kt ]] || fail 'The generator wrote no CounterViewModel.kt.'
read_classes Debug
defines Debug "$types/CounterViewModelScreenKt;" || fail "The APK has no class of the module's screen."
defines Debug "$types/CounterViewModel;" || fail 'The APK has no class of the generated model.'
assets=$app/obj/project.assets.json
LC_ALL=C grep -qF 'AdamE.Oahu.Testing' "$assets" && fail "The app's assets hold the preview project's AdamE.Oahu.Testing."
cp "$assets" "$copy/assets-cold.json"
[[ -f $previews/CounterViewModelPreviews.kt ]] || fail 'The generator wrote no CounterViewModelPreviews.kt in the debug source set.'
LC_ALL=C grep -qF 'GradleModuleApp: captures the previews of ' "$log" || fail 'The cold build captured no previews.'
defines Debug "$types/CounterViewModelPreviews;" || fail 'The APK has no class of the preview catalog.'
# The times of the AAR and POM the cold build handed back, which a build with nothing changed keeps.
touch -r "$(work Debug)/module.aar" "$copy/aar-time"
touch -r "$(work Debug)/module.pom" "$copy/pom-time"

step '2. A build with nothing changed' again
build Debug || fail 'The build with nothing changed failed.'
LC_ALL=C grep -qF 'All projects are up-to-date for restore.' "$log" || fail 'The build with nothing changed restored again.'
cmp -s "$copy/assets-cold.json" "$assets" || fail "The build with the build package's targets changed the app's assets."
# A plain restore, in a copy of its own with nothing restored, and again now that the build package's targets are
# imported: the second is up to date and leaves the app's assets as they were. A plain restore is compared with a
# plain restore, as a build's restore of an app with a runtime identifier also downloads the runtime pack.
restored=$copy/restore/GradleModuleApp
rm -rf "$copy/restore"
mkdir -p "$restored"
rsync -r --exclude bin/ --exclude obj/ --exclude generated/ --exclude build/ --exclude .gradle/ --exclude .kotlin/ \
    "$copy/checkout/" "$restored/"
restore() {
    (cd "$copy" && dotnet restore "$restored/App/GradleModuleApp.csproj" -r android-x64 "-p:OahuPackageVersion=$version" \
        "-p:RestorePackagesPath=$copy/packages" -v:n) > "$log" 2>&1
}
log=$copy/logs/restore-first.log
restore || fail 'The first plain restore failed.'
cp "$restored/App/obj/project.assets.json" "$copy/assets-restore.json"
log=$copy/logs/restore-again.log
restore || fail "The plain restore with the build package's targets failed."
LC_ALL=C grep -qF 'All projects are up-to-date for restore.' "$log" || fail "The plain restore with the build package's targets restored again."
cmp -s "$copy/assets-restore.json" "$restored/App/obj/project.assets.json" ||
    fail "The plain restore with the build package's targets changed the app's assets."
log=$copy/logs/again.log
ran_gradle || fail 'The build with nothing changed ran no Gradle.'
# The tasks Gradle printed with no outcome after their names, as UP-TO-DATE: the hand-back alone, which always runs.
ran=$(LC_ALL=C sed -n 's/^> Task \([^ ]*\)$/\1/p' "$(work Debug)/gradle.log")
[[ $ran == :Screens:oahuHandBack ]] || fail "The build with nothing changed ran Gradle tasks that were not up to date: $ran"
for file in aar pom; do
    [[ ! $(work Debug)/module.$file -nt $copy/$file-time && ! $copy/$file-time -nt $(work Debug)/module.$file ]] ||
        fail "The build with nothing changed rewrote the module's $file."
done
LC_ALL=C grep -qF 'Skipping target "_CompileToDalvik" because all output files are up-to-date' "$log" ||
    fail 'The build with nothing changed compiled the DEX files again.'
! LC_ALL=C grep -qF 'GradleModuleApp: captures the previews of ' "$log" || fail 'The build with nothing changed captured the previews again.'
read_classes Debug
defines Debug "$types/CounterViewModelScreenKt;" || fail "The APK lost the module's screen."

step '3. A changed screen' screen
perl -pi -e 's/"The counter"/"The changed counter"/' "$screen"
build Debug || fail 'The build after the change failed.'
ran_gradle || fail 'The build after the change ran no Gradle.'
holds Debug 'The changed counter' || fail "The APK does not hold the screen's change."
sync_sources

step '4. A renamed contract' rename
contract=$copy/GradleModuleApp/Contracts/Contract.cs
# The fixtures follow with the contract: the build builds them, and captures them, before it generates.
perl -pi -e 's/CounterViewModel/TallyViewModel/g' "$contract" "$fixtures"
if build Debug; then
    fail 'The build after the rename succeeded with a screen that names the old model.'
fi
[[ ! -e $generated/CounterViewModel.kt && -f $generated/TallyViewModel.kt ]] ||
    fail 'The rename did not replace CounterViewModel.kt with TallyViewModel.kt.'
LC_ALL=C grep -F "$screen(" "$log" | LC_ALL=C grep -qF ": error : Unresolved reference 'CounterViewModel'" ||
    fail "The build gave no error at the screen for the old model's name."
# The app's C# follows too: Gradle builds before the C# compiles, so the build failed at the screen first.
perl -pi -e 's/CounterViewModel/TallyViewModel/g' "$screen" "$app"/*.cs
mv "$screen" "$screens/TallyViewModelScreen.kt"
log=$copy/logs/rename-followed.log
build Debug || fail 'The build after the screen followed the rename failed.'
read_classes Debug
defines Debug "$types/TallyViewModel;" || fail 'The APK has no class of the renamed model.'
! defines Debug "$types/CounterViewModel;" || fail "The APK still has the old model's class."
[[ ! -e $previews/CounterViewModelPreviews.kt && -f $previews/TallyViewModelPreviews.kt ]] ||
    fail 'The rename did not replace CounterViewModelPreviews.kt with TallyViewModelPreviews.kt.'
defines Debug "$types/TallyViewModelPreviews;" || fail 'The APK has no class of the renamed preview catalog.'
sync_sources

step '5. A generation error' generation
log=$copy/logs/generation-before.log
build Debug || fail 'The build after undoing the rename failed.'
log=$copy/logs/generation.log
cp "$(work Debug)/module.aar" "$copy/module-before.aar"
rm -f "$(work Debug)/gradle.log"
# A generated folder that holds the module's own generated folder, which the generator refuses, OAHU204.
if build Debug -p:OahuKotlinGeneratedFolder=Screens/src/main/kotlin; then
    fail 'The build into a folder the generator refuses succeeded.'
fi
LC_ALL=C grep -m 1 -F 'error OAHU204:' "$log" || fail "The build gave no OAHU204, the generator's refusal of the folder."
LC_ALL=C grep -m 1 -F 'error OAHU215:' "$log" || fail 'The build gave no OAHU215, which stops the build after a generation error.'
! ran_gradle || fail 'The build ran Gradle after a generation error.'
[[ ! -e $(work Debug)/gradle.log ]] || fail 'Gradle wrote a log after a generation error.'
cmp -s "$copy/module-before.aar" "$(work Debug)/module.aar" || fail "The generation error changed the module's AAR."

step '6. A Kotlin error' kotlin
printf '\nval notANumber: Int = "text"\n' >> "$screen"
line=$(wc -l < "$screen" | tr -d ' ')
if build Debug; then
    fail 'The build with a Kotlin error succeeded.'
fi
# The file's path is text, not a pattern: the copy's folder may hold what a pattern reads, as $.
LC_ALL=C grep -F "$screen($line," "$log" | LC_ALL=C grep -E '\([0-9]+,[0-9]+\): error : ' || fail 'The Kotlin error is not an error at its file, line and column.'
LC_ALL=C grep -m 1 -F 'error OAHU228: Gradle could not build the module :Screens' "$log" || fail 'The build gave no error that names the log.'
sync_sources

step '7. A Release build' release
build Release || fail 'The Release build failed.'
LC_ALL=C grep -qF 'GradleModuleApp: Gradle builds :Screens, release,' "$log" || fail 'The Release build did not build the release variant.'
read_classes Release
defines Release "$types/CounterViewModelScreenKt;" || fail "The Release APK has no class of the module's screen."
! defines Release "$types/CounterViewModelPreviews;" || fail 'The Release APK has the class of the preview catalog.'
LC_ALL=C grep -qF 'kotlinpreviews: 0 written, 0 deleted, 1 unchanged in ' "$log" || fail 'The Release build rewrote the catalog the Debug build wrote.'

step '8. A module that compiles no Kotlin' no-kotlin
# The Android Gradle plugin 9 without its built-in Kotlin, and the module's script without its kotlin block, which
# only a Kotlin plugin gives it.
printf '\nandroid.builtInKotlin=false\n' >> "$app/gradle.properties"
python3 - "$app/Screens/build.gradle.kts" <<'PY'
import re, sys
text = open(sys.argv[1], encoding="utf-8").read()
text, count = re.subn(r"\nkotlin \{.*?\n\}\n", "\n", text, flags=re.S)
assert count == 1
open(sys.argv[1], "w", encoding="utf-8").write(text)
PY
if build Debug; then
    fail 'The build of a module that compiles no Kotlin succeeded.'
fi
LC_ALL=C grep -m 1 -F 'error : The module :Screens compiles no Kotlin, so its AAR would hold none of the generated models.' "$log" ||
    fail "The build gave no error that the module compiles no Kotlin."
sync_sources

step '9. A module with product flavors' flavors
# Two flavors, so that every variant of the module is a flavor's, as freeDebug, and none is debug.
python3 - "$app/Screens/build.gradle.kts" <<'PY'
import sys
text = open(sys.argv[1], encoding="utf-8").read()
features = "    buildFeatures { compose = true }\n"
assert text.count(features) == 1
flavors = '    flavorDimensions += "tier"\n    productFlavors {\n        create("free") { dimension = "tier" }\n        create("paid") { dimension = "tier" }\n    }\n'
open(sys.argv[1], "w", encoding="utf-8").write(text.replace(features, flavors + features))
PY
if build Debug; then
    fail 'The build of a module with product flavors succeeded.'
fi
LC_ALL=C grep -m 1 -F 'error : The module :Screens has no debug variant to build for the app; its variants: freeDebug, freeRelease, paidDebug, paidRelease.' "$log" ||
    fail "The build gave no error that the module has no debug variant, with the variants it has."
sync_sources

step '10. Clean, then a build' clean
log=$copy/logs/clean-only.log
(cd "$copy" && dotnet clean "$app" -c Debug -r android-x64 "-p:OahuPackageVersion=$version" \
    "-p:RestorePackagesPath=$copy/packages" ${java[@]+"${java[@]}"} -v:n) > "$log" 2>&1 || fail 'Clean failed.'
[[ ! -e $(work Debug) ]] || fail 'Clean left the Gradle work folder.'
log=$copy/logs/clean.log
build Debug || fail 'The build after Clean failed.'
ran_gradle || fail 'The build after Clean ran no Gradle.'
read_classes Debug
defines Debug "$types/CounterViewModelScreenKt;" || fail "The APK after Clean has no class of the module's screen."
echo "check-build.sh: every step passed. The app is $(apk Debug)."
