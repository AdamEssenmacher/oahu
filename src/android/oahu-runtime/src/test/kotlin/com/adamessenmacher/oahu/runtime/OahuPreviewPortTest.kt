package com.adamessenmacher.oahu.runtime

import java.nio.ByteBuffer
import java.time.Instant
import java.util.concurrent.atomic.AtomicReference
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.take
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

class OahuPreviewPortTest {
    @Test
    fun unobservedEventStreamsCanStillBeSeeded() {
        val port = OahuPreviewPort()
        val screen = OahuConnection(port)
        port.publish(3) { error("An unobserved event must not run its writer.") }
        port.setState(3) { it.writeInt(5) }
        screen.subscribe(4, OahuReader::readInt) {}
        screen.unsubscribe(4)
        port.setState(4) { it.writeInt(6) }
        port.publish(6) { error("An unobserved event must not run its writer.") }
        port.setList(6, listOf("a"), { it }, OahuReader::readString, OahuWriter::writeString)

        assertEquals(5, screen.subscribeState(3, OahuReader::readInt).value)
        assertEquals(6, screen.subscribeState(4, OahuReader::readInt).value)
        assertNull(port.reportedFault)
        screen.subscribe(5, OahuReader::readInt) {}
        assertThrows(IllegalArgumentException::class.java) { port.setState(5) { it.writeInt(7) } }
    }

    @Test
    fun subscribingToAnUnseededStateOrListIsAPreviewFault() {
        for (open in listOf<(OahuConnection) -> Unit>(
            { it.subscribeState(3, OahuReader::readInt) },
            { it.subscribeKeyedList(3, { row -> row }, OahuReader::readString) },
        )) {
            val port = OahuPreviewPort()
            val screen = OahuConnection(port)
            val failure = assertThrows(IllegalStateException::class.java) { open(screen) }
            assertEquals("Stream 3 received no current value during subscribe.", port.reportedFault)
            assertEquals(port.reportedFault, failure.message)
            assertTrue(screen.isClosed)
            val later = assertThrows(IllegalStateException::class.java) { port.setState(3) { it.writeInt(1) } }
            assertEquals(port.reportedFault, later.message)
            screen.close()
        }
    }

    @Test
    fun unobservedEventsSkipTheirWriterAndLetTheMethodFinish() {
        val port = OahuPreviewPort()
        port.setState(0) { it.writeInt(0) }
        val screen = OahuConnection(port)
        val state = screen.subscribeState(0, OahuReader::readInt)
        var calls = 0
        var writes = 0
        port.onMethod(2) { {
            calls++
            port.publish(1) {
                writes++
                check(calls == 2) { "Only the second call has an event subscriber." }
                it.writeInt(calls)
            }
            port.setState(0) { it.writeInt(calls) }
        } }

        screen.call(2)
        assertEquals(1, state.value)
        val events = mutableListOf<Int>()
        screen.subscribe(1, OahuReader::readInt) { events += it }
        screen.call(2)
        screen.unsubscribe(1)
        screen.call(2)
        assertEquals(3, state.value)
        assertEquals(listOf(2), events)
        assertEquals(1, writes)
        assertTrue(port.reportedFailures.isEmpty())
    }

    @Test
    fun retainedWriterCannotChangeEqualityOfThePublishedState() {
        val port = OahuPreviewPort()
        lateinit var original: OahuWriter
        port.setState(0) { original = it; it.writeInt(1) }
        val screen = OahuConnection(port)
        val seen = mutableListOf<Int>()
        screen.subscribe(0, OahuReader::readInt) { seen += it }
        original.writeDouble(0.0)
        port.setState(0) { it.writeInt(1) }
        port.setState(0) { it.writeInt(2) }
        assertEquals(listOf(1, 2), seen)
    }

