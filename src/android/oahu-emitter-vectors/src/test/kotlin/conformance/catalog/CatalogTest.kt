package conformance.catalog

import com.adamessenmacher.oahu.runtime.OahuBytes
import com.adamessenmacher.oahu.runtime.OahuColor
import java.time.Duration
import java.time.Instant
import java.time.LocalDate
import java.time.LocalTime
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

// The preview catalog of the Catalog contract, generated from two previews whose replays C#'s own writer encoded, as
// CatalogConformance.cs in the build tool's tests says: each entry's model reads what C# wrote.
class CatalogTest {
    // The entries are the previews, in order of their IDs, with their IDs and titles; a title keeps every character
    // the literal escapes.
    @Test
    fun the_entries_are_the_previews_with_their_ids_and_titles() {
        assertEquals(listOf(CatalogPreviews.Empty, CatalogPreviews.Filled), CatalogPreviews.entries)
        assertEquals(listOf("catalog-empty", "catalog-filled"), CatalogPreviews.entries.map { it.id })
        assertEquals("Empty", CatalogPreviews.Empty.title)
        assertEquals("Every kind: \"quoted\" \\ \$dollar \\(paren) é中😀\t", CatalogPreviews.Filled.title)
    }

    // Every value kind reads as C# wrote it.
    @Test
    fun the_filled_preview_reads_every_value_as_csharp_wrote_it() {
        val model = CatalogPreviews.Filled.model()

        assertEquals(true, model.flag)
        assertEquals(-42, model.count)
        assertEquals(9_000_000_000_123L, model.total)
        assertEquals(2.5, model.ratio, 0.0)
        assertEquals("Grüße", model.name)
        assertEquals(Instant.parse("2024-05-06T07:08:09.123Z"), model.at)
        assertEquals(Duration.ofMinutes(90).plusNanos(100), model.took)
        assertEquals(OahuColor(10, 20, 30, 40), model.tint)
        assertEquals(CatalogShape.Square(7), model.shape)
        assertEquals(CatalogSize.Large, model.size)
        assertEquals(CatalogSpot(3, null), model.spot)
        assertEquals("present", model.note)
        assertEquals(listOf(listOf(1, 2), null, emptyList<Int>()), model.lists)
        assertEquals("Draft", model.title)
        assertEquals(listOf(CatalogRow("a", "Alpha"), CatalogRow("b", "Beta")), model.rows)
        assertEquals(LocalDate.of(2024, 2, 29), model.due)
        assertEquals(LocalTime.ofNanoOfDay(86_399_999_999_900), model.alarm)
        // Its base64 is in two of the catalog's string constants, which the read joins.
        assertEquals(OahuBytes(ByteArray(49_152) { it.toByte() }), model.picture)
        model._close()
    }

    @Test
    fun the_empty_preview_reads_the_least_values() {
        val model = CatalogPreviews.Empty.model()

        assertEquals(false, model.flag)
        assertEquals(0, model.count)
        assertEquals(0.0, model.ratio, 0.0)
        assertEquals("", model.name)
        assertEquals(Instant.EPOCH, model.at)
        assertEquals(Duration.ZERO, model.took)
        assertEquals(OahuColor(0, 0, 0), model.tint)
        assertEquals(CatalogShape.Circle(1.5), model.shape)
        assertEquals(CatalogSize.Small, model.size)
        assertEquals(CatalogSpot(0, 5), model.spot)
        assertNull(model.note)
        assertEquals(emptyList<List<Int>?>(), model.lists)
        assertEquals(emptyList<CatalogRow>(), model.rows)
        assertEquals(LocalDate.of(1, 1, 1), model.due)
        assertEquals(LocalTime.MIDNIGHT, model.alarm)
        assertEquals(OahuBytes.EMPTY, model.picture)
        model._close()
    }

    // An edit is accepted as proposed, as the catalog answers each editable before configure runs.
    @Test
    fun an_edit_is_accepted_as_proposed() {
        val model = CatalogPreviews.Filled.model()
        model.title = "Renamed"

        assertEquals("Renamed", model.title)
        model._close()
    }

    // Configure runs after the captured values, so what it seeds or answers is what the model has.
    @Test
    fun configure_runs_after_the_values() {
        val model = CatalogPreviews.Filled.model {
            setTitle("Configured")
            onTitle { it.uppercase() }
        }
        assertEquals("Configured", model.title)

        model.title = "loud"
        assertEquals("LOUD", model.title)
        model._close()
    }
}
