// Generated types named as the names Windows reserves for devices, built by the Android Gradle plugin as an app's library
// module builds generated code: the Kotlin emitter's output for them, checked in and kept current by a test of the build
// tool (KotlinDeviceNameSourcesTests), and a hand-written object that uses each type through its contract's preview
// model. The module oahu-device-names-load checks that each class reaches the build's class folder and its AAR, and
// loads it from the AAR. Not shipped, and outside the other modules' builds: run only by its own check.
plugins {
    alias(libs.plugins.android.library)
    alias(libs.plugins.kotlin.compose)
}

android {
    namespace = "devices"
    compileSdk = 37

    defaultConfig {
        minSdk = 28
    }
    buildFeatures { compose = true }
    sourceSets.named("main") { kotlin.directories.add("src/oahu-devices/kotlin") }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
}

kotlin {
    explicitApi()
    compilerOptions {
        jvmTarget.set(org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17)
        allWarningsAsErrors.set(true)
    }
}

dependencies {
    api(project(":oahu-runtime"))
    api(libs.compose.runtime)
}
