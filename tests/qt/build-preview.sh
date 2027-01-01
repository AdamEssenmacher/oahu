#!/usr/bin/env bash
# Exercise the normal SDK entry points without touching a developer's sources or caches.
set -euo pipefail
cd -P "$(dirname "$0")/../.."
export QT_QPA_PLATFORM=${QT_QPA_PLATFORM:-offscreen}
export QT_QUICK_BACKEND=${QT_QUICK_BACKEND:-software}
export CMAKE_BUILD_PARALLEL_LEVEL=${CMAKE_BUILD_PARALLEL_LEVEL:-3}

work=$(mktemp -d "${TMPDIR:-/tmp}/oahu qt.XXXXXXXX")
trap 'rm -rf -- "$work"' EXIT
tar --exclude=bin --exclude=obj -cf - \
    Directory.Build.props Directory.Packages.props NuGet.config global.json icon.png README.md \
    src/analyzers src/build src/core src/hosts src/qt src/testing/AdamE.Oahu.Testing \
    tests/qt/RepositoryApp.targets tests/qt/Alerts tests/qt/Alerts.Shared tests/qt/Alerts.Previews \
    samples/ReferenceApp/Contracts/Controls.cs samples/ReferenceApp/Shared/Examples/Controls.cs \
    samples/ReferenceApp/Previews/AlertPreviews.cs | tar -C "$work" -xf -
cd "$work"

app=tests/qt/Alerts
obj=$app/obj/Debug/net11.0
build=$obj/qt/build
live=$build/liboahu-qt.so
preview=$build/oahu-qt-preview
headers=$obj/qt/generated
model=$headers/ControlsViewModel.h
catalog=$headers/ControlsViewModelPreviews.h
capture=$obj/oahu/previews/Alerts.Previews.json
fixture=samples/ReferenceApp/Previews/AlertPreviews.cs
debug=$app/bin/Debug/net11.0

# Include subsecond timestamps to catch unnecessary rewrites of identical output.
stamp() { stat -c '%n %y %s' "$@"; }
rebuild() { dotnet build "$app" --no-restore -c Debug "$@"; }
fail() { echo "Qt build check failed ($*)" >&2; exit 1; }
check_output() {
    local folder=$1
    [[ -f $folder/liboahu-qt.so ]] || fail "missing Qt library"
    if find "$folder" \( -iname '*preview*' -o -name 'AdamE.Oahu.Testing*' \) -print | grep .; then
        fail "preview files in $folder"
    fi
    # The preview's summary is a base64 wire payload in the catalog.
    if grep -aFq 'E1dlZWtseSDCtyA3NSUgwrcgM3g=' "$folder/liboahu-qt.so"; then
        fail "catalog compiled into the app"
    fi
    timeout 30 "$folder/Alerts" --check
}

dotnet build "$app" -c Debug
check_output "$debug"
cmp "$live" "$debug/liboahu-qt.so"
dotnet msbuild "$app/Alerts.csproj" -t:OahuCheckNative -v:minimal
cmake --build "$build" --target all_qmllint 2>&1 | tee lint.log
if grep -iE '^(warning|error):' lint.log; then fail "qmllint"; fi

# Run with just the native executable, the app's Qt library and system Qt.
grep -aFq 'E1dlZWtseSDCtyA3NSUgwrcgM3g=' "$preview" || fail "missing preview payload"
mkdir standalone
cp "$preview" "$live" standalone/
(
    cd standalone
    timeout 30 env -u DOTNET_ROOT -u LD_LIBRARY_PATH PATH=/nonexistent ./oahu-qt-preview --check
)
"$preview" --list | grep -Fx $'ControlsViewModel.WeeklyAlerts\tWeeklyAlerts'
before=$(stamp "$capture" "$model" "$catalog" "$live" "$preview" "$debug/liboahu-qt.so")
rebuild
[[ $(stamp "$capture" "$model" "$catalog" "$live" "$preview" "$debug/liboahu-qt.so") == "$before" ]] ||
    fail "unchanged Debug build rewrote outputs"
echo "PASS clean and unchanged Debug builds"

# Recapture a fixture without recompiling the live QML module.
before=$(stamp "$model" "$live")
sed -i 's/\[OahuPreview\]/[OahuPreview(Title = "Café ☕")]/' "$fixture"
rebuild
"$preview" --list | grep -Fx $'ControlsViewModel.WeeklyAlerts\tCafé ☕'
[[ $(stamp "$model" "$live") == "$before" ]] || fail "fixture changed the live library"

before=$(stamp "$capture" "$model" "$catalog")
library=$(stamp "$live")
sed -i 's/width: 430/width: 450/' "$app/Alerts.qml"
rebuild
[[ $(stamp "$capture" "$model" "$catalog") == "$before" ]] || fail "QML edit changed generated files"
[[ $(stamp "$live") != "$library" ]] || fail "QML edit did not rebuild the library"
cmp "$live" "$debug/liboahu-qt.so"

library=$(stamp "$live")
sed -i 's/LowerLimit/ReduceLimit/g' samples/ReferenceApp/{Contracts,Shared/Examples}/Controls.cs
rebuild
grep -Fq 'void reduceLimit()' "$model" || fail "contract change did not regenerate the model"
[[ $(stamp "$live") != "$library" ]] || fail "contract change did not recompile the model"
timeout 30 "$preview" --check
echo "PASS fixture, QML and contract changes"

rebuild -p:OahuPreviews=false
[[ ! -e $catalog && ! -e $preview ]] || fail "stale preview after disabling captures"
check_output "$debug"
rebuild
timeout 30 "$preview" --check
dotnet clean "$app" -c Debug
[[ ! -e $preview && ! -e $live && ! -e $catalog && ! -e $model ]] || fail "stale outputs after clean"
rebuild
timeout 30 "$preview" --check
echo "PASS previews off, back on, clean and rebuild"

custom="$work/external build"
rebuild -p:OahuQtBuildDirectory="$custom"
timeout 30 "$custom/oahu-qt-preview" --check
rebuild -p:OahuQtBuildDirectory="$custom" -p:OahuPreviews=false
[[ ! -e $custom/oahu-qt-preview ]] || fail "stale preview in custom build directory"
echo "PASS preview cleanup outside obj"

publish() { dotnet publish "$app" -c Release -o "$work/published" "$@"; }
publish
check_output published
release=$(find "$app/obj/Release" -path '*/qt/build/liboahu-qt.so' -print -quit)
cmp "$release" published/liboahu-qt.so
[[ ! -e $(dirname "$release")/oahu-qt-preview ]] || fail "preview built for Release"
before=$(stamp "$release" published/liboahu-qt.so)
publish --no-restore
[[ $(stamp "$release" published/liboahu-qt.so) == "$before" ]] || fail "unchanged publish rewrote the library"
echo "PASS clean and unchanged Native AOT publishes"
