#!/usr/bin/env bash
set -euo pipefail

# Builds throwaway Android apps that reference only AdamE.Oahu.Android and add a screens AAR with a POM, as an app with
# its own Gradle module does, and checks the SDK's Java dependency check on that POM. The first case builds its app
# whole; every other build runs to the check alone, and the errors of missing and newer show that it gets there:
# - brought: the POM names the package's Kotlin modules and libraries it brings, at the versions it brings and one
#   older, and the whole app builds with no other reference;
# - missing: the POM also names a library the package does not bring, which is the check's error for that library;
# - newer: the POM names a library the package brings at a newer version, which is the check's error too;
# - central: the app uses central package management and references a package the package brings itself, which the
#   check reads from that reference, and the check passes;
# - override: so too with the reference's VersionOverride, and a PackageVersion of a version that does not exist;
# - named: another AAR's JavaArtifact names a library the package brings, which is left to the app;
# - ignored: the app's own AndroidIgnoredJavaDependency items name a library no package brings and a newer version of
#   one the package brings, which is left to the app too, and the check passes with a POM that asks for both;
# - maven: an AndroidMavenLibrary names a library the package brings, which is left to the app too. A whole
#   build would refuse the library's classes, as they are the package's too. The SDK takes the library's jar from
#   Gradle's cache when Gradle has it, and downloads it only otherwise.
# PACKAGES is a folder with the AdamE.Oahu.Android and AdamE.Oahu packages of one version. Needs the Android workload
# and Python 3; packages the folder does not hold come from nuget.org. The JDK is the one JavaSdkDirectory, an
# environment variable MSBuild reads as a property, or the SDK finds.
usage='Usage: check-java-dependencies.sh PACKAGES'
if (( $# != 1 )) || [[ ! -d $1 ]]; then
    echo "$usage" >&2
    exit 2
fi
packages=$(cd "$1" && pwd)
shopt -s nullglob
android=("$packages"/AdamE.Oahu.Android.*.nupkg)
shopt -u nullglob
if (( ${#android[@]} != 1 )); then
    echo "$packages must hold one AdamE.Oahu.Android package." >&2
    exit 2
fi
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

# The package's version, the libraries its props list and the version its nuspec gives Compose UI.
python3 - "${android[0]}" "$work" <<'PY'
import re, sys, zipfile
from xml.etree import ElementTree
package, work = sys.argv[1], sys.argv[2]
with zipfile.ZipFile(package) as archive:
    props = archive.read("buildTransitive/AdamE.Oahu.Android.props").decode()
    (nuspec,) = [name for name in archive.namelist() if "/" not in name and name.endswith(".nuspec")]
    spec = ElementTree.fromstring(archive.read(nuspec))
version = re.search(r"<OahuAndroidVersion>([^<]*)</OahuAndroidVersion>", props).group(1)
libraries = dict(re.findall(r'<_OahuAndroidJavaDependency Include="([^"]+):([^":]+)"', props))
if not libraries:
    sys.exit(f"{package}'s props list no Java libraries.")
ui = [d.get("version") for d in spec.iter() if d.tag.endswith("dependency") and d.get("id") == "Xamarin.AndroidX.Compose.UI"]
with open(f"{work}/facts.sh", "w") as facts:
    facts.write(f"version='{version}'\nui_package='{ui[0]}'\n")
    for name in ("androidx.compose.ui:ui", "androidx.compose.ui:ui-graphics", "androidx.compose.runtime:runtime",
                 "androidx.lifecycle:lifecycle-runtime", "androidx.savedstate:savedstate-compose",
                 "org.jetbrains.kotlin:kotlin-stdlib", "org.jetbrains.kotlinx:kotlinx-coroutines-core"):
        facts.write(f"brought_{re.sub('[^a-z]', '_', name.split(':')[1])}='{name}:{libraries[name]}'\n")
PY
# shellcheck source=/dev/null
source "$work/facts.sh"
echo "AdamE.Oahu.Android $version brings $brought_ui, $brought_kotlin_stdlib and the others."

# A newer version of Compose UI than the package brings: its minor version and one.
ui_version=${brought_ui##*:}
newer_ui="androidx.compose.ui:ui:${ui_version%%.*}.$(( $(cut -d. -f2 <<< "$ui_version") + 1 )).0"

cat > "$work/NuGet.config" <<XML
<configuration>
  <packageSources>
    <clear />
    <add key="oahu" value="$packages" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
</configuration>
XML
# The packages restore into the work folder, so that a package of this version from an earlier run is not reused.
export NUGET_PACKAGES="$work/nuget"

# An app with the screens AAR and a POM that depends on oahu-compose and on each library given.
app() {
    local name=$1 references=$2
    shift 2
    mkdir -p "$work/$name"
    {
        echo '<project xmlns="http://maven.apache.org/POM/4.0.0"><modelVersion>4.0.0</modelVersion>'
        echo '<groupId>com.example</groupId><artifactId>screens</artifactId><version>1.0</version><dependencies>'
        for library in "com.adamessenmacher.oahu:oahu-compose:$version" "com.adamessenmacher.oahu:oahu-runtime:$version" "$@"; do
            IFS=: read -r group artifact library_version <<< "$library"
            echo "<dependency><groupId>$group</groupId><artifactId>$artifact</artifactId><version>$library_version</version><scope>runtime</scope></dependency>"
        done
        echo '</dependencies></project>'
    } > "$work/$name/screens.pom"
    python3 - "$work/$name/screens.aar" <<'PY'
import io, sys, zipfile
classes = io.BytesIO()
with zipfile.ZipFile(classes, "w") as jar:
    jar.writestr("META-INF/MANIFEST.MF", "Manifest-Version: 1.0\n")
with zipfile.ZipFile(sys.argv[1], "w") as aar:
    aar.writestr("AndroidManifest.xml", '<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="com.example.screens" />')
    aar.writestr("classes.jar", classes.getvalue())
PY
    cat > "$work/$name/App.csproj" <<XML
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0-android</TargetFramework>
    <OutputType>Exe</OutputType>
    <SupportedOSPlatformVersion>28</SupportedOSPlatformVersion>
    <ApplicationId>com.example.app</ApplicationId>
  </PropertyGroup>
  <ItemGroup>
    $references
    <AndroidLibrary Include="screens.aar" Bind="false" JavaArtifact="com.example:screens:1.0" Manifest="screens.pom" />
  </ItemGroup>
</Project>
XML
    echo 'internal static class Program { private static void Main() { } }' > "$work/$name/Program.cs"
}

status=0
fail() {
    echo "::error::$1"
    status=1
}

# Builds an app, and checks that it built or failed with exactly the errors given, one line each: every error of the
# build, its file and project left out, so that an error not expected fails the check too. The build runs to the Java
# dependency check alone, unless WHOLE_APP is set.
check_targets='AndroidPrepareForBuild;_CategorizeAndroidLibraries'
build() {
    local name=$1 passed='passed the check'
    [[ -z ${WHOLE_APP:-} ]] || passed=built
    shift
    local log="$work/$name/build.log" expected actual check_only=()
    [[ -n ${WHOLE_APP:-} ]] || check_only=("-t:$check_targets")
    if dotnet build "$work/$name/App.csproj" -nologo -clp:NoSummary ${check_only[@]+"${check_only[@]}"} > "$log" 2>&1; then
        actual=
    else
        actual=$(sed -nE 's/^.*[: ]error ([A-Za-z]*[0-9]*) ?: (.*)$/error \1: \2/p' "$log" | sed -E 's/ \[[^]]*\]$//; s/ *$//' | sort -u)
        [[ -n $actual ]] || actual="failed: $(tail -5 "$log")"
    fi
    expected=$(printf '%s\n' "$@" | sed '/^$/d' | sort -u)
    if [[ $actual == "$expected" ]]; then
        echo "$name: ${expected:-$passed}"
    else
        cat "$log"
        fail "$name: expected ${expected:-a build}, got ${actual:-a build}."
    fi
}

direct="<PackageReference Include=\"AdamE.Oahu.Android\" Version=\"$version\" />"
app brought "$direct" "$brought_ui" "$brought_ui_graphics" "$brought_runtime" "$brought_lifecycle_runtime" \
    "$brought_savedstate_compose" "$brought_kotlinx_coroutines_core" "org.jetbrains.kotlin:kotlin-stdlib:1.9.0"
WHOLE_APP=1 build brought

# A library that no package brings, so a package added to the binding does not change this case.
app missing "$direct" "$brought_ui" "com.example:widgets:1.0"
build missing "error XA4241: Java dependency 'com.example:widgets:1.0' is not satisfied."

app newer "$direct" "$newer_ui" "$brought_runtime"
# The error names the package that brings the library from a list the SDK downloads into its Maven cache when it has
# none of today, and without the list it is XA4241 with no package named. So the case's cache holds a list of today
# with that one entry, and the SDK asks for nothing; it reads the list of another day too when a download fails.
mkdir -p "$work/newer/cache"
echo "{\"packages\": [{\"javaId\": \"${newer_ui%:*}\", \"nugetId\": \"Xamarin.AndroidX.Compose.UI\"}]}" \
    > "$work/newer/cache/microsoft-packages-$(date +%Y%m%d).json"
MavenCacheDirectory="$work/newer/cache" build newer "error XA4242: Java dependency '$newer_ui' is not satisfied. Microsoft maintains the NuGet package 'Xamarin.AndroidX.Compose.UI' that could fulfill this dependency."

app central '<PackageReference Include="AdamE.Oahu.Android" /><PackageReference Include="Xamarin.AndroidX.Compose.UI" />' \
    "$brought_ui" "$brought_kotlin_stdlib"
cat > "$work/central/Directory.Packages.props" <<XML
<Project>
  <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
  <ItemGroup>
    <PackageVersion Include="AdamE.Oahu.Android" Version="$version" />
    <PackageVersion Include="Xamarin.AndroidX.Compose.UI" Version="$ui_package" />
  </ItemGroup>
</Project>
XML
build central

# The reference's VersionOverride is its version: a check that took the PackageVersion's would look up a version the
# restore never read.
app override '<PackageReference Include="AdamE.Oahu.Android" /><PackageReference Include="Xamarin.AndroidX.Compose.UI" VersionOverride="'"$ui_package"'" />' \
    "$brought_ui" "$brought_kotlin_stdlib"
cat > "$work/override/Directory.Packages.props" <<XML
<Project>
  <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
  <ItemGroup>
    <PackageVersion Include="AdamE.Oahu.Android" Version="$version" />
    <PackageVersion Include="Xamarin.AndroidX.Compose.UI" Version="0.0.1" />
  </ItemGroup>
</Project>
XML
build override

# An AAR of no classes, as the library's classes are the package's too.
app named "$direct<AndroidLibrary Include=\"coroutines.aar\" Bind=\"false\" JavaArtifact=\"$brought_kotlinx_coroutines_core\" />" \
    "$brought_ui" "$brought_kotlinx_coroutines_core"
cp "$work/named/screens.aar" "$work/named/coroutines.aar"
build named

# The items are as the SDK reads them, a group, artifact and version with no metadata. The library the package brings
# is at a newer version, so only the app's item satisfies the POM, and the check fails when the package tells it of
# the library too.
app ignored "$direct<AndroidIgnoredJavaDependency Include=\"com.example:widgets:1.0\" /><AndroidIgnoredJavaDependency Include=\"$newer_ui\" />" \
    "com.example:widgets:1.0" "$newer_ui" "$brought_runtime"
build ignored

stdlib=${brought_kotlin_stdlib%:*} stdlib_version=${brought_kotlin_stdlib##*:}
app maven "$direct<AndroidMavenLibrary Include=\"$stdlib\" Version=\"$stdlib_version\" Bind=\"false\" Pack=\"false\" VerifyDependencies=\"false\" />" \
    "$brought_ui" "$brought_kotlin_stdlib"
# The SDK downloads the library's jar from Maven Central into its Maven cache, and asks for nothing when the jar is
# there. Central refuses at times, so the case's cache is a folder of its own, given the jar that Gradle resolved and
# verified for the binding's build, as on CI. Without that jar the SDK downloads it.
stdlib_path="${stdlib/://}/$stdlib_version"
stdlib_jars=("${GRADLE_USER_HOME:-$HOME/.gradle}/caches/modules-2/files-2.1/$stdlib_path"/*/"${stdlib#*:}-$stdlib_version.jar")
if [[ -f ${stdlib_jars[0]} ]]; then
    mkdir -p "$work/maven/cache/central/$stdlib_path"
    cp "${stdlib_jars[0]}" "$work/maven/cache/central/$stdlib_path/"
    echo "maven: the jar from Gradle's cache, ${stdlib_jars[0]}"
fi
MavenCacheDirectory="$work/maven/cache" build maven

exit $status
