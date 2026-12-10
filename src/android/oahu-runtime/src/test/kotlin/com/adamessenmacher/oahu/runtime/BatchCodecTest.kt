package com.adamessenmacher.oahu.runtime

import java.nio.ByteBuffer
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Test

class BatchCodecTest {
    private data class Row(val key: String, val title: String)

    private fun writeRow(writer: OahuWriter, row: Row) = writer.nested {
        writer.writeString(row.key)
        writer.writeString(row.title)
    }

    private fun readRow(reader: OahuReader): Row = reader.nested {
        Row(reader.readString(), reader.readString())
    }

    @Test
    fun replayAndChangesUseTheSameTypedRowCodec() {
        val operations = listOf(
            ListOp.Clear,
            ListOp.Insert(0, Row("🍍", "First")),
            ListOp.Insert(1, Row("", "Second")),
            ListOp.Move(0, 1),
            ListOp.Replace(1, Row("🍍", "Edited")),
            ListOp.Remove(0),
        )
        val bytes = OahuWriter.encode { it.writeBatch(operations, Row::key, ::writeRow) }
        val reader = OahuReader(ByteBuffer.wrap(bytes))
        assertEquals(operations, reader.readBatch(::readRow))
        reader.expectEnd()
    }

    @Test
    fun aMalformedSecondTagReportsItsOwnOffset() {
        val reader = OahuReader(ByteBuffer.wrap(byteArrayOf(2, 4, 5)))
        val failure = assertThrows(OahuFormatException::class.java) { reader.readBatch(::readRow) }
        assertEquals("tag-range", failure.reason)
        assertEquals(2, failure.offset)
        assertEquals(1, reader.remaining)
    }

    @Test
    fun decodingLeavesValidationAgainstTheCurrentListToTheConnection() {
        val operations = listOf(ListOp.Clear, ListOp.Remove(0))
        val bytes = OahuWriter.encode { it.writeBatch(operations, Row::key, ::writeRow) }
        val reader = OahuReader(ByteBuffer.wrap(bytes))
        assertEquals(operations, reader.readBatch(::readRow))
        reader.expectEnd()
    }

    @Test
    fun refusesAnInvalidKeyBeforeInvokingTheRowCodec() {
        val operations = listOf(ListOp.Clear, ListOp.Insert(0, Row("a\uD800b", "Bad key")))
        val failure = assertThrows(OahuEncodingException::class.java) {
            OahuWriter.encode { writer ->
                writer.writeBatch(operations, Row::key) { _, _ -> error("The row codec must not run.") }
            }
        }
        assertEquals("row-key", failure.reason)
    }
}
