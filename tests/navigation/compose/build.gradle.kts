plugins {
    id("com.android.application") version libs.versions.agp
    alias(libs.plugins.android.library) apply false
    alias(libs.plugins.kotlin.jvm) apply false
    alias(libs.plugins.kotlin.compose)
}

android {
    namespace = "probe"
    compileSdk = 37
    defaultConfig {
        applicationId = "com.adamessenmacher.oahu.navigation.probe"
        minSdk = 28
        targetSdk = 37
    }
    buildFeatures { compose = true }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
}

val navigationVersion = providers.gradleProperty("navigationVersion").orElse("1.2.1")

dependencies {
    implementation(project(":oahu-compose"))
    implementation(libs.compose.foundation)
    implementation("androidx.activity:activity-compose:1.13.0")
    implementation("androidx.navigation3:navigation3-ui:${navigationVersion.get()}")
}

// Keep this experiment's outputs out of the shipping Android build.
subprojects {
    layout.buildDirectory.set(rootProject.layout.buildDirectory.dir("probe-modules/$name"))
}
