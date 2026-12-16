package conformance.limits

import java.nio.file.Files
import java.nio.file.Path
import java.nio.file.Paths
import org.junit.Assert.assertEquals
import org.junit.Test

/**
 * The class files this module's build wrote for the generated folders are those the emitter predicts for them, in
 * class-files.txt, which a test of the build tool writes; the emitter checks the length of each name it predicts.
 */
class ClassFilesTest {
    @Test
    fun theBuildWroteTheClassFilesTheEmitterPredicts() {
        // The folder the build compiled the generated classes into, which holds the conformance package.
        val root: Path = Paths.get(checkNotNull(javaClass.getResource("/conformance/names/Members.class")).toURI()).parent.parent.parent
        val written = Files.walk(root.resolve("conformance")).use { paths ->
            paths.filter { it.toString().endsWith(".class") }.map { root.relativize(it).joinToString("/") }.toList()
        }.sorted()
        val predicted = checkNotNull(javaClass.getResource("/class-files.txt")).readText().lines().filter { it.isNotEmpty() }

        assertEquals(predicted, written)
    }
}
