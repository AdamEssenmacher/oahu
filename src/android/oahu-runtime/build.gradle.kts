import groovy.xml.MarkupBuilder
import java.io.PrintWriter
import java.io.StringWriter
import java.util.spi.ToolProvider
import java.util.zip.ZipFile
import javax.inject.Inject
import org.gradle.process.ExecOperations

plugins {
    kotlin("jvm") version "2.4.0"
}

repositories {
    mavenCentral()
    google {
        content { includeModule("com.android.tools", "r8") }
    }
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
val r8 = configurations.create("r8")

dependencies {
    // Check the shipped bytecode against the APIs available on Android 9.
    animalSniffer("org.apache.ant:ant:1.10.15")
    animalSniffer("org.codehaus.mojo:animal-sniffer-ant-tasks:1.29")
    androidSignature("net.sf.androidscents.signature:android-api-level-28:9_r6@signature")
    // The R8 release that the .NET Android SDK 37.2 workload runs for Release builds.
    r8("com.android.tools:r8:9.5.26")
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

// A consumer app that references nothing in the runtime, so only the runtime JAR's own rules can keep the ABI.
val keepRulesConsumer = sourceSets.create("keepRulesConsumer")

val keepRulesConsumerJar = tasks.register<Jar>("keepRulesConsumerJar") {
    archiveClassifier.set("keep-rules-consumer")
    destinationDirectory.set(layout.buildDirectory.dir("tmp/jniKeepRules"))
    from(keepRulesConsumer.output)
}

// The negative control: the same runtime JAR without its embedded keep rules.
val jniKeepRulesControlJar = tasks.register<Jar>("jniKeepRulesControlJar") {
    archiveClassifier.set("without-keep-rules")
    destinationDirectory.set(layout.buildDirectory.dir("tmp/jniKeepRules"))
    from(zipTree(tasks.jar.flatMap { it.archiveFile })) {
        exclude("META-INF/proguard/**", "META-INF/com.android.tools/**")
    }
}

/**
 * Shrinks the runtime JAR with a consumer that adds no rules of its own, using R8 in full mode with obfuscation, and
 * checks that every class in the ABI package keeps its name and the name and descriptor of each public method. The
 * .NET Android build adds its own rules for bound interfaces, so only this standalone run tests the shipped ones.
 */
abstract class JniKeepRulesCheck @Inject constructor(private val exec: ExecOperations) : DefaultTask() {
    @get:Classpath abstract val r8: ConfigurableFileCollection
    @get:InputFile @get:PathSensitive(PathSensitivity.NONE) abstract val runtimeJar: RegularFileProperty
    @get:InputFile @get:PathSensitive(PathSensitivity.NONE) abstract val controlJar: RegularFileProperty
    @get:InputFile @get:PathSensitive(PathSensitivity.NONE) abstract val consumerJar: RegularFileProperty
    @get:InputFile @get:PathSensitive(PathSensitivity.NONE) abstract val consumerRules: RegularFileProperty
    @get:Classpath abstract val runtimeDependencies: ConfigurableFileCollection
    @get:Input abstract val abiPackage: Property<String>
    @get:OutputDirectory abstract val workDirectory: DirectoryProperty

    @TaskAction
    fun check() {
        val work = workDirectory.get().asFile
        work.deleteRecursively()
        work.mkdirs()
        val prefix = abiPackage.get().replace('.', '/') + "/"
        val classes = ZipFile(runtimeJar.get().asFile).use { jar ->
            jar.entries().asSequence().map { it.name }
                .filter { it.startsWith(prefix) && it.endsWith(".class") && '/' !in it.removePrefix(prefix) }
                .map { it.removeSuffix(".class").replace('/', '.') }
                .sorted().toList()
        }
        check(classes.isNotEmpty()) { "The runtime JAR has no classes in ${abiPackage.get()}." }

        val expected = classes.associateWith { methods(runtimeJar.get().asFile, it) ?: emptySet() }
        check(expected.values.all { it.isNotEmpty() }) { "An ABI class has no public methods: $expected" }

        val kept = shrink(runtimeJar.get().asFile, work.resolve("shipped.jar"))
        val lost = expected.flatMap { (type, members) ->
            val shrunk = methods(kept, type) ?: return@flatMap listOf("$type (class removed or renamed)")
            (members - shrunk).map { "$type.$it" }
        }
        if (lost.isNotEmpty()) {
            throw GradleException(
                "R8 removed or renamed JNI entry points that the managed binding resolves by name. " +
                    "Check META-INF/proguard/oahu-jni.pro in the runtime JAR:\n  " + lost.joinToString("\n  ")
            )
        }

        // Without the embedded rules, R8 must lose every entry point. Otherwise something else keeps it and
        // this check could not see the shipped rule for it go missing.
        val control = shrink(controlJar.get().asFile, work.resolve("control.jar"))
        val masked = expected.flatMap { (type, members) ->
            val shrunk = methods(control, type) ?: return@flatMap emptyList()
            members.intersect(shrunk).map { "$type.$it" }
        }
        if (masked.isNotEmpty()) {
            throw GradleException(
                "R8 kept these entry points without the runtime JAR's keep rules, so this check cannot test the " +
                    "rules for them:\n  " + masked.joinToString("\n  ")
            )
        }
        logger.lifecycle("The shipped keep rules preserve ${expected.values.sumOf { it.size }} methods in $classes.")
    }

    private fun shrink(input: File, output: File): File {
        val log = output.resolveSibling(output.nameWithoutExtension + "-r8.log")
        val result = log.outputStream().use { stream ->
            exec.javaexec {
                isIgnoreExitValue = true
                classpath = r8
                mainClass.set("com.android.tools.r8.R8")
                // R8's command line runs in full mode unless given --pg-compat. Shrinking and obfuscation are on.
                args("--release", "--classfile", "--lib", System.getProperty("java.home"))
                runtimeDependencies.forEach { args("--classpath", it.absolutePath) }
                args("--pg-conf", consumerRules.get().asFile.absolutePath, "--output", output.absolutePath)
                args(input.absolutePath, consumerJar.get().asFile.absolutePath)
                standardOutput = stream
                errorOutput = stream
            }
        }
        if (result.exitValue != 0) {
            throw GradleException("R8 failed for ${input.name}:\n" + log.readLines().take(20).joinToString("\n"))
        }
        return output
    }

    /** Public method names with JVM descriptors, or null when the class is absent under this name. */
    private fun methods(jar: File, type: String): Set<String>? {
        val javap = ToolProvider.findFirst("javap")
            .orElseThrow { GradleException("Run Gradle on a JDK that provides javap.") }
        val out = StringWriter()
        val err = StringWriter()
        val status = javap.run(PrintWriter(out), PrintWriter(err), "-public", "-s", "-classpath", jar.absolutePath, type)
        if (status != 0) return null
        val lines = out.toString().lines()
        return lines.indices.mapNotNull { index ->
            val descriptor = lines[index].trim().removePrefix("descriptor: ")
            if (index == 0 || !descriptor.startsWith("(")) return@mapNotNull null
            val name = lines[index - 1].substringBefore('(').trim().substringAfterLast(' ')
            name + descriptor
        }.toSet()
    }
}

val jniKeepRulesCheck = tasks.register<JniKeepRulesCheck>("jniKeepRulesCheck") {
    group = "verification"
    description = "Check with R8 that the runtime JAR's own keep rules preserve the JNI interfaces."
    r8.from(configurations["r8"])
    runtimeJar.set(tasks.jar.flatMap { it.archiveFile })
    controlJar.set(jniKeepRulesControlJar.flatMap { it.archiveFile })
    consumerJar.set(keepRulesConsumerJar.flatMap { it.archiveFile })
    consumerRules.set(layout.projectDirectory.file("src/keepRulesConsumer/consumer.pro"))
    runtimeDependencies.from(configurations.runtimeClasspath)
    abiPackage.set("com.adamessenmacher.oahu.abi")
    workDirectory.set(layout.buildDirectory.dir("verification/jniKeepRulesCheck"))
}

tasks.check { dependsOn(jniKeepRulesCheck) }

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
