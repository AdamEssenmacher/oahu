package com.adamessenmacher.oahu.runtime

import java.nio.ByteBuffer
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

/** A message that arrives while another is being applied is applied afterwards, in arrival order. */
class OahuApplyOrderTest {
    private val port = TestPort()
    private val connection = OahuConnection(port)
    private val log = mutableListOf<String>()

    // Streams: 0 plain handler, 1 state, 2 events, 3 keyed list, 4 editable.
    private fun sendPlain(value: Int) = port.send(0) { it.writeInt(value) }
    private fun sendState(value: Int) = port.send(1) { it.writeInt(value) }
    private fun sendEvent(value: Int) = port.send(2) { it.writeInt(value) }
    private fun sendRows(vararg operations: ListOp<String>) =
        port.send(3) { it.writeBatch(operations.asList(), { row -> row }, OahuWriter::writeString) }
    private fun sendEditable(value: Int) = port.send(4) { it.writeInt(value) }

    private fun CoroutineScope.collect(flow: Flow<Int>, react: (Int) -> Unit): Job =
        launch(Dispatchers.Unconfined) { flow.collect(react) }

    private fun replayEveryStream() {
        port.replay = { stream ->
            when (stream) {
                1 -> sendState(0)
                3 -> sendRows(ListOp.Clear)
                4 -> sendEditable(0)
            }
        }
    }

    @Test
    fun nestedDeliveryThreeDeepAppliesEachKindInArrivalOrder() = runBlocking {
        replayEveryStream()
        connection.subscribe(0, OahuReader::readInt) { value ->
            log += "plain $value start"
            if (value == 1) {
                sendState(10)
                sendEvent(20)
                sendPlain(2)
            }
            log += "plain $value end"
        }
        val state = connection.subscribeState(1, OahuReader::readInt)
        val events = connection.subscribeEvents(2, OahuReader::readInt)
        val rows = connection.subscribeKeyedList(3, { it }, OahuReader::readString) { operations, snapshot ->
            log += "rows ${snapshot.size} start"
            if (operations.first() is ListOp.Insert) sendEditable(40)
            log += "rows ${snapshot.size} end"
        }
        val editable = connection.subscribeEditable(4, 9, OahuReader::readInt, OahuWriter::writeInt)
        val jobs = listOf(
            collect(state) { value ->
                log += "state $value start"
                // The second level: this batch waits behind the event and the plain message.
                if (value == 10) sendRows(ListOp.Insert(0, "a"))
                log += "state $value end"
            },
            collect(events) { value ->
                log += "event $value start"
                assertEquals(10, state.value)
                assertTrue(rows.value.isEmpty())
                log += "event $value end"
            },
            collect(editable.flow) { value -> log += "editable $value" },
        )
        log.clear()
        try {
            sendPlain(1)
            assertEquals(
                listOf(
                    "plain 1 start", "plain 1 end",
                    "state 10 start", "state 10 end",
                    "event 20 start", "event 20 end",
                    "plain 2 start", "plain 2 end",
                    // The third level: the editable's value arrived during the batch callback.
                    "rows 1 start", "rows 1 end",
                    "editable 40",
                ),
                log,
            )
            assertEquals(listOf("a"), rows.value)
            assertEquals(40, editable.value)
            assertTrue(port.faults.isEmpty())
        } finally {
            jobs.forEach { it.cancelAndJoin() }
        }
    }

    @Test
    fun aStateValueArrivingDuringItsOwnCollectorWaitsForIt() = runBlocking {
        port.replay = { sendState(0) }
        val state = connection.subscribeState(1, OahuReader::readInt)
        val job = collect(state) { value ->
            log += "state $value"
            if (value == 1) {
                sendState(2)
                log += "inside ${state.value}"
            }
        }
        try {
            sendState(1)
            assertEquals(listOf("state 0", "state 1", "inside 1", "state 2"), log)
        } finally {
            job.cancelAndJoin()
        }
    }

    @Test
    fun anEditableAnswerDuringItsOwnCollectorWaitsForIt() = runBlocking {
        port.replay = { sendEditable(0) }
        port.onRun = { _, argument -> sendEditable(OahuReader(argument).readInt()) }
        val editable = connection.subscribeEditable(4, 9, OahuReader::readInt, OahuWriter::writeInt)
        val job = collect(editable.flow) { value ->
            log += "editable $value"
            if (value == 1) {
                editable.set(2)
                log += "after set ${editable.value}"
            }
        }
        try {
            editable.set(1)
            assertEquals(listOf("editable 0", "editable 1", "after set 1", "editable 2"), log)
        } finally {
            job.cancelAndJoin()
        }
    }

