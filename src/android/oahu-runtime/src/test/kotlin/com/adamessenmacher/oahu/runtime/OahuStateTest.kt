package com.adamessenmacher.oahu.runtime

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

class OahuStateTest {
    private val port = TestPort()
    private val connection = OahuConnection(port)

    @Test
    fun nullIsARealReplayAndLaterValuesArriveUntilClose() {
        port.replay = { stream -> port.send(stream) { it.writeNullable(null, OahuWriter::writeString) } }
        val state = connection.subscribeState(0) { it.readNullable(OahuReader::readString) }
        assertNull(state.value)
        assertFalse(state is MutableStateFlow<*>)
        port.send(0) { it.writeNullable("present", OahuWriter::writeString) }
        assertEquals("present", state.value)
        connection.close()
        port.send(0) { it.writeNullable(null, OahuWriter::writeString) }
        assertEquals("present", state.value)
    }

    @Test
    fun missingStateReplayIsAFaultAndCallsThePortNoMore() {
        assertMissingReplayFaults { connection.subscribeState(1, OahuReader::readInt) }
    }

    @Test
    fun missingEditableReplayIsAFaultAndCallsThePortNoMore() {
        assertMissingReplayFaults {
            connection.subscribeEditable(1, 5, OahuReader::readInt, OahuWriter::writeInt)
        }
    }

    @Test
    fun subscribeDuringTheProvidersHashReadIsAFault() {
        // While the exporter reads a screen provider's contract hash it answers every subscribe with nothing.
        // A hand-written provider that subscribes in its hash getter therefore faults, and on Android the app ends.
        val hashRead = TestPort()
        var opened: OahuConnection? = null
        var applied = 0
        val provider = object {
            val contractHash: Long
                get() {
                    val screen = OahuConnection(hashRead).also { opened = it }
                    screen.subscribeState(0) { reader -> reader.readInt().also { applied++ } }
                    return 1
                }
        }

        val failure = assertThrows(IllegalStateException::class.java) { provider.contractHash }

        val report = "Stream 0 received no current value during subscribe."
        assertEquals(listOf(report), hashRead.faults)
        assertEquals(report, failure.message)
        val screen = opened!!
        assertTrue(screen.isClosed)
        hashRead.send(0) { it.writeInt(10) }
        screen.close()
        assertEquals(0, applied)
        assertTrue(hashRead.ended.isEmpty())
        assertEquals(listOf(report), hashRead.faults)
    }

    private fun assertMissingReplayFaults(open: () -> Unit) {
        var earlier = 0
        connection.subscribe(0, { Unit }) { earlier++ }
        var closedWhenReported = false
        port.onFault = { closedWhenReported = connection.isClosed }

        // A host ends the process inside the report. This test port returns, so the open has no value to return.
        val failure = assertThrows(IllegalStateException::class.java) { open() }

        val report = "Stream 1 received no current value during subscribe."
        assertEquals(listOf(report), port.faults)
        assertEquals(report, failure.message)
        assertTrue(closedWhenReported)
        assertTrue(connection.isClosed)
        port.send(0)
        port.send(1) { it.writeInt(10) }
        connection.close()
        assertEquals(0, earlier)
        assertTrue(port.ended.isEmpty())
        assertEquals(listOf(report), port.faults)
    }

    @Test
    fun unsubscribingBeforeReplayStillClosesEarlierStreams() {
        assertEndedOpenClosesScreen(replayFirst = false)
    }

    @Test
    fun unsubscribingAfterReplayStillClosesEarlierStreams() {
        assertEndedOpenClosesScreen(replayFirst = true)
    }

    private fun assertEndedOpenClosesScreen(replayFirst: Boolean) {
        connection.subscribe(0, { Unit }) { connection.unsubscribe(1) }
        port.replay = { stream ->
            if (replayFirst) port.send(stream) { it.writeInt(10) }
            port.send(0)
        }

        assertThrows(IllegalStateException::class.java) {
            connection.subscribeState(1, OahuReader::readInt)
        }

        assertTrue(connection.isClosed)
        assertEquals(listOf(1, 0), port.ended)
        assertTrue(port.active.isEmpty())
    }

    @Test
    fun aThrowingStateOpenClosesEarlierStreamsAndKeepsTheOpeningException() {
        port.replay = { stream -> port.send(stream) { it.writeInt(10) } }
        val earlier = connection.subscribeState(0, OahuReader::readInt)
        val opening = IllegalArgumentException("Open failed")
        val cleanup = IllegalStateException("Teardown failed")
        port.replay = { throw opening }
        port.onEnd = { throw cleanup }

        val failure = assertThrows(IllegalArgumentException::class.java) {
            connection.subscribeState(1, OahuReader::readInt)
        }

        assertSame(opening, failure)
        assertSame(cleanup, failure.suppressed.single())
        assertEquals(listOf(0), port.ended)
        assertTrue(port.active.isEmpty())
        assertTrue(connection.isClosed)
        port.send(0) { it.writeInt(11) }
        assertEquals(10, earlier.value)
    }

    @Test
    fun replacingTheSubscriptionAfterReplayRefusesTheOldEditableAndKeepsTheReplacement() {
        assertReplacementSurvives(replayOriginal = true)
    }

