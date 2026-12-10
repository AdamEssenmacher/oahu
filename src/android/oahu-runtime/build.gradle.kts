import groovy.xml.MarkupBuilder

plugins {
    kotlin("jvm") version "2.4.0"
}

repositories {
    mavenCentral()
}

java {
    sourceCompatibility = JavaVersion.VERSION_17
    targetCompatibility = JavaVersion.VERSION_17
}

kotlin {
    explicitApi()
    compilerOptions {
        jvmTarget.set(org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17)
        allWarningsAsErrors.set(true)
    }
}

val animalSniffer = configurations.create("animalSniffer")
val androidSignature = configurations.create("androidSignature")

dependencies {
    // Check the shipped bytecode against the APIs available on Android 9.
    animalSniffer("org.apache.ant:ant:1.10.15")
    animalSniffer("org.codehaus.mojo:animal-sniffer-ant-tasks:1.29")
    androidSignature("net.sf.androidscents.signature:android-api-level-28:9_r6@signature")
    implementation("org.jetbrains.kotlinx:kotlinx-coroutines-core:1.11.0")

    testImplementation("junit:junit:4.13.2")
    testImplementation("com.google.code.gson:gson:2.11.0")
}

// Run the upstream signature checker directly so its Gradle reporting adapter is not required.
val animalsnifferMain = tasks.register<JavaExec>("animalsnifferMain") {
    group = "verification"
    description = "Check the shipped runtime bytecode against Android API 28."
    classpath = animalSniffer
    mainClass.set("org.apache.tools.ant.Main")
    val runtimeJar = tasks.jar.flatMap { it.archiveFile }
    val signature = androidSignature.incoming.files
    val compileClasspath = sourceSets.main.get().compileClasspath
    val checkDefinition = layout.buildDirectory.file("tmp/animalsnifferMain/check.xml")
    val successMarker = layout.buildDirectory.file("verification/animalsnifferMain/passed")
    inputs.file(runtimeJar).withPropertyName("runtimeJar").withPathSensitivity(PathSensitivity.NONE)
    inputs.files(signature).withPropertyName("androidSignature").withPathSensitivity(PathSensitivity.NONE)
    inputs.files(compileClasspath).withPropertyName("dependencies").withNormalizer(ClasspathNormalizer::class.java)
    outputs.file(successMarker)
    outputs.cacheIf { true }

    argumentProviders.add(CommandLineArgumentProvider { listOf("-f", checkDefinition.get().asFile.absolutePath) })
    doFirst {
        // Ant's path-list syntax splits valid Unix filenames at semicolons. Give it individual locations.
        // Ant also expands dollar signs in XML attributes, including individual file locations.
        fun File.antPath() = absolutePath.replace("$", "$$")

        val definition = checkDefinition.get().asFile
        definition.parentFile.mkdirs()
        definition.bufferedWriter().use { writer ->
            MarkupBuilder(writer).withGroovyBuilder {
                "project"("default" to "check", "xmlns:as" to "antlib:org.codehaus.mojo.animal_sniffer") {
                    "target"("name" to "check") {
                        "as:check-signature"("signature" to signature.singleFile.antPath()) {
                            "path"("location" to runtimeJar.get().asFile.antPath())
                            "classpath" {
                                compileClasspath.forEach { "pathelement"("location" to it.antPath()) }
                            }
                        }
                    }
                }
            }
        }
    }
    doLast { successMarker.get().asFile.writeText("passed\n") }
}

tasks.check { dependsOn(animalsnifferMain) }

tasks.processTestResources {
    from(rootProject.file("../../tests/conformance/wire-format/vectors.json"))
}

// .NET reads these signatures to generate JNI bindings. Devices receive the complete runtime jar.
tasks.register<Jar>("jniAbiJar") {
    archiveClassifier.set("abi")
    from(sourceSets.main.get().output)
    include("com/adamessenmacher/oahu/abi/*.class")
}

tasks.register<Jar>("jniSmokeJar") {
    archiveClassifier.set("smoke")
    from(sourceSets.test.get().output)
    include("com/adamessenmacher/oahu/smoke/**")
}
