import com.android.build.api.artifact.SingleArtifact
import groovy.json.JsonSlurper
import java.io.DataInputStream
import java.util.Properties
import java.util.zip.ZipFile
import java.util.zip.ZipInputStream
import javax.xml.parsers.DocumentBuilderFactory
import org.w3c.dom.Element

plugins {
    alias(libs.plugins.android.library)
    alias(libs.plugins.kotlin.compose)
    `maven-publish`
}

// A .NET build names a directory that only its own Gradle command writes. This project builds in a folder of it named
// after the project, beside the runtime's output, so another Gradle run cannot replace what that build takes.
providers.gradleProperty("oahuBuildDirectory").orNull?.let { layout.buildDirectory.set(file(it).resolve(project.name)) }

// Online, Robolectric fetches the Android framework jar for each SDK a test runs on from Maven Central itself, outside
// Gradle's repositories, cache and dependency verification. Gradle resolves them instead, one configuration per SDK
// because they are versions of one module, and the tests run Robolectric offline from a copy in the build directory.
val robolectricSdks = mapOf(28 to libs.robolectric.android.all.sdk28, 36 to libs.robolectric.android.all.sdk36)
    .map { (sdk, jar) ->
        configurations.create("robolectricAndroidAll$sdk") {
            isCanBeConsumed = false
            isTransitive = false
            dependencies.addLater(jar)
        }
    }
val robolectricAndroidAll = tasks.register<Sync>("robolectricAndroidAll") {
    description = "Copies Robolectric's Android framework jars to the directory its offline mode reads."
    from(robolectricSdks)
    into(layout.buildDirectory.dir("robolectric/android-all"))
}

android {
    namespace = "com.adamessenmacher.oahu.compose"
    compileSdk = 37

    defaultConfig {
        minSdk = 28
        consumerProguardFiles("consumer-rules.pro")
    }
    publishing { singleVariant("release") }
    buildFeatures { compose = true }
    // The Kotlin emitter's output for the screens contracts, models and screen providers, checked in and kept current by
    // a test of the build tool (KotlinConformanceSourcesTests). The tests compile it against their own screens, as an
    // app's module does, and drive each provider as the host does.
    sourceSets.named("test") { kotlin.directories.add("src/oahu-screens/kotlin") }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_1_8
        targetCompatibility = JavaVersion.VERSION_1_8
    }
    testOptions {
        unitTests.isIncludeAndroidResources = true
        unitTests.all { test ->
            test.jvmArgs("--add-exports=java.base/jdk.internal.access=ALL-UNNAMED")
            // Robolectric reads its Android framework jars from the synced directory and never downloads them.
            test.inputs.files(robolectricAndroidAll).withPropertyName("robolectricAndroidAll")
                .withNormalizer(ClasspathNormalizer::class.java)
            test.systemProperty("robolectric.offline", "true")
            val directory = robolectricAndroidAll.map { it.destinationDir.absolutePath }
            test.jvmArgumentProviders.add(
                CommandLineArgumentProvider { listOf("-Drobolectric.dependency.dir=${directory.get()}") }
            )
        }
    }
}

// The Android Gradle plugin downloads AAPT2 as one jar per operating system, only the one it runs on. Nothing in a build
// resolves this configuration: writing gradle/verification-metadata.xml does, so the file holds all three jars' hashes
// whichever system writes it. The version is the plugin's own followed by the AAPT2 build its jar names.
val aapt2AllSystems = configurations.create("aapt2AllSystems") {
    isCanBeConsumed = false
    isTransitive = false
}
dependencies {
    val aapt2Build = android.javaClass.classLoader
        .getResourceAsStream("com/android/build/gradle/internal/res/aapt2_version.properties")
        ?.use { Properties().apply { load(it) }.getProperty("aapt2Version") }
        ?: throw GradleException("The Android Gradle plugin no longer names its AAPT2 build where this script reads it.")
    for (system in listOf("linux", "osx", "windows")) {
        aapt2AllSystems("com.android.tools.build:aapt2:${libs.versions.agp.get()}-$aapt2Build:$system")
    }
}

