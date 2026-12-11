plugins {
    alias(libs.plugins.android.library)
    alias(libs.plugins.kotlin.compose)
}

// A .NET build names a directory that only its own Gradle command writes. This project builds in a folder of it named
// after the project, beside the runtime's output, so another Gradle run cannot replace what that build takes.
providers.gradleProperty("oahuBuildDirectory").orNull?.let { layout.buildDirectory.set(file(it).resolve(project.name)) }

android {
    namespace = "com.adamessenmacher.oahu.compose"
    compileSdk = 37

    defaultConfig {
        minSdk = 28
        consumerProguardFiles("consumer-rules.pro")
    }
    buildFeatures { compose = true }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    testOptions {
        unitTests.isIncludeAndroidResources = true
        unitTests.all { it.jvmArgs("--add-exports=java.base/jdk.internal.access=ALL-UNNAMED") }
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
    implementation(libs.compose.runtime.saveable)
    implementation(libs.compose.ui)
    implementation(libs.lifecycle.runtime)
    implementation(libs.savedstate.compose)
    testImplementation(libs.junit)
    testImplementation(libs.robolectric)
    testImplementation(libs.activity)
    testImplementation(libs.compose.foundation)
    testImplementation(libs.compose.ui.test.junit4)
    testImplementation(libs.compose.ui.test.manifest)
    testRuntimeOnly(libs.espresso.core)
}
