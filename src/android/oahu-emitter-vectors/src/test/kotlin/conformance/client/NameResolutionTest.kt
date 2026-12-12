@file:OptIn(OahuGeneratedApi::class)

package conformance.client

import com.adamessenmacher.oahu.runtime.OahuColor
import com.adamessenmacher.oahu.runtime.OahuGeneratedApi
import com.adamessenmacher.oahu.runtime.OahuReader
import com.adamessenmacher.oahu.runtime.OahuWriter
import conformance.values.VectorPort
import org.junit.Assert.assertEquals
import org.junit.Test

/**
 * The types of a contract whose names are those of what generated code refers to, from a package of their own: each
 * member is given to a value of its expected type, named in full, so a reference in generated code that resolved to
 * another declaration does not compile; and each value goes through its codec and back.
 */
class NameResolutionTest {
    @Test
    fun aRecordNamedStringHoldsKotlinStringsAndKeywordFields() {
        val text: conformance.names.String = conformance.names.String("v", 1, listOf("a"), listOf(conformance.names.String("w", 2, emptyList(), null)))
        val value: kotlin.String = text.value
        val number: kotlin.Int = text.`in`
        val words: kotlin.collections.List<kotlin.String> = text.`fun`
        val nested: kotlin.collections.List<conformance.names.String>? = text.`when`
        assertEquals(listOf("v", 1, listOf("a"), "w"), listOf(value, number, words, nested?.single()?.value))
        assertEquals(text, roundTrip(text, conformance.names.StringCodec::read, conformance.names.StringCodec::write))
    }

    // A case named as a record another case holds, and fields named as packages.
    @Test
    fun aCaseNamedAsARecordHoldsTheRecord() {
        val record: conformance.names.Destination = conformance.names.Destination("f", conformance.names.List(listOf(1, 2)))
        val case: conformance.names.Results.Destination = conformance.names.Results.Destination(record, "k")
        val held: conformance.names.Destination = case.where
        val items: kotlin.collections.List<kotlin.Int> = held.com.items
        val error: conformance.names.Results = conformance.names.Results.Error("m", conformance.names.Duration.Long)
        val kind: conformance.names.Duration? = (error as conformance.names.Results.Error).java
        assertEquals(listOf(1, 2), items)
        assertEquals(conformance.names.Duration.Long, kind)
        for (outcome in listOf(case, error)) {
            assertEquals(outcome, roundTrip(outcome, conformance.names.ResultsCodec::read, conformance.names.ResultsCodec::write))
        }
    }

    // A row's case named Companion, beside the row's key.
    @Test
    fun aRowsCaseNamedCompanionIsACaseWithItsKey() {
        val boxes: kotlin.collections.List<conformance.names.Box> = listOf(conformance.names.Box.Companion("k", 3, true), conformance.names.Box.Empty("e"))
        val size: kotlin.Int = (boxes[0] as conformance.names.Box.Companion).size
        val isSet: kotlin.Boolean = (boxes[0] as conformance.names.Box.Companion).`is`
        assertEquals(listOf<Any>(3, true, "k", "e"), listOf(size, isSet, boxes[0].key, boxes[1].key))
        for (box in boxes) assertEquals(box, roundTrip(box, conformance.names.BoxCodec::read, conformance.names.BoxCodec::write))
    }

    // Entries named as hard keywords, soft ones, the enum's own functions, Companion and the enum itself, each at its index.
    @Test
    fun anEnumsOddlyNamedEntriesAreItsEntriesInOrder() {
        val entries: kotlin.collections.List<conformance.names.Mode> = listOf(
            conformance.names.Mode.`when`, conformance.names.Mode.`fun`, conformance.names.Mode.`in`, conformance.names.Mode.`is`,
            conformance.names.Mode.`object`, conformance.names.Mode.values, conformance.names.Mode.valueOf,
            conformance.names.Mode.compareTo, conformance.names.Mode.Companion, conformance.names.Mode.Mode,
            conformance.names.Mode.value, conformance.names.Mode.data,
        )
        assertEquals(conformance.names.Mode.entries, entries)
        assertEquals(listOf("when", "fun", "in", "is", "object", "values", "valueOf", "compareTo", "Companion", "Mode", "value", "data"), entries.map { it.name })
        for ((index, entry) in entries.withIndex()) {
            val bytes = VectorPort.write { conformance.names.ModeCodec.write(it, entry) }.getOrThrow()
            assertEquals(index, bytes.single().toInt())
            assertEquals(entry, (VectorPort.read(bytes, conformance.names.ModeCodec::read) as VectorPort.Read.Value).value)
        }
    }

    // Fields named as a data class's own members and as hard keywords keep both: the field, and the member.
    @Test
    fun fieldsNamedAsADataClasssMembersKeepTheMembers() {
        val words = conformance.names.Words(1, 2, 3, 4, 5, 6, "t", true)
        val fields: kotlin.collections.List<Any> = listOf(words.copy, words.component1, words.hashCode, words.toString, words.equals, words.`class`, words.`this`, words.`super`)
        assertEquals(listOf<Any>(1, 2, 3, 4, 5, 6, "t", true), fields)
        assertEquals(words.copy(copy = 9).copy, 9)
        assertEquals(1, words.component1())
        assertEquals(conformance.names.Words(1, 2, 3, 4, 5, 6, "t", true).hashCode(), words.hashCode())
        assertEquals(words, roundTrip(words, conformance.names.WordsCodec::read, conformance.names.WordsCodec::write))
    }

    // Types named Unit, Any and Nothing beside Kotlin's.
    @Test
    fun typesNamedAsKotlinsOwnAreThePackages() {
        val units = listOf(conformance.names.Unit(conformance.names.Any.One, conformance.names.Nothing), conformance.names.Unit(conformance.names.Any.One, null))
        val nothing: conformance.names.Nothing? = units[0].nothing
        assertEquals(conformance.names.Nothing, nothing)
        for (unit in units) assertEquals(unit, roundTrip(unit, conformance.names.UnitCodec::read, conformance.names.UnitCodec::write))
    }

    // Types named as the runtime's, java.time's and Kotlin's own declarations, side by side with them.
    @Test
    fun typesNamedAsTheRuntimesAndThePlatformsStandApart() {
        val instant: conformance.names.Instant = conformance.names.Instant(
            java.time.Instant.ofEpochMilli(5),
            java.time.Duration.ofMillis(7),
            conformance.names.JvmField(OahuColor(1, 2, 3, 4)),
            conformance.names.OahuGeneratedApi.Val(1.5),
        )
        val at: java.time.Instant = instant.at
        val took: java.time.Duration = instant.took
        val color: OahuColor = instant.mark.`object`
        val number: kotlin.Double = (instant.api as conformance.names.OahuGeneratedApi.Val).`var`
        assertEquals(listOf<Any>(5L, 7L, 4, 1.5), listOf(at.toEpochMilli(), took.toMillis(), color.alpha, number))
        assertEquals(instant, roundTrip(instant, conformance.names.InstantCodec::read, conformance.names.InstantCodec::write))
        val kind: conformance.names.OahuReader = conformance.names.OahuReader.Other
        assertEquals(kind, roundTrip(kind, conformance.names.OahuReaderCodec::read, conformance.names.OahuReaderCodec::write))
    }

    private fun <T : Any> roundTrip(value: T, read: (OahuReader) -> T, write: (OahuWriter, T) -> Unit): Any? =
        (VectorPort.read(VectorPort.write { write(it, value) }.getOrThrow(), read) as VectorPort.Read.Value).value
}
