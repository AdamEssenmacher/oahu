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
include(":Screens")
