pluginManagement {
    repositories {
        google {
            content {
                includeGroupByRegex("com\\.android.*")
                includeGroupByRegex("com\\.google.*")
                includeGroupByRegex("androidx.*")
            }
        }
        mavenCentral()
        gradlePluginPortal()
    }
}

// The Compose library resolves from these. The Kotlin runtime declares its own repositories, which take precedence.
dependencyResolutionManagement {
    repositories {
        google()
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
