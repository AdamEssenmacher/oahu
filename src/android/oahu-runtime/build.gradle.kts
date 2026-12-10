import java.io.PrintWriter
import java.io.StringWriter
import java.util.spi.ToolProvider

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

dependencies {
    implementation("org.jetbrains.kotlinx:kotlinx-coroutines-core:1.11.0")

    testImplementation("junit:junit:4.13.2")
    testImplementation("com.google.code.gson:gson:2.11.0")
}

tasks.processTestResources {
    from(rootProject.file("../../tests/conformance/wire-format/vectors.json"))
}

// The build JDK has covariant cursor methods on each Buffer subclass that older Android devices lack.
val checkAndroidBufferCalls by tasks.registering {
    val classes = sourceSets.main.get().output.classesDirs.asFileTree.matching { include("**/*.class") }
    inputs.files(classes)
    dependsOn(tasks.classes)
    doLast {
        val javap = ToolProvider.findFirst("javap").orElseThrow {
            GradleException("checkAndroidBufferCalls needs a full JDK that provides javap; the Java runtime running Gradle has none.")
        }
        val output = StringWriter()
        val writer = PrintWriter(output)
        val args = listOf("-verbose") + classes.files.map { it.absolutePath }
        check(javap.run(writer, writer, *args.toTypedArray()) == 0) { output.toString() }
        val incompatible = Regex("""java/nio/(\w+Buffer)\.(flip|position|limit|clear|rewind|mark|reset):\(I?\)Ljava/nio/\1;""")
        val calls = incompatible.findAll(output.toString()).map { it.value }.toSortedSet()
        check(calls.isEmpty()) { "Use java.nio.Buffer for Android-compatible cursor calls: ${calls.joinToString()}" }
    }
}

tasks.check { dependsOn(checkAndroidBufferCalls) }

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
