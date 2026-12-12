// The Kotlin emitter's conformance suite for values. Two folders hold the emitter's output, each checked in and kept
// current by a test of the build tool (KotlinConformanceSourcesTests): src/oahu/kotlin, for one contract that uses every
// record, union and enum of the wire format's vector file, whose value vectors the tests here run through the generated
// codecs; and src/oahu-names/kotlin, for a contract whose type and field names hide what generated code refers to,
// which the tests name by full names. On the JVM, against the runtime as a module that depends on it sees it. Not shipped.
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
    }
}

dependencies {
    implementation(project(":oahu-runtime"))

    testImplementation(libs.junit)
    testImplementation(libs.gson)
}

tasks.processTestResources {
    from(rootProject.file("../../tests/conformance/wire-format/vectors.json"))
}
