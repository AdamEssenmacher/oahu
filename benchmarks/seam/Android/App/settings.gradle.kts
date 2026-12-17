// The Android plugin and the Compose compiler plugin, from Google first, as src/android's settings take them.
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

// As docs/architecture.md gives it: the runtime from the Maven repository of AdamE.Oahu.Android, whose folder and
// version the .NET build writes to oahu.local.properties.
val oahu = java.util.Properties().apply { file("oahu.local.properties").reader().use { load(it) } }
dependencyResolutionManagement {
    repositories {
        exclusiveContent {
            forRepository { maven { name = "oahu"; url = uri(oahu.getProperty("oahu.repository")) } }
            filter { includeGroup("com.adamessenmacher.oahu") }
        }
        google()
        mavenCentral()
    }
    versionCatalogs {
        create("oahu") { library("compose", "com.adamessenmacher.oahu", "oahu-compose").version(oahu.getProperty("oahu.version")) }
    }
}
// Peered holds the Java classes of the peered side, which the driver in Screens compiles against.
include(":Screens", ":Peered")
