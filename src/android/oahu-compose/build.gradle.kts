plugins {
    id("com.android.library") version "9.5.2"
    id("org.jetbrains.kotlin.plugin.compose") version "2.4.0"
}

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
    api("androidx.compose.runtime:runtime:1.11.3")
    implementation("androidx.compose.runtime:runtime-saveable:1.11.3")
    implementation("androidx.compose.ui:ui:1.11.3")
    implementation("androidx.lifecycle:lifecycle-runtime:2.11.0")
    implementation("org.jetbrains.kotlinx:kotlinx-coroutines-android:1.11.0")
    testImplementation("junit:junit:4.13.2")
    testImplementation("org.robolectric:robolectric:4.17")
    testImplementation("androidx.activity:activity:1.13.0")
    testImplementation("androidx.compose.foundation:foundation:1.11.3")
    testImplementation("androidx.compose.ui:ui-test-junit4:1.11.3")
    testImplementation("androidx.compose.ui:ui-test-manifest:1.11.3")
    testRuntimeOnly("androidx.test.espresso:espresso-core:3.7.0")
}
