@file:OptIn(OahuGeneratedApi::class)

package conformance.screens

import android.widget.FrameLayout
import androidx.activity.ComponentActivity
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithText
import com.adamessenmacher.oahu.compose.abi.OahuScreenProvider
import com.adamessenmacher.oahu.runtime.OahuGeneratedApi
import com.adamessenmacher.oahu.runtime.OahuPreviewPort
import java.security.MessageDigest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/**
 * The emitter's screen providers, found by name as the Android host finds them and driven over the preview port: each
 * builds its model and shows the app's screen of the model's name.
 */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [28, 36])
class GeneratedScreenProviderTest {
    @get:Rule val ui = createAndroidComposeRule<ComponentActivity>()

    // As the host does: the fixed package, the contract's native name and ScreenProvider, made with no arguments.
    private fun provider(contract: String) =
        Class.forName("com.adamessenmacher.oahu.screens.${contract}ScreenProvider")
            .getDeclaredConstructor().newInstance() as OahuScreenProvider

    @Test
    fun theProviderShowsTheAppsScreenOverItsModel() {
        val port = OahuPreviewPort().apply { setState(0) { it.writeString("Hello") } }
        val handle = ui.runOnIdle {
            val handle = provider("Welcome").createScreen(ui.activity, port)
            ui.activity.setContentView(FrameLayout(ui.activity).apply { addView(handle.view) })
            handle
        }
        ui.onNodeWithText("Hello").assertExists()
        ui.runOnIdle { port.setState(0) { it.writeString("Again") } }
        ui.onNodeWithText("Again").assertExists()
        ui.runOnIdle {
            assertEquals(1, port.liveSubscriptions)
            handle.close()
            assertEquals(0, port.liveSubscriptions)
            assertNull(port.reportedFault)
        }
    }

    // The model named Context, as Android's Context the provider takes, which the provider imports under an alias.
    @Test
    fun aModelNamedAsAnAndroidTypeIsTheOneItsProviderBuilds() {
        val port = OahuPreviewPort().apply { setState(0) { it.writeInt(7) } }
        val handle = ui.runOnIdle {
            val handle = provider("Context").createScreen(ui.activity, port)
            ui.activity.setContentView(FrameLayout(ui.activity).apply { addView(handle.view) })
            handle
        }
        ui.onNodeWithText("Shown 7").assertExists()
        ui.runOnIdle {
            assertEquals(1, port.liveSubscriptions)
            handle.close()
            assertEquals(0, port.liveSubscriptions)
            assertNull(port.reportedFault)
        }
    }

    // The model of the awaited examples in docs/contracts.md, whose screen awaits Load as it is composed: over a preview
    // port the call returns once the handler has run.
    @Test
    fun theProviderOfAModelWithTaskMethodsShowsItsScreen() {
        var loads = 0
        val port = OahuPreviewPort().apply {
            setState(0) { SaveStatusCodec.write(it, SaveStatus.Editing) }
            onMethod(1) { { loads++ } }
        }
        val handle = ui.runOnIdle {
            val handle = provider("Editor").createScreen(ui.activity, port)
            ui.activity.setContentView(FrameLayout(ui.activity).apply { addView(handle.view) })
            handle
        }
        ui.onNodeWithText("Save").assertExists()
        ui.runOnIdle {
            assertEquals(1, loads)
            assertEquals(1, port.liveSubscriptions)
            handle.close()
            assertEquals(0, port.liveSubscriptions)
            assertNull(port.reportedFault)
        }
    }

    // The hash is the first 8 bytes of the SHA-256 of the contract's signature, big-endian, as the exporter has it.
    @Test
    fun theHashIsTheContractsHashAsTheSameBits() {
        for ((contract, signature) in listOf(
            "Welcome" to "oahu 3 contract Welcome\nstream 0 state Greeting: string\nmember 0 method Wave()",
            "Context" to "oahu 3 contract Context\nstream 0 state Shown: int",
            "Editor" to "oahu 3 contract Editor\nstream 0 state Status: SaveStatus\nmember 0 method Save() task\n" +
                "member 1 method Load() task\ntype SaveStatus = enum {Editing, Saving, Saved, Refused}",
        )) {
            val digest = MessageDigest.getInstance("SHA-256").digest(signature.toByteArray(Charsets.UTF_8))
            val expected = digest.take(8).fold(0L) { hash, byte -> (hash shl 8) or (byte.toLong() and 0xff) }
            assertEquals(expected, provider(contract).contractHash)
        }
    }

    @Test
    fun anUnseededStateIsAMissingReplayAndLeavesNothingConnected() {
        val port = OahuPreviewPort()
        ui.runOnIdle {
            val failure = assertThrows(IllegalStateException::class.java) { provider("Welcome").createScreen(ui.activity, port) }
            assertEquals("Stream 0 received no current value during subscribe.", failure.message)
            assertEquals(0, port.liveSubscriptions)
        }
    }

    @Test
    fun createScreenOffTheUiThreadThrowsAndConnectsNothing() {
        val port = OahuPreviewPort().apply { setState(0) { it.writeString("Hello") } }
        val activity = ui.activity
        var failure: Throwable? = null
        Thread { failure = runCatching { provider("Welcome").createScreen(activity, port) }.exceptionOrNull() }
            .apply { start(); join() }
        assertEquals(IllegalStateException::class.java, failure?.javaClass)
        assertEquals("Create a screen on the Android UI thread.", failure?.message)
        assertEquals(0, port.liveSubscriptions)
    }
}
