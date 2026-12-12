// Hand-written screen providers for the .NET smoke app's test contracts, in the package and with the names the Android
// host looks up. Not shipped: the smoke app packages this module's AAR, and gets what it runs on from AdamE.Oahu.Android.
plugins {
    alias(libs.plugins.android.library)
    alias(libs.plugins.kotlin.compose)
    `maven-publish`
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
    publishing { singleVariant("release") }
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

// The module's POM, for the .NET build's Java dependency check: every library it names must come from a NuGet package
// the smoke app references, or from AdamE.Oahu.Android. Generated only, never published.
group = "com.adamessenmacher.oahu"
publishing {
    publications {
        create<MavenPublication>("smoke") {
            afterEvaluate { from(components["release"]) }
            artifactId = "oahu-smoke-screens"
            version = providers.gradleProperty("oahuVersion").getOrElse("0.0.0-local")
        }
    }
}

// The smoke app's own Android library and its POM. Everything it runs on, the Compose library included, comes from
// AdamE.Oahu.Android and the NuGet packages, as in an app.
tasks.register<Sync>("dotnetSmokeLibraries") {
    from(tasks.named("bundleReleaseAar"))
    from(tasks.named("generatePomFileForSmokePublication")) { rename { "oahu-smoke-screens.pom" } }
    into(layout.buildDirectory.dir("dotnet-smoke-libraries"))
}
