package com.adamessenmacher.oahu.runtime

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

/** `updateList` publishes a batch with the seed's row codecs, under the rules `publish` has for any batch. */
class OahuPreviewListUpdateTest {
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

    @Test
    fun anUpdateBeforeTheScreenSubscribesIsInItsReplay() {
        seed(listOf(a))
        preview.updateList(0, listOf(ListOp.Insert(1, b), ListOp.Move(0, 1)))

        val screen = OahuConnection(preview)
        val batches = mutableListOf<List<ListOp<Row>>>()
        val visible = screen.subscribeKeyedList(0, Row::key, read) { ops, _ -> batches += ops }

        assertEquals(listOf(b, a), visible.value)
        assertEquals(listOf(listOf(ListOp.Clear, ListOp.Insert(0, b), ListOp.Insert(1, a))), batches)
    }

    @Test
    fun anUpdateWhileSubscribedIsDeliveredAsOneBatch() {
        seed(listOf(a, b))
        val screen = OahuConnection(preview)
        val batches = mutableListOf<List<ListOp<Row>>>()
        val visible = screen.subscribeKeyedList(0, Row::key, read) { ops, _ -> batches += ops }

        preview.updateList(0, listOf(ListOp.Replace(0, a.copy(number = 9)), ListOp.Remove(1), ListOp.Insert(1, c)))

        assertEquals(listOf(a.copy(number = 9), c), visible.value)
        assertEquals(listOf(ListOp.Replace(0, a.copy(number = 9)), ListOp.Remove(1), ListOp.Insert(1, c)), batches.last())
    }

    // Inside a member's action the port settles once the outermost call returns, so updates join one batch.
    @Test
    fun updatesInOneCallAreDeliveredTogetherWhenItSettles() {
        seed(emptyList())
        val screen = OahuConnection(preview)
        val batches = mutableListOf<List<ListOp<Row>>>()
        screen.subscribeKeyedList(0, Row::key, read) { ops, _ -> batches += ops }
        preview.onMethod(2) {
            {
                preview.updateList(0, listOf(ListOp.Insert(0, a)))
                preview.updateList(0, listOf(ListOp.Insert(1, b)))
                assertEquals(1, batches.size)
            }
        }

        screen.call(2)

        assertEquals(listOf(listOf(ListOp.Clear), listOf(ListOp.Insert(0, a), ListOp.Insert(1, b))), batches)
    }

    // Each stream that is not a seeded list throws with what it is, and the message's advice works: setList seeds a
    // stream never seeded or an events stream no one observes, and an update then succeeds.
    @Test
    fun aStreamThatIsNotASeededListSaysWhatItIs() {
        preview.setState(1) { it.writeInt(1) }
        val screen = OahuConnection(preview)
        screen.subscribeEvents(2, OahuReader::readInt)
        preview.publish(3) { it.writeInt(1) }

        for ((stream, message) in listOf(
            0 to "Stream 0 has no rows to update: give its rows with setList first.",
            1 to "Stream 1 is a state, so it has a value, not rows.",
            2 to "Stream 2 is a subscribed events stream, so it has occurrences, not rows.",
            3 to "Stream 3 has no rows to update: give its rows with setList first.",
        )) {
            val failure = assertThrows(IllegalArgumentException::class.java) { preview.updateList(stream, listOf(ListOp.Insert(0, a))) }
            assertEquals(message, failure.message)
        }
        assertNull(preview.reportedFault)
        for (stream in listOf(0, 3)) {
            preview.setList(stream, emptyList(), Row::key, read, write)
            preview.updateList(stream, listOf(ListOp.Insert(0, a)))
            assertEquals(listOf(a), screen.subscribeKeyedList(stream, Row::key, read).value)
        }
    }

    @Test
    fun aBatchThatBreaksARuleChangesNothing() {
        seed(listOf(a))
        val screen = OahuConnection(preview)
        val visible = screen.subscribeKeyedList(0, Row::key, read)

        for (operations in listOf(
            listOf(ListOp.Insert(1, a)), // a key already present
            listOf(ListOp.Remove(1)), // an index past the end
            listOf(ListOp.Replace(0, b)), // a replacement of another key
            listOf(ListOp.Insert(1, b), ListOp.Move(0, 2)),
        )) {
            assertThrows(BatchRejection::class.java) { preview.updateList(0, operations) }
        }

        assertEquals(listOf(a), visible.value)
        assertNull(preview.reportedFault)
        assertFalse(screen.isClosed)
        screen.unsubscribe(0)
        assertEquals(listOf(a), screen.subscribeKeyedList(0, Row::key, read).value)
    }

    @Test
    fun anEmptyBatchDoesNothing() {
        preview.updateList(0, emptyList<ListOp<Row>>())
        seed(listOf(a))
        val screen = OahuConnection(preview)
        val batches = mutableListOf<List<ListOp<Row>>>()
        screen.subscribeKeyedList(0, Row::key, read) { ops, _ -> batches += ops }

        preview.updateList(0, emptyList<ListOp<Row>>())

        assertEquals(1, batches.size)
    }

    @Test
    fun aKeyAccessorCannotUpdateWhileTheBatchIsChecked() {
        var updateDuringValidation = false
        preview.setList(0, listOf(a), { row ->
            if (updateDuringValidation) {
                updateDuringValidation = false
                runCatching { preview.updateList(0, listOf(ListOp.Insert(0, c))) }
            }
            row.key
        }, read, write)
        val screen = OahuConnection(preview)
        val visible = screen.subscribeKeyedList(0, Row::key, read)
        updateDuringValidation = true

        val fault = assertThrows(IllegalStateException::class.java) { preview.updateList(0, listOf(ListOp.Insert(1, b))) }

        assertEquals(preview.reportedFault, fault.message)
        assertTrue(screen.isClosed)
        assertEquals(listOf(a), visible.value)
    }
}
