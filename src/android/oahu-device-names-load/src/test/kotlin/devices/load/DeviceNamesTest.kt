package devices.load

import java.io.File
import java.net.URLClassLoader
import java.nio.file.Files
import java.util.zip.ZipFile
import org.junit.Assert.assertEquals
import org.junit.Test

/**
 * Each class the Kotlin emitter predicts for the generated types of oahu-device-names, at each stage of that library's
 * Android build: in the Kotlin compiler's class folder, in the AAR, and loaded from the AAR and used. Each stage lists
 * every class it lacks, so a run reports all three stages. A folder is read by listing it, not by asking whether a
 * path exists: on Windows a path named as a device exists whether or not a file was written.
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
        assertEquals("missing from $folder", emptyList<String>(), expected.filterNot { it in listed })
    }

    @Test
    fun each_class_is_in_the_aar() {
        val entries = classesJar().let { jar -> ZipFile(jar).use { zip -> zip.entries().asSequence().map { it.name }.toSet() } }
        assertEquals("missing from the AAR's classes.jar", emptyList<String>(), expected.filterNot { it in entries })
    }

    @Test
    fun each_class_loads_from_the_aar_and_is_used() {
        URLClassLoader(arrayOf(classesJar().toURI().toURL()), javaClass.classLoader).use { loader ->
            val failed = expected.mapNotNull { path ->
                val name = path.removeSuffix(".class").replace('/', '.')
                runCatching { Class.forName(name, true, loader) }.exceptionOrNull()?.let { "$name: $it" }
            }
            assertEquals("classes that did not load", emptyList<String>(), failed)

            val use = Class.forName("devices.use.Use", true, loader)
            @Suppress("UNCHECKED_CAST")
            val used = use.getMethod("all").invoke(use.getField("INSTANCE").get(null)) as List<String>
            val types = expected.map { it.removeSuffix(".class").replace('/', '.') }
                .filter { '$' !in it && !it.endsWith("Codec") && it.substringAfterLast('.') !in setOf("Records", "Capitals", "Enums", "Unions") }
                .map { name -> if (name.startsWith("devices.unions.")) "$name\$Case" else name }
            assertEquals(types.sorted(), used.sorted())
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
}
