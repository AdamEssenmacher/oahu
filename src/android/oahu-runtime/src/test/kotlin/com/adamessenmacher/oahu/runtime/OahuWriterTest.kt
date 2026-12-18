package com.adamessenmacher.oahu.runtime

import java.nio.ByteBuffer
import java.time.Instant
import java.time.LocalDate
import java.time.LocalTime
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

class OahuWriterTest {
    @Test
    fun fractionalMillisecondsRoundDownOnBothSidesOfTheEpoch() {
        for (value in listOf(Instant.EPOCH.minusNanos(1), Instant.EPOCH.plusNanos(999_999))) {
            val bytes = OahuWriter.encode { it.writeInstant(value) }
            val milliseconds = OahuReader(ByteBuffer.wrap(bytes)).readLong()
            assertEquals(if (value < Instant.EPOCH) -1L else 0L, milliseconds)
        }
    }

    @Test
    fun acceptsTheLastFractionOfTheLastMillisecond() {
        val value = Instant.parse("9999-12-31T23:59:59.999999999Z")
        val bytes = OahuWriter.encode { it.writeInstant(value) }
        assertEquals(253_402_300_799_999L, OahuReader(ByteBuffer.wrap(bytes)).readLong())
    }

    @Test
    fun refusesOutOfRangeInstantsEvenWhenTheirMillisecondsOverflow() {
        val before = Instant.parse("0001-01-01T00:00:00Z").minusNanos(1)
        val after = Instant.parse("+10000-01-01T00:00:00Z")
        for (value in listOf(Instant.MIN, before, after, Instant.MAX)) {
            val failure = assertThrows(OahuEncodingException::class.java) {
                OahuWriter.encode { it.writeInstant(value) }
            }
            assertEquals("instant-range", failure.reason)
        }
    }

    @Test
    fun daysRoundTripAtTheBoundsAndALeapDay() {
        for ((day, days) in listOf(
            LocalDate.of(1, 1, 1) to -719_162,
            LocalDate.of(1969, 12, 31) to -1,
            LocalDate.of(1970, 1, 1) to 0,
            LocalDate.of(2024, 2, 29) to 19_782,
            LocalDate.of(9999, 12, 31) to 2_932_896,
        )) {
            val bytes = OahuWriter.encode { it.writeDay(day) }
            assertEquals(days, OahuReader(ByteBuffer.wrap(bytes)).readInt())
            assertEquals(day, OahuReader(ByteBuffer.wrap(bytes)).readDay())
        }
    }

    @Test
    fun refusesDaysOutsideYearsOneThroughNineThousandNineHundredNinetyNine() {
        for (day in listOf(LocalDate.MIN, LocalDate.of(0, 12, 31), LocalDate.of(10000, 1, 1), LocalDate.MAX)) {
            var written: ByteArray? = null
            val failure = assertThrows(OahuEncodingException::class.java) {
                OahuWriter.encode {
                    it.writeCount(7)
                    try {
                        it.writeDay(day)
                    } finally {
                        written = it.output.toByteArray()
                    }
                }
            }
            assertEquals("day-range", failure.reason)
            assertArrayEquals(byteArrayOf(7), written)
        }
    }

    @Test
    fun timesRoundTripAtTheBounds() {
        for ((time, ticks) in listOf(
            LocalTime.MIDNIGHT to 0L,
            LocalTime.ofNanoOfDay(100) to 1L,
            LocalTime.NOON to 432_000_000_000L,
            LocalTime.ofNanoOfDay(86_399_999_999_900L) to 863_999_999_999L,
        )) {
            val bytes = OahuWriter.encode { it.writeTime(time) }
            assertEquals(ticks, OahuReader(ByteBuffer.wrap(bytes)).readLong())
            assertEquals(time, OahuReader(ByteBuffer.wrap(bytes)).readTime())
        }
    }

    @Test
    fun aPartOfATickRoundsDown() {
        for ((time, ticks) in listOf(
            LocalTime.MAX to 863_999_999_999L,
            LocalTime.ofNanoOfDay(1) to 0L,
            LocalTime.ofNanoOfDay(99) to 0L,
            LocalTime.ofNanoOfDay(33_300_000_000_050L) to 333_000_000_000L,
        )) {
            val bytes = OahuWriter.encode { it.writeTime(time) }
            assertEquals(ticks, OahuReader(ByteBuffer.wrap(bytes)).readLong())
        }
    }

    @Test
    fun everyColorComponentMustFitInOneByte() {
        for (bad in listOf(-1, 256)) {
            assertThrows(IllegalArgumentException::class.java) { OahuColor(bad, 0, 0) }
            assertThrows(IllegalArgumentException::class.java) { OahuColor(0, bad, 0) }
            assertThrows(IllegalArgumentException::class.java) { OahuColor(0, 0, bad) }
            assertThrows(IllegalArgumentException::class.java) { OahuColor(0, 0, 0, bad) }
        }
        assertEquals(255, OahuColor(0, 0, 0).alpha)
    }

    @Test
    fun bytesRoundTripAtTheLengthsWhereTheCountGrows() {
        for (length in listOf(0, 1, 127, 128, 16_383, 16_384, 1_048_577)) {
            val content = ByteArray(length) { (it * 31 + 7).toByte() }
            val bytes = OahuWriter.encode { it.writeBytes(OahuBytes(content)) }
            val countBytes = when {
                length < 128 -> 1
                length < 16_384 -> 2
                else -> 3
            }
            assertEquals("$length", countBytes + length, bytes.size)
            val reader = OahuReader(ByteBuffer.wrap(bytes))
            assertEquals(length, reader.readCount())
            assertArrayEquals("$length", content, bytes.copyOfRange(countBytes, bytes.size))
            val read = OahuReader(ByteBuffer.wrap(bytes)).let { it.readBytes().also { _ -> it.expectEnd() } }
            assertEquals("$length", OahuBytes(content), read)
            assertArrayEquals("$length", content, read.toByteArray())
        }
    }

    @Test
    fun bytesAreWrittenUnchangedAfterTheFieldsBeforeThem() {
        val bytes = OahuWriter.encode {
            it.writeString("a")
            it.writeBytes(OahuBytes(byteArrayOf(0xc3.toByte(), 0x28, 0, -1)))
            it.writeBytes(OahuBytes.EMPTY)
            it.writeBool(true)
        }
        assertEquals("0161" + "04c32800ff" + "00" + "01", bytes.toHexString())
    }

    @Test
    fun previewStatesWithEqualBytesAreTheSameValue() {
        fun preview(vararg content: Byte) = OahuWriter.encodePreview(true) { it.writeBytes(OahuBytes(content)) }
        assertEquals("020102", preview(1, 2).bytes.toHexString())
        assertTrue(preview(1, 2).sameValue(preview(1, 2)))
        assertFalse(preview(1, 2).sameValue(preview(1, 3)))
    }
}
