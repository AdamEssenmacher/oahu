package com.adamessenmacher.oahu.runtime

import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Test

class OahuPreviewListTest {
    private data class Row(val key: String, val number: Int)
    private val preview = OahuPreviewPort()
    private val read: (OahuReader) -> Row = { Row(it.readString(), it.readInt()) }
    private val write: (OahuWriter, Row) -> Unit = { writer, row ->
        writer.writeString(row.key)
        writer.writeInt(row.number)
    }
    private val a = Row("a", 1)
    private val b = Row("b", 2)
    private val c = Row("c", 3)

    private fun seed(rows: List<Row>) = preview.setList(0, rows, Row::key, read, write)
    private fun change(vararg ops: ListOp<Row>) =
        preview.publish(0) { it.writeBatch(ops.toList(), Row::key, write) }

    @Test
    fun replayReflectsDeltasMadeBeforeDuringAndBetweenSubscriptions() {
        val input = mutableListOf(a)
        seed(input)
        input.clear()
        change(ListOp.Insert(1, b))
        val screen = OahuConnection(preview)
        val first = screen.subscribeKeyedList(0, Row::key, read)
        val initial = first.value
        assertEquals(listOf(a, b), initial)
        val modified = a.copy(number = 99)
        change(ListOp.Move(0, 1), ListOp.Replace(1, modified))
        assertEquals(listOf(b, modified), first.value)
        screen.unsubscribe(0)
        change(ListOp.Remove(0), ListOp.Insert(1, c))
        val next = screen.subscribeKeyedList(0, Row::key, read)
        assertEquals(listOf(modified, c), next.value)
        seed(emptyList())
        assertEquals(emptyList<Row>(), next.value)
        assertEquals(listOf(a, b), initial)
        assertEquals(listOf(b, modified), first.value)
    }

    @Test
    fun anOuterCallPublishesItsListOperationsAsOneBatch() {
        seed(emptyList())
        val screen = OahuConnection(preview)
        val batches = mutableListOf<List<ListOp<Row>>>()
        screen.subscribe(0, { it.readBatch(read) }) { batches += it }
        preview.onMethod(2) {
            {
                change(ListOp.Insert(0, a))
                change(ListOp.Insert(1, b), ListOp.Move(0, 1))
                assertEquals(listOf(listOf(ListOp.Clear)), batches)
            }
        }
        screen.call(2)
        assertEquals(listOf(listOf(ListOp.Clear), listOf(ListOp.Insert(0, a), ListOp.Insert(1, b), ListOp.Move(0, 1))), batches)
    }

    @Test
    fun anInvalidDeltaCannotChangeTheCurrentRowsOrTheirReplay() {
        seed(listOf(a))
        val screen = OahuConnection(preview)
        val visible = screen.subscribeKeyedList(0, Row::key, read)
        assertThrows(BatchRejection::class.java) { change(ListOp.Insert(1, b), ListOp.Remove(2)) }
        assertThrows(OahuFormatException::class.java) {
            preview.publish(0) { it.writeBatch(listOf(ListOp.Clear), Row::key, write); it.writeBool(true) }
        }
        assertEquals(listOf(a), visible.value)
        screen.unsubscribe(0)
        assertEquals(listOf(a), screen.subscribeKeyedList(0, Row::key, read).value)
    }
}
