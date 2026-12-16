package conformance.screens

import java.nio.file.Files
import java.nio.file.Path
import java.nio.file.Paths
import org.junit.Assert.assertEquals
import org.junit.Test

/**
 * The class files this module's build wrote for the generated folder are those the emitter predicts for it, in
 * class-files.txt, which a test of the build tool writes. The folder is compiled with the module's own tests, so the
 * classes compared are those of each top-level class the emitter predicts: its nested classes and its lambdas.
 */
class ClassFilesTest {
    @Test
    fun theBuildWroteTheClassFilesTheEmitterPredicts() {
        // The folder the build compiled the generated classes into, which holds the conformance package.
        val root: Path = Paths.get(checkNotNull(javaClass.getResource("/conformance/screens/Welcome.class")).toURI()).parent.parent.parent
        val predicted = checkNotNull(javaClass.getResource("/class-files.txt")).readText().lines().filter { it.isNotEmpty() }
        val outer = predicted.map { it.removeSuffix(".class").substringBefore('$') }.toSet()
        val written = outer.map { root.resolve(it).parent }.toSet().flatMap { folder ->
            Files.list(folder).use { files ->
                files.map { root.relativize(it).joinToString("/") }
                    .filter { it.endsWith(".class") && it.removeSuffix(".class").substringBefore('$') in outer }
                    .toList()
            }
        }.sorted()

        assertEquals(predicted, written)
    }
}
