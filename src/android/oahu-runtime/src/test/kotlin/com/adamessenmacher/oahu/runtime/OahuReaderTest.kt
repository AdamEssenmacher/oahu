package com.adamessenmacher.oahu.runtime

import java.nio.ByteBuffer
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
import org.junit.Assert.assertThrows
import org.junit.Test

class OahuReaderTest {
    @Test
    fun anEarlyReturnFromACompositeCallbackCannotAcceptAMessage() {
        fun list(reader: OahuReader) {
            reader.readList<Int> { return }
        }
        fun nullable(reader: OahuReader) {
            reader.readNullable<Int> { return }
        }
        fun batch(reader: OahuReader) {
            reader.readBatch<Int> { return }
        }
        fun record(reader: OahuReader) {
            reader.nested { return }
        }
        for ((read, bytes) in listOf(
            ::list to byteArrayOf(1, 1, 0),
            ::nullable to byteArrayOf(1, 1, 0),
            ::batch to byteArrayOf(1, 0, 0, 1, 0),
            ::record to byteArrayOf(1, 0),
        )) {
            val reader = OahuReader(ByteBuffer.wrap(bytes))
            read(reader)
            assertEquals("\u0000", reader.readString())
            assertEquals(0, reader.remaining)
            val failure = assertThrows(read.name, IllegalStateException::class.java) { reader.expectEnd() }
            assertEquals("A codec left a composite value unfinished.", failure.message)
        }
    }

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
    fun aDayOrTimeOutOfRangeLeavesTheReaderAtTheStartOfTheField() {
        val cases = listOf<Triple<(OahuWriter) -> Unit, (OahuReader) -> Any, String>>(
            Triple({ it.writeInt(-719_163) }, { it.readDay() }, "day-range"),
            Triple({ it.writeInt(2_932_897) }, { it.readDay() }, "day-range"),
            Triple({ it.writeLong(-1) }, { it.readTime() }, "time-range"),
            Triple({ it.writeLong(864_000_000_000) }, { it.readTime() }, "time-range"),
        )
        for ((write, read, reason) in cases) {
            val bytes = OahuWriter.encode {
                it.writeCount(42)
                write(it)
            }
            val reader = OahuReader(ByteBuffer.wrap(bytes))
            assertEquals(42, reader.readCount())
            val failure = assertThrows(OahuFormatException::class.java) { read(reader) }
            assertEquals(reason, failure.reason)
            assertEquals(1, failure.offset)
            assertEquals(bytes.size - 1, reader.remaining)
        }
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

    @Test
    fun mixedFieldsRoundTripThroughAReadOnlyWindow() {
        val bytes = OahuWriter.encode {
            it.writeString("A\u0000🍍")
            it.writeBool(true)
            it.writeDouble(-17.25)
            it.writeInt(Int.MIN_VALUE)
            it.writeLong(Long.MAX_VALUE)
            it.writeString("")
        }
        val buffer = ByteBuffer.allocateDirect(bytes.size + 2)
            .put(99).put(bytes).put(99).position(1).limit(bytes.size + 1).asReadOnlyBuffer()
        val reader = OahuReader(buffer)
        assertEquals("A\u0000🍍", reader.readString())
        assertEquals(true, reader.readBool())
        assertEquals(-17.25, reader.readDouble(), 0.0)
        assertEquals(Int.MIN_VALUE, reader.readInt())
        assertEquals(Long.MAX_VALUE, reader.readLong())
        assertEquals("", reader.readString())
        reader.expectEnd()
        assertEquals(1, buffer.position())
        assertEquals(bytes.size + 1, buffer.limit())
    }

    @Test
    fun aStringCannotBorrowAContinuationByteFromTheNextField() {
        val reader = OahuReader(ByteBuffer.wrap(byteArrayOf(0, 1, 0xc2.toByte(), 0x80.toByte())))
        assertEquals(false, reader.readBool())
        val failure = assertThrows(OahuFormatException::class.java) { reader.readString() }
        assertEquals("string-utf8", failure.reason)
        assertEquals(1, failure.offset)
        assertEquals(3, reader.remaining)
    }

    @Test
    fun aBytesValueDoesNotKeepTheMessagesBuffer() {
        val message = byteArrayOf(3, 1, 2, 3, 2, 4, 5)
        val reader = OahuReader(ByteBuffer.wrap(message))
        val first = reader.readBytes()
        val second = reader.readBytes()
        reader.expectEnd()
        message.fill(9)
        assertEquals(OahuBytes(byteArrayOf(1, 2, 3)), first)
        assertEquals(OahuBytes(byteArrayOf(4, 5)), second)
        assertArrayEquals(byteArrayOf(1, 2, 3), first.toByteArray())
        assertEquals(2, second.asByteBuffer().capacity())
    }

    @Test
    fun anEmptyBytesValueIsTheSharedEmptyValue() {
        val reader = OahuReader(ByteBuffer.wrap(byteArrayOf(0)))
        assertSame(OahuBytes.EMPTY, reader.readBytes())
        reader.expectEnd()
    }

    @Test
    fun readsBytesFromTheBorrowedWindowOfADirectBuffer() {
        val buffer = ByteBuffer.allocateDirect(6)
            .put(byteArrayOf(99, 2, 0xde.toByte(), 0xad.toByte(), 0, 99))
            .position(1).limit(5).asReadOnlyBuffer()
        val reader = OahuReader(buffer)
        assertEquals(OahuBytes(byteArrayOf(0xde.toByte(), 0xad.toByte())), reader.readBytes())
        assertSame(OahuBytes.EMPTY, reader.readBytes())
        reader.expectEnd()
        assertEquals(1, buffer.position())
        assertEquals(5, buffer.limit())
    }

    @Test
    fun aRejectedBytesValueLeavesTheReaderAtItsLength() {
        val cases = listOf<Pair<(OahuWriter) -> Unit, String>>(
            { w: OahuWriter -> w.writeCount(2); w.writeBool(true) } to "bytes-length-exceeds-bytes",
            { w: OahuWriter -> w.writeCount(1) } to "bytes-length-exceeds-bytes",
            { w: OahuWriter -> w.writeCount(128); repeat(127) { w.writeBool(true) } } to "bytes-length-exceeds-bytes",
            { w: OahuWriter -> w.writeVarUInt(Int.MAX_VALUE.toULong() + 1uL) } to "count-too-large",
        )
        for ((write, reason) in cases) {
            val bytes = OahuWriter.encode {
                it.writeCount(42)
                write(it)
            }
            val reader = OahuReader(ByteBuffer.wrap(bytes))
            assertEquals(42, reader.readCount())
            val failure = assertThrows(reason, OahuFormatException::class.java) { reader.readBytes() }
            assertEquals(reason, failure.reason)
            assertEquals(1, failure.offset)
            assertEquals(bytes.size - 1, reader.remaining)
        }
    }

    @Test
    fun aBytesValuesLengthCutShortIsATruncatedCount() {
        val reader = OahuReader(ByteBuffer.wrap(byteArrayOf(0, 0x80.toByte())))
        assertEquals(false, reader.readBool())
        val failure = assertThrows(OahuFormatException::class.java) { reader.readBytes() }
        assertEquals("varuint-truncated", failure.reason)
        assertEquals(1, failure.offset)
        assertEquals(1, reader.remaining)
    }

    @Test
    fun bytesRoundTripAsNullableValuesAndListItems() {
        val items = listOf(OahuBytes.EMPTY, OahuBytes(byteArrayOf(0xab.toByte())), OahuBytes(byteArrayOf(1, 2)))
        val bytes = OahuWriter.encode { writer ->
            writer.writeNullable<OahuBytes>(null) { w, value -> w.writeBytes(value) }
            writer.writeNullable(OahuBytes.EMPTY) { w, value -> w.writeBytes(value) }
            writer.writeList(items) { w, value -> w.writeBytes(value) }
        }
        assertEquals("00" + "0100" + "030001ab020102", bytes.toHexString())
        val reader = OahuReader(ByteBuffer.wrap(bytes))
        assertNull(reader.readNullable { it.readBytes() })
        assertEquals(OahuBytes.EMPTY, reader.readNullable { it.readBytes() })
        assertEquals(items, reader.readList { it.readBytes() })
        reader.expectEnd()
    }
}