    @Test
    fun anOccurrenceArrivingDuringAnEventCollectorWaitsForEveryCollector() = runBlocking {
        val events = connection.subscribeEvents(2, OahuReader::readInt)
        val jobs = listOf(
            collect(events) { value ->
                log += "first $value"
                if (value == 1) sendEvent(2)
            },
            collect(events) { value -> log += "second $value" },
        )
        try {
            sendEvent(1)
            assertEquals(listOf("first 1", "second 1", "first 2", "second 2"), log)
        } finally {
            jobs.forEach { it.cancelAndJoin() }
        }
    }

    @Test
    fun aPlainHandlerSeesNestedMessagesOnlyAfterItReturns() {
        connection.subscribe(0, OahuReader::readInt) { value ->
            log += "start $value"
            if (value < 3) sendPlain(value + 1)
            log += "end $value"
        }
        sendPlain(1)
        assertEquals(listOf("start 1", "end 1", "start 2", "end 2", "start 3", "end 3"), log)
    }

    @Test
    fun closingInsideAnApplyDropsTheQueuedMessages() = runBlocking {
        replayEveryStream()
        val state = connection.subscribeState(1, OahuReader::readInt)
        val events = connection.subscribeEvents(2, OahuReader::readInt)
        val rows = connection.subscribeKeyedList(3, { it }, OahuReader::readString) { _, _ -> log += "rows" }
        val job = collect(events) { log += "event $it" }
        log.clear()
        connection.subscribe(0, OahuReader::readInt) {
            sendState(1)
            sendEvent(2)
            sendRows(ListOp.Insert(0, "a"))
            sendPlain(3)
            connection.close()
        }
        try {
            sendPlain(0)
            assertEquals(0, state.value)
            assertTrue(rows.value.isEmpty())
            assertTrue(log.isEmpty())
            assertEquals(listOf(1, 2, 3, 0), port.ended)
            assertTrue(port.faults.isEmpty())
        } finally {
            job.cancelAndJoin()
        }
    }

    @Test
    fun unsubscribingInsideAnApplyDropsThatStreamsQueuedMessagesOnly() = runBlocking {
        replayEveryStream()
        val state = connection.subscribeState(1, OahuReader::readInt)
        val events = connection.subscribeEvents(2, OahuReader::readInt)
        val rows = connection.subscribeKeyedList(3, { it }, OahuReader::readString) { operations, _ ->
            log += "rows ${operations.size}"
        }
        val job = collect(events) { log += "event $it" }
        log.clear()
        connection.subscribe(0, OahuReader::readInt) { value ->
            log += "plain $value"
            if (value != 0) return@subscribe
            sendState(1)
            sendEvent(2)
            sendRows(ListOp.Insert(0, "a"))
            sendPlain(3)
            connection.unsubscribe(1)
            connection.unsubscribe(3)
        }
        try {
            sendPlain(0)
            assertEquals(0, state.value)
            assertTrue(rows.value.isEmpty())
            assertEquals(listOf("plain 0", "event 2", "plain 3"), log)
            assertEquals(listOf(1, 3), port.ended)
            assertTrue(port.faults.isEmpty())
        } finally {
            job.cancelAndJoin()
        }
    }