    @Test(timeout = 5_000)
    fun screenEditsAndAnnouncesThroughTheProductionConnection() = runBlocking {
        val preview = OahuPreviewPort()
        preview.setState(0) { it.writeString("draft") }
        preview.onEdit(2, 0, OahuReader::readString, OahuWriter::writeString) { it.trim() }
        preview.onMethod(3) { reader ->
            val message = reader.readString()
            return@onMethod { repeat(2) { preview.publish(1) { it.writeString(message) } } }
        }
        preview.publish(1) { it.writeString("before screen") }
        val screen = OahuConnection(preview)
        val name = screen.subscribeEditable(0, 2, OahuReader::readString, OahuWriter::writeString)
        val announcements = screen.subscribeEvents(1, OahuReader::readString)
        name.set("  changed ")
        assertEquals("changed", name.value)
        preview.onEdit(2, 0, OahuReader::readString, OahuWriter::writeString) { name.value }
        name.set("refused")
        assertEquals("changed", name.value)
        screen.call(3) { it.writeString(name.value) }
        assertEquals(listOf("changed", "changed"), announcements.take(2).toList())
        assertEquals(listOf(2, 2, 3), preview.calls.map { it.member })
        assertEquals(2, preview.liveSubscriptions)
        screen.close()
        assertTrue(announcements.toList().isEmpty())
        assertEquals(0, preview.liveSubscriptions)
    }

    @Test
    fun outerCallDeliversStreamsInOrderAndCoalescesCurrentValues() {
        val preview = OahuPreviewPort()
        preview.setState(0) { it.writeInt(10) }
        val screen = OahuConnection(preview)
        val seen = mutableListOf<String>()
        screen.subscribe(0, OahuReader::readInt) { seen += "state $it" }
        screen.subscribe(1, OahuReader::readInt) { seen += "event $it" }
        preview.onMethod(2) {
            {
                // A no-op does not put the state ahead of the event in this turn.
                preview.publish(0) { it.writeInt(10) }
                preview.publish(1) { it.writeInt(1) }
                preview.publish(0) { it.writeInt(11) }
                preview.publish(1) { it.writeInt(1) }
                preview.publish(0) { it.writeInt(12) }
                assertEquals(listOf("state 10"), seen)
            }
        }
        screen.call(2)
        val expected = listOf("state 10", "event 1", "event 1", "state 12")
        assertEquals(expected, seen)
        preview.onMethod(2) {
            {
                preview.publish(0) { it.writeInt(11) }
                preview.publish(0) { it.writeInt(12) }
            }
        }
        screen.call(2)
        assertEquals(expected, seen)
    }

    @Test
    fun nestedMemberDuringReplaySettlesAfterTheObserverReturns() {
        val preview = OahuPreviewPort()
        preview.setState(0) { it.writeInt(1) }
        preview.onMethod(2) { { preview.publish(0) { it.writeInt(2) } } }
        val screen = OahuConnection(preview)
        val seen = mutableListOf<Int>()
        screen.subscribe(0, OahuReader::readInt) { value ->
            seen += value
            if (value == 1) {
                screen.call(2)
                assertEquals(listOf(1), seen)
            }
        }
        assertEquals(listOf(1, 2), seen)
        screen.unsubscribe(0)
        assertEquals(2, screen.subscribeState(0, OahuReader::readInt).value)
    }

    @Test
    fun replacingAnObserverSkipsStaleEventsIncludingTheRemainingBatch() {
        val preview = OahuPreviewPort()
        val screen = OahuConnection(preview)
        val seen = mutableListOf<Int>()
        screen.subscribe(1, OahuReader::readInt) {
            seen += it
            screen.unsubscribe(1)
            screen.subscribe(1, OahuReader::readInt) { next -> seen += -next }
            preview.publish(1) { writer -> writer.writeInt(3) }
        }
        preview.onMethod(4) {
            {
                preview.publish(1) { it.writeInt(1) }
                preview.publish(1) { it.writeInt(2) }
            }
        }
        screen.call(4)
        assertEquals(listOf(1, -3), seen)
    }

    @Test
    fun replacingAnObserverPreservesTheQueuedStreamsOrder() {
        val preview = OahuPreviewPort()
        val screen = OahuConnection(preview)
        val seen = mutableListOf<String>()
        screen.subscribe(0, OahuReader::readInt) { seen += "old A$it" }
        screen.subscribe(1, OahuReader::readInt) { seen += "B$it" }
        preview.onMethod(2) { {
            preview.publish(0) { it.writeInt(1) }
            preview.publish(1) { it.writeInt(1) }
            screen.unsubscribe(0)
            screen.subscribe(0, OahuReader::readInt) { seen += "A$it" }
            preview.publish(0) { it.writeInt(2) }
        } }

        screen.call(2)
        assertEquals(listOf("A2", "B1"), seen)
    }

