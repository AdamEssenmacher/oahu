@file:OptIn(OahuGeneratedApi::class)

package conformance.model

import androidx.compose.runtime.snapshots.Snapshot
import com.adamessenmacher.oahu.runtime.OahuGeneratedApi
import com.adamessenmacher.oahu.runtime.OahuPreviewPort
import conformance.names.Box
import conformance.names.BoxCodec
import conformance.names.Flow
import conformance.names.FlowCodec
import conformance.names.KProperty
import conformance.names.KPropertyCodec
import conformance.names.Members
import conformance.names.MutableState
import conformance.names.MutableStateCodec
import conformance.names.OahuConnection
import conformance.names.OahuConnectionCodec
import conformance.names.OahuPort
import conformance.names.OahuPortCodec
import conformance.names.T
import conformance.names.TCodec
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.take
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.Duration

/**
 * Drives the generated model of the contract Members through the runtime's preview port, an in-process exporter: each
 * member kind is carried on its stream or member number, in the bytes its codec writes.
 */
class GeneratedModelTest {
    // An exporter with a replay for every state, editable and keyed list of the contract, and its edits.
    private fun exporter(seed: Set<Int> = setOf(0, 1, 2, 5, 6, 7, 8, 9, 10, 11)): OahuPreviewPort {
        val port = OahuPreviewPort()
        if (0 in seed) port.setState(0) { FlowCodec.write(it, Flow(7)) }
        if (1 in seed) port.setState(1) { it.writeString("first") }
        if (2 in seed) port.setState(2) { it.writeBool(false) }
        if (5 in seed) port.setList(5, listOf<Box>(Box.Companion("a", 1, true)), { it.key }, BoxCodec::read, BoxCodec::write)
        if (6 in seed) port.setState(6) { writer -> writer.writeNullable(null as T?) { _, value -> TCodec.write(writer, value) } }
        if (7 in seed) port.setState(7) { writer -> writer.writeList(listOf(OahuConnection(3))) { _, item -> OahuConnectionCodec.write(writer, item) } }
        if (8 in seed) port.setState(8) { it.writeNullable(null as Duration?) { _, _ -> } }
        if (9 in seed) port.setState(9) { it.writeInt(4) }
        if (10 in seed) port.setList(10, emptyList<Box>(), { it.key }, BoxCodec::read, BoxCodec::write)
        if (11 in seed) port.setState(11) { it.writeNullable(null as Int?) { _, _ -> } }
        port.onEdit(1, 1, { it.readString() }, { writer, value -> writer.writeString(value) }) { it.uppercase() }
        port.onEdit(2, 2, { it.readBool() }, { writer, value -> writer.writeBool(value) })
        port.onEdit(4, 8, { reader -> reader.readNullable { reader.readDurationTicks() } }, { writer, ticks -> writer.writeNullable(ticks) { _, value -> writer.writeDurationTicks(value) } })
        return port
    }

    @Test
    fun the_constructor_gives_every_replayed_value() {
        val model = Members(exporter())

        assertEquals(Flow(7), model.`fun`)
        assertEquals("first", model.`is`)
        assertEquals(false, model.isOpen)
        assertEquals(listOf<Box>(Box.Companion("a", 1, true)), model.`in`)
        assertNull(model.port)
        assertEquals(listOf(OahuConnection(3)), model.openSubscription)
        assertNull(model.lasts)
        model._close()
    }

    @Test
    fun a_state_follows_the_exporter_and_is_snapshot_state() {
        val port = exporter()
        val model = Members(port)
        val reads = mutableListOf<Any>()

        port.setState(0) { FlowCodec.write(it, Flow(8)) }
        Snapshot.observe(readObserver = { reads += it }) { model.`fun` }

        assertEquals(Flow(8), model.`fun`)
        assertEquals(1, reads.size)
        model._close()
    }

