package conformance.longest

import java.nio.file.Files
import java.nio.file.Path
import java.nio.file.Paths
import java.util.Locale
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertSame
import org.junit.Test

// The generated declarations at the longest names the emitter accepts, as KotlinLongestNamesFixture names them: a record
// and an enum of 200 characters, the longest source file stem; a union of 200 characters whose case's class file, of
// the union's name, $, the case's and .class, has the 255 characters a build can write; a union of one letter with the
// longest case it may have; and a model of 186 characters, whose screen provider's source file stem is 200, with a
// preview catalog of 300 entries.
internal typealias LongestRecord = LongestRecordrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrrr
internal typealias LongestEnum = LongestEnumeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee
internal typealias LongestUnion = LongestUnionuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuu
internal typealias LongestUnionCase = LongestUnionuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuuu.LongestUnionCasecccccccccccccccccccccccccccccccc
internal typealias LongestShortCase = L.LongestCasecccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc
internal typealias LongestModel = LongestModelmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmm
internal typealias LongestModelPreviews = LongestModelmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmPreviews

/**
 * The emitter's output at its longest accepted names compiles to loose class files of those names, which load and work:
 * each class file the emitter predicts is the one the build wrote, each loads by its name, and the model, built on the
 * preview port, reads back each value its preview wrote through the codecs.
 */
class LongestNamesTest {
    @Test
    fun theBuildWroteTheClassFilesTheEmitterPredicts() {
        assertEquals(predicted(), written())
        assertEquals(255, written().maxOf { it.substringAfterLast('/').length })
    }

    @Test
    fun eachPredictedClassLoadsByItsName() {
        val loader = javaClass.classLoader
        for (file in predicted()) {
            val name = file.removeSuffix(".class").replace('/', '.')
            assertEquals(name, Class.forName(name, true, loader).name)
        }
    }

    @Test
    fun theModelReadsBackEachValueItsPreviewWrote() {
        val pings = mutableListOf<Int>()
        val model = LongestModel.preview {
            setOfRecord(LongestRecord(1))
            setOfEnum(LongestEnum.Second)
            setOfUnion(LongestUnionCase(2))
            setOfShort(LongestShortCase(3))
            setTitle("first")
            setRows(listOf(Row("a", 4)))
            onTitle { it.uppercase() }
            onPing { pings.add(it) }
        }

        assertEquals(LongestRecord(1), model.ofRecord)
        assertSame(LongestEnum.Second, model.ofEnum)
        assertEquals(LongestUnionCase(2), model.ofUnion)
        assertEquals(LongestShortCase(3), model.ofShort)
        assertEquals(listOf(Row("a", 4)), model.rows)
        model.title = "second"
        assertEquals("SECOND", model.title)
        model.ping(5)
        assertEquals(listOf(5), pings)
        // The preview runs an awaited call as it runs any, and its work is over when the handler returns.
        runBlocking { model.awaitPing(6) }
        assertEquals(listOf(5, 6), pings)
        model._close()
    }

    // The model's catalog of 300 previews, KotlinLongestNamesFixture.PreviewCount, in one class: each entry builds its
    // model with the values of its own number.
    @Test
    fun eachOfTheCatalogsPreviewsBuildsItsModel() {
        assertEquals(300, LongestModelPreviews.entries.size)
        for ((number, entry) in LongestModelPreviews.entries.withIndex()) {
            assertEquals("longest-%03d".format(Locale.ROOT, number), entry.id)
            assertEquals("Preview $number", entry.title)
            val model = entry.model()
            assertEquals(LongestRecord(number), model.ofRecord)
            assertSame(LongestEnum.entries[number % 2], model.ofEnum)
            assertEquals(LongestUnionCase(number), model.ofUnion)
            assertEquals(LongestShortCase(number), model.ofShort)
            assertEquals("Preview $number", model.title)
            assertEquals(listOf(Row("a", number)), model.rows)
            model._close()
        }
    }

    private fun predicted(): List<String> =
        checkNotNull(javaClass.getResource("/class-files.txt")).readText().lines().filter { it.isNotEmpty() }

    // The class files under the folder the build compiled the generated package into.
    private fun written(): List<String> {
        val root: Path = Paths.get(checkNotNull(javaClass.getResource("/conformance/longest/Row.class")).toURI()).parent.parent.parent
        return Files.walk(root.resolve("conformance")).use { paths ->
            paths.filter { it.toString().endsWith(".class") }.map { root.relativize(it).joinToString("/") }.toList()
        }.sorted()
    }
}
