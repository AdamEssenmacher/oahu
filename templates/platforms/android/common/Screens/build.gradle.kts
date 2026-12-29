plugins {
    alias(libs.plugins.android.library)
    alias(libs.plugins.kotlin.compose)
}

android {
    namespace = "com.example.app__APPID__"
    compileSdk = 37

    defaultConfig {
        minSdk = 28
    }
    buildFeatures { compose = true }
    // The C# fixture is optional and its generated catalog is removed when previews are disabled.
    if (!fileTree("src/debug/kotlin/generated").matching { include("**/*Previews.kt") }.isEmpty) {
        sourceSets.named("debug") { kotlin.directories.add("src/preview/kotlin") }
    }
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

dependencies {
    implementation(oahu.compose)
    implementation(libs.compose.ui)
    implementation(libs.compose.foundation)
    implementation(libs.material3)
    implementation(libs.activity.compose)
    implementation(libs.lifecycle.runtime)
    implementation(libs.savedstate.compose)

    // Only Android Studio needs the preview renderer. Keep it out of the .NET app's AAR dependencies.
    debugCompileOnly(libs.compose.tooling.preview)
    if (!providers.environmentVariable("OAHU_GRADLE_ROOT").isPresent) {
        debugRuntimeOnly(libs.compose.tooling)
    }
}
