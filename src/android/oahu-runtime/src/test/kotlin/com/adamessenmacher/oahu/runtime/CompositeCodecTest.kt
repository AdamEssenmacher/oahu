package com.adamessenmacher.oahu.runtime

import java.nio.ByteBuffer
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Test

class CompositeCodecTest {
    @Test
    fun typedCodecsCanComposeListAndNullableFields() {
        val values = listOf("first", null, "", "last")
        val bytes = OahuWriter.encode { writer ->
            writer.writeList(values) { w, value -> w.writeNullable(value, OahuWriter::writeString) }
        }
        val reader = OahuReader(ByteBuffer.wrap(bytes))
        assertEquals(values, reader.readList { it.readNullable(OahuReader::readString) })
        reader.expectEnd()
    }

    @Test
    fun rejectsImpossibleLengthsBeforeCallingTheItemCodec() {
        val bytes = OahuWriter.encode { it.writeCount(Int.MAX_VALUE) }
        val reader = OahuReader(ByteBuffer.wrap(bytes))
        val failure = assertThrows(OahuFormatException::class.java) {
            reader.readList { error("The item codec must not run.") }
        }
        assertEquals("list-count-exceeds-bytes", failure.reason)
        assertEquals(bytes.size, reader.remaining)
    }

    @Test
    fun aCodecThatConsumesNoBytesCannotBeAListItemCodec() {
        val reader = OahuReader(ByteBuffer.wrap(byteArrayOf(1, 0)))
        assertThrows(IllegalStateException::class.java) { reader.readList { Unit } }
        assertThrows(IllegalStateException::class.java) {
            OahuWriter.encode { it.writeList(listOf(Unit)) { _, _ -> } }
        }
    }

    @Test
    fun theWriterRejectsUndeclaredIndices() {
        for (index in listOf(-1, 3)) {
            assertThrows(IllegalArgumentException::class.java) {
                OahuWriter.encode { it.writeIndex(index, 3) }
            }
        }
    }
}
