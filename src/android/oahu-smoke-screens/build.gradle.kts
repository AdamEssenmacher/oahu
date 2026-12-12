// Hand-written screen providers for the .NET smoke app's test contracts, in the package and with the names the Android
// host looks up. Not shipped: the smoke app packages this module's AAR with the libraries it runs on.
plugins {
    alias(libs.plugins.android.library)
    alias(libs.plugins.kotlin.compose)
}

// A .NET build names a directory that only its own Gradle command writes. This project builds in a folder of it named
// after the project, beside the runtime's output, so another Gradle run cannot replace what that build takes.
providers.gradleProperty("oahuBuildDirectory").orNull?.let { layout.buildDirectory.set(file(it).resolve(project.name)) }

android {
    namespace = "com.adamessenmacher.oahu.smokescreens"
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
        optIn.add("com.adamessenmacher.oahu.runtime.OahuGeneratedApi")
    }
}

dependencies {
    implementation(project(":oahu-compose"))
    // For the mount placement. The Compose library runs on these already, so nothing more is packaged.
    implementation(libs.compose.ui)
    implementation(libs.lifecycle.runtime)
    implementation(libs.savedstate.compose)
}

// What the smoke app has already, from AdamE.Oahu.Android: the Kotlin runtime JAR, and these modules, from the NuGet
// packages it references. Packaging a second copy would define their classes twice.
val providedByDotNet = setOf(
    "org.jetbrains:annotations",
    "org.jetbrains.kotlin:kotlin-stdlib",
    "org.jetbrains.kotlinx:kotlinx-coroutines-core",
    "org.jetbrains.kotlinx:kotlinx-coroutines-core-jvm",
)

// The smoke app's Android libraries: this module's AAR, the Compose library's, and every other library they run on.
tasks.register<Sync>("dotnetSmokeLibraries") {
    val external = configurations.named("releaseRuntimeClasspath").map { classpath ->
        classpath.incoming.artifactView {
            componentFilter { id -> id is ModuleComponentIdentifier && "${id.group}:${id.module}" !in providedByDotNet }
        }.files
    }
    from(tasks.named("bundleReleaseAar"))
    from(project(":oahu-compose").tasks.named("bundleReleaseAar"))
    from(external)
    into(layout.buildDirectory.dir("dotnet-smoke-libraries"))
}
