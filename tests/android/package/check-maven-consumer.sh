#!/usr/bin/env bash
set -euo pipefail

# Resolves com.adamessenmacher.oahu:oahu-compose from a package's maven folder in a throwaway Android library build,
# as an app's Gradle module will: the group comes only from that folder, through exclusiveContent, and everything else
# from Google and Maven Central. Passes when both Oahu modules resolve at the package's version to the folder's own
# files, which Gradle reads in place from a file repository, and when a Kotlin source that uses both modules compiles
# against them, so that what the compile classpath downloads is verified too.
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

mkdir -p "$work/build/consumer" "$work/build/gradle"
echo 'android.useAndroidX=true' > "$work/build/gradle.properties"
# The build under src/android may name the Android SDK in its local.properties; the settings script reads it.
export OAHU_LOCAL_PROPERTIES="$repository_root/src/android/local.properties"
# Verify what the build downloads and runs against the repository's own verification metadata, as the build under
# src/android does. The Oahu modules are the files this script checks, from the package's folder alone, and
# check_package.py checks them against the hashes their .module files record: only their group at the package's
# version is trusted without a hash. Gradle writes the trusted-artifacts element only while it holds a rule, and may
# write it self-closing, so the rule goes in that element when it has one, and otherwise in a new one at the end of the
# configuration element.
awk -v rule="<trust group=\"com.adamessenmacher.oahu\" version=\"$version\"/>" '
    function block(indent) {
        print indent "<trusted-artifacts>"
        print indent "   " rule
        print indent "</trusted-artifacts>"
        added = 1
    }
    !added && /<trusted-artifacts>/ { print; match($0, /^ */); print substr($0, 1, RLENGTH) "   " rule; added = 1; next }
    !added && /<trusted-artifacts *\/>/ { match($0, /^ */); block(substr($0, 1, RLENGTH)); next }
    !added && /<\/configuration>/ { match($0, /^ */); block(substr($0, 1, RLENGTH) "   ") }
    { print }
    END { exit !added }' \
    "$repository_root/src/android/gradle/verification-metadata.xml" > "$work/build/gradle/verification-metadata.xml" || {
    echo "The repository's verification metadata has no configuration element." >&2
    exit 1
}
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

// The consumer's compile needs the SDK the build under src/android uses, which its local.properties may name rather
// than ANDROID_HOME. These settings are evaluated before the Android Gradle plugin reads this build's local.properties,
// so they read that file as Java properties, resolve its sdk.dir against src/android as the plugin does, and write
// that one key here, absolute. As there, sdk.dir then comes before ANDROID_HOME. Nothing of the file is printed.
File(System.getenv("OAHU_LOCAL_PROPERTIES")).takeIf { it.isFile }?.let { file ->
    val properties = java.util.Properties().apply { file.reader().use { load(it) } }
    properties.getProperty("sdk.dir")?.let { dir ->
        val sdk = java.util.Properties()
        sdk.setProperty("sdk.dir", file.parentFile.resolve(dir).absoluteFile.normalize().path)
        settingsDir.resolve("local.properties").writer().use { sdk.store(it, null) }
    }
}
KTS
# The plugins of the root of the build under src/android, so that the plugin classpath resolves to the versions its
# verification metadata lists. The Android Gradle plugin alone would resolve the older Kotlin Gradle plugin it depends
# on, which the catalog's Kotlin version replaces there.
cat > "$work/build/build.gradle.kts" <<'KTS'
plugins {
    alias(libs.plugins.android.library) apply false
    alias(libs.plugins.kotlin.jvm) apply false
    alias(libs.plugins.kotlin.compose) apply false
}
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
# The compile classpath holds more than the runtime one, such as the annotation JARs a library compiles against, so the
# consumer compiles a source that uses a type of each module: the runtime's OahuColor, and the Compose library's
# toColor(), whose Color comes from Compose UI graphics.
mkdir -p "$work/build/consumer/src/main/kotlin/com/example/oahu/consumer"
cat > "$work/build/consumer/src/main/kotlin/com/example/oahu/consumer/Use.kt" <<'KT'
package com.example.oahu.consumer

import androidx.compose.ui.graphics.Color
import com.adamessenmacher.oahu.compose.toColor
import com.adamessenmacher.oahu.runtime.OahuColor

fun component(value: OahuColor): Int = value.red

fun color(value: OahuColor): Color = value.toColor()
KT

"$repository_root/src/android/gradlew" -p "$work/build" --quiet :consumer:printOahuArtifacts \
    :consumer:compileReleaseKotlin > "$work/resolved.txt"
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
(( status == 0 )) && echo "oahu-compose $version and oahu-runtime $version resolve from the package's maven folder, and a consumer compiles against them."
exit $status
