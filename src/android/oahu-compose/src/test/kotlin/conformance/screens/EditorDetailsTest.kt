@file:OptIn(OahuGeneratedApi::class)

package conformance.screens

import androidx.activity.ComponentActivity
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import com.adamessenmacher.oahu.abi.OahuPort
import com.adamessenmacher.oahu.abi.OahuSink
import com.adamessenmacher.oahu.runtime.OahuGeneratedApi
import com.adamessenmacher.oahu.runtime.OahuPreviewPort
import java.nio.ByteBuffer
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/**
 * The example EditorDetails of docs/contracts.md, Cancelling an awaited call, composed over a port that leaves each
 * awaited call waiting until the test completes it, as a C# Load at work does: onLoaded runs once Load's work has
 * ended, and not at all when EditorDetails leaves the composition while Load is at work, before or after that work ends.
 */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [28, 36])
class EditorDetailsTest {
    @get:Rule val ui = createAndroidComposeRule<ComponentActivity>()

    /** A preview port with Status seeded, which records each awaited call and its cancel and leaves the call waiting. */
    private class AwaitingPort(val preview: OahuPreviewPort = OahuPreviewPort()) : OahuPort by preview {
        lateinit var sink: OahuSink
        val awaited = mutableListOf<Pair<Int, Long>>()
        val cancels = mutableListOf<Long>()

        init {
            preview.setState(0) { SaveStatusCodec.write(it, SaveStatus.Editing) }
        }

        override fun connect(sink: OahuSink) {
            this.sink = sink
            preview.connect(sink)
        }

        override fun runAwaited(member: Int, call: Long, argument: ByteBuffer): Boolean {
            awaited += member to call
            return false
        }

        override fun cancel(call: Long) {
            cancels += call
        }
    }

    private val port = AwaitingPort()
    private lateinit var model: Editor
    private var loaded = 0
    private var shown by mutableStateOf(true)

    private fun compose(): Long {
        model = ui.runOnIdle { Editor(port) }
        ui.setContent { if (shown) EditorDetails(model, onLoaded = { loaded++ }) }
        ui.waitForIdle()
        // Load is member 1, awaited on a call of its own.
        val (member, call) = port.awaited.single()
        assertEquals(1, member)
        return call
    }

    @Test
    fun onLoadedRunsOnceLoadsWorkHasEnded() {
        val call = compose()
        assertEquals(0, loaded)

        ui.runOnIdle { port.sink.complete(call) }
        ui.waitForIdle()
        assertEquals(1, loaded)
        assertTrue(port.cancels.isEmpty())
        ui.runOnIdle {
            model._close()
            assertNull(port.preview.reportedFault)
        }
    }

    @Test
    fun leavingTheCompositionWhileLoadIsAtWorkCancelsItsTokenAndOnLoadedDoesNotRun() {
        val call = compose()

        ui.runOnIdle { shown = false }
        ui.waitForIdle()
        // The cancel reaches the port, and the call goes on waiting for Load's work.
        assertEquals(listOf(call), port.cancels)
        assertEquals(0, loaded)

        ui.runOnIdle { port.sink.complete(call) }
        ui.waitForIdle()
        // Once the work has ended the call throws the coroutine's CancellationException, so onLoaded never runs.
        assertEquals(0, loaded)
        assertEquals(listOf(call), port.cancels)
        ui.runOnIdle {
            model._close()
            assertEquals(0, port.preview.liveSubscriptions)
            assertNull(port.preview.reportedFault)
        }
    }
}
