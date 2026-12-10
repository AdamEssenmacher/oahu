package com.adamessenmacher.oahu.runtime

import kotlinx.coroutines.flow.MutableStateFlow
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
    fun missingReplayRefusesTheScreenAndReleasesEarlierStreams() {
        connection.subscribe(0, { Unit }) {}
        val cleanup = IllegalStateException("Teardown failed")
        port.onEnd = { if (it == 0) throw cleanup }
        val failure = assertThrows(IllegalStateException::class.java) {
            connection.subscribeState(1, OahuReader::readInt)
        }
        assertTrue(failure.message!!.contains("Stream 1"))
        assertSame(cleanup, failure.suppressed.single())
        assertEquals(listOf(0, 1), port.ended)
        assertTrue(port.active.isEmpty())
        assertTrue(connection.isClosed)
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
