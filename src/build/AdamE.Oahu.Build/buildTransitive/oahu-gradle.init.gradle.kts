// Run by AdamE.Oahu.Build.Kotlin.targets with --init-script, so that the app's Gradle scripts need no setting for the
// .NET build. Every value comes from the environment, which the targets set:
//   OAHU_GRADLE_ROOT      the Gradle build's root folder, which holds its settings script
//   OAHU_GRADLE_WORK      the .NET build's own folder for this Gradle build, one per configuration, framework and RID
//   OAHU_GRADLE_MODULE    the module's Gradle path, as :screens
//   OAHU_GRADLE_MODULE_FOLDER  the module's folder, which the generator writes into and which must be that project's
//   OAHU_GRADLE_VARIANT   debug or release
//   OAHU_GRADLE_ARTIFACT  group:artifact:version, the module's coordinates in its POM
//
// Each project of the build, and of buildSrc and included builds, builds in a folder of the work folder named after its
// own folder, so the build folders Android Studio uses are untouched, and two .NET builds never write one folder.
// The task oahuHandBack, on the module, which must have the variant and compile Kotlin, builds the variant's AAR and
// writes it, and a POM of the module's direct runtime dependencies at the versions Gradle resolved, as
// staged/module.aar and staged/module.pom in the work folder. A line that starts with "oahu-error: " is a build error of
// the .NET build, with the rest of the line as its text.

import org.gradle.api.artifacts.component.ModuleComponentIdentifier
import org.gradle.api.artifacts.component.ProjectComponentIdentifier
import org.gradle.api.artifacts.result.ResolvedDependencyResult
import org.gradle.api.tasks.bundling.AbstractArchiveTask

fun setting(name: String): String =
    System.getenv(name)?.takeIf { it.isNotEmpty() } ?: throw GradleException("oahu-error: $name is not set: run this init script from the .NET build.")

val oahuRoot = File(setting("OAHU_GRADLE_ROOT")).canonicalFile
val oahuWork = File(setting("OAHU_GRADLE_WORK"))
val oahuModule = setting("OAHU_GRADLE_MODULE")
val oahuModuleFolder = File(setting("OAHU_GRADLE_MODULE_FOLDER"))

// A folder's path as the file system has it, links followed and letter case as on disk, so that screens and Screens
// are one folder where the file system does not tell case.
fun realPath(folder: File): String = try { folder.toPath().toRealPath().toString() } catch (e: java.io.IOException) { folder.canonicalPath }
val oahuVariant = setting("OAHU_GRADLE_VARIANT")
val oahuArtifact = setting("OAHU_GRADLE_ARTIFACT").split(':')

gradle.allprojects {
    val folder = projectDir.canonicalFile
    val relative = folder.relativeToOrNull(oahuRoot)?.invariantSeparatorsPath?.takeUnless { it.startsWith("..") }
    val name = when (relative) {
        null -> "outside/${folder.name}-${Integer.toHexString(folder.path.hashCode())}"
        "" -> "root"
        else -> "projects/$relative"
    }
    layout.buildDirectory.set(File(oahuWork, "build/$name"))
}

// The main build alone: buildSrc and included builds run this script too, as builds of their own.
if (gradle.parent == null) {
    gradle.projectsLoaded {
        val module = rootProject.findProject(oahuModule) ?: throw GradleException(
            "oahu-error: The Gradle build at $oahuRoot has no project $oahuModule. Include the module's folder in its settings, " +
                "or name the project with ModulePath on the OahuGradleModule item.")
        // The generator writes the models into the module's folder, so another project's AAR would hold none of them.
        if (realPath(module.projectDir) != realPath(oahuModuleFolder)) {
            throw GradleException(
                "oahu-error: The Gradle project $oahuModule is in ${realPath(module.projectDir)}, not in the module's folder " +
                    "${realPath(oahuModuleFolder)}. Set ModulePath on the OahuGradleModule item to the project of that folder, or leave it out.")
        }
    }
    gradle.allprojects {
        if (path == oahuModule) {
            afterEvaluate {
                // A script that failed to evaluate may not have applied its plugins yet, and Gradle reports why it failed.
                if (state.failure == null && !pluginManager.hasPlugin("com.android.library")) {
                    throw GradleException("oahu-error: The module $oahuModule is not an Android library: apply the com.android.library plugin, whose AAR the app gets.")
                }
            }
            pluginManager.withPlugin("com.android.library") { registerHandBack(this@allprojects) }
        }
    }
}

