package com.adamessenmacher.oahu.runtime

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
    fun duplicateSubscriptionsLeaveTheFirstHandlerAndFailedOpensCanRetry() {
        port.replay = { error("Open failed") }
        assertThrows(IllegalStateException::class.java) { connection.subscribe(0, { Unit }) {} }
        port.replay = {}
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
    fun outboundCallsFromAnotherThreadNeverUseThePort() {
        var ran = false
        port.onRun = { _, _ -> ran = true }
        val failure = AtomicReference<Throwable>()
        thread {
            failure.set(runCatching { connection.call(4) }.exceptionOrNull())
        }.join()
        assertTrue(failure.get() is IllegalStateException)
        assertFalse(ran)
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
}
