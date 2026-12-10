package com.adamessenmacher.oahu.runtime

import java.util.Collections
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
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
    fun failedFirstSeedCanBeRetriedWithCorrectedCodecs() {
        assertThrows(IllegalStateException::class.java) {
            preview.setList(0, listOf(a), Row::key, read) { _, _ -> error("invalid writer") }
        }
        seed(listOf(b))
        val screen = OahuConnection(preview)
        val visible = screen.subscribeKeyedList(0, Row::key, read)
        assertEquals(listOf(b), visible.value)
        change(ListOp.Insert(1, c))
        assertEquals(listOf(b, c), visible.value)
    }

    @Test
    fun aLaterSeedReplacesTheRowCodecs() {
        seed(listOf(a))
        val screen = OahuConnection(preview)
        val visible = screen.subscribeKeyedList(0, Row::key, read)
        val numbered: (Row) -> String = { "${it.key}${it.number}" }
        preview.setList(0, listOf(b), numbered, read, write)
        assertEquals(listOf(b), visible.value)
        assertThrows(BatchRejection::class.java) { change(ListOp.Replace(0, b.copy(number = 9))) }
        assertEquals(listOf(b), visible.value)
    }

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
    fun reseedingKeepsQueuedOperationsWithTheirOriginalCodecs() {
        seed(emptyList())
        val screen = OahuConnection(preview)
        val batches = mutableListOf<List<ListOp<Row>>>()
        val visible = screen.subscribeKeyedList(0, Row::key, read) { ops, _ -> batches += ops }
        // The replacement source uses strings for its rows but the same wire format.
        val readKey: (OahuReader) -> String = { read(it).key }
        val writeKey: (OahuWriter, String) -> Unit = { writer, key -> write(writer, Row(key, 20)) }
        preview.onMethod(2) { {
            change(ListOp.Insert(0, a))
            preview.setList(0, listOf(b.key), { it }, readKey, writeKey)
            change(ListOp.Insert(1, c))
        } }

        screen.call(2)
        val newRows = listOf(b.copy(number = 20), c.copy(number = 20))
        assertEquals(listOf(
            listOf(ListOp.Clear),
            listOf(ListOp.Insert(0, a), ListOp.Clear, ListOp.Insert(0, newRows[0]), ListOp.Insert(1, newRows[1])),
        ), batches)
        assertEquals(newRows, visible.value)
        screen.unsubscribe(0)
        assertEquals(newRows, screen.subscribeKeyedList(0, Row::key, read).value)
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

    @Test
    fun aKeyAccessorCannotPublishAnotherBatchWhileValidatingRows() {
        var insertDuringValidation = false
        preview.setList(0, listOf(a), { row ->
            if (insertDuringValidation) {
                insertDuringValidation = false
                runCatching { change(ListOp.Insert(0, c)) }
            }
            row.key
        }, read, write)
        val screen = OahuConnection(preview)
        val visible = screen.subscribeKeyedList(0, Row::key, read)
        insertDuringValidation = true

        val fault = assertThrows(IllegalStateException::class.java) { change(ListOp.Insert(1, b)) }
        assertEquals(preview.reportedFault, fault.message)
        assertTrue(screen.isClosed)
        assertEquals(listOf(a), visible.value)
    }

    @Test
    fun aListPastTheDeliveryLimitNeverRunsItsWriter() {
        for (replay in listOf(false, true)) {
            val port = OahuPreviewPort()
            var countWrites = false
            var writes = 0
            port.setList(0, listOf(a), Row::key, read) { writer, row ->
                if (countWrites) writes++
                write(writer, row)
            }
            val screen = OahuConnection(port)
            if (!replay) screen.subscribeKeyedList(0, Row::key, read)
            var received = 0
            screen.subscribe(1, { Unit }) {
                received++
                if (replay && received == 1_000_000) screen.subscribeKeyedList(0, Row::key, read)
            }
            port.onMethod(2) { {
                repeat(1_000_000) { port.publish(1) {} }
                if (!replay) {
                    port.publish(0) { it.writeBatch(listOf(ListOp.Insert(1, b)), Row::key, write) }
                }
                countWrites = true
            } }

            val fault = assertThrows(IllegalStateException::class.java) { screen.call(2) }
            assertEquals("Preview exceeded the delivery limit on stream 0.", fault.message)
            assertEquals(1_000_000, received)
            assertEquals(0, writes)
        }
    }

    @Test
    fun queuedRowWriterFailureStopsTheTurnAndLaterCalls() {
        var refuse = false
        preview.setList(0, listOf(a), Row::key, read) { writer, row ->
            check(!refuse)
            write(writer, row)
        }
        val screen = OahuConnection(preview)
        val visible = screen.subscribeKeyedList(0, Row::key, read)
        var events = 0
        screen.subscribe(1, { Unit }) { events++ }
        preview.onMethod(2) { {
            change(ListOp.Insert(1, b))
            preview.publish(1) {}
            refuse = true
        } }

        val fault = assertThrows(IllegalStateException::class.java) { screen.call(2) }
        assertEquals("Stream 0 failed during delivery encoding: java.lang.IllegalStateException", fault.message)
        assertEquals(fault.message, preview.reportedFault)
        assertTrue(screen.isClosed)
        assertTrue(preview.reportedFailures.isEmpty())
        screen.call(3)
        assertEquals(listOf(2), preview.calls.map { it.member })
        assertEquals(listOf(a), visible.value)
        assertEquals(0, events)
    }

    @Test
    fun actionFailureSurvivesAFaultWhileSettlingItsChanges() {
        var refuse = false
        preview.setList(0, listOf(a), Row::key, read) { writer, row ->
            check(!refuse)
            write(writer, row)
        }
        val screen = OahuConnection(preview)
        val visible = screen.subscribeKeyedList(0, Row::key, read)
        preview.onMethod(2) { {
            change(ListOp.Insert(1, b))
            refuse = true
            throw AssertionError("handler check")
        } }

        val failure = assertThrows(AssertionError::class.java) { screen.call(2) }
        assertEquals("handler check", failure.message)
        val fault = failure.suppressed.single()
        assertEquals("Stream 0 failed during delivery encoding: java.lang.IllegalStateException", fault.message)
        assertEquals(fault.message, preview.reportedFault)
        assertTrue(screen.isClosed)
        assertEquals(listOf(a), visible.value)
    }

    @Test
    fun caughtMemberCallFromRowWriterFaultsBothReplayAndQueuedDelivery() {
        for (duringReplay in listOf(true, false)) {
            val port = OahuPreviewPort()
            val screen = OahuConnection(port)
            var guardedWrite = false
            var nestedCalls = 0
            port.onMethod(2) { { nestedCalls++ } }
            port.setList(0, listOf(a), Row::key, read) { writer, row ->
                if (guardedWrite) runCatching { screen.call(2) }
                write(writer, row)
            }
            val seen = mutableListOf<List<ListOp<Row>>>()
            fun subscribe() = screen.subscribe(0, { it.readBatch(read) }) { seen += it }
            if (!duringReplay) subscribe()
            val before = seen.toList()
            guardedWrite = true
            val fault = assertThrows(IllegalStateException::class.java) {
                if (duringReplay) subscribe() else port.publish(0) {
                    it.writeBatch(listOf(ListOp.Insert(1, b)), Row::key, write)
                }
            }
            assertEquals("Cannot enter the preview port while encoding stream 0.", fault.message)
            assertEquals(fault.message, port.reportedFault)
            assertTrue(port.calls.isEmpty())
            assertEquals(0, nestedCalls)
            assertEquals(before, seen)
        }
    }

    @Test
    fun listObserverCanCallAMemberAfterReplayAndBatchEncoding() {
        seed(listOf(a))
        val screen = OahuConnection(preview)
        val observed = mutableListOf<Int>()
        preview.onMethod(2) { reader ->
            val count = reader.readInt()
            return@onMethod { observed += count }
        }
        screen.subscribeKeyedList(0, Row::key, read) { _, rows ->
            screen.call(2) { it.writeInt(rows.size) }
        }
        change(ListOp.Insert(1, b))
        assertEquals(listOf(1, 2), observed)
    }

    private fun publishClears(count: Int) = preview.publish(0) {
        it.writeBatch(Collections.nCopies(count, ListOp.Clear), Row::key, write)
    }

    @Test
    fun methodCanQueueMoreThanTheDeliveryAllowanceBeforeTheDrain() {
        seed(listOf(a))
        val screen = OahuConnection(preview)
        val sizes = mutableListOf<Int>()
        screen.subscribeKeyedList(0, Row::key, read) { ops, _ -> sizes += ops.size }
        preview.onMethod(1) { { publishClears(1_000_001) } }
        screen.call(1)
        assertEquals(listOf(2, 1_000_001), sizes)
    }

    @Test
    fun replayAndDrainShareTheAllowanceAcrossNestedCallbacks() {
        seed(listOf(a))
        val screen = OahuConnection(preview)
        screen.subscribeKeyedList(0, Row::key, read)
        preview.setState(1) { it.writeInt(1) }
        screen.subscribe(2, { Unit }) { publishClears(1) }
        val failure = assertThrows(IllegalStateException::class.java) {
            screen.subscribe(1, OahuReader::readInt) {
                publishClears(1_000_000)
                preview.publish(2) {}
            }
        }
        assertEquals("Preview exceeded the list operation limit on stream 0.", failure.message)
    }
}
