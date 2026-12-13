package conformance.model

import com.adamessenmacher.oahu.runtime.ListOp
import conformance.names.Box
import conformance.names.Companion
import conformance.names.Flow
import conformance.names.KProperty
import conformance.names.Members
import conformance.names.MutableState
import conformance.names.OahuConnection
import conformance.names.Preview
import conformance.names.T
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.take
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Test
import java.time.Duration

/**
 * Builds the generated model of the contract Members with its generated preview, as an app's @Preview does, with no
 * exporter: the preview seeds its values, changes a keyed list's rows by a batch of operations, answers its edits and
 * methods and raises its events. The file does not opt in to the runtime's surface for generated code, as an app's
 * preview does not, so ListOp and every preview function are usable without it.
 */
class GeneratedPreviewTest {
    // Seeds every state, editable and keyed list but those named.
    private fun Members.Preview.seed(except: Set<String> = emptySet()) {
        if ("Fun" !in except) setFun(Flow(7))
        if ("Is" !in except) setIs("first")
        if ("IsOpen" !in except) setIsOpen(false)
        if ("In" !in except) setIn(listOf(Box.Companion("a", 1, true)))
        if ("Port" !in except) setPort(null)
        if ("OpenSubscription" !in except) setOpenSubscription(listOf(OahuConnection(3)))
        if ("Lasts" !in except) setLasts(Duration.ofSeconds(2))
        if ("Preview" !in except) setPreview(Preview(4))
        if ("List" !in except) setList(emptyList())
        if ("State" !in except) setState(null)
    }

    @Test
    fun a_preview_built_model_shows_the_seeded_values() {
        val model = Members.preview { seed() }

        assertEquals(Flow(7), model.`fun`)
        assertEquals("first", model.`is`)
        assertEquals(false, model.isOpen)
        assertEquals(listOf<Box>(Box.Companion("a", 1, true)), model.`in`)
        assertNull(model.port)
        assertEquals(listOf(OahuConnection(3)), model.openSubscription)
        assertEquals(Duration.ofSeconds(2), model.lasts)
        assertEquals(Preview(4), model.preview)
        assertEquals(emptyList<Box>(), model.list)
        assertNull(model.state)
        model._close()
    }

    @Test
    fun the_preview_kept_from_configure_changes_values_later() {
        lateinit var preview: Members.Preview
        val model = Members.preview {
            seed()
            preview = this
        }

        preview.setFun(Flow(8))
        preview.setPort(T("here"))
        preview.setList(listOf(Box.Empty("b")))
        preview.setState(Companion.Only)

        assertEquals(Flow(8), model.`fun`)
        assertEquals(T("here"), model.port)
        assertEquals(listOf<Box>(Box.Empty("b")), model.list)
        assertEquals(Companion.Only, model.state)
        model._close()
    }

    // A keyed list's update, in configure, changes the rows the model replays when it is built.
    @Test
    fun an_update_before_the_model_is_built_shows_in_its_replay() {
        val model = Members.preview {
            seed()
            updateIn(listOf(ListOp.Insert(1, Box.Empty("b")), ListOp.Move(0, 1)))
        }

        assertEquals(listOf<Box>(Box.Empty("b"), Box.Companion("a", 1, true)), model.`in`)
        model._close()
    }

    // Once the model is built, an update is delivered to the list it collects.
    @Test
    fun an_update_after_the_model_is_built_is_delivered() {
        lateinit var preview: Members.Preview
        val model = Members.preview {
            seed()
            preview = this
        }

        preview.updateIn(listOf(ListOp.Replace(0, Box.Companion("a", 2, false)), ListOp.Insert(1, Box.Empty("c"))))

        assertEquals(listOf<Box>(Box.Companion("a", 2, false), Box.Empty("c")), model.`in`)
        model._close()
    }

    // A batch that breaks a rule throws, and the rows and the model's list stay as they were.
    @Test
    fun an_update_that_breaks_a_rule_throws_and_changes_nothing() {
        lateinit var preview: Members.Preview
        val model = Members.preview {
            seed()
            preview = this
        }

        for (operations in listOf<List<ListOp<Box>>>(
            listOf(ListOp.Insert(1, Box.Empty("a"))), // a key already present
            listOf(ListOp.Remove(1)), // an index past the end
        )) {
            assertThrows(IllegalArgumentException::class.java) { preview.updateIn(operations) }
        }

        assertEquals(listOf<Box>(Box.Companion("a", 1, true)), model.`in`)
        model._close()
    }

    @Test
    fun an_answered_edit_settles_and_an_unanswered_one_is_ignored() {
        val model = Members.preview {
            seed()
            onIs { it.uppercase() }
            onLasts { it?.plusSeconds(1) }
        }

        model.`is` = "second"
        model.lasts = Duration.ofSeconds(5)
        model.isOpen = true

        assertEquals("SECOND", model.`is`)
        assertEquals(Duration.ofSeconds(6), model.lasts)
        assertEquals(false, model.isOpen)
        model._close()
    }

    @Test
    fun an_answered_method_gets_its_value_and_may_change_values() {
        val calls = mutableListOf<Any?>()
        val model = Members.preview {
            seed()
            onReturn { calls.add("return") }
            onCall { calls.add(it) }
            onSubscribeEvents { calls.add(it) }
            onEdit { setIs(it) }
            onMethod { calls.add("method") }
        }

        model.`return`()
        model.call(KProperty.Some)
        model.subscribeEvents(listOf(null, Duration.ofMillis(1)))
        model.edit("from a method")
        model.method()
        model.checkNotNull("unanswered")

        assertEquals(listOf("return", KProperty.Some, listOf(null, Duration.ofMillis(1)), "method"), calls)
        assertEquals("from a method", model.`is`)
        model._close()
    }

    @Test
    fun raised_events_reach_a_collector() {
        lateinit var preview: Members.Preview
        val model = Members.preview {
            seed()
            preview = this
        }

        preview.emitObject(MutableState.Unset)
        preview.emitPinged()
        preview.emitPublish(null)
        preview.emitPublish(Companion.Only)

        runBlocking {
            assertEquals(MutableState.Unset, model.`object`.first())
            assertEquals(Unit, model.pinged.first())
            assertEquals(listOf(null, Companion.Only), model.publish.take(2).toList())
        }
        model._close()
    }

    // An event raised in configure, before the model subscribes, reaches no one, as the preview's KDoc says: the first
    // value a collector of the same stream gets is the one raised after.
    @Test
    fun an_event_raised_before_the_model_is_built_reaches_no_one() {
        lateinit var preview: Members.Preview
        val model = Members.preview {
            seed()
            emitPublish(null)
            preview = this
        }

        preview.emitPublish(Companion.Only)

        runBlocking { assertEquals(Companion.Only, model.publish.first()) }
        model._close()
    }

    // The runtime's rule for a stream that must replay and does not: the port records the fault, and the open throws.
    @Test
    fun an_unseeded_state_editable_or_keyed_list_is_a_missing_replay() {
        for ((name, stream) in listOf("Fun" to 0, "Is" to 1, "In" to 5, "Preview" to 9)) {
            val failure = assertThrows(IllegalStateException::class.java) { Members.preview { seed(except = setOf(name)) } }

            assertEquals("Stream $stream received no current value during subscribe.", failure.message)
        }
    }
}
