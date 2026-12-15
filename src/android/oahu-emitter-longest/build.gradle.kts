// The Kotlin emitter's output at the longest names it accepts, compiled as an app's module compiles generated code, to
// loose class files under build/classes, and loaded and used from them. A test of the build tool
// (KotlinLongestNamesFixture) writes the sources, under kotlin, and the class files the emitter predicts for them, in
// class-files.txt, to a folder outside the repository, which -PoahuLongestNames names: a source file of a 200-character
// stem does not check out on Windows without core.longpaths, so the sources are never checked in. Run it as
// tests/conformance/kotlin/longest-names/README.md says. Not shipped.
plugins {
    alias(libs.plugins.kotlin.jvm)
}

java {
    sourceCompatibility = JavaVersion.VERSION_17
    targetCompatibility = JavaVersion.VERSION_17
}

// settings.gradle.kts includes this module only when the property is set.
val longestNames = file(providers.gradleProperty("oahuLongestNames").get())

kotlin {
    explicitApi()
    compilerOptions {
        jvmTarget.set(org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17)
        allWarningsAsErrors.set(true)
    }
    sourceSets.named("main") {
        kotlin.srcDir(longestNames.resolve("kotlin"))
    }
}

dependencies {
    implementation(project(":oahu-runtime"))
    // A generated model's states are Compose snapshot state; on the JVM this resolves Compose's desktop runtime.
    implementation(libs.compose.runtime)

    testImplementation(libs.junit)
}

tasks.processTestResources {
    from(longestNames) { include("class-files.txt") }
}
