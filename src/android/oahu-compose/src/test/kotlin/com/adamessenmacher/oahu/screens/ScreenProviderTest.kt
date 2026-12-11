@file:OptIn(OahuGeneratedApi::class)

package com.adamessenmacher.oahu.screens

import android.widget.FrameLayout
import androidx.activity.ComponentActivity
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithText
import com.adamessenmacher.oahu.abi.OahuPort
import com.adamessenmacher.oahu.compose.abi.OahuScreenProvider
import com.adamessenmacher.oahu.runtime.OahuGeneratedApi
import com.adamessenmacher.oahu.runtime.OahuPreviewPort
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotSame
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
import org.junit.Assert.assertThrows
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/** A provider written as generated code, over the preview port, as the host calls it. */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [28, 36])
class ScreenProviderTest {
    @get:Rule val ui = createAndroidComposeRule<ComponentActivity>()

    private fun seeded(greeting: String) = OahuPreviewPort().apply { setState(0) { it.writeString(greeting) } }

    @Test
    fun createScreenConnectsTheModelAndItsViewShowsTheReplayedValue() {
        val port = seeded("Hello")
        val provider: OahuScreenProvider = GreetingModelScreenProvider()
        val handle = ui.runOnIdle {
            val handle = provider.createScreen(ui.activity, port)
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

    @Test
    fun eachCreateScreenGivesAnIndependentScreen() {
        val provider = GreetingModelScreenProvider()
        val first = seeded("First")
        val second = seeded("Second")
        ui.runOnIdle {
            val one = provider.createScreen(ui.activity, first)
            val two = provider.createScreen(ui.activity, second)
            assertNotSame(one, two)
            one.close()
            assertEquals(0, first.liveSubscriptions)
            assertEquals(1, second.liveSubscriptions)
            two.close()
            assertEquals(0, second.liveSubscriptions)
        }
    }

    @Test
    fun aHandleThatFailsToBuildClosesTheConnectedModelBeforeTheExceptionLeaves() {
        val port = seeded("Hello")
        val failure = IllegalStateException("No handle")
        var connectedWhenBuilding = -1
        ui.runOnIdle {
            val thrown = assertThrows(IllegalStateException::class.java) {
                connectGreetingScreen(port) { model ->
                    assertEquals("Hello", model.greeting)
                    connectedWhenBuilding = port.liveSubscriptions
                    throw failure
                }
            }
            assertSame(failure, thrown)
            assertEquals(1, connectedWhenBuilding)
            assertEquals(0, port.liveSubscriptions)
        }
    }

    @Test
    fun aModelThatFailsToCloseAfterAFailedBuildTravelsWithTheBuildFailure() {
        val preview = seeded("Hello")
        val detach = IllegalArgumentException("Detach failed")
        // Not a preview port to the connection, so closing the model detaches through it.
        val port = object : OahuPort by preview {
            override fun unsubscribe(stream: Int) = throw detach
        }
        val failure = IllegalStateException("No handle")
        ui.runOnIdle {
            val thrown = assertThrows(IllegalStateException::class.java) {
                connectGreetingScreen(port) { throw failure }
            }
            assertSame(failure, thrown)
            assertSame(detach, thrown.suppressed.single())
        }
    }

    @Test
    fun createScreenOffTheUiThreadThrowsAndConnectsNothing() {
        val port = seeded("Hello")
        val activity = ui.activity
        var failure: Throwable? = null
        Thread { failure = runCatching { GreetingModelScreenProvider().createScreen(activity, port) }.exceptionOrNull() }
            .apply { start(); join() }
        assertEquals(IllegalStateException::class.java, failure?.javaClass)
        assertEquals("Create a screen on the Android UI thread.", failure?.message)
        assertEquals(0, port.liveSubscriptions)
    }

    @Test
    fun theHashIsTheUnsignedHashAsTheSameBits() {
        val hash = GreetingModelScreenProvider().contractHash
        // The host reads getContractHash()J and takes the bits as unsigned, as C# does with unchecked((ulong)value).
        assertEquals(0x8000_0000_0000_0000uL, hash.toULong())
        assertEquals(Long.MIN_VALUE, 0x8000_0000_0000_0000uL.toLong())
        assertEquals("8000000000000000", java.lang.Long.toUnsignedString(hash, 16))
    }
}
