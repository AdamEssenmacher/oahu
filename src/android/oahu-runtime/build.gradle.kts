plugins {
    kotlin("jvm") version "2.4.0"
    id("ru.vyarus.animalsniffer") version "2.0.1"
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

animalsniffer {
    sourceSets = listOf(project.sourceSets.main.get())
}

dependencies {
    // Check the shipped bytecode against the APIs available on Android 9.
    signature("net.sf.androidscents.signature:android-api-level-28:9_r6@signature")
    implementation("org.jetbrains.kotlinx:kotlinx-coroutines-core:1.11.0")

    testImplementation("junit:junit:4.13.2")
    testImplementation("com.google.code.gson:gson:2.11.0")
}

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
