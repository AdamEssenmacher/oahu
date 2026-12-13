// Checks what the Android build of oahu-device-names writes for types named as Windows device names, at each stage: the
// class folder the Kotlin compiler writes, the AAR the library packages, and classes loaded from that AAR and used. Its
// test sees the library only through those outputs, by path, and runs the libraries it uses, the runtime and Compose's
// runtime, from its own class path. Not shipped, and outside the other modules' builds: run only by its own check.
import org.jetbrains.kotlin.gradle.tasks.KotlinCompile

plugins {
    alias(libs.plugins.kotlin.jvm)
}

evaluationDependsOn(":oahu-device-names")

java {
    sourceCompatibility = JavaVersion.VERSION_17
    targetCompatibility = JavaVersion.VERSION_17
}

kotlin {
    compilerOptions {
        jvmTarget.set(org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17)
        allWarningsAsErrors.set(true)
    }
}

dependencies {
    testImplementation(project(":oahu-runtime"))
    // The generated models hold Compose snapshot state; on the JVM this resolves Compose's desktop runtime.
    testImplementation(libs.compose.runtime)
    testImplementation(libs.junit)
}

val library = project(":oahu-device-names")
val classes = library.tasks.named<KotlinCompile>("compileReleaseKotlin").flatMap { it.destinationDirectory }
val aar = library.tasks.named<Zip>("bundleReleaseAar").flatMap { it.archiveFile }

// Each stage's result for each class, one file a stage, which a run reports from even when the test fails.
val results = layout.buildDirectory.dir("device-names")

tasks.test {
    inputs.dir(classes).withPropertyName("deviceClasses")
    inputs.file(aar).withPropertyName("deviceAar")
    outputs.dir(results).withPropertyName("deviceResults")
    jvmArgumentProviders.add(
        CommandLineArgumentProvider {
            listOf(
                "-Ddevices.classes=${classes.get().asFile.absolutePath}",
                "-Ddevices.aar=${aar.get().asFile.absolutePath}",
                "-Ddevices.results=${results.get().asFile.absolutePath}",
            )
        }
    )
}
