import groovy.json.JsonSlurper
import groovy.xml.MarkupBuilder
import java.io.ByteArrayOutputStream
import java.io.DataInputStream
import java.util.zip.ZipFile
import javax.inject.Inject
import javax.xml.parsers.DocumentBuilderFactory
import org.gradle.process.ExecOperations
import org.jetbrains.kotlin.gradle.dsl.abi.ExperimentalAbiValidation
import org.jetbrains.kotlin.gradle.tasks.KotlinJvmCompile
import org.w3c.dom.Element

plugins {
    alias(libs.plugins.kotlin.jvm)
    `maven-publish`
}

// A .NET build names a directory that only its own Gradle command writes, so the classes, resources and JARs it takes
// cannot be replaced by another Gradle run between their build and the .NET build moving the JARs out.
providers.gradleProperty("oahuBuildDirectory").orNull?.let { layout.buildDirectory.set(file(it)) }

// Google's copy of Maven Central first, as in settings.gradle.kts, which says why. R8 and AndroidX are published only to
// Google's Maven repository, so they are asked for there alone.
repositories {
    exclusiveContent {
        forRepository { google() }
        filter {
            includeModule("com.android.tools", "r8")
            includeGroupByRegex("androidx.*")
        }
    }
    maven("https://maven-central.storage-download.googleapis.com/maven2/") { name = "MavenCentralMirror" }
    mavenCentral()
}

// Built for the oldest Kotlin and JVM target a module that uses the runtime may have, which kotlinFloorCheck below
// checks: the language version of the catalog's kotlin-floor, and JVM 1.8, as the standard library and coroutines are.
// A module cannot inline bytecode built for a higher target than its own.
java {
    sourceCompatibility = JavaVersion.VERSION_1_8
    targetCompatibility = JavaVersion.VERSION_1_8
}

kotlin {
    explicitApi()
    val floor = libs.versions.kotlin.floor.get()
    coreLibrariesVersion = floor
    compilerOptions {
        jvmTarget.set(org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_1_8)
        languageVersion.set(org.jetbrains.kotlin.gradle.dsl.KotlinVersion.fromVersion(floor.substringBeforeLast('.')))
        apiVersion.set(languageVersion)
        allWarningsAsErrors.set(true)
        // The runtime and its own tests use the surface it marks for generated code.
        optIn.add("com.adamessenmacher.oahu.runtime.OahuGeneratedApi")
    }
    // Pin the public surface. After a reviewed change, run updateKotlinAbi and commit the dump in api/.
    @OptIn(ExperimentalAbiValidation::class)
    abiValidation()
}

val animalSniffer = configurations.create("animalSniffer")
val androidSignature = configurations.create("androidSignature")
val r8 = configurations.create("r8")
val kotlinCompiler = configurations.create("kotlinCompiler")
val kotlinFloorCompiler = configurations.create("kotlinFloorCompiler")

dependencies {
    // Check the shipped bytecode against the APIs available on Android 9.
    animalSniffer(libs.ant)
    animalSniffer(libs.animal.sniffer.ant.tasks)
    androidSignature(variantOf(libs.android.signature.api28) { artifactType("signature") })
    r8(libs.r8)
    kotlinCompiler(libs.kotlin.compiler.embeddable)
    kotlinFloorCompiler(libs.kotlin.compiler.embeddable.floor)
    // Events are a Flow and a keyed list a StateFlow in the surface generated code calls.
    api(libs.kotlinx.coroutines.core)

    testImplementation(libs.junit)
    testImplementation(libs.gson)
    testImplementation(libs.kotlinx.coroutines.test)
}