    @Test
    fun replayBeforeTheDrainLeavesTheFullDeliveryAllowance() {
        val preview = OahuPreviewPort()
        val screen = OahuConnection(preview)
        preview.setState(0) { it.writeInt(7) }
        var events = 0
        screen.subscribe(1, { Unit }) { events++ }
        preview.onMethod(2) { {
            assertEquals(7, screen.subscribeState(0, OahuReader::readInt).value)
            repeat(1_000_000) { preview.publish(1) {} }
        } }

        screen.call(2)
        assertEquals(1_000_000, events)
    }

    @Test
    fun replayDuringTheDrainSpendsOneDelivery() {
        val preview = OahuPreviewPort()
        val screen = OahuConnection(preview)
        preview.setState(0) { it.writeInt(7) }
        var events = 0
        screen.subscribe(1, { Unit }) {
            events++
            if (events == 1) screen.subscribeState(0, OahuReader::readInt)
        }
        preview.onMethod(2) { { repeat(1_000_000) { preview.publish(1) {} } } }

        val failure = assertThrows(IllegalStateException::class.java) { screen.call(2) }
        assertEquals("Preview exceeded the delivery limit on stream 1.", failure.message)
        assertEquals(999_999, events)
    }

    @Test(timeout = 5_000)
    fun inlineCollectorCanStopWhileAnotherKeepsReceiving() = runBlocking {
        val preview = OahuPreviewPort()
        val screen = OahuConnection(preview)
        val events = screen.subscribeEvents(0, OahuReader::readInt)
        val a = launch(Dispatchers.Unconfined) { assertEquals(1, events.first()) }
        val b = launch(Dispatchers.Unconfined) { assertEquals(listOf(1, 2), events.take(2).toList()) }
        preview.publish(0) { it.writeInt(1) }
        preview.publish(0) { it.writeInt(2) }
        a.join()
        b.join()
    }

    @Test
    fun methodConsumesOnlyTheBorrowedSliceAndRecordsAnIndependentCopy() {
        val preview = OahuPreviewPort()
        OahuConnection(preview)
        val seen = mutableListOf<Boolean>()
        preview.onMethod(4) { reader ->
            val arg = reader.readBool()
            return@onMethod { seen += arg }
        }
        val buffer = ByteBuffer.allocateDirect(4).put(byteArrayOf(7, 1, 0, 8)).flip().position(1).limit(2)
        preview.run(4, buffer)
        assertEquals(1, buffer.position())
        assertEquals(2, buffer.limit())
        val saved = preview.calls
        buffer.put(1, 0)
        buffer.limit(3)
        preview.run(7, buffer)
        assertEquals(listOf(true), seen)
        assertEquals(listOf(1.toByte()), saved.single().arguments)
        assertEquals(listOf(4, 7), preview.calls.map { it.member })
    }

    @Test
    fun methodFailureReturnsToTheObserverAndTheDrainContinues() {
        val preview = OahuPreviewPort()
        val screen = OahuConnection(preview)
        val failure = IllegalArgumentException("method failed")
        val seen = mutableListOf<Int>()
        screen.subscribe(0, OahuReader::readInt) {
            if (it == 1) screen.call(2)
            seen += it
        }
        preview.onMethod(2) { { throw failure } }
        preview.onMethod(3) { {
            preview.publish(0) { it.writeInt(1) }
            preview.publish(0) { it.writeInt(2) }
        } }

        screen.call(3)
        assertEquals(listOf(1, 2), seen)
        assertEquals(listOf(failure), preview.reportedFailures)
        assertNull(preview.reportedFault)
        assertFalse(screen.isClosed)
    }

