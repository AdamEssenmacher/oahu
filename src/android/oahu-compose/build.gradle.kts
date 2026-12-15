import java.util.Properties

plugins {
    alias(libs.plugins.android.library)
    alias(libs.plugins.kotlin.compose)
    `maven-publish`
}

// A .NET build names a directory that only its own Gradle command writes. This project builds in a folder of it named
// after the project, beside the runtime's output, so another Gradle run cannot replace what that build takes.
providers.gradleProperty("oahuBuildDirectory").orNull?.let { layout.buildDirectory.set(file(it).resolve(project.name)) }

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
    publishing { singleVariant("release") }
    buildFeatures { compose = true }
    // The Kotlin emitter's output for the screens contracts, models and screen providers, checked in and kept current by
    // a test of the build tool (KotlinConformanceSourcesTests). The tests compile it against their own screens, as an
    // app's module does, and drive each provider as the host does.
    sourceSets.named("test") { kotlin.directories.add("src/oahu-screens/kotlin") }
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

// The Android Gradle plugin downloads AAPT2 as one jar per operating system, only the one it runs on. Nothing in a build
// resolves this configuration: writing gradle/verification-metadata.xml does, so the file holds all three jars' hashes
// whichever system writes it. The version is the plugin's own followed by the AAPT2 build its jar names.
val aapt2AllSystems = configurations.create("aapt2AllSystems") {
    isCanBeConsumed = false
    isTransitive = false
}
dependencies {
    val aapt2Build = android.javaClass.classLoader
        .getResourceAsStream("com/android/build/gradle/internal/res/aapt2_version.properties")
        ?.use { Properties().apply { load(it) }.getProperty("aapt2Version") }
        ?: throw GradleException("The Android Gradle plugin no longer names its AAPT2 build where this script reads it.")
    for (system in listOf("linux", "osx", "windows")) {
        aapt2AllSystems("com.android.tools.build:aapt2:${libs.versions.agp.get()}-$aapt2Build:$system")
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
    // OahuColor.toColor() returns its Color, so a screen that calls it names this library's type.
    api(libs.compose.ui.graphics)
    implementation(libs.compose.runtime.saveable)
    implementation(libs.compose.ui)
    implementation(libs.lifecycle.runtime)
    implementation(libs.savedstate.compose)
    // The runtime resumes a call it runs awaited with Dispatchers.Main, which this brings on Android. The runtime itself
    // stays a JVM library with no Android dependency.
    implementation(libs.kotlinx.coroutines.android)
    testImplementation(libs.junit)
    testImplementation(libs.robolectric)
    testImplementation(libs.activity)
    testImplementation(libs.compose.foundation)
    testImplementation(libs.compose.ui.test.junit4)
    testImplementation(libs.compose.ui.test.manifest)
    testRuntimeOnly(libs.espresso.core)
}

// The release AAR as a Maven module beside the runtime's, as oahu-runtime/build.gradle.kts publishes it. Its dependency
// on the runtime project becomes one on com.adamessenmacher.oahu:oahu-runtime at the same version.
group = "com.adamessenmacher.oahu"
publishing {
    publications {
        create<MavenPublication>("oahu") {
            afterEvaluate { from(components["release"]) }
            artifactId = "oahu-compose"
            version = providers.gradleProperty("oahuVersion").getOrElse("0.0.0-local")
        }
    }
    repositories {
        maven {
            name = "oahu"
            url = uri(providers.gradleProperty("oahuBuildDirectory").map { file(it).resolve("maven") }
                .getOrElse(rootProject.layout.buildDirectory.dir("maven").get().asFile))
        }
    }
}
