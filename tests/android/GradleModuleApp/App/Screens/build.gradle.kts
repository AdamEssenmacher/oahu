// The app's screens, over the models the .NET build generates into src/main/kotlin/generated.
plugins {
    alias(libs.plugins.android.library)
    alias(libs.plugins.kotlin.compose)
}

android {
    namespace = "com.adamessenmacher.oahu.gradlemoduleapp"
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

// The libraries at the versions AdamE.Oahu.Android's NuGet dependencies bring, as src/android's smoke screens take them:
// the Compose library's own dependencies name older Lifecycle and SavedState releases.
dependencies {
    implementation(oahu.compose)
    implementation(libs.compose.ui)
    implementation(libs.lifecycle.runtime)
    implementation(libs.savedstate.compose)
}