    @Test
    fun aMethodFailureAfterANestedFaultIsReportedSeparately() {
        for (rethrowFault in listOf(false, true)) {
            val preview = OahuPreviewPort()
            val screen = OahuConnection(preview)
            preview.onMethod(1) { reader ->
                reader.readBool()
                return@onMethod {}
            }
            // Match the fault's type and message so only the exception's identity distinguishes it.
            lateinit var nestedFault: IllegalStateException
            lateinit var methodFailure: IllegalStateException
            preview.onMethod(2) { {
                try {
                    screen.call(1) { it.writeInt(1) }
                } catch (fault: IllegalStateException) {
                    nestedFault = fault
                    methodFailure = IllegalStateException(fault.message)
                    throw if (rethrowFault) fault else methodFailure
                }
            } }

            val fault = assertThrows(IllegalStateException::class.java) { screen.call(2) }
            assertSame(nestedFault, fault)
            assertEquals(fault.message, preview.reportedFault)
            assertTrue(screen.isClosed)
            assertEquals(if (rethrowFault) emptyList() else listOf(methodFailure), preview.reportedFailures)
        }
    }

    @Test
    fun malformedMethodArgumentStopsThePreviewBeforeTheAction() {
        for ((bytes, detail) in listOf(byteArrayOf(2) to "bool-invalid", byteArrayOf(1, 0) to "leftover-bytes")) {
            val preview = OahuPreviewPort()
            val screen = OahuConnection(preview)
            var calls = 0
            preview.onMethod(4) { reader ->
                reader.readBool()
                return@onMethod { calls++ }
            }
            val failure = assertThrows(IllegalStateException::class.java) { preview.run(4, ByteBuffer.wrap(bytes)) }
            assertEquals(preview.reportedFault, failure.message)
            assertTrue(failure.message!!.contains("Member 4"))
            assertTrue(failure.message!!.contains(detail))
            assertTrue(screen.isClosed)
            screen.call(4) { it.writeBool(true) }
            assertEquals(0, calls)
            assertEquals(listOf(4), preview.calls.map { it.member })
            assertTrue(preview.reportedFailures.isEmpty())
        }
    }

    @Test
    fun anErrorFromAnArgumentReaderStopsThePreviewLikeADeliveryCodec() {
        val preview = OahuPreviewPort()
        val screen = OahuConnection(preview)
        preview.onMethod(4) { TODO("reader") }
        val failure = assertThrows(IllegalStateException::class.java) { preview.run(4, ByteBuffer.allocate(0)) }
        assertEquals(preview.reportedFault, failure.message)
        assertTrue(failure.message!!.contains("Member 4"))
        assertTrue(failure.message!!.contains(NotImplementedError::class.java.name))
        assertTrue(screen.isClosed)
        assertTrue(preview.reportedFailures.isEmpty())
    }

    @Test
    fun aReaderCannotReenterAndRecoverByCatchingTheFault() {
        val preview = OahuPreviewPort()
        val screen = OahuConnection(preview)
        val ran = mutableListOf<Int>()
        preview.onMethod(1) { reader ->
            reader.readBool()
            assertThrows(IllegalStateException::class.java) { screen.call(2) }
            return@onMethod { ran += 1 }
        }
        preview.onMethod(2) { { ran += 2 } }
        // A method action may call another member. Even catching its fault cannot resume the preview.
        preview.onMethod(3) { {
            assertThrows(IllegalStateException::class.java) { screen.call(1) { it.writeBool(true) } }
        } }

        val failure = assertThrows(IllegalStateException::class.java) { screen.call(3) }
        assertEquals("Cannot enter the preview port while decoding member 1.", failure.message)
        assertEquals(preview.reportedFault, failure.message)
        assertTrue(ran.isEmpty())
        assertTrue(preview.reportedFailures.isEmpty())
        assertEquals(listOf(3, 1), preview.calls.map { it.member })
        assertTrue(screen.isClosed)
    }

    @Test(timeout = 5_000)
    fun argumentReaderCannotUnsubscribeOrCloseTheScreen() = runBlocking {
        for (close in listOf(false, true)) {
            val preview = OahuPreviewPort()
            val screen = OahuConnection(preview)
            val events = screen.subscribeEvents(0) { Unit }
            val collector = launch(start = CoroutineStart.UNDISPATCHED) { events.collect {} }
            var ran = false
            preview.onMethod(1) {
                assertThrows(IllegalStateException::class.java) {
                    if (close) screen.close() else screen.unsubscribe(0)
                }
                return@onMethod { ran = true }
            }

            val fault = assertThrows(IllegalStateException::class.java) { screen.call(1) }
            assertEquals("Cannot enter the preview port while decoding member 1.", fault.message)
            assertEquals(fault.message, preview.reportedFault)
            assertFalse(ran)
            assertEquals(1, preview.liveSubscriptions)
            assertTrue(collector.isActive)
            screen.close()
            collector.join()
            assertEquals(0, preview.liveSubscriptions)
        }
    }

