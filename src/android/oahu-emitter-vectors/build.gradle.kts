// The Kotlin emitter's conformance suite. Two folders hold the emitter's output, each checked in and kept current by a
// test of the build tool (KotlinConformanceSourcesTests): src/oahu/kotlin, for one contract that uses every record,
// union and enum of the wire format's vector file, whose value vectors the tests here run through the generated codecs;
// and src/oahu-names/kotlin, for contracts whose names hide what generated code refers to, which the tests name by full
// names, and a model of every member kind, which the tests drive through the runtime's preview port; and
// src/oahu-nested/kotlin, for models named as a model's nested classes, Preview and Companion; and src/oahu-catalog/kotlin
// with src/oahu-catalog-previews/kotlin, a contract of every value kind and its preview catalog, in the folder of its
// own an app's debug source set compiles, which the tests here build each preview's model from. On the JVM,
// against the runtime as a module that depends on it sees it, and Compose's runtime, whose snapshot state a model
// holds. Not shipped.
plugins {
    alias(libs.plugins.kotlin.jvm)
}

java {
    sourceCompatibility = JavaVersion.VERSION_17
    targetCompatibility = JavaVersion.VERSION_17
}

kotlin {
    // As an app's module compiles generated code: explicit API and warnings as errors, and no module-wide opt-in to
    // the runtime's surface for generated code, which each generated file opts in to itself.
    explicitApi()
    compilerOptions {
        jvmTarget.set(org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17)
        allWarningsAsErrors.set(true)
    }
    sourceSets.named("main") {
        kotlin.srcDir("src/oahu/kotlin")
        kotlin.srcDir("src/oahu-names/kotlin")
        kotlin.srcDir("src/oahu-nested/kotlin")
        kotlin.srcDir("src/oahu-sessions/kotlin")
        kotlin.srcDir("src/oahu-catalog/kotlin")
        kotlin.srcDir("src/oahu-catalog-previews/kotlin")
    }
}

dependencies {
    implementation(project(":oahu-runtime"))
    // A generated model's states are Compose snapshot state; on the JVM this resolves Compose's desktop runtime.
    implementation(libs.compose.runtime)

    testImplementation(libs.junit)
    testImplementation(libs.gson)
    // Sets Dispatchers.Main, where an awaited call resumes, to a test's dispatcher.
    testImplementation(libs.kotlinx.coroutines.test)
}

// The shared wire vectors, found from this module so that another Gradle root that includes it finds them too. A
// missing file fails the task when it reads its sources: Gradle skips a missing source and would copy nothing.
val wireVectors = layout.projectDirectory.file("../../../tests/conformance/wire-format/vectors.json").asFile
tasks.processTestResources {
    from(provider { wireVectors.also { check(it.isFile) { "The shared wire vectors are missing: $it" } } })
}

// The session player reads the recorded sessions in place, and the signature lines of the files generated for its contract.
tasks.test {
    // Found from this module, as the wire vectors are, so that another Gradle root that includes it finds them too.
    val sessions = layout.projectDirectory.dir("../../../tests/conformance/sessions").asFile
    val generated = file("src/oahu-sessions/kotlin/conformance/sessions")
    inputs.dir(sessions).withPropertyName("sessions")
    // Compiling a header comment's change can leave the classes as they were, so the test reads the files themselves.
    inputs.dir(generated).withPropertyName("sessionSources")
    systemProperty("oahu.sessions", sessions.absolutePath)
    systemProperty("oahu.sessions.generated", generated.absolutePath)
}
