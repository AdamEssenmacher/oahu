package com.adamessenmacher.oahu.runtime

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.take
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

class OahuEventsTest {
    private val port = TestPort()
    private val screen by lazy { OahuConnection(port) }
    private fun send(value: Int) = port.send(1) { it.writeInt(value) }

    @Test(timeout = 5_000)
    fun startupKeepsTheNewest64ForOnlyTheFirstCollector() = runBlocking {
        port.replay = { repeat(70, ::send) }
        val events = screen.subscribeEvents(1, OahuReader::readInt)
        val first = mutableListOf<Int>()
        val second = mutableListOf<Int>()
        val a = launch(start = CoroutineStart.UNDISPATCHED) { events.take(66).toList(first) }
        val b = launch(start = CoroutineStart.UNDISPATCHED) { events.take(2).toList(second) }
        repeat(2) { send(7) }
        a.join()
        b.join()
        assertEquals((6..69).toList() + listOf(7, 7), first)
        assertEquals(listOf(7, 7), second)
    }

    @Test(timeout = 5_000)
    fun failedDetachFinishesCollectorsBeforeThePortRetry() = runBlocking {
        val events = screen.subscribeEvents(1, OahuReader::readInt)
        val seen = mutableListOf<Int>()
        val collector = launch(start = CoroutineStart.UNDISPATCHED) { events.toList(seen) }
        send(1)
        port.beforeEnd = { error("before detach") }
        assertThrows(IllegalStateException::class.java) { screen.unsubscribe(1) }
        send(2)
        collector.join()
        assertEquals(listOf(1), seen)
        assertEquals(setOf(1), port.active)
        port.beforeEnd = {}
        screen.unsubscribe(1)
        assertTrue(port.active.isEmpty())
        assertTrue(events.toList().isEmpty())
    }

    @Test(timeout = 5_000)
    fun cancellationDropsTheGapBeforeRecollection() = runBlocking {
        val events = screen.subscribeEvents(1, OahuReader::readInt)
        val a = launch(start = CoroutineStart.UNDISPATCHED) { events.collect {} }
        a.cancelAndJoin()
        send(1)
        val b = launch(start = CoroutineStart.UNDISPATCHED) { assertEquals(2, events.first()) }
        send(2)
        b.join()
        assertEquals(setOf(1), port.active)
    }

    @Test(timeout = 5_000)
    fun slowCollectorDrainsItsOwnNewest64OnClose() = runBlocking {
        val events = screen.subscribeEvents(1, OahuReader::readInt)
        val slow = mutableListOf<Int>()
        val fast = mutableListOf<Int>()
        val gate = CompletableDeferred<Unit>()
        val a = launch(start = CoroutineStart.UNDISPATCHED) { events.collect { slow += it; gate.await() } }
        val b = launch(start = CoroutineStart.UNDISPATCHED) { events.toList(fast) }
        repeat(80) { send(it); kotlinx.coroutines.yield() }
        screen.close()
        gate.complete(Unit)
        a.join()
        b.join()
        assertEquals(listOf(0) + (16..79).toList(), slow)
        assertEquals((0..79).toList(), fast)
        assertTrue(events.toList().isEmpty())
    }

    @Test(timeout = 5_000)
    fun unsubscribeDiscardsUnclaimedEventsAndAllowsAFreshStream() = runBlocking {
        val old = screen.subscribeEvents(1, OahuReader::readInt)
        send(1)
        screen.unsubscribe(1)
        val next = screen.subscribeEvents(1, OahuReader::readInt)
        send(2)
        assertTrue(old.toList().isEmpty())
        assertEquals(2, next.first())
        screen.close()
    }

    @Test(timeout = 5_000)
    fun rejectedMessageIsNeverBufferedAndCloseAfterFaultCompletesCollectors() = runBlocking {
        val events = screen.subscribeEvents(1, OahuReader::readInt)
        val seen = mutableListOf<Int>()
        val collector = launch(start = CoroutineStart.UNDISPATCHED) { events.toList(seen) }
        send(4)
        port.send(1) { it.writeInt(5); it.writeBool(true) }
        assertTrue(port.faults.single().contains("leftover-bytes"))
        screen.close()
        collector.join()
        assertEquals(listOf(4), seen)
    }

    @Test(timeout = 5_000)
    fun unsubscribeAfterFaultCompletesCollectorsWithoutCallingThePort() = runBlocking {
        val events = screen.subscribeEvents(1, OahuReader::readInt)
        val seen = mutableListOf<Int>()
        val collector = launch(start = CoroutineStart.UNDISPATCHED) { events.toList(seen) }
        send(4)
        port.send(1) { it.writeInt(5); it.writeBool(true) }
        assertTrue(port.faults.single().contains("leftover-bytes"))
        screen.unsubscribe(1)
        collector.join()
        assertEquals(listOf(4), seen)
        assertTrue(events.toList().isEmpty())
        assertEquals(setOf(1), port.active)
        assertTrue(port.ended.isEmpty())
        screen.close()
    }

    @Test(timeout = 5_000)
    fun nullAndDuplicateOccurrencesRemainDistinct() = runBlocking {
        val events = screen.subscribeEvents(1) { it.readNullable(OahuReader::readString) }
        repeat(2) { port.send(1) { it.writeNullable(null, OahuWriter::writeString) } }
        assertEquals(listOf(null, null), events.take(2).toList())
    }

    @Test(timeout = 5_000)
    fun closingFromAnInlineCollectorFinishesTheCurrentBroadcast() = runBlocking {
        val events = screen.subscribeEvents(1, OahuReader::readInt)
        val first = launch(Dispatchers.Unconfined) {
            events.collect { screen.close() }
        }
        val seen = mutableListOf<Int>()
        val second = launch(Dispatchers.Unconfined) { events.toList(seen) }

        send(42)
        first.join()
        second.join()
        assertEquals(listOf(42), seen)
        assertTrue(events.toList().isEmpty())
    }

    @Test(timeout = 5_000)
    fun nestedPublicationKeepsTheSameOrderForBothCollectors() = runBlocking {
        val events = screen.subscribeEvents(1, OahuReader::readInt)
        val first = mutableListOf<Int>()
        val second = mutableListOf<Int>()
        val a = launch(Dispatchers.Unconfined) {
            events.collect {
                first += it
                if (it == 1) send(2)
            }
        }
        val b = launch(Dispatchers.Unconfined) { events.toList(second) }
        send(1)
        screen.unsubscribe(1)
        a.join()
        b.join()
        assertEquals(listOf(1, 2), first)
        assertEquals(first, second)
    }
}
