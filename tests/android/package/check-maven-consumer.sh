#!/usr/bin/env bash
set -euo pipefail

# Resolves com.adamessenmacher.oahu:oahu-compose from a package's maven folder in a throwaway Android library build,
# as an app's Gradle module will: the group comes only from that folder, through exclusiveContent, and everything else
# from Google and Maven Central. Passes when both Oahu modules resolve at the package's version to the folder's own
# files, which Gradle reads in place from a file repository.
usage='Usage: check-maven-consumer.sh PACKAGE.nupkg'
if (( $# != 1 )) || [[ ! -f $1 ]]; then
    echo "$usage" >&2
    exit 2
fi
repository_root=$(cd "$(dirname "$0")/../../.." && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkdir "$work/package"
unzip -q "$1" -d "$work/package"
props="$work/package/buildTransitive/AdamE.Oahu.Android.props"
version=$(sed -n 's:.*<OahuAndroidVersion>\(.*\)</OahuAndroidVersion>.*:\1:p' "$props")
if [[ -z $version ]]; then
    echo "The package's props give no version." >&2
    exit 1
fi
export OAHU_MAVEN="$work/package/maven" OAHU_VERSION="$version"
export OAHU_CATALOG="$repository_root/src/android/gradle/libs.gradle.versions.toml"

mkdir -p "$work/build/consumer"
echo 'android.useAndroidX=true' > "$work/build/gradle.properties"
cat > "$work/build/settings.gradle.kts" <<'KTS'
pluginManagement {
    repositories {
        google()
        maven("https://maven-central.storage-download.googleapis.com/maven2/") { name = "MavenCentralMirror" }
        mavenCentral()
        gradlePluginPortal()
    }
}
dependencyResolutionManagement {
    repositories {
        exclusiveContent {
            forRepository { maven { name = "oahu"; url = uri(System.getenv("OAHU_MAVEN")) } }
            filter { includeGroup("com.adamessenmacher.oahu") }
        }
        google()
        maven("https://maven-central.storage-download.googleapis.com/maven2/") { name = "MavenCentralMirror" }
        mavenCentral()
    }
    versionCatalogs { create("libs") { from(files(System.getenv("OAHU_CATALOG"))) } }
}
include(":consumer")
KTS
cat > "$work/build/build.gradle.kts" <<'KTS'
plugins { alias(libs.plugins.android.library) apply false }
KTS
cat > "$work/build/consumer/build.gradle.kts" <<'KTS'
plugins { alias(libs.plugins.android.library) }
android {
    namespace = "com.example.oahu.consumer"
    compileSdk = 37
    defaultConfig { minSdk = 28 }
}
dependencies { implementation("com.adamessenmacher.oahu:oahu-compose:${System.getenv("OAHU_VERSION")}") }
tasks.register("printOahuArtifacts") {
    val artifacts = configurations.named("releaseRuntimeClasspath").map { it.incoming.artifacts }
    doLast {
        artifacts.get().artifacts.forEach { println("resolved ${it.id.componentIdentifier.displayName} ${it.file}") }
    }
}
KTS

"$repository_root/src/android/gradlew" -p "$work/build" --quiet :consumer:printOahuArtifacts > "$work/resolved.txt"
grep -F 'resolved com.adamessenmacher.oahu:' "$work/resolved.txt" || true
group_path="$OAHU_MAVEN/com/adamessenmacher/oahu"
status=0
for module in oahu-runtime:jar oahu-compose:aar; do
    name=${module%%:*} extension=${module##*:}
    expected="resolved com.adamessenmacher.oahu:$name:$version $group_path/$name/$version/$name-$version.$extension"
    if ! grep -qFx -e "$expected" "$work/resolved.txt"; then
        echo "Gradle did not resolve $name $version from the package's maven folder." >&2
        status=1
    fi
done
(( status == 0 )) && echo "oahu-compose $version and oahu-runtime $version resolve from the package's maven folder."
exit $status