    @Test
    fun faultIsReportedInsideDeliveryAndAClosedPreviewReleasesTheScreen() {
        val preview = OahuPreviewPort()
        val screen = OahuConnection(preview)
        screen.subscribe(8, OahuReader::readBool) { error("should not deliver") }
        val failure = assertThrows(IllegalStateException::class.java) {
            preview.publish(8) { it.writeInt(7) }
        }
        assertTrue(screen.isClosed)
        assertEquals(preview.reportedFault, failure.message)
        assertTrue(failure.message!!.contains("Stream 8"))
        assertTrue(failure.message!!.contains("bool-invalid"))
        screen.close()
        screen.close()
        assertEquals(0, preview.liveSubscriptions)
    }

    @Test(timeout = 5_000)
    fun unsubscribeAfterAPreviewFaultCompletesItsCollectors() = runBlocking {
        val preview = OahuPreviewPort()
        val screen = OahuConnection(preview)
        val events = screen.subscribeEvents(8, OahuReader::readBool)
        val seen = mutableListOf<Boolean>()
        val collector = launch(start = CoroutineStart.UNDISPATCHED) { events.toList(seen) }
        preview.publish(8) { it.writeBool(true) }
        assertThrows(IllegalStateException::class.java) { preview.publish(8) { it.writeInt(7) } }
        assertTrue(screen.isClosed)
        screen.unsubscribe(8)
        collector.join()
        assertEquals(listOf(true), seen)
        assertTrue(events.toList().isEmpty())
        screen.close()
        assertEquals(0, preview.liveSubscriptions)
    }

    @Test
    fun outerTurnStopsFeedbackWithoutOverflowingTheStack() {
        val preview = OahuPreviewPort()
        val screen = OahuConnection(preview)
        var seen = 0
        screen.subscribe(1, { Unit }) {
            seen++
            preview.publish(1) {}
        }
        val failure = assertThrows(IllegalStateException::class.java) { preview.publish(1) {} }
        assertEquals(100, seen)
        assertEquals(preview.reportedFault, failure.message)
        assertTrue(failure.message!!.contains("feedback"))
        screen.close()
    }

    @Test
    fun wrongThreadCannotMutateThePreviewAndAnotherScreenCannotAttach() {
        val preview = OahuPreviewPort()
        val failure = AtomicReference<Throwable?>()
        Thread { failure.set(runCatching { preview.setState(0) { it.writeInt(5) } }.exceptionOrNull()) }
            .also { it.start(); it.join() }
        assertTrue(failure.get() is IllegalStateException)
        val screen = OahuConnection(preview)
        assertThrows(IllegalStateException::class.java) { OahuConnection(preview) }
        preview.setState(0) { it.writeInt(1) }
        assertEquals(1, screen.subscribeState(0, OahuReader::readInt).value)
        assertFalse(screen.isClosed)
        assertNull(preview.reportedFault)
    }

    @Test
    fun publicationWritersCannotCallMembersEvenIfTheyCatchTheRefusal() {
        for (state in listOf(false, true)) {
            val port = OahuPreviewPort()
            if (state) port.setState(0) { it.writeInt(0) }
            val screen = OahuConnection(port)
            val seen = mutableListOf<Int>()
            screen.subscribe(0, OahuReader::readInt) { seen += it }
            var calls = 0
            port.onMethod(1) { { calls++ } }

            val fault = assertThrows(IllegalStateException::class.java) {
                port.publish(0) { writer ->
                    runCatching { screen.call(1) }
                    writer.writeInt(1)
                }
            }
            assertEquals(port.reportedFault, fault.message)
            assertTrue(screen.isClosed)
            assertTrue(port.calls.isEmpty())
            assertEquals(0, calls)
            assertEquals(if (state) listOf(0) else emptyList<Int>(), seen)
        }
    }

