pluginManagement {
    repositories {
        google()
        mavenCentral()
        gradlePluginPortal()
    }
}
dependencyResolutionManagement {
    repositories {
        google()
        mavenCentral()
    }
    versionCatalogs {
        create("libs") { from(files("../../../src/android/gradle/libs.gradle.versions.toml")) }
    }
}
rootProject.name = "navigation-probe"
include(":oahu-runtime", ":oahu-compose")
project(":oahu-runtime").projectDir = file("../../../src/android/oahu-runtime")
project(":oahu-compose").projectDir = file("../../../src/android/oahu-compose")
