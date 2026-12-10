package com.adamessenmacher.oahu.runtime

import java.nio.ByteBuffer
import java.time.Instant
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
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
    fun everyColorComponentMustFitInOneByte() {
        for (bad in listOf(-1, 256)) {
            assertThrows(IllegalArgumentException::class.java) { OahuColor(bad, 0, 0) }
            assertThrows(IllegalArgumentException::class.java) { OahuColor(0, bad, 0) }
            assertThrows(IllegalArgumentException::class.java) { OahuColor(0, 0, bad) }
            assertThrows(IllegalArgumentException::class.java) { OahuColor(0, 0, 0, bad) }
        }
        assertEquals(255, OahuColor(0, 0, 0).alpha)
    }
}