// The Android plugin adds the variant's tasks and configurations after the module's script ran, so the task finds them
// when it is configured, as the task graph is built, and not when it is registered.
fun registerHandBack(project: Project) {
    val capitalized = oahuVariant.replaceFirstChar { it.uppercase() }
    val variant = oahuVariant
    val staged = File(oahuWork, "staged")
    val module = oahuModule
    val (group, artifact, version) = oahuArtifact
    project.tasks.register("oahuHandBack") {
        // A module with product flavors has only flavored variants, as freeDebug, and a module may disable a variant:
        // either way it has no task that builds this variant's AAR. The error lists the variants it has, from their
        // tasks, as bundleFreeDebugAar.
        if ("bundle${capitalized}Aar" !in project.tasks.names) {
            val bundle = Regex("bundle(.+?)(?:LocalLint)?Aar")
            val variants = project.tasks.names.mapNotNull { bundle.matchEntire(it)?.groupValues?.get(1)?.replaceFirstChar(Char::lowercase) }
                .distinct().joinToString(", ")
            throw GradleException(
                "oahu-error: The module $module has no $variant variant to build for the app; its variants: ${variants.ifEmpty { "none" }}. " +
                    "Use a module without product flavors, with its debug and release variants enabled.")
        }
        // The generated models are Kotlin, which com.android.library alone on the Android Gradle plugin 8 does not
        // compile: its AAR would hand back no model, and the app fail only when a screen opens.
        if ("compile${capitalized}Kotlin" !in project.tasks.names) {
            throw GradleException(
                "oahu-error: The module $module compiles no Kotlin, so its AAR would hold none of the generated models. " +
                    "Use the Android Gradle plugin 9's built-in Kotlin, or apply the Kotlin Android plugin, org.jetbrains.kotlin.android.")
        }
        val bundle = project.tasks.named("bundle${capitalized}Aar", AbstractArchiveTask::class.java)
        val aar = bundle.flatMap { it.archiveFile }
        val graph = project.configurations.named("${variant}RuntimeClasspath").flatMap { it.incoming.resolutionResult.rootComponent }
        dependsOn(bundle)
        inputs.file(aar)
        outputs.upToDateWhen { false }
        doLast {
            val direct = graph.get().dependencies.filterIsInstance<ResolvedDependencyResult>().filter { !it.isConstraint }
            // A platform, as a BOM, gives versions and no classes.
            fun isPlatform(dependency: ResolvedDependencyResult) = dependency.resolvedVariant.attributes.let { attributes ->
                attributes.keySet().filter { it.name == "org.gradle.category" }
                    .any { attributes.getAttribute(it).toString() in setOf("platform", "enforced-platform") }
            }
            val projects = direct.map { it.selected.id }.filterIsInstance<ProjectComponentIdentifier>()
            if (projects.isNotEmpty()) {
                val named = projects.joinToString(", ") { it.displayName }
                throw GradleException(
                    "oahu-error: The module $module depends on $named of the same Gradle build, whose classes its AAR does not hold, " +
                        "so the app would not have them. Move them into the module, or depend on a published library instead.")
            }
            fun xml(text: String) = text.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")
            val dependencies = direct.filterNot(::isPlatform).mapNotNull { it.selected.id as? ModuleComponentIdentifier }
                .distinctBy { it.group to it.module }
                .joinToString("") {
                    "\n    <dependency><groupId>${xml(it.group)}</groupId><artifactId>${xml(it.module)}</artifactId>" +
                        "<version>${xml(it.version)}</version><scope>runtime</scope></dependency>"
                }
            staged.mkdirs()
            aar.get().asFile.copyTo(File(staged, "module.aar"), overwrite = true)
            File(staged, "module.pom").writeText(
                """
                |<?xml version="1.0" encoding="UTF-8"?>
                |<project xmlns="http://maven.apache.org/POM/4.0.0">
                |  <modelVersion>4.0.0</modelVersion>
                |  <groupId>${xml(group)}</groupId>
                |  <artifactId>${xml(artifact)}</artifactId>
                |  <version>${xml(version)}</version>
                |  <packaging>aar</packaging>
                |  <dependencies>$dependencies
                |  </dependencies>
                |</project>
                |""".trimMargin())
        }
    }
}