// Built for the oldest Kotlin and JVM target a module that uses the library may have, as the runtime is.
// kotlinFloorCheck below checks the Kotlin, and the Java targets in compileOptions match the JVM one.
kotlin {
    explicitApi()
    val floor = libs.versions.kotlin.floor.get()
    coreLibrariesVersion = floor
    compilerOptions {
        jvmTarget.set(org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_1_8)
        languageVersion.set(org.jetbrains.kotlin.gradle.dsl.KotlinVersion.fromVersion(floor.substringBeforeLast('.')))
        apiVersion.set(languageVersion)
        allWarningsAsErrors.set(true)
    }
}

dependencies {
    api(project(":oahu-runtime"))
    api(libs.compose.runtime)
    // OahuColor.toColor() returns its Color, so a screen that calls it names this library's type.
    api(libs.compose.ui.graphics)
    api(libs.compose.foundation)
    implementation(libs.compose.runtime.saveable)
    implementation(libs.compose.ui)
    implementation(libs.lifecycle.runtime)
    implementation(libs.savedstate.compose)
    // The runtime resumes a call it runs awaited with Dispatchers.Main, which this brings on Android. The runtime itself
    // stays a JVM library with no Android dependency.
    implementation(libs.kotlinx.coroutines.android)
    testImplementation(libs.junit)
    testImplementation(libs.robolectric)
    testImplementation(libs.activity)
    testImplementation(libs.compose.ui.test.junit4)
    testImplementation(libs.compose.ui.test.manifest)
    testRuntimeOnly(libs.espresso.core)
}

// The release AAR as a Maven module beside the runtime's, as oahu-runtime/build.gradle.kts publishes it. Its dependency
// on the runtime project becomes one on com.adamessenmacher.oahu:oahu-runtime at the same version.
group = "com.adamessenmacher.oahu"
publishing {
    publications {
        create<MavenPublication>("oahu") {
            afterEvaluate { from(components["release"]) }
            artifactId = "oahu-compose"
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

/**
 * Checks that the library is built for the oldest Kotlin the runtime supports, as the runtime's kotlinFloorCheck checks
 * the runtime: the Kotlin metadata of the release AAR's classes must be of the language version of the catalog's
 * kotlin-floor, and the POM and Gradle module file must ask for kotlin-floor's standard library.
 */
abstract class KotlinFloorCheck : DefaultTask() {
    @get:Input abstract val floor: Property<String>
    @get:InputFile @get:PathSensitive(PathSensitivity.NONE) abstract val aar: RegularFileProperty
    @get:InputFile @get:PathSensitive(PathSensitivity.NONE) abstract val pom: RegularFileProperty
    @get:InputFile @get:PathSensitive(PathSensitivity.NONE) abstract val moduleMetadata: RegularFileProperty

    @TaskAction
    fun check() {
        val floor = floor.get()
        val language = floor.substringBeforeLast('.')
        val metadata = ZipFile(aar.get().asFile).use { archive ->
            ZipInputStream(archive.getInputStream(archive.getEntry("classes.jar"))).use { classes ->
                generateSequence { classes.nextEntry }.filter { it.name.endsWith(".kotlin_module") }.map {
                    // A .kotlin_module file starts with its metadata version: the number of parts, then each part.
                    DataInputStream(classes).let { input -> List(input.readInt()) { input.readInt() } }.joinToString(".")
                }.toList()
            }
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
                "The Compose library must be built for Kotlin $floor, the catalog's kotlin-floor, but " +
                    "${problems.joinToString("; ")}."
            )
        }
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
    description = "Check that the library is built for the oldest Kotlin the runtime supports."
    floor.set(libs.versions.kotlin.floor)
    pom.fileProvider(tasks.named<GenerateMavenPom>("generatePomFileForOahuPublication").map { it.destination })
    moduleMetadata.set(tasks.named<GenerateModuleMetadata>("generateMetadataFileForOahuPublication").flatMap { it.outputFile })
}
androidComponents {
    onVariants(selector().withBuildType("release")) { variant ->
        kotlinFloorCheck.configure { aar.set(variant.artifacts.get(SingleArtifact.AAR)) }
    }
}

tasks.check { dependsOn(kotlinFloorCheck) }
