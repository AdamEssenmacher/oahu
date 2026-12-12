plugins {
    alias(libs.plugins.android.library)
    alias(libs.plugins.kotlin.compose)
}

// Online, Robolectric fetches the Android framework jar for each SDK a test runs on from Maven Central itself, outside
// Gradle's repositories, cache and dependency verification. Gradle resolves them instead, one configuration per SDK
// because they are versions of one module, and the tests run Robolectric offline from a copy in the build directory.
val robolectricSdks = mapOf(28 to libs.robolectric.android.all.sdk28, 36 to libs.robolectric.android.all.sdk36)
    .map { (sdk, jar) ->
        configurations.create("robolectricAndroidAll$sdk") {
            isCanBeConsumed = false
            isTransitive = false
            dependencies.addLater(jar)
        }
    }
val robolectricAndroidAll = tasks.register<Sync>("robolectricAndroidAll") {
    description = "Copies Robolectric's Android framework jars to the directory its offline mode reads."
    from(robolectricSdks)
    into(layout.buildDirectory.dir("robolectric/android-all"))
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
        unitTests.all { test ->
            test.jvmArgs("--add-exports=java.base/jdk.internal.access=ALL-UNNAMED")
            // Robolectric reads its Android framework jars from the synced directory and never downloads them.
            test.inputs.files(robolectricAndroidAll).withPropertyName("robolectricAndroidAll")
                .withNormalizer(ClasspathNormalizer::class.java)
            test.systemProperty("robolectric.offline", "true")
            val directory = robolectricAndroidAll.map { it.destinationDir.absolutePath }
            test.jvmArgumentProviders.add(
                CommandLineArgumentProvider { listOf("-Drobolectric.dependency.dir=${directory.get()}") }
            )
        }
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
