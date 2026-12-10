package com.adamessenmacher.oahu.runtime

import java.nio.ByteBuffer
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Test

class OahuReaderTest {
    @Test
    fun readsOnlyTheBorrowedWindowOfADirectBuffer() {
        val buffer = ByteBuffer.allocateDirect(6)
            .put(byteArrayOf(99, 1, 0xac.toByte(), 2, 0x80.toByte(), 0))
            .position(1).limit(5).asReadOnlyBuffer()
        val reader = OahuReader(buffer)
        assertEquals(1, reader.readCount())
        assertEquals(300uL, reader.readVarUInt())
        val failure = assertThrows(OahuFormatException::class.java) { reader.readCount() }
        assertEquals("varuint-truncated", failure.reason)
        assertEquals(3, failure.offset)
        assertEquals(1, reader.remaining)
        assertEquals(1, buffer.position())
        assertEquals(5, buffer.limit())
    }

    @Test
    fun countOverflowLeavesTheReaderAtTheStartOfTheCount() {
        val bytes = OahuWriter.encode {
            it.writeCount(42)
            it.writeVarUInt(ULong.MAX_VALUE)
        }
        val reader = OahuReader(ByteBuffer.wrap(bytes))
        assertEquals(42, reader.readCount())
        val failure = assertThrows(OahuFormatException::class.java) { reader.readCount() }
        assertEquals("count-too-large", failure.reason)
        assertEquals(1, failure.offset)
        assertEquals(10, reader.remaining)
    }
}
