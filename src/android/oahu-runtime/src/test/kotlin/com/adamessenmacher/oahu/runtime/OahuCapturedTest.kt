@file:OptIn(OahuGeneratedApi::class)

package com.adamessenmacher.oahu.runtime

import java.util.Base64
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Test

// The values a generated preview catalog carries, decoded as OahuCaptured decodes them.
class OahuCapturedTest {
    private data class Row(val key: String, val title: String)

    private fun writeRow(writer: OahuWriter, row: Row) = writer.nested {
        writer.writeString(row.key)
        writer.writeString(row.title)
    }

    private fun readRow(reader: OahuReader): Row = reader.nested { Row(reader.readString(), reader.readString()) }

    private fun base64(write: (OahuWriter) -> Unit): String = Base64.getEncoder().encodeToString(OahuWriter.encode(write))

    private fun batch(operations: List<ListOp<Row>>) = base64 { it.writeBatch(operations, Row::key, ::writeRow) }

    @Test
    fun aValueIsTheWholeMessageOfItsPiecesJoined() {
        val text = base64 { it.writeString("a long enough text") }

        assertEquals("a long enough text", OahuCaptured.value(text) { it.readString() })
        assertEquals("a long enough text", OahuCaptured.value(text.substring(0, 5), text.substring(5)) { it.readString() })
    }

    @Test
    fun aValueWithBytesLeftOverOrNotBase64DoesNotDecode() {
        val two = base64 {
            it.writeInt(1)
            it.writeInt(2)
        }

        val left = assertThrows(IllegalStateException::class.java) { OahuCaptured.value(two) { it.readInt() } }
        assertEquals(true, left.message!!.startsWith("A preview's value does not decode: "))
        val text = assertThrows(IllegalStateException::class.java) { OahuCaptured.value("not base64!") { it.readInt() } }
        assertEquals("A preview's value is not base64.", text.message)
    }

    @Test
    fun aReplayIsItsRowsInOrder() {
        val rows = listOf(Row("a", "A"), Row("b", "B"))

        assertEquals(rows, OahuCaptured.rows(batch(listOf(ListOp.Clear, ListOp.Insert(0, rows[0]), ListOp.Insert(1, rows[1]))), readRow = ::readRow))
        assertEquals(emptyList<Row>(), OahuCaptured.rows(batch(listOf(ListOp.Clear)), readRow = ::readRow))
    }

    // Anything but a clear and an insert of each row at the end is no replay.
    @Test
    fun anyOtherBatchIsNoReplay() {
        for (operations in listOf(
            listOf(ListOp.Insert(0, Row("a", "A"))),
            listOf(ListOp.Clear, ListOp.Insert(0, Row("a", "A")), ListOp.Insert(0, Row("b", "B"))),
            listOf(ListOp.Clear, ListOp.Remove(0)),
        )) {
            val failure = assertThrows(IllegalStateException::class.java) { OahuCaptured.rows(batch(operations), readRow = ::readRow) }
            assertEquals("A preview's keyed list is not a replay: a clear, then an insert of each row at the end.", failure.message)
        }
    }
}
