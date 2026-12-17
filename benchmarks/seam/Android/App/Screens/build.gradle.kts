// The benchmark's screen and driver, over the model the .NET build generates into src/main/kotlin/generated.
plugins {
    alias(libs.plugins.android.library)
    alias(libs.plugins.kotlin.compose)
}

android {
    namespace = "com.example.seambench"
    compileSdk = 37

    defaultConfig {
        minSdk = 28
    }
    buildFeatures { compose = true }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
}

kotlin {
    compilerOptions {
        jvmTarget.set(org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17)
        allWarningsAsErrors.set(true)
    }
}

// The libraries at the versions AdamE.Oahu.Android's NuGet dependencies bring, as tests/android's Gradle module app
// takes them. The peered side's classes are compiled against only: the app has them from its binding project.
dependencies {
    compileOnly(project(":Peered"))
    implementation(oahu.compose)
    implementation(libs.compose.ui)
    implementation(libs.compose.foundation)
    implementation(libs.lifecycle.runtime)
    implementation(libs.savedstate.compose)
}
