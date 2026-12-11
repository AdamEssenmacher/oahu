package com.adamessenmacher.oahu.runtime

import com.adamessenmacher.oahu.abi.OahuSink
import java.nio.ByteBuffer
import java.util.concurrent.atomic.AtomicReference
import kotlin.concurrent.thread
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertSame
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

class OahuConnectionTest {
    private val port = TestPort()
    private val connection = OahuConnection(port)

    @Test
    fun oneSinkRoutesReplayAndEveryEventIncludingDuplicates() {
        val seen = mutableListOf<String>()
        port.replay = { if (it == 9) port.send(9) { w -> w.writeString("ready") } }
        connection.subscribe(2, OahuReader::readInt) { seen += "event $it" }
        connection.subscribe(9, OahuReader::readString) { seen += it }
        assertEquals(listOf("ready"), seen)
        repeat(2) { port.send(2) { it.writeInt(42) } }
        port.send(9) { it.writeString("done") }
        assertEquals(listOf("ready", "event 42", "event 42", "done"), seen)
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun replayCanUnsubscribeAndReplaceItsOwnStream() {
        val seen = mutableListOf<Int>()
        port.replay = { stream -> port.send(stream) { it.writeInt(7) } }
        connection.subscribe(4, OahuReader::readInt) {
            seen += it
            connection.unsubscribe(4)
            connection.subscribe(4, OahuReader::readInt) { n -> seen += -n }
        }
        port.send(4) { it.writeInt(8) }
        assertEquals(listOf(7, -7, -8), seen)
        assertEquals(listOf(4), port.ended)
        assertEquals(setOf(4), port.active)
    }

    @Test
    fun aFailedOuterOpenClosesTheScreenWithTheSubscriptionInstalledDuringReplay() {
        val failure = IllegalStateException("Outer open failed")
        val seen = mutableListOf<Int>()
        port.replay = { stream ->
            port.send(stream) { it.writeInt(1) }
            throw failure
        }
        val thrown = assertThrows(IllegalStateException::class.java) {
            connection.subscribe(4, OahuReader::readInt) {
                connection.unsubscribe(4)
                port.replay = { stream -> port.send(stream) { writer -> writer.writeInt(2) } }
                connection.subscribe(4, OahuReader::readInt) { replacement -> seen += replacement }
            }
        }
        assertSame(failure, thrown)
        assertTrue(connection.isClosed)
        assertEquals(listOf(4, 4), port.ended)
        assertTrue(port.active.isEmpty())
        port.send(4) { it.writeInt(3) }
        assertEquals(listOf(2), seen)
    }

    @Test
    fun closingDuringReplayDetachesEverythingBeforeCallingOut() {
        connection.subscribe(0, { Unit }) { error("Late callback") }
        port.onEnd = {
            connection.close()
            port.send(0)
        }
        port.replay = { port.send(it) }
        connection.subscribe(1, { Unit }) { connection.close() }
        connection.close()
        connection.unsubscribe(0)
        connection.call(7) { error("No encoding after close") }
        port.send(1)
        assertTrue(connection.isClosed)
        assertEquals(listOf(0, 1), port.ended)
        assertTrue(port.active.isEmpty())
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun closeAttemptsEveryUnsubscribeEvenIfCleanupFails() {
        repeat(3) { connection.subscribe(it, { Unit }) {} }
        val failures = listOf(IllegalStateException("first"), IllegalArgumentException("second"))
        port.onEnd = { if (it < 2) throw failures[it] }
        val failure = assertThrows(IllegalStateException::class.java) { connection.close() }
        assertSame(failures.first(), failure)
        assertSame(failures.last(), failure.suppressed.single())
        assertEquals(listOf(0, 1, 2), port.ended)
        connection.close()
        assertTrue(port.active.isEmpty())
    }

    @Test
    fun failedUnsubscribeReservesTheStreamUntilRetryAndDisablesItsHandlerAndEdits() {
        var deliveries = 0
        connection.subscribe(4, { Unit }) { deliveries++ }
        val edit = connection.bindEdit<Int>(4, 5) { _, _ -> error("Stale edit") }
        val attempts = mutableListOf<Int>()
        val failure = IllegalStateException("Before detach")
        port.beforeEnd = { stream ->
            attempts += stream
            if (attempts.size == 1) {
                connection.unsubscribe(stream)
                port.send(stream)
                throw failure
            }
        }

        assertSame(failure, assertThrows(IllegalStateException::class.java) { connection.unsubscribe(4) })
        assertEquals(setOf(4), port.active)
        val reserved = assertThrows(IllegalStateException::class.java) { connection.subscribe(4, { Unit }) {} }
        assertTrue(reserved.message.orEmpty().contains("4"))
        assertTrue(reserved.message.orEmpty().contains("unsubscribe"))
        val reservedEdit = assertThrows(IllegalStateException::class.java) { connection.bindEdit<Int>(4, 5) { _, _ -> } }
        assertEquals(reserved.message, reservedEdit.message)
        val unknownEdit = assertThrows(IllegalStateException::class.java) { connection.bindEdit<Int>(6, 5) { _, _ -> } }
        assertTrue(unknownEdit.message.orEmpty().contains("6"))
        port.send(4)
        edit(1)
        connection.unsubscribe(4)
        connection.unsubscribe(4)
        assertEquals(listOf(4, 4), attempts)
        assertEquals(listOf(4), port.ended)
        assertTrue(port.active.isEmpty())
        assertEquals(0, deliveries)
        assertTrue(port.faults.isEmpty())

        connection.subscribe(4, { Unit }) { deliveries++ }
        edit(2)
        port.send(4)
        assertEquals(1, deliveries)
    }

    @Test
    fun closeRetriesAnUnsubscribeThatFailedBeforeDetach() {
        connection.subscribe(4, { Unit }) { error("Late delivery") }
        val attempts = mutableListOf<Int>()
        port.beforeEnd = { stream ->
            attempts += stream
            if (attempts.size == 1) error("Before detach")
        }

        assertThrows(IllegalStateException::class.java) { connection.unsubscribe(4) }
        port.send(4)
        connection.close()
        connection.close()

        assertEquals(listOf(4, 4), attempts)
        assertEquals(listOf(4), port.ended)
        assertTrue(port.active.isEmpty())
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun closeRetriesTheOuterDetachIfItFailsAfterClosingFromThePort() {
        connection.subscribe(4, { Unit }) {}
        val failure = IllegalStateException("Before detach")
        val attempts = mutableListOf<Int>()
        port.beforeEnd = { stream ->
            attempts += stream
            if (attempts.size == 1) {
                connection.close()
                throw failure
            }
        }

        assertSame(failure, assertThrows(IllegalStateException::class.java) { connection.unsubscribe(4) })
        assertTrue(connection.isClosed)
        assertEquals(setOf(4), port.active)
        connection.close()
        assertEquals(listOf(4, 4), attempts)
        assertTrue(port.active.isEmpty())
    }

    @Test
    fun closeRetriesOtherStreamsWhileAnExplicitUnsubscribeIsStillRunning() {
        connection.subscribe(4, { Unit }) {}
        connection.subscribe(5, { Unit }) {}
        val failure = IllegalStateException("Before detach")
        val attempts = mutableListOf<Int>()
        port.beforeEnd = { stream ->
            attempts += stream
            when (stream) {
                4 -> {
                    assertSame(failure, assertThrows(IllegalStateException::class.java) { connection.close() })
                    connection.close()
                    assertEquals(setOf(4), port.active)
                }
                5 -> if (attempts.count { it == 5 } == 1) throw failure
            }
        }

        connection.unsubscribe(4)
        connection.close()
        assertEquals(listOf(4, 5, 5), attempts)
        assertEquals(listOf(5, 4), port.ended)
        assertTrue(port.active.isEmpty())
    }

    @Test
    fun closeCanRetryAfterAReentrantCloseAndAnUncertainDetach() {
        connection.subscribe(4, { Unit }) {}
        connection.subscribe(5, { Unit }) {}
        val attempts = mutableListOf<Int>()
        port.beforeEnd = { stream ->
            attempts += stream
            if (attempts.size == 1) connection.close()
        }
        port.onEnd = { if (it == 5) error("After detach") }

        val failure = assertThrows(IllegalStateException::class.java) { connection.unsubscribe(4) }
        assertEquals("After detach", failure.message)
        assertTrue(connection.isClosed)
        assertEquals(setOf(4), port.active)
        connection.close()

        assertEquals(2, attempts.count { it == 4 })
        assertEquals(2, attempts.count { it == 5 })
        assertEquals(listOf(5, 4), port.ended)
        assertTrue(port.active.isEmpty())
    }

    @Test
    fun duplicateSubscriptionsLeaveTheFirstHandler() {
        var count = 0
        connection.subscribe(0, { Unit }) { count++ }
        assertThrows(IllegalStateException::class.java) { connection.subscribe(0, { Unit }) { count += 10 } }
        port.send(0)
        assertEquals(1, count)
    }

    @Test
    fun nestedCallsCannotOverwriteArgumentsStillBorrowedByThePort() {
        val calls = mutableListOf<Int>()
        connection.subscribe(1, OahuReader::readString) { name ->
            connection.call(7) { it.writeString(name) }
        }
        port.onRun = { member, bytes ->
            calls += member
            assertTrue(bytes.isDirect)
            assertEquals(0, bytes.position())
            when (member) {
                6 -> {
                    port.send(1) { it.writeString("nested") }
                    assertEquals("outer", OahuReader(bytes).readString())
                }
                7 -> assertEquals("nested", OahuReader(bytes).readString())
                8 -> assertEquals(0, bytes.remaining())
            }
        }
        connection.call(6) { it.writeString("outer") }
        connection.call(8)
        assertEquals(listOf(6, 7, 8), calls)
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun failedOrAbandonedEncodingSendsNoPartialCall() {
        var calls = 0
        port.onRun = { _, _ -> calls++ }
        assertThrows(OahuEncodingException::class.java) {
            connection.call(4) {
                it.writeInt(1)
                it.writeCount(-1)
            }
        }
        connection.call(4) { connection.close() }
        assertEquals(0, calls)
    }

    @Test
    fun malformedOrTrailingBytesFaultSynchronouslyAndStopFurtherDelivery() {
        for (bytes in listOf(byteArrayOf(2), byteArrayOf(1, 0))) {
            val host = TestPort()
            val link = OahuConnection(host)
            var callbacks = 0
            link.subscribe(0, OahuReader::readBool) { callbacks++ }
            host.onFault = { host.send(0) { it.writeBool(true) } }
            host.sink.receive(0, ByteBuffer.wrap(bytes))
            assertTrue(host.faults.single().contains("Stream 0"))
            assertTrue(link.isClosed)
            host.send(0) { it.writeBool(false) }
            link.call(0) { error("The connection has faulted.") }
            assertEquals(0, callbacks)
        }
    }

    @Test
    fun aCodecThatBreaksTheReaderRulesFaultsWithTheCauseBeforeApplying() {
        fun unfinished(reader: OahuReader): String = reader.nested { return "partial" }
        fun emptyItems(reader: OahuReader): List<Unit> = reader.readList { }
        for ((read, cause) in listOf(
            ::unfinished to "A codec left a composite value unfinished.",
            ::emptyItems to "A list item must consume at least one byte.",
        )) {
            val host = TestPort()
            val link = OahuConnection(host)
            var callbacks = 0
            link.subscribe(0, read) { callbacks++ }
            host.sink.receive(0, ByteBuffer.wrap(byteArrayOf(1, 0)))
            assertEquals("Stream 0 failed during delivery: $cause", host.faults.single())
            assertTrue(link.isClosed)
            assertEquals(0, callbacks)
        }
    }

    @Test
    fun nullBufferAtTheJvmBoundaryFaultsBeforeApplying() {
        var callbacks = 0
        connection.subscribe(3, { Unit }) { callbacks++ }
        val receive = OahuSink::class.java.getMethod("receive", Int::class.javaPrimitiveType, ByteBuffer::class.java)
        receive.invoke(port.sink, 3, null)
        assertTrue(connection.isClosed)
        assertTrue(port.faults.single().contains("Stream 3 arrived with a null message buffer"))
        port.send(3)
        assertEquals(0, callbacks)
    }

    @Test
    fun anObserverFailureCannotUnwindIntoThePortOrRunItsMessageGetter() {
        var inspected = false
        val failure = object : Error() {
            override val message: String get() {
                inspected = true
                error("Unsafe message")
            }
        }
        connection.subscribe(7, { Unit }) { throw failure }
        port.send(7)
        assertTrue(port.faults.single().contains(failure.javaClass.name))
        assertFalse(inspected)
    }

    @Test
    fun anObserverThatClosesAndThenThrowsStillFaultsOnce() {
        connection.subscribe(3, { Unit }) {
            connection.close()
            error("Failed after close")
        }
        port.send(3)
        assertEquals(listOf(3), port.ended)
        assertTrue(port.faults.single().contains("Stream 3"))
    }

    @Test
    fun anOffThreadEditReportsOnceOnTheWorkerAndStopsTheConnection() {
        var encoded = false
        var ran = false
        var reportedOn: Thread? = null
        var closedWhenReported = false
        port.replay = { stream -> port.send(stream) { it.writeInt(1) } }
        val editable = connection.subscribeEditable(1, 4, OahuReader::readInt) { writer, value ->
            encoded = true
            writer.writeInt(value)
        }
        port.onRun = { _, _ -> ran = true }
        port.onFault = {
            reportedOn = Thread.currentThread()
            closedWhenReported = connection.isClosed
        }
        val failure = AtomicReference<Throwable>()
        val worker = thread {
            failure.set(runCatching { editable.set(2) }.exceptionOrNull())
            runCatching { editable.set(3) }
        }
        worker.join()
        editable.set(4)
        port.send(1) { it.writeInt(5) }
        assertTrue(failure.get() is IllegalStateException)
        assertSame(worker, reportedOn)
        assertTrue(closedWhenReported)
        assertTrue(port.faults.single().contains("UI thread"))
        assertFalse(encoded)
        assertFalse(ran)
        assertEquals(1, editable.value)
    }

    @Test
    fun anUnknownStreamFaultsOnce() {
        port.send(77)
        port.send(78)
        assertTrue(port.faults.single().contains("77"))
        assertTrue(connection.isClosed)
    }

    @Test
    fun offThreadDeliveryReportsOnThatThreadWithoutApplyingOrUnwinding() {
        var delivered = false
        var reportedOn: Thread? = null
        val escaped = AtomicReference<Throwable>()
        port.onFault = { reportedOn = Thread.currentThread() }
        connection.subscribe(0, { Unit }) { delivered = true }
        val worker = thread {
            try {
                port.send(0)
            } catch (failure: Throwable) {
                escaped.set(failure)
            }
        }
        worker.join()
        assertEquals(null, escaped.get())
        assertSame(worker, reportedOn)
        assertFalse(delivered)
        assertTrue(port.faults.single().contains("UI thread"))
        assertTrue(connection.isClosed)
    }

    private fun open(stream: Int, finish: () -> Unit) =
        connection.openSubscription(stream, { Unit }, { it }, requiresReplay = false, finish = finish) { _, _ -> }

    @Test
    fun closeEndsEverySubscriptionAndDetachesEveryStreamWhenAFinishThrows() {
        val first = IllegalStateException("First finish")
        val second = IllegalArgumentException("Second finish")
        val ended = mutableListOf<Int>()
        open(0) { ended += 0; throw first }
        open(1) { ended += 1; throw second }
        open(2) { ended += 2 }

        val failure = assertThrows(IllegalStateException::class.java) { connection.close() }

        assertSame(first, failure)
        assertSame(second, failure.suppressed.single())
        assertEquals(listOf(0, 1, 2), ended)
        assertEquals(listOf(0, 1, 2), port.ended)
        assertTrue(port.active.isEmpty())
        connection.close()
        assertEquals(listOf(0, 1, 2), ended)
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun unsubscribeDetachesBeforeAThrowingFinishLeavesAndTheStreamCanOpenAgain() {
        val failure = IllegalStateException("Finish failed")
        var finishes = 0
        open(0) { finishes++; throw failure }

        assertSame(failure, assertThrows(IllegalStateException::class.java) { connection.unsubscribe(0) })

        assertEquals(1, finishes)
        assertEquals(listOf(0), port.ended)
        open(0) {}
        assertEquals(setOf(0), port.active)
    }

    @Test
    fun aPortThatFailsToDetachKeepsItsExceptionAndTheFinishFailureFollowsIt() {
        val detach = IllegalStateException("Detach failed")
        val finish = IllegalArgumentException("Finish failed")
        var finishes = 0
        open(0) { finishes++; throw finish }
        port.beforeEnd = { throw detach }

        val failure = assertThrows(IllegalStateException::class.java) { connection.unsubscribe(0) }

        assertSame(detach, failure)
        assertSame(finish, failure.suppressed.single())
        assertEquals(1, finishes)
        port.beforeEnd = {}
        connection.unsubscribe(0)
        assertEquals(1, finishes)
        assertEquals(listOf(0), port.ended)
    }

    @Test
    fun aMissingReplayIsStillReportedWhenItsFinishThrows() {
        val finish = IllegalArgumentException("Finish failed")

        val failure = assertThrows(IllegalStateException::class.java) {
            connection.openSubscription(0, { Unit }, { it }, requiresReplay = true, finish = { throw finish }) { _, _ -> }
        }

        val report = "Stream 0 received no current value during subscribe."
        assertEquals(listOf(report), port.faults)
        assertEquals(report, failure.message)
        assertSame(finish, failure.suppressed.single())
    }

    @Test
    fun aPortThatFailsToSubscribeKeepsItsExceptionWhenTheFinishThrows() {
        val subscribe = IllegalStateException("Subscribe failed")
        val finish = IllegalArgumentException("Finish failed")
        port.replay = { throw subscribe }

        val failure = assertThrows(IllegalStateException::class.java) { open(0) { throw finish } }

        assertSame(subscribe, failure)
        assertSame(finish, failure.suppressed.single())
        assertTrue(port.active.isEmpty())
    }

    @Test
    fun aFailedOpenOfAnyKindClosesTheScreenAndDetachesTheStreamsAlreadyOpen() {
        val subscribe = IllegalStateException("Event subscribe failed")
        val ended = mutableListOf<Int>()
        port.replay = { stream -> if (stream == 1) throw subscribe else port.send(stream) }
        connection.openSubscription(0, { Unit }, { it }, requiresReplay = true, finish = { ended += 0 }) { _, _ -> }

        val failure = assertThrows(IllegalStateException::class.java) { open(1) { ended += 1 } }

        assertSame(subscribe, failure)
        assertTrue(connection.isClosed)
        assertEquals(listOf(0, 1), ended)
        assertEquals(listOf(0), port.ended)
        assertTrue(port.active.isEmpty())
        assertTrue(port.faults.isEmpty())
        val closed = assertThrows(IllegalStateException::class.java) { open(1) {} }
        assertEquals("Cannot subscribe after the screen closed.", closed.message)
    }

    @Test
    fun aMissingReplayFaultsBeforeAFinishCallbackCanReachThePort() {
        val seen = mutableListOf<String>()
        port.onRun = { member, _ -> seen += "run $member" }
        port.onFault = { seen += "fault" }
        port.beforeEnd = { seen += "unsubscribe $it" }
        port.replay = { stream -> seen += "subscribe $stream"; if (stream == 1) port.send(1) }
        open(1) { reenter(1); seen += "finish 1" }

        val failure = assertThrows(IllegalStateException::class.java) {
            connection.openSubscription(0, { Unit }, { it }, requiresReplay = true, finish = {
                reenter(0)
                seen += "finish 0"
            }) { _, _ -> }
        }

        assertEquals("Stream 0 received no current value during subscribe.", failure.message)
        assertTrue(failure.suppressed.isEmpty())
        assertEquals(listOf("subscribe 1", "subscribe 0", "fault", "finish 1", "finish 0"), seen)
        assertTrue(connection.isClosed)
    }

    @Test
    fun finishCallbacksOnCloseAndOnAFailedOpenCannotReachThePort() {
        for (failOpen in listOf(false, true)) {
            val host = TestPort()
            val link = OahuConnection(host)
            val seen = mutableListOf<String>()
            host.onRun = { member, _ -> seen += "run $member" }
            host.beforeEnd = { seen += "unsubscribe $it" }
            host.replay = { stream -> seen += "subscribe $stream"; if (stream == 1) error("Open failed") }
            link.openSubscription(0, { Unit }, { it }, requiresReplay = false, finish = {
                link.call(7)
                assertThrows(IllegalStateException::class.java) { link.subscribe(2, { Unit }) {} }
                link.unsubscribe(0)
                link.close()
                seen += "finish 0"
            }) { _, _ -> }

            if (failOpen) assertThrows(IllegalStateException::class.java) { link.subscribe(1, { Unit }) {} } else link.close()

            val opened = if (failOpen) listOf("subscribe 0", "subscribe 1") else listOf("subscribe 0")
            val detached = if (failOpen) listOf("unsubscribe 0", "unsubscribe 1") else listOf("unsubscribe 0")
            assertEquals(opened + "finish 0" + detached, seen)
            assertTrue(host.active.isEmpty())
        }
    }

    @Test
    fun aFinishCallbackOnUnsubscribeRunsAfterTheDetachAndTheScreenStaysOpen() {
        val seen = mutableListOf<String>()
        port.onRun = { member, _ -> seen += "run $member" }
        port.beforeEnd = { seen += "unsubscribe $it" }
        open(0) { connection.call(7); seen += "finish 0" }

        connection.unsubscribe(0)

        assertEquals(listOf("unsubscribe 0", "run 7", "finish 0"), seen)
        assertFalse(connection.isClosed)
    }

    // A finish callback that calls back into every member of its connection.
    private fun reenter(stream: Int) {
        connection.call(7)
        assertThrows(IllegalStateException::class.java) { connection.subscribe(9, { Unit }) {} }
        connection.unsubscribe(stream)
        connection.close()
    }
}