    @Test
    fun aCaughtEncodingFailureLeavesPreviewStateUnchanged() {
        val preview = OahuPreviewPort()
        preview.setState(0) { it.writeInt(1) }
        val screen = OahuConnection(preview)
        val state = screen.subscribeState(0, OahuReader::readInt)
        val failure = assertThrows(OahuEncodingException::class.java) {
            preview.setState(0) { writer ->
                writer.writeInt(2)
                assertThrows(OahuEncodingException::class.java) { writer.writeCount(-1) }
            }
        }
        assertEquals("negative-count", failure.reason)
        assertEquals(1, state.value)
        screen.unsubscribe(0)
        assertEquals(1, screen.subscribeState(0, OahuReader::readInt).value)
    }

    @Test
    fun equalEditPreservesTheReplayedSignOfZero() {
        val preview = OahuPreviewPort()
        preview.setState(0) { it.writeDouble(0.0) }
        preview.onEdit(2, 0, OahuReader::readDouble, OahuWriter::writeDouble)
        val screen = OahuConnection(preview)
        val edit = screen.subscribeEditable(0, 2, OahuReader::readDouble, OahuWriter::writeDouble)
        edit.set(-0.0)
        assertEquals(0L, edit.value.toRawBits())
        screen.unsubscribe(0)
        assertEquals(0L, screen.subscribeState(0, OahuReader::readDouble).value.toRawBits())
    }

    @Test
    fun nestedDoublesUseContractEqualityForCurrentAndLastDeliveredValues() {
        val preview = OahuPreviewPort()
        val firstNaN = Double.fromBits(0x7ff8000000000001L)
        val nextNaN = Double.fromBits(0x7ff8000000000002L)
        fun set(label: Int, zero: Double, nan: Double) = preview.setState(0) { writer ->
            writer.nested {
                writer.writeList(listOf(zero, nan), OahuWriter::writeDouble)
                writer.writeInt(label)
            }
        }
        set(0, 0.0, firstNaN)
        val screen = OahuConnection(preview)
        val seen = mutableListOf<Pair<List<Long>, Int>>()
        screen.subscribe(0, { reader ->
            reader.readList { it.readDouble().toRawBits() } to reader.readInt()
        }) { seen += it }
        set(0, -0.0, nextNaN)
        preview.onMethod(1) { {
            set(1, 1.0, firstNaN)
            set(0, -0.0, nextNaN)
        } }
        screen.call(1)
        assertEquals(listOf(listOf(0L, firstNaN.toRawBits()) to 0), seen)
        set(2, -0.0, nextNaN)
        assertEquals(listOf((-0.0).toRawBits(), nextNaN.toRawBits()) to 2, seen.last())
        assertEquals(2, seen.size)
    }

    @Test
    fun instantsCompareByWholeTicks() {
        val preview = OahuPreviewPort()
        val base = Instant.EPOCH.plusMillis(1)
        preview.setState(0) { it.writeInstant(base) }
        val screen = OahuConnection(preview)
        val seen = mutableListOf<Instant>()
        screen.subscribe(0, OahuReader::readInstant) { seen += it }
        preview.setState(0) { it.writeInstant(base.plusNanos(99)) }
        preview.setState(0) { it.writeInstant(base.plusNanos(100)) }
        preview.setState(0) { it.writeInstant(base.plusNanos(199)) }
        assertEquals(listOf(base, base), seen)
    }

    @Test
    fun distinctSourceValuesCanDeliverIdenticalWireBytes() {
        val preview = OahuPreviewPort()
        val epoch = Instant.EPOCH
        fun set(time: Instant, text: String) = preview.setState(0) {
            it.writeInstant(time)
            it.writeString(text)
        }
        set(epoch, "\uFFFD")
        val screen = OahuConnection(preview)
        val seen = mutableListOf<Pair<Instant, String>>()
        screen.subscribe(0, { it.readInstant() to it.readString() }) { seen += it }
        set(epoch.plusNanos(100), "\uFFFD")
        set(epoch.plusNanos(100), "\uD800")
        set(epoch.plusNanos(100), "\uD800")
        assertEquals(List(3) { epoch to "\uFFFD" }, seen)
    }
}
