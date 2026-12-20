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

// The report of what took part in this run, report/current.txt in the work folder, for the .NET build to hash as its
// inputs. It is UTF-8 lines of tab-separated fields, which MSBuild's ReadLinesFromFile reads with no task of Oahu's,
// with paths absolute and as Gradle gives them:
//   oahu-gradle-report  1                    the format's version
//   user-home  <folder>                      the Gradle user home, whose gradle.properties and init.d take part
//   build  <folder>                          the root of each build the script ran in: the main build, an included build,
//                                            a plugin build, used or not, and buildSrc, each once
//   project  <mark>  <folder>  <script>  <build folder>
//                                            each project whose script ran, after its build's line: tasks when it had
//                                            tasks in its build's task graph and no-tasks when not, its build script,
//                                            which need not exist, and the build folder it uses, read after the scripts
//                                            ran, so a script's own wins over the work folder's
// Each build runs this script as an instance of its own, and keeps its part of the report in a map of the main build's.
// A task of the main build, oahuReport, which this script adds to the tasks the run was asked for, writes the whole
// report in one rename over the last one, so a reader sees all of one or the other. Its text is the task's input, which
// a configuration cache entry stores: a run that reuses an entry runs no script, but runs the task, which writes the
// report of the run that stored that entry, whichever entry of the cache folder it is. A run that fails before the task
// leaves the last report. The parts stay in memory, and not in files of the work folder: a file that the configuration
// reads is an input of the configuration cache, and a part written anew each run would make every run miss it.
//
// The script reads nothing of a project's that the project may still set, and decides nothing about which projects took
// part, until Gradle computes the task's input: each build's part is a function that reads then which projects it has,
// which of them ran their script, each one's folder, build script and build folder, and which had tasks in the build's
// task graph, which is empty in a build that scheduled none. That is after the configuration
// ended, which Gradle guarantees: when the configuration cache stores the entry, once the task graph is calculated, or as
// the task runs. So a project that sets its build folder in a hook of its own, or finalizes it on the first read, and one
// that configure on demand evaluates only as the task graph is built, are reported as they end. The hooks keep only what
// the function cannot reach by itself: the build's settings and its root project, which Gradle hands to them. That every
// build's task graph is ready by the time the input is computed, so that its marks are in, is only observed.
val reportParts: java.util.concurrent.ConcurrentHashMap<String, java.util.function.Supplier<String?>> = run {
    val extra = generateSequence(gradle) { it.parent }.last().extensions.extraProperties
    if (gradle.parent == null) extra.set("oahuReportParts", java.util.concurrent.ConcurrentHashMap<String, java.util.function.Supplier<String?>>())
    // The map's and the function's classes are the JDK's, which every build's class loader shares, where a class of this
    // script is not.
    @Suppress("UNCHECKED_CAST")
    extra.get("oahuReportParts") as java.util.concurrent.ConcurrentHashMap<String, java.util.function.Supplier<String?>>
}
// A plugin build that nothing uses only evaluates its settings, and loads no project: its settings script took part all
// the same.
var reportRootProject: Project? = null

fun isField(text: String?) = text != null && text.none { it == '\t' || it == '\n' || it == '\r' }

// A build's part, or null when it cannot be reported: a project whose build folder has no value, as one set from an
// environment variable that is not set, or a path with a tab or a line break, which cannot be a field. The run then
// leaves no report, rather than one the .NET build would misread, and succeeds as it would without the report.
gradle.settingsEvaluated {
    val settings = this
    reportParts[gradle.buildPath] = java.util.function.Supplier {
        val projects = reportRootProject?.allprojects.orEmpty().filter { it.state.executed }.sortedBy { it.path }
        // A task's project, from its path, as :sub:compileJava, and not from Task.project, which is not for the
        // execution, when the input is computed without the configuration cache. The report's own task does not count
        // as a task of the main build's root project.
        val projectsWithTasks = gradle.taskGraph.allTasks.map { it.path }.filterNot { gradle.parent == null && it == ":oahuReport" }
            .map { it.substringBeforeLast(':').ifEmpty { ":" } }.toSet()
        val fields = listOf(listOf("build", settings.rootDir.path)) + projects.map {
            listOf("project", if (it.path in projectsWithTasks) "tasks" else "no-tasks", it.projectDir.path, it.buildFile.path,
                it.layout.buildDirectory.orNull?.asFile?.path)
        }
        if (fields.flatten().all(::isField)) fields.joinToString("") { it.joinToString("\t", postfix = "\n") } else null
    }
}
gradle.projectsLoaded { reportRootProject = rootProject }

if (gradle.parent == null) {
    gradle.startParameter.setTaskNames(gradle.startParameter.taskNames + ":oahuReport")
    val home = gradle.gradleUserHomeDir.path
    gradle.rootProject {
        val folder = File(oahuWork, "report")
        // Empty when the run cannot be reported. The main build's part comes first, as its build path, ":", sorts first.
        val text = providers.provider {
            val parts = reportParts.toSortedMap().values.map { it.get() }
            if (null in parts || !isField(home)) "" else "oahu-gradle-report\t1\nuser-home\t$home\n" + parts.joinToString("")
        }
        tasks.register("oahuReport") {
            inputs.property("report", text)
            outputs.file(File(folder, "current.txt"))
            doLast {
                val current = folder.toPath().resolve("current.txt")
                val report = text.get()
                if (report.isEmpty()) {
                    java.nio.file.Files.deleteIfExists(current)
                } else {
                    val next = folder.toPath().resolve("next.txt")
                    java.nio.file.Files.createDirectories(folder.toPath())
                    java.nio.file.Files.write(next, report.toByteArray(Charsets.UTF_8))
                    java.nio.file.Files.move(next, current, java.nio.file.StandardCopyOption.REPLACE_EXISTING, java.nio.file.StandardCopyOption.ATOMIC_MOVE)
                }
            }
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