// Run the upstream signature checker directly so its Gradle reporting adapter is not required.
val animalsnifferMain = tasks.register<JavaExec>("animalsnifferMain") {
    group = "verification"
    description = "Check the shipped runtime bytecode against Android API 28."
    classpath = animalSniffer
    mainClass.set("org.apache.tools.ant.Main")
    // Ant turns the jar URL of the Animal Sniffer antlib into a path with a heuristic for Windows drive letters: when
    // the working directory contains a colon, it prefixes the absolute path with the working directory up to that
    // colon. Run Ant from the root of the project's file system, "/" on Linux and macOS, so a colon in the checkout
    // path does not reach it. On Windows the root is the drive, as before, and the drive-letter paths that Ant reads
    // there are not prefixed. The check file names every location absolutely, and the working directory is not part
    // of the task's cache key.
    workingDir = layout.projectDirectory.asFile.toPath().root.toFile()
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

// These fixtures run on JDK 17 or in the smoke APK. Keep the shipped runtime at JVM 1.8, but compile the
// fixtures' Java and Kotlin together at 17 so javac on JDK 21 does not warn about obsolete Java 8 options.
for (fixture in listOf(sourceSets.test.get(), keepRulesConsumer)) {
    tasks.named<JavaCompile>(fixture.compileJavaTaskName) {
        options.release.set(17)
        options.compilerArgs.add("-Werror")
    }
    tasks.named<KotlinJvmCompile>(fixture.getCompileTaskName("kotlin")) {
        compilerOptions.jvmTarget.set(org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17)
    }
}

// Package just the fixture classes. Jar would add a second manifest alongside the runtime's in R8.
val keepRulesConsumerJar = tasks.register<Zip>("keepRulesConsumerJar") {
    archiveExtension.set("jar")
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
                args("--release", "--classfile", "--map-diagnostics", "warning", "error", "--lib", System.getProperty("java.home"))
                runtimeDependencies.forEach { args("--classpath", it.absolutePath) }
                args("--pg-conf", consumerRules.get().asFile.absolutePath, "--output", output.absolutePath)
                args(input.absolutePath, consumerJar.get().asFile.absolutePath)
                standardOutput = stream
                errorOutput = stream
            }
        }
        if (result.exitValue != 0) {
            // R8 reports the error after any warnings, then a Java stack trace. Show the end of the diagnostics.
            val diagnostics = log.readLines().takeWhile { !it.startsWith("Exception in thread ") }
            throw GradleException(
                "R8 failed for ${input.name}. The last lines of its diagnostics follow; the full output is in $log:\n" +
                    diagnostics.takeLast(30).joinToString("\n")
            )
        }
        return output
    }

    /**
     * Public method names with JVM descriptors, or null when the JAR has no class file under this name. The class file
     * is read from the JAR directly, so no tool has to split a class path that might contain a path separator.
     */
    private fun methods(jar: File, type: String): Set<String>? = ZipFile(jar).use { zip ->
        val entry = type.replace('.', '/') + ".class"
        val bytes = zip.getEntry(entry)?.let { zip.getInputStream(it).use { stream -> stream.readBytes() } }
            ?: return null
        try {
            publicMethods(DataInputStream(bytes.inputStream()))
        } catch (failure: Exception) {
            throw GradleException("Could not read $entry in $jar: $failure", failure)
        }
    }

    // The class file layout is in chapter 4 of the Java Virtual Machine Specification.
    private fun publicMethods(input: DataInputStream): Set<String> {
        check(input.readInt() == 0xCAFEBABE.toInt()) { "not a class file" }
        input.skipBytes(4) // minor_version, major_version
        val count = input.readUnsignedShort()
        val utf8 = arrayOfNulls<String>(count)
        var index = 1
        while (index < count) {
            when (val tag = input.readUnsignedByte()) {
                1 -> utf8[index] = input.readUTF()
                7, 8, 16, 19, 20 -> input.skipBytes(2)
                15 -> input.skipBytes(3)
                3, 4, 9, 10, 11, 12, 17, 18 -> input.skipBytes(4)
                5, 6 -> { input.skipBytes(8); index++ } // A long or double takes two entries.
                else -> error("unknown constant pool tag $tag")
            }
            index++
        }
        input.skipBytes(6) // access_flags, this_class, super_class
        input.skipBytes(2 * input.readUnsignedShort()) // interfaces
        fun skipAttributes() = repeat(input.readUnsignedShort()) {
            input.skipBytes(2)
            input.skipBytes(input.readInt())
        }
        repeat(input.readUnsignedShort()) { // fields
            input.skipBytes(6)
            skipAttributes()
        }
        return buildSet {
            repeat(input.readUnsignedShort()) {
                val access = input.readUnsignedShort()
                val name = utf8[input.readUnsignedShort()] ?: error("method name is not a UTF-8 constant")
                val descriptor = utf8[input.readUnsignedShort()] ?: error("method descriptor is not a UTF-8 constant")
                skipAttributes()
                if (access and 0x0001 != 0) add(name + descriptor) // ACC_PUBLIC
            }
        }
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

// The shared wire vectors, found from this module so that another Gradle root that includes it finds them too. A
// missing file fails the task when it reads its sources: Gradle skips a missing source and would copy nothing.
val wireVectors = layout.projectDirectory.file("../../../tests/conformance/wire-format/vectors.json").asFile
tasks.processTestResources {
    from(provider { wireVectors.also { check(it.isFile) { "The shared wire vectors are missing: $it" } } })
}

// The runtime as a Maven module, which the .NET package carries in its maven/ folder. The .NET build passes the package
// version and publishes into its run's own directory; a Gradle run of its own publishes 0.0.0-local under build/maven.
// The version is the publication's only, so the jar tasks keep their unversioned names.
group = "com.adamessenmacher.oahu"
publishing {
    publications {
        create<MavenPublication>("oahu") {
            from(components["java"])
            artifactId = "oahu-runtime"
            version = providers.gradleProperty("oahuVersion").getOrElse("0.0.0-local")
        }
    }
    repositories {
        maven {
            name = "oahu"
            url = uri(providers.gradleProperty("oahuBuildDirectory").map { file(it).resolve("maven") }
                .getOrElse(rootProject.layout.buildDirectory.dir("maven").get().asFile))
        }
    }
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

/**
 * Compiles code written as generated code against the runtime as a Gradle consumer of its API sees it: a sample model
 * and its test. Once as written, which must succeed, and once with every `@file:OptIn(OahuGeneratedApi::class)` line
 * taken out, which must fail with only the opt-in error, at each marked name the files use. So a hand-written screen
 * that calls the connection, the codecs or the preview port's codec members and `updateList` cannot compile.
 * `ListOp` is not marked, so a preview can build list operations with it.
 */
abstract class GeneratedApiOptInCheck @Inject constructor(private val exec: ExecOperations) : DefaultTask() {
    @get:Classpath abstract val compiler: ConfigurableFileCollection
    @get:Classpath abstract val classpath: ConfigurableFileCollection
    @get:InputFiles @get:PathSensitive(PathSensitivity.NAME_ONLY) abstract val sources: ConfigurableFileCollection
    @get:Input abstract val optInLine: Property<String>
    @get:Input abstract val optInMessage: Property<String>
    @get:Input abstract val markedNames: SetProperty<String>
    @get:OutputDirectory abstract val workDirectory: DirectoryProperty

    @TaskAction
    fun check() {
        val work = workDirectory.get().asFile
        work.deleteRecursively()
        work.mkdirs()

        val opted = compile(work.resolve("opted-in"), sources.files.toList())
        if (opted.first != 0) {
            throw GradleException("The samples did not compile against the runtime's API:\n${opted.second}")
        }

        val stripped = sources.files.associate { file ->
            val text = file.readText()
            val without = text.replace(optInLine.get() + "\n", "")
            check(without != text) { "${file.name} has no line '${optInLine.get()}'." }
            file.name to without
        }
        val directory = work.resolve("without-opt-in/src")
        directory.mkdirs()
        val copies = stripped.map { (name, text) -> directory.resolve(name).apply { writeText(text) } }
        val (exit, output) = compile(work.resolve("without-opt-in"), copies)
        val errors = output.lines().filter { ": error: " in it }
        if (exit == 0 || errors.isEmpty() || errors.any { optInMessage.get() !in it }) {
            throw GradleException(
                "Without the opt-in, the samples must fail to compile with only the opt-in error. Exit $exit:\n$output"
            )
        }
        // The name at each error's file, line and column. Every marked declaration the samples use must be refused.
        val refused = errors.mapNotNull { Regex("""([^/\\]+\.kt):(\d+):(\d+): error: """).find(it) }.map { match ->
            val (name, line, column) = match.destructured
            val text = stripped[name] ?: throw GradleException("An error names an unknown file: ${match.value}")
            text.lines()[line.toInt() - 1].drop(column.toInt() - 1).takeWhile { it.isLetterOrDigit() || it == '_' }
        }.toSet()
        val missing = markedNames.get() - refused
        if (missing.isNotEmpty()) {
            throw GradleException("Without the opt-in, the samples still used $missing. They were refused only at $refused.")
        }
        logger.lifecycle("Without the opt-in, the samples fail with ${errors.size} opt-in errors and no others, at $refused.")
    }

    private fun compile(directory: File, files: List<File>): Pair<Int, String> {
        val output = ByteArrayOutputStream()
        val result = exec.javaexec {
            isIgnoreExitValue = true
            classpath = compiler
            mainClass.set("org.jetbrains.kotlin.cli.jvm.K2JVMCompiler")
            args("-Werror", "-no-stdlib", "-no-reflect", "-jvm-target", "1.8", "-module-name", "outside-the-runtime")
            args("-classpath", this@GeneratedApiOptInCheck.classpath.asPath, "-d", directory.resolve("classes").absolutePath)
            args(files.map { it.absolutePath })
            standardOutput = output
            errorOutput = output
        }
        return result.exitValue to output.toString()
    }
}

// What a module that depends on the runtime compiles against: the runtime's API variant, so its JAR and its api
// dependencies only. The samples' own test library is declared beside it, and Compose's runtime, whose snapshot state
// the Kotlin emitter's models hold.
val optInCheckClasspath = configurations.create("optInCheckClasspath") {
    isCanBeConsumed = false
    isCanBeResolved = true
    attributes {
        val compile = configurations.compileClasspath.get().attributes
        for (key in compile.keySet()) {
            @Suppress("UNCHECKED_CAST")
            attribute(key as Attribute<Any>, compile.getAttribute(key)!!)
        }
        attribute(LibraryElements.LIBRARY_ELEMENTS_ATTRIBUTE, objects.named(LibraryElements.JAR))
    }
}

dependencies {
    optInCheckClasspath(project(":oahu-runtime"))
    optInCheckClasspath(libs.junit)
    optInCheckClasspath(libs.compose.runtime)
}

val generatedApiOptInCheck = tasks.register<GeneratedApiOptInCheck>("generatedApiOptInCheck") {
    group = "verification"
    description = "Check that only code that opts in to OahuGeneratedApi can call the connection from another module."
    compiler.from(kotlinCompiler)
    classpath.from(optInCheckClasspath)
    val samples = layout.projectDirectory.dir("src/test/kotlin/com/example/generated")
    sources.from(samples.file("SampleModel.kt"), samples.file("SampleModelTest.kt"))
    optInLine.set("@file:OptIn(OahuGeneratedApi::class)")
    optInMessage.set("Oahu runtime API is for generated code and may change without notice.")
    markedNames.set(
        listOf(
            "OahuConnection", "openSubscription", "bindEdit", "call", "callAwaited", "subscribeEvents",
            "subscribeKeyedList", "OahuReader", "OahuWriter", "setState", "setList", "updateList", "publish", "onMethod",
            "onEdit",
        )
    )
    workDirectory.set(layout.buildDirectory.dir("verification/generatedApiOptInCheck"))
}

tasks.check { dependsOn(generatedApiOptInCheck) }

/**
 * Checks that a module on the Kotlin language version the runtime is built for, at JVM target 1.8, can compile against
 * it. The runtime JAR's Kotlin metadata must be of the language version of the catalog's kotlin-floor, and its POM and
 * Gradle module file must ask for kotlin-floor's standard library. Then kotlin-floor's compiler compiles the samples
 * written as generated code and the Kotlin emitter's checked-in output at JVM target 1.8, against the runtime as a
 * module that depends on it sees it. Finding none of that output fails the check.
 */
abstract class KotlinFloorCheck @Inject constructor(private val exec: ExecOperations) : DefaultTask() {
    @get:Input abstract val floor: Property<String>
    @get:InputFile @get:PathSensitive(PathSensitivity.NONE) abstract val runtimeJar: RegularFileProperty
    @get:InputFile @get:PathSensitive(PathSensitivity.NONE) abstract val pom: RegularFileProperty
    @get:InputFile @get:PathSensitive(PathSensitivity.NONE) abstract val moduleMetadata: RegularFileProperty
    @get:Classpath abstract val compiler: ConfigurableFileCollection
    @get:Classpath abstract val classpath: ConfigurableFileCollection
    @get:InputFiles @get:PathSensitive(PathSensitivity.RELATIVE) abstract val sources: ConfigurableFileCollection
    @get:InputFiles @get:PathSensitive(PathSensitivity.RELATIVE) abstract val emitterOutput: ConfigurableFileCollection
    @get:OutputDirectory abstract val workDirectory: DirectoryProperty

    @TaskAction
    fun check() {
        val floor = floor.get()
        val language = floor.substringBeforeLast('.')
        // A moved or renamed folder of the emitter's output would otherwise leave only the samples to compile.
        if (emitterOutput.isEmpty) {
            throw GradleException("The check found none of the Kotlin emitter's checked-in output to compile.")
        }
        val metadata = ZipFile(runtimeJar.get().asFile).use { jar ->
            jar.entries().asSequence().filter { it.name.endsWith(".kotlin_module") }.map { entry ->
                // A .kotlin_module file starts with its metadata version: the number of parts, then each part.
                DataInputStream(jar.getInputStream(entry)).use { input -> List(input.readInt()) { input.readInt() } }
                    .joinToString(".")
            }.toList()
        }
        val pomStdlib = stdlibInPom(pom.get().asFile)
        val moduleStdlib = stdlibInModule(moduleMetadata.get().asFile)
        val problems = listOfNotNull(
            "its Kotlin metadata is $metadata".takeIf { metadata.isEmpty() || metadata.any { !it.startsWith("$language.") } },
            "its POM asks for kotlin-stdlib $pomStdlib".takeIf { pomStdlib.isEmpty() || pomStdlib.any { it != floor } },
            "its Gradle module file asks for kotlin-stdlib $moduleStdlib"
                .takeIf { moduleStdlib.isEmpty() || moduleStdlib.any { it != floor } },
        )
        if (problems.isNotEmpty()) {
            throw GradleException(
                "The runtime must be built for Kotlin $floor, the catalog's kotlin-floor, but ${problems.joinToString("; ")}."
            )
        }

        val work = workDirectory.get().asFile
        work.deleteRecursively()
        val files = sources.files + emitterOutput.files
        val output = ByteArrayOutputStream()
        val result = exec.javaexec {
            isIgnoreExitValue = true
            classpath = compiler
            mainClass.set("org.jetbrains.kotlin.cli.jvm.K2JVMCompiler")
            args("-Werror", "-no-stdlib", "-no-reflect", "-jvm-target", "1.8", "-module-name", "outside-the-runtime")
            args("-classpath", this@KotlinFloorCheck.classpath.asPath, "-d", work.resolve("classes").absolutePath)
            args(files.map { it.absolutePath })
            standardOutput = output
            errorOutput = output
        }
        if (result.exitValue != 0) {
            throw GradleException("Generated code did not compile with Kotlin $floor at JVM target 1.8:\n$output")
        }
        logger.lifecycle("Kotlin $floor compiled ${files.size} files of generated code at JVM target 1.8.")
    }

    private fun stdlibInPom(file: File): List<String> {
        val dependencies = DocumentBuilderFactory.newInstance().newDocumentBuilder().parse(file)
            .getElementsByTagName("dependency")
        return (0 until dependencies.length).map { dependencies.item(it) as Element }
            .filter { it.getElementsByTagName("artifactId").item(0)?.textContent == "kotlin-stdlib" }
            .map { it.getElementsByTagName("version").item(0)?.textContent.toString() }
    }

    @Suppress("UNCHECKED_CAST")
    private fun stdlibInModule(file: File): List<String> =
        ((JsonSlurper().parse(file) as Map<String, Any?>)["variants"] as List<Map<String, Any?>>)
            .flatMap { (it["dependencies"] as List<Map<String, Any?>>?).orEmpty() }
            .filter { it["module"] == "kotlin-stdlib" }
            .map { (it["version"] as Map<String, Any?>?)?.get("requires").toString() }
}

val kotlinFloorCheck = tasks.register<KotlinFloorCheck>("kotlinFloorCheck") {
    group = "verification"
    description = "Check that a module on the runtime's Kotlin language version and JVM target can compile against it."
    floor.set(libs.versions.kotlin.floor)
    runtimeJar.set(tasks.jar.flatMap { it.archiveFile })
    pom.fileProvider(tasks.named<GenerateMavenPom>("generatePomFileForOahuPublication").map { it.destination })
    moduleMetadata.set(tasks.named<GenerateModuleMetadata>("generateMetadataFileForOahuPublication").flatMap { it.outputFile })
    compiler.from(kotlinFloorCompiler)
    classpath.from(optInCheckClasspath)
    val samples = layout.projectDirectory.dir("src/test/kotlin/com/example/generated")
    sources.from(samples.file("SampleModel.kt"), samples.file("SampleModelTest.kt"))
    // The emitter's checked-in output that oahu-emitter-vectors compiles.
    emitterOutput.from(fileTree("../oahu-emitter-vectors/src") { include("oahu*/kotlin/**/*.kt") })
    workDirectory.set(layout.buildDirectory.dir("verification/kotlinFloorCheck"))
}

tasks.check { dependsOn(kotlinFloorCheck) }
