// Maven Central rate-limits the shared addresses of CI runners and answers 429 Too Many Requests, so every repository
// block in this build asks Google's copy of Maven Central first. Maven Central stays after it for anything the copy
// lacks or has not copied yet. The runtime's own block in oahu-runtime/build.gradle.kts does the same.
pluginManagement {
    repositories {
        google {
            content {
                includeGroupByRegex("com\\.android.*")
                includeGroupByRegex("com\\.google.*")
                includeGroupByRegex("androidx.*")
            }
        }
        maven("https://maven-central.storage-download.googleapis.com/maven2/") { name = "MavenCentralMirror" }
        mavenCentral()
        gradlePluginPortal()
    }
}

// The Compose library resolves from these. The Kotlin runtime declares its own repositories, which take precedence.
dependencyResolutionManagement {
    repositories {
        google()
        maven("https://maven-central.storage-download.googleapis.com/maven2/") { name = "MavenCentralMirror" }
        mavenCentral()
    }
    // Not the default gradle/libs.versions.toml: the CI Gradle cache key hashes the files whose names contain ".gradle",
    // but version catalogs only at gradle/*.versions.toml from the repository root. With this name a version change
    // in the catalog also changes the key.
    versionCatalogs {
        create("libs") { from(files("gradle/libs.gradle.versions.toml")) }
    }
}

rootProject.name = "oahu-android"

include(":oahu-runtime")
include(":oahu-compose")
include(":oahu-smoke-screens")
include(":oahu-emitter-vectors")
// The Kotlin emitter's output at its longest accepted names is never checked in: the module is part of the build only
// when -PoahuLongestNames names the folder a test of the build tool wrote it to, so that a build of every project needs
// no .NET. oahu-emitter-longest/build.gradle.kts says how.
if (providers.gradleProperty("oahuLongestNames").isPresent) {
    include(":oahu-emitter-longest")
}