    @Test
    fun aStreamReopenedInsideAnApplyGetsItsReplayButNotTheOldQueuedMessage() {
        var replayed = 10
        port.replay = { stream -> if (stream == 1) sendState(replayed++) }
        val original = connection.subscribeState(1, OahuReader::readInt)
        lateinit var reopened: kotlinx.coroutines.flow.StateFlow<Int>
        connection.subscribe(0, OahuReader::readInt) {
            sendState(99)
            connection.unsubscribe(1)
            // The replay waits behind this apply, yet the opener already has its current value.
            reopened = connection.subscribeState(1, OahuReader::readInt)
            log += "reopened ${reopened.value}"
        }
        sendPlain(0)
        assertEquals(listOf("reopened 11"), log)
        assertEquals(10, original.value)
        assertEquals(11, reopened.value)
        sendState(12)
        assertEquals(12, reopened.value)
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun aKeyedListOpenedInsideAnApplyReceivesItsReplayBatchAfterTheApply() {
        port.replay = { stream -> if (stream == 3) sendRows(ListOp.Clear, ListOp.Insert(0, "a")) }
        connection.subscribe(0, OahuReader::readInt) {
            val rows = connection.subscribeKeyedList(3, { it }, OahuReader::readString) { operations, _ ->
                log += "batch ${operations.size}"
            }
            log += "opened ${rows.value}"
        }
        sendPlain(0)
        assertEquals(listOf("opened [a]", "batch 2"), log)
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun aMessageThatDoesNotDecodeFaultsInsideTheSinkCallThatDeliveredIt() {
        port.replay = { stream -> if (stream == 1) sendState(0) }
        val state = connection.subscribeState(1, OahuReader::readInt)
        var faultsWhenSent = -1
        connection.subscribe(0, OahuReader::readInt) {
            sendPlain(5)
            port.sink.receive(1, ByteBuffer.wrap(byteArrayOf(2, 0)))
            faultsWhenSent = port.faults.size
            log += "applied"
        }
        sendPlain(0)
        assertEquals(1, faultsWhenSent)
        assertTrue(port.faults.single().contains("Stream 1"))
        assertEquals(listOf("applied"), log)
        assertEquals(0, state.value)
        assertTrue(connection.isClosed)
    }

    @Test
    fun aRejectedBatchFaultsInsideItsSinkCallAgainstTheRowsStillWaiting() {
        port.replay = { stream -> if (stream == 3) sendRows(ListOp.Clear) }
        val batches = mutableListOf<Int>()
        val rows = connection.subscribeKeyedList(3, { it }, OahuReader::readString) { operations, _ ->
            batches += operations.size
        }
        var faultsWhenSent = -1
        connection.subscribe(0, OahuReader::readInt) {
            sendRows(ListOp.Insert(0, "a"))
            // Valid only after the batch still waiting: the list then has one row.
            sendRows(ListOp.Insert(1, "b"))
            sendRows(ListOp.Remove(2))
            faultsWhenSent = port.faults.size
        }
        sendPlain(0)
        assertEquals(1, faultsWhenSent)
        val diagnostic = port.faults.single()
        assertTrue(diagnostic, diagnostic.contains("Stream 3"))
        assertTrue(diagnostic, diagnostic.contains("list size 2"))
        assertEquals(listOf(1), batches)
        assertTrue(rows.value.isEmpty())
    }

    @Test
    fun aWaitingApplyThatThrowsFaultsWithItsOwnStream() {
        connection.subscribe(5, { Unit }) { error("Observer failed") }
        var after = false
        connection.subscribe(6, { Unit }) { after = true }
        connection.subscribe(7, { Unit }) {
            port.send(5)
            port.send(6)
            log += "outer returned"
        }
        port.send(7)
        assertEquals(listOf("outer returned"), log)
        assertTrue(port.faults.single().startsWith("Stream 5 failed during delivery"))
        assertFalse(after)
        assertTrue(connection.isClosed)
    }

    @Test(timeout = 60_000)
    fun aBatchCallbackThatReopensItsStreamOnEveryReplayFaultsAtTheDeliveryLimit() {
        // A timeout runs the test on another thread, so the connection is made here.
        val host = TestPort()
        val screen = OahuConnection(host)
        host.replay = { stream ->
            host.send(stream) { it.writeBatch(listOf(ListOp.Clear), { row: String -> row }, OahuWriter::writeString) }
        }
        var callbacks = 0
        fun open() {
            screen.subscribeKeyedList(3, { it }, OahuReader::readString) { _, _ ->
                callbacks++
                screen.unsubscribe(3)
                open()
            }
        }
        // A host ends the process inside the report. This test port returns, so the outermost open fails.
        assertThrows(IllegalStateException::class.java) { open() }
        assertEquals(1_000_000, callbacks)
        assertEquals(
            listOf("Stream 3 exceeded the limit of 1,000,000 messages applied in one delivery."),
            host.faults,
        )
        assertTrue(screen.isClosed)
    }

    @Test
    fun aLargeNestedBurstBelowTheLimitAppliesInArrivalOrder() {
        val seen = mutableListOf<Int>()
        connection.subscribe(5, OahuReader::readInt) { seen += it }
        connection.subscribe(6, OahuReader::readInt) { seen += it }
        connection.subscribe(0, OahuReader::readInt) {
            for (value in 0 until 200_000) port.send(5 + value % 2) { it.writeInt(value) }
        }
        sendPlain(0)
        assertEquals((0 until 200_000).toList(), seen)
        assertTrue(port.faults.isEmpty())
    }
}
