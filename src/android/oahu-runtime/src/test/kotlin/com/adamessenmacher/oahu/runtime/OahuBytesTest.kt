package com.adamessenmacher.oahu.runtime

import java.nio.ReadOnlyBufferException
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNotSame
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

class OahuBytesTest {
    @Test
    fun theConstructorCopiesSoChangingTheSourceChangesNothing() {
        val source = byteArrayOf(1, 2, 3)
        val value = OahuBytes(source)
        source[0] = 9
        assertArrayEquals(byteArrayOf(1, 2, 3), value.toByteArray())
        assertEquals(1.toByte(), value[0])
    }

    @Test
    fun theConstructorTakesTheRangeItIsGiven() {
        val source = byteArrayOf(0, 1, 2, 3, 4)
        assertArrayEquals(byteArrayOf(1, 2), OahuBytes(source, 1, 2).toByteArray())
        assertArrayEquals(byteArrayOf(3, 4), OahuBytes(source, 3).toByteArray())
        assertTrue(OahuBytes(source, 5).isEmpty())
        assertTrue(OahuBytes(source, 2, 0).isEmpty())
        val tail = OahuBytes(source, 3)
        source[4] = 9
        assertEquals(4.toByte(), tail[1])
    }

    @Test
    fun theConstructorRefusesARangeOutsideTheArray() {
        val source = ByteArray(4)
        for ((offset, length) in listOf(
            -1 to 1,
            0 to -1,
            0 to 5,
            3 to 2,
            5 to 0,
            1 to Int.MAX_VALUE, // offset + length overflows to a negative sum.
            Int.MAX_VALUE to 1,
            Int.MIN_VALUE to 0,
        )) {
            val failure = assertThrows("$offset, $length", IllegalArgumentException::class.java) {
                OahuBytes(source, offset, length)
            }
            assertEquals(
                "The range of $length bytes from offset $offset is not within an array of 4 bytes.",
                failure.message,
            )
        }
        assertThrows(IllegalArgumentException::class.java) { OahuBytes(source, 5) }
        assertThrows(IllegalArgumentException::class.java) { OahuBytes(source, -1) }
    }

    @Test
    fun sizeIsEmptyAndGet() {
        val value = OahuBytes(byteArrayOf(7, -1))
        assertEquals(2, value.size)
        assertFalse(value.isEmpty())
        assertEquals((-1).toByte(), value[1])
        assertThrows(IndexOutOfBoundsException::class.java) { value[2] }
        assertThrows(IndexOutOfBoundsException::class.java) { value[-1] }
        assertEquals(0, OahuBytes.EMPTY.size)
        assertTrue(OahuBytes.EMPTY.isEmpty())
        assertEquals(OahuBytes.EMPTY, OahuBytes(ByteArray(0)))
    }

    @Test
    fun toByteArrayReturnsANewCopyEachTime() {
        val value = OahuBytes(byteArrayOf(1, 2))
        val first = value.toByteArray()
        val second = value.toByteArray()
        assertNotSame(first, second)
        first[0] = 9
        assertArrayEquals(byteArrayOf(1, 2), second)
        assertArrayEquals(byteArrayOf(1, 2), value.toByteArray())
    }

    @Test
    fun asByteBufferIsReadOnlyAndHidesTheArray() {
        val value = OahuBytes(byteArrayOf(1, 2, 3))
        val buffer = value.asByteBuffer()
        assertTrue(buffer.isReadOnly)
        assertFalse(buffer.hasArray())
        assertThrows(ReadOnlyBufferException::class.java) { buffer.array() }
        assertThrows(ReadOnlyBufferException::class.java) { buffer.put(0, 9) }
        assertEquals(0, buffer.position())
        assertEquals(3, buffer.remaining())
        assertArrayEquals(byteArrayOf(1, 2, 3), value.toByteArray())
    }

    @Test
    fun buffersFromSeparateCallsHavePositionsOfTheirOwn() {
        val value = OahuBytes(byteArrayOf(1, 2, 3))
        val first = value.asByteBuffer()
        val second = value.asByteBuffer()
        assertEquals(1.toByte(), first.get())
        assertEquals(2.toByte(), first.get())
        assertEquals(0, second.position())
        assertEquals(1.toByte(), second.get())
        assertEquals(0, value.asByteBuffer().position())
    }

    @Test
    fun valuesAreEqualByContent() {
        val a = OahuBytes(byteArrayOf(1, 2, 3))
        val b = OahuBytes(byteArrayOf(0, 1, 2, 3), 1)
        assertEquals(a, b)
        assertEquals(a.hashCode(), b.hashCode())
        assertNotEquals(a, OahuBytes(byteArrayOf(1, 2, 4)))
        assertNotEquals(a, OahuBytes(byteArrayOf(1, 2)))
        assertNotEquals(OahuBytes(byteArrayOf(1, 2)), a)
        assertNotEquals(a, OahuBytes.EMPTY)
        assertFalse(a.equals(byteArrayOf(1, 2, 3)))
        assertFalse(a.equals(null))
    }

    private data class Holder(val name: String, val content: OahuBytes)

    @Test
    fun aDataClassThatHoldsOneComparesByContent() {
        val first = Holder("a", OahuBytes(byteArrayOf(1, 2)))
        val second = Holder("a", OahuBytes(byteArrayOf(1, 2)))
        assertEquals(first, second)
        assertEquals(first.hashCode(), second.hashCode())
        assertNotEquals(first, Holder("a", OahuBytes(byteArrayOf(1, 3))))
    }

    @Test
    fun toStringGivesTheLengthAndNeverTheContent() {
        assertEquals("OahuBytes(0 bytes)", OahuBytes.EMPTY.toString())
        assertEquals("OahuBytes(1 byte)", OahuBytes(byteArrayOf(0x41)).toString())
        assertEquals("OahuBytes(1024 bytes)", OahuBytes(ByteArray(1024) { 0x41 }).toString())
        val secret = "hunter2".toByteArray()
        val text = OahuBytes(secret).toString()
        assertEquals("OahuBytes(7 bytes)", text)
        assertFalse(text.contains("hunter2"))
        assertEquals("Holder(name=a, content=OahuBytes(7 bytes))", Holder("a", OahuBytes(secret)).toString())
    }
}
