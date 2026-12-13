package devices.load

import java.io.File
import java.net.URLClassLoader
import java.nio.file.Files
import java.util.zip.ZipFile
import org.junit.Assert.assertEquals
import org.junit.Test

/**
 * Each class the Kotlin emitter predicts for the generated types of oahu-device-names, at each stage of that library's
 * Android build: in the Kotlin compiler's class folder, in the AAR, loaded from the AAR, and used. Each stage writes
 * each class's result to a file of its own in the folder the property devices.results names, then fails listing every
 * class it lacks, so a run reports every stage and every class. A folder is read by listing it, not by asking whether
 * a path exists: on Windows a path named as a device exists whether or not a file was written.
 */
class DeviceNamesTest {
    private val expected: List<String> =
        javaClass.getResource("/class-files.txt")!!.readText().lines().filter { it.isNotEmpty() }

    @Test
    fun each_class_is_in_the_compiler_s_class_folder() {
        val folder = File(System.getProperty("devices.classes")).toPath()
        val listed = Files.walk(folder).use { paths ->
            paths.filter { Files.isRegularFile(it) }.map { folder.relativize(it).toString().replace(File.separatorChar, '/') }.toList()
        }.toSet()
        check("folder", expected.associateWith { if (it in listed) PRESENT else "missing" })
    }

    @Test
    fun each_class_is_in_the_aar() {
        val entries = ZipFile(classesJar()).use { zip -> zip.entries().asSequence().map { it.name }.toSet() }
        check("aar", expected.associateWith { if (it in entries) PRESENT else "missing" })
    }

    @Test
    fun each_class_loads_from_the_aar_and_is_used() {
        URLClassLoader(arrayOf(classesJar().toURI().toURL()), javaClass.classLoader).use { loader ->
            val loaded = expected.associateWith { path ->
                runCatching { Class.forName(className(path), true, loader) }.fold({ PRESENT }, { "failed: $it" })
            }

            // Use returns the name of each type and model it used; a codec, a case's union or a model's nested class
            // is used through them.
            val used = runCatching {
                val use = Class.forName("devices.use.Use", true, loader)
                @Suppress("UNCHECKED_CAST")
                (use.getMethod("all").invoke(use.getField("INSTANCE").get(null)) as List<String>).toSet()
            }
            val usedResults = expected.associateWith { path ->
                used.fold(
                    { names -> if (usedName(path)?.let { it in names } != false) PRESENT else "not used" },
                    { "failed: ${it.cause ?: it}" },
                )
            }
            write("load", loaded)
            write("use", usedResults)
            assertEquals("classes that did not load or were not used", emptyMap<String, String>(), (loaded + usedResults).filterValues { it != PRESENT })
        }
    }

    private fun check(stage: String, results: Map<String, String>) {
        write(stage, results)
        assertEquals("classes missing at stage $stage", emptyList<String>(), results.filterValues { it != PRESENT }.keys.toList())
    }

    // One line per class: its file in the build's output and its result at the stage.
    private fun write(stage: String, results: Map<String, String>) {
        val folder = File(System.getProperty("devices.results")).apply { mkdirs() }
        File(folder, "$stage.tsv").writeText(results.entries.joinToString("") { "${it.key}\t${it.value}\n" })
    }

    private fun className(path: String) = path.removeSuffix(".class").replace('/', '.')

    // The name Use reports for a class file: a type or a model by its own, a union by its case's; null for a class Use
    // reaches only through another, a codec, a contract of types or a nested class.
    private fun usedName(path: String): String? {
        val name = className(path)
        val simple = name.substringAfterLast('.')
        return when {
            '$' in simple || simple.endsWith("Codec") || simple in setOf("Records", "Capitals", "Enums", "Unions") -> null
            name.startsWith("devices.unions.") -> "$name\$Case"
            else -> name
        }
    }

    // The AAR's classes.jar, copied out to a file a class loader reads.
    private fun classesJar(): File {
        val jar = File.createTempFile("devices", ".jar").apply { deleteOnExit() }
        ZipFile(System.getProperty("devices.aar")).use { aar ->
            aar.getInputStream(aar.getEntry("classes.jar")).use { input -> jar.outputStream().use { input.copyTo(it) } }
        }
        return jar
    }

    private companion object {
        const val PRESENT = "ok"
    }
}