    @Test
    fun an_edit_proposes_and_the_editable_gives_the_settled_value() {
        val model = Members(exporter())

        model.`is` = "second"
        model.isOpen = true
        model.lasts = Duration.ofMillis(1500)

        assertEquals("SECOND", model.`is`)
        assertEquals(true, model.isOpen)
        assertEquals(Duration.ofMillis(1500), model.lasts)
        model._close()
    }

    // An edit made while another message is being applied, here from an events collector that runs inside the apply of
    // its event, settles before the edit call returns, but the settled value is applied after the current apply.
    @Test
    fun an_edit_made_during_an_apply_is_applied_after_it() {
        val port = exporter()
        val model = Members(port)
        val seen = mutableListOf<String>()
        val scope = CoroutineScope(Dispatchers.Unconfined)
        scope.launch {
            model.`object`.collect {
                model.`is` = "nested"
                seen += model.`is`
            }
        }

        port.publish(3) { MutableStateCodec.write(it, MutableState.Set) }

        assertEquals(listOf("first"), seen)
        assertEquals("NESTED", model.`is`)
        scope.cancel()
        model._close()
    }

    @Test
    fun a_method_sends_its_value_on_its_member_number() {
        val port = exporter()
        val calls = mutableListOf<Any?>()
        port.onMethod(0) { { calls.add("return") } }
        port.onMethod(3) { reader -> KPropertyCodec.read(reader).let { value -> { calls.add(value) } } }
        port.onMethod(5) { reader -> reader.readNullable { OahuPortCodec.read(reader) }.let { value -> { calls.add(value) } } }
        port.onMethod(6) { reader -> reader.readList { reader.readNullable { reader.readDurationTicks() } }.let { value -> { calls.add(value) } } }
        port.onMethod(7) { reader -> reader.readInt().let { value -> { calls.add(value) } } }
        port.onMethod(8) { reader -> reader.readNullable { reader.readString() }.let { value -> { calls.add(value) } } }
        val model = Members(port)

        model.`return`()
        model.call(KProperty.None)
        model.close(OahuPort.Here)
        model.close(null)
        model.subscribeEvents(listOf(Duration.ofSeconds(-1).plusNanos(100), null))
        model.mutableStateOf(5)
        model.checkNotNull(null)

        assertEquals(listOf("return", KProperty.None, OahuPort.Here, null, listOf(-9_999_999L, null), 5, null), calls)
        model._close()
    }

    @Test
    fun events_reach_a_collector_in_order() {
        val port = exporter()
        val model = Members(port)

        port.publish(3) { MutableStateCodec.write(it, MutableState.Unset) }
        port.publish(3) { MutableStateCodec.write(it, MutableState.Set) }
        port.publish(4) { }

        runBlocking {
            assertEquals(listOf(MutableState.Unset, MutableState.Set), model.`object`.take(2).toList())
            assertEquals(Unit, model.pinged.first())
        }
        model._close()
    }

    @Test
    fun a_batch_replaces_the_rows() {
        val port = exporter()
        val model = Members(port)
        val rows = listOf<Box>(Box.Empty("b"), Box.Companion("a", 2, false))

        port.setList(5, rows, { it.key }, BoxCodec::read, BoxCodec::write)

        assertEquals(rows, model.`in`)
        model._close()
    }

    @Test
    fun closing_ends_every_stream_and_drops_later_calls() {
        val port = exporter()
        val model = Members(port)

        model._close()
        model.`return`()
        model.`is` = "late"

        assertEquals(0, port.liveSubscriptions)
        assertTrue(port.calls.isEmpty())
    }

    @Test
    fun a_stream_with_no_replay_is_a_fault_and_closes_the_model() {
        val port = exporter(seed = setOf(0, 1, 2, 5, 6, 8, 9, 10, 11))

        val failure = assertThrows(IllegalStateException::class.java) { Members(port) }

        assertEquals("Stream 7 received no current value during subscribe.", failure.message)
        assertNotNull(port.reportedFault)
        assertEquals(0, port.liveSubscriptions)
    }
}