    @Test
    fun replacingTheSubscriptionBeforeReplayKeepsTheReplacement() {
        assertReplacementSurvives(replayOriginal = false)
    }

    private fun assertReplacementSurvives(replayOriginal: Boolean) {
        lateinit var replacement: StateFlow<Int>
        connection.subscribe(0, { Unit }) {
            connection.unsubscribe(1)
            port.replay = { stream -> port.send(stream) { it.writeInt(20) } }
            replacement = connection.subscribeState(1, OahuReader::readInt)
        }
        port.replay = { stream ->
            if (replayOriginal) port.send(stream) { it.writeInt(10) }
            port.send(0)
        }

        assertThrows(IllegalStateException::class.java) {
            connection.subscribeEditable(1, 5, OahuReader::readInt, OahuWriter::writeInt)
        }

        assertEquals(setOf(0, 1), port.active)
        assertEquals(20, replacement.value)
        port.send(1) { it.writeInt(21) }
        assertEquals(21, replacement.value)
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun aDuplicateStateOpenLeavesItsExistingStateSubscribed() {
        port.replay = { stream -> port.send(stream) { it.writeInt(10) } }
        val existing = connection.subscribeState(1, OahuReader::readInt)

        assertThrows(IllegalStateException::class.java) { connection.subscribeState(1, OahuReader::readInt) }

        port.send(1) { it.writeInt(11) }
        assertEquals(11, existing.value)
        assertTrue(port.ended.isEmpty())
    }

    @Test
    fun detachedEditableCannotProposeBeforeOrAfterItsStreamIsReopened() {
        var current = 1
        val proposals = mutableListOf<Int>()
        port.replay = { stream -> port.send(stream) { it.writeInt(current) } }
        port.onRun = { _, bytes ->
            current = OahuReader(bytes).readInt()
            proposals += current
            port.send(1) { it.writeInt(current) }
        }
        var encodes = 0
        val original = connection.subscribeEditable(1, 4, OahuReader::readInt) { writer, value ->
            encodes++
            writer.writeInt(value)
        }
        connection.unsubscribe(1)
        original.set(98)
        assertEquals(0, encodes)
        assertTrue(proposals.isEmpty())

        current = 2
        val replacement = connection.subscribeEditable(1, 4, OahuReader::readInt, OahuWriter::writeInt)
        original.set(99)
        assertEquals(0, encodes)
        assertEquals(1, original.value)
        assertEquals(2, replacement.value)
        replacement.set(3)
        assertEquals(listOf(3), proposals)
        assertEquals(3, replacement.value)
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun replacingTheStreamDuringEncodingDropsTheOldProposal() {
        port.replay = { stream -> port.send(stream) { it.writeInt(2) } }
        lateinit var replacement: OahuEditable<Int>
        val original = connection.subscribeEditable(1, 4, OahuReader::readInt) { writer, value ->
            writer.writeInt(value)
            connection.unsubscribe(1)
            replacement = connection.subscribeEditable(1, 4, OahuReader::readInt, OahuWriter::writeInt)
        }
        original.set(99)
        port.onRun = { _, bytes -> port.sink.receive(1, bytes) }
        replacement.set(3)
        assertEquals(2, original.value)
        assertEquals(3, replacement.value)
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun editsSendEvenEqualProposalsAndOnlyPublishTheExportersAnswer() {
        port.replay = { stream -> port.send(stream) { it.writeString("before") } }
        val name = connection.subscribeEditable(3, 8, OahuReader::readString, OahuWriter::writeString)
        val proposals = mutableListOf<String>()
        port.onRun = { member, bytes ->
            assertEquals(8, member)
            val proposal = OahuReader(bytes).readString()
            proposals += proposal
            if (proposal.isNotBlank()) port.send(3) { it.writeString(proposal.trim()) }
        }
        name.set("before")
        name.set("  edited  ")
        assertEquals("edited", name.value)
        name.set("   ")
        assertEquals("edited", name.flow.value)
        connection.close()
        name.set("after close")
        assertEquals(listOf("before", "  edited  ", "   "), proposals)
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun aReentrantProposalKeepsTheOldValueUntilTheEnclosingTurnDelivers() {
        port.replay = { stream -> port.send(stream) { it.writeBool(false) } }
        val enabled = connection.subscribeEditable(1, 4, OahuReader::readBool, OahuWriter::writeBool)
        port.replay = {}
        var pending: Boolean? = null
        port.onRun = { _, bytes -> pending = OahuReader(bytes).readBool() }
        connection.subscribe(2, { Unit }) {
            enabled.set(true)
            assertFalse(enabled.value)
        }
        port.send(2)
        assertEquals(true, pending)
        assertFalse(enabled.value)
        port.send(1) { it.writeBool(checkNotNull(pending)) }
        assertTrue(enabled.value)
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun badBytesCannotReplaceAnAlreadyReplayedState() {
        port.replay = { stream -> port.send(stream) { it.writeInt(10) } }
        val state = connection.subscribeState(5, OahuReader::readInt)
        port.send(5) {
            it.writeInt(11)
            it.writeBool(false)
        }
        assertEquals(10, state.value)
        assertTrue(port.faults.single().contains("leftover-bytes"))
    }
}
