#!/usr/bin/env bash
# Mutate only an isolated copy. The paths deliberately contain spaces.
set -euo pipefail
cd -P "$(dirname "$0")/../.."
ulimit -c 0

work=$(mktemp -d "${TMPDIR:-/tmp}/oahu gtk.XXXXXXXX")
trap 'rm -rf -- "$work"' EXIT
tar --exclude=bin --exclude=obj -cf - \
    Directory.Build.props Directory.Packages.props NuGet.config global.json icon.png README.md \
    src/analyzers src/build src/core src/hosts src/gtk src/testing/AdamE.Oahu.Testing \
    tests/gtk/RepositoryApp.targets tests/gtk/Alerts tests/gtk/Alerts.Shared tests/gtk/Alerts.Previews \
    samples/ReferenceApp/Contracts/Controls.cs samples/ReferenceApp/Shared/Examples/Controls.cs \
    samples/ReferenceApp/Previews/AlertPreviews.cs | tar -C "$work" -xf -
cd "$work"

app=tests/gtk/Alerts
obj=$app/obj/Debug/net11.0
build=$obj/gtk/build
live=$build/liboahu-gtk.so
preview=$build/oahu-gtk-preview
model=$obj/gtk/generated/ControlsViewModel.vala
catalog=$obj/gtk/generated/previews/ControlsViewModelPreviews.vala
capture=$obj/oahu/previews/Alerts.Previews.json
fixture=samples/ReferenceApp/Previews/AlertPreviews.cs
debug=$app/bin/Debug/net11.0
payload='E1dlZWtseSDCtyA3NSUgwrcgM3g='

stamp() { stat -c '%n %y %s' "$@"; }
rebuild() { dotnet build "$app" --no-restore -c Debug "$@"; }
fail() { echo "GTK build check failed ($*)" >&2; exit 1; }
check_output() {
    local folder=$1
    [[ -f $folder/liboahu-gtk.so ]] || fail "missing GTK library"
    if find "$folder" \( -iname '*preview*' -o -name 'AdamE.Oahu.Testing*' \) -print | grep .; then
        fail "preview files in $folder"
    fi
    if grep -aFq "$payload" "$folder/liboahu-gtk.so"; then
        fail "fixture compiled into the app"
    fi
    timeout 30 env G_DEBUG=fatal-warnings "$folder/Alerts" --check
}

dotnet build "$app" -c Debug
check_output "$debug"
cmp "$live" "$debug/liboahu-gtk.so"
dotnet msbuild "$app/Alerts.csproj" -t:OahuCheckNative -v:minimal
grep -aFq "$payload" "$preview" || fail "missing fixture"
"$preview" --list | grep -Fx $'ControlsViewModel.WeeklyAlerts\tWeeklyAlerts'
mkdir standalone
cp "$preview" standalone/
(
    cd standalone
    timeout 30 env -u DOTNET_ROOT -u LD_LIBRARY_PATH G_DEBUG=fatal-warnings PATH=/nonexistent ./oahu-gtk-preview --check
)
before=$(stamp "$capture" "$model" "$catalog" "$live" "$preview" "$debug/liboahu-gtk.so" "$build/build.ninja")
rebuild
[[ $(stamp "$capture" "$model" "$catalog" "$live" "$preview" "$debug/liboahu-gtk.so" "$build/build.ninja") == "$before" ]] ||
    fail "unchanged Debug build rewrote outputs"
echo "PASS clean and unchanged Debug builds"

before=$(stamp "$model" "$live")
sed -i 's/\[OahuPreview\]/[OahuPreview(Title = "Café ☕")]/' "$fixture"
rebuild
"$preview" --list | grep -Fx $'ControlsViewModel.WeeklyAlerts\tCafé ☕'
[[ $(stamp "$model" "$live") == "$before" ]] || fail "fixture changed the live library"

before=$(stamp "$capture" "$model" "$catalog")
library=$(stamp "$live")
viewer=$(stamp "$preview")
sed -i 's/default_width: 424/default_width: 440/' "$app/window.vala"
rebuild
[[ $(stamp "$capture" "$model" "$catalog") == "$before" ]] || fail "Vala edit changed generated files"
[[ $(stamp "$live") != "$library" && $(stamp "$preview") != "$viewer" ]] || fail "Vala edit was missed"
cmp "$live" "$debug/liboahu-gtk.so"

library=$(stamp "$live")
sed -i 's/LowerLimit/ReduceLimit/g' samples/ReferenceApp/{Contracts,Shared/Examples}/Controls.cs
rebuild
grep -Fq 'void reduce_limit' "$model"
[[ $(stamp "$live") != "$library" ]] || fail "contract change did not recompile the model"
timeout 30 "$preview" --check
echo "PASS fixture, Vala and contract changes"

# A type rename must change Meson's list of inputs as well as the sources.
sed -i 's/Delivery/Schedule/g' samples/ReferenceApp/{Contracts,Shared/Examples}/Controls.cs "$fixture" "$app/window.vala"
rebuild
[[ ! -e $obj/gtk/generated/Delivery.vala && -e $obj/gtk/generated/Schedule.vala ]] || fail "stale generated type"
check_output "$debug"
timeout 30 "$preview" --check
echo "PASS added and removed Vala sources"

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
rebuild -p:OahuGtkBuildDirectory="$custom"
timeout 30 "$custom/oahu-gtk-preview" --check
rebuild -p:OahuGtkBuildDirectory="$custom" -p:OahuPreviews=false
[[ ! -e $custom/oahu-gtk-preview ]] || fail "stale preview in custom build directory"
echo "PASS preview cleanup outside obj"

publish() { dotnet publish "$app" -c Release -o "$work/published" "$@"; }
publish
check_output published
release=$(find "$app/obj/Release" -path '*/gtk/build/liboahu-gtk.so' -print -quit)
cmp "$release" published/liboahu-gtk.so
[[ ! -e $(dirname "$release")/oahu-gtk-preview ]] || fail "preview built for Release"
before=$(stamp "$release" published/liboahu-gtk.so)
publish --no-restore
[[ $(stamp "$release" published/liboahu-gtk.so) == "$before" ]] || fail "unchanged publish rewrote the library"
echo "PASS clean and unchanged Native AOT publishes"
