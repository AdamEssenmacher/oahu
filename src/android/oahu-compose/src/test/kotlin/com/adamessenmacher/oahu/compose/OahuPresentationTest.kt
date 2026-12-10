package com.adamessenmacher.oahu.compose

import android.widget.FrameLayout
import androidx.activity.ComponentActivity
import androidx.compose.foundation.clickable
import androidx.compose.foundation.text.BasicText
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.findViewTreeLifecycleOwner
import com.adamessenmacher.oahu.abi.OahuMounts
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertSame
import org.junit.Assert.assertThrows
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [36])
class OahuPresentationTest {
    @get:Rule val ui = createAndroidComposeRule<ComponentActivity>()

    @Test
    fun mountInheritsHostEnvironmentAndKeepsOutgoingContentDuringExit() {
        val destination = staticCompositionLocalOf { "missing" }
        var closes = 0
        var edits by mutableIntStateOf(0)
        val handle = OahuComposeScreen(ui.activity, { closes++ }) {
            BasicText("${destination.current} $edits", Modifier.clickable { edits++ })
        }
        val id = ui.runOnIdle { OahuMounts.register(handle) }
        var active by mutableLongStateOf(id)
        ui.setContent {
            CompositionLocalProvider(destination provides "Detail") { OahuMount(active) }
        }
        ui.onNodeWithText("Detail 0").performClick()
        ui.onNodeWithText("Detail 1").assertExists()
        ui.runOnIdle {
            assertThrows(IllegalStateException::class.java) { handle.view }
            assertThrows(IllegalStateException::class.java) { OahuMounts.register(handle) }
            OahuMounts.unregister(id)
            handle.close()
            handle.close()
            assertEquals(1, closes)
        }
        ui.onNodeWithText("Detail 1").assertExists()
        ui.runOnIdle { active = 0 }
        ui.onNodeWithText("Detail 1").assertDoesNotExist()
        ui.runOnIdle { active = id }
        ui.onNodeWithText("Detail 1").assertDoesNotExist()
    }

    @Test
    fun replacingMountAtOnePositionCreatesFreshRememberedState() {
        val first = OahuComposeScreen(ui.activity, {}) {
            var edited by remember { mutableStateOf(false) }
            BasicText(if (edited) "edited" else "first", Modifier.clickable { edited = true })
        }
        val second = OahuComposeScreen(ui.activity, {}) { BasicText("second") }
        val firstId = ui.runOnIdle { OahuMounts.register(first) }
        val secondId = ui.runOnIdle { OahuMounts.register(second) }
        assertNotEquals(firstId, secondId)
        var target by mutableLongStateOf(firstId)
        ui.setContent { OahuMount(target) }
        ui.onNodeWithText("first").performClick()
        ui.onNodeWithText("edited").assertExists()
        ui.runOnIdle { target = secondId }
        ui.onNodeWithText("second").assertExists()
        ui.runOnIdle { target = firstId }
        ui.onNodeWithText("first").assertExists()
        ui.runOnIdle {
            first.close()
            second.close()
        }
    }

    @Test
    fun containerSurvivesDetachAndDisposesCompositionBeforeModel() {
        val order = mutableListOf<String>()
        var compositions = 0
        val handle = OahuComposeScreen(ui.activity, { order += "model" }) {
            val instance = remember { ++compositions }
            DisposableEffect(Unit) { onDispose { order += "composition" } }
            BasicText("container $instance")
        }
        val host = ui.runOnIdle {
            FrameLayout(ui.activity).also {
                ui.activity.setContentView(it)
                it.addView(handle.view)
            }
        }
        ui.onNodeWithText("container 1").assertExists()
        ui.runOnIdle {
            val view = handle.view
            val lifecycle = checkNotNull(view.findViewTreeLifecycleOwner()).lifecycle
            assertSame(view, handle.view)
            assertThrows(IllegalStateException::class.java) { OahuMounts.register(handle) }
            host.removeView(view)
            assertEquals(Lifecycle.State.CREATED, lifecycle.currentState)
            host.addView(view)
        }
        ui.onNodeWithText("container 1").assertExists()
        ui.runOnIdle {
            val lifecycle = checkNotNull(handle.view.findViewTreeLifecycleOwner()).lifecycle
            handle.close()
            handle.close()
            assertEquals(Lifecycle.State.DESTROYED, lifecycle.currentState)
            assertEquals(listOf("composition", "model"), order)
            assertThrows(IllegalStateException::class.java) { handle.view }
        }
    }
}
