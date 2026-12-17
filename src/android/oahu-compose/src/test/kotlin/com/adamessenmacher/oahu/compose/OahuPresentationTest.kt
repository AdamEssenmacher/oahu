package com.adamessenmacher.oahu.compose

import android.widget.FrameLayout
import androidx.activity.ComponentActivity
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.text.BasicText
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.ComposeView
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.test.assertCountEquals
import androidx.compose.ui.test.assertHeightIsEqualTo
import androidx.compose.ui.test.assertWidthIsEqualTo
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onChildren
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.findViewTreeLifecycleOwner
import com.adamessenmacher.oahu.compose.abi.LoggedIds
import com.adamessenmacher.oahu.compose.abi.OahuMounts
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertSame
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.shadows.ShadowLog

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [28, 36])
class OahuPresentationTest {
    @get:Rule val ui = createAndroidComposeRule<ComponentActivity>()

    @Test
    fun aDeferredPlacementCanCheckRegistrationAgainWithoutDrawingContent() {
        ui.runOnIdle {
            val first = OahuComposeScreen(ui.activity, {}) { error("Unexpected composition") }
            val second = OahuComposeScreen(ui.activity, {}) { error("Unexpected composition") }
            val a = OahuMounts.register(first)
            val b = OahuMounts.register(second)
            try {
                assertFalse(OahuMounts.isRegistered(0))
                assertTrue(listOf(a, b).all(OahuMounts::isRegistered))
                OahuMounts.unregister(b)
                assertFalse(listOf(a, b).all(OahuMounts::isRegistered))
                assertTrue(OahuMounts.isRegistered(a))
                first.close()
                assertFalse(OahuMounts.isRegistered(a))
            } finally {
                first.close()
                second.close()
            }
        }
    }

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
            CompositionLocalProvider(destination provides "Detail") {
                Box(Modifier.testTag("mount")) { OahuMount(active) }
            }
        }
        ui.onNodeWithText("Detail 0").performClick()
        ui.onNodeWithText("Detail 1").assertExists()
        ui.runOnIdle {
            assertThrows(IllegalStateException::class.java) { handle.view }
            assertThrows(IllegalStateException::class.java) { OahuMounts.register(handle) }
            OahuMounts.unregister(id)
            assertFalse(OahuMounts.isRegistered(id))
            handle.close()
            handle.close()
            assertEquals(1, closes)
        }
        ui.onNodeWithText("Detail 1").assertExists()
        ui.runOnIdle { active = 0 }
        assertNothingIsDrawn()
        ui.runOnIdle { active = id }
        assertNothingIsDrawn()
    }

    // An ID that resolves to no screen draws nothing and takes no space: 0, a negative ID, a positive one never issued,
    // and one no longer registered.
    @Test
    fun aMountOfAnIdThatIsNotRegisteredDrawsNothing() {
        val handle = OahuComposeScreen(ui.activity, {}) { BasicText("Shown") }
        val gone = ui.runOnIdle { OahuMounts.register(handle).also { handle.close() } }
        // IDs are issued in increasing order, so the one after the last issued has not been.
        val unissued = gone + 1
        var target by mutableLongStateOf(0)
        ui.setContent { Box(Modifier.testTag("mount")) { OahuMount(target) } }
        for (id in listOf(0L, -1L, Long.MIN_VALUE, unissued, gone)) {
            ui.runOnIdle {
                assertFalse(OahuMounts.isRegistered(id))
                target = id
            }
            assertNothingIsDrawn()
        }
    }

    // A placement that resolved its screen keeps drawing it after the ID is unregistered, as an
    // outgoing destination finishing its exit does, and logs nothing however often it recomposes. A
    // new placement of the ID then draws nothing and logs one line, once, however often it
    // recomposes and however many new placements follow. The key is a new, equal list on each
    // composition, so the mount is not skipped and does recompose; an equal key is the same
    // destination, so it stays the same placement.
    @Test
    fun onlyANewPlacementOfAnUnregisteredIdLogsAndOnlyOnce() {
        val handle = OahuComposeScreen(ui.activity, {}) { BasicText("Shown") }
        val id = ui.runOnIdle { OahuMounts.register(handle) }
        var active by mutableLongStateOf(id)
        var redraws by mutableIntStateOf(0)
        ui.setContent {
            Box(Modifier.testTag("mount")) {
                BasicText("$redraws")
                OahuMount(active, arrayListOf("detail"))
            }
        }
        ui.onNodeWithText("Shown").assertExists()
        ui.runOnIdle { OahuMounts.unregister(id) }
        repeat(3) {
            ui.runOnIdle { redraws++ }
            ui.onNodeWithText("$redraws").assertExists()
        }
        ui.onNodeWithText("Shown").assertExists()
        ui.runOnIdle { assertFalse(id in OahuMounts.unresolved) }
        assertEquals(0, linesNaming(id))

        repeat(3) {
            ui.runOnIdle { active = 0 }
            ui.runOnIdle { active = id }
            ui.runOnIdle { redraws++ }
            ui.onNodeWithText("$redraws").assertExists()
            ui.onNodeWithText("Shown").assertDoesNotExist()
        }
        ui.runOnIdle { assertTrue(id in OahuMounts.unresolved) }
        assertEquals(1, linesNaming(id))
        ui.runOnIdle { handle.close() }
    }

    @Test
    fun theLogLineNamesTheIdAndWhyItIsNotRegistered() {
        assertEquals(
            "No screen is registered under mount ID 42, so the mount view draws nothing. Either the screen's close " +
                "was requested, which unregisters its ID, or this process never issued the ID, as with one kept from " +
                "an earlier process.",
            OahuMounts.unresolvedMessage(42),
        )
    }

    @Test
    fun eachIdIsLoggedOnceAndTheRecordStaysBounded() {
        val logged = LoggedIds()
        assertTrue(logged.add(1))
        assertFalse(logged.add(1))
        for (id in 2L..LoggedIds.CAPACITY) assertTrue(logged.add(id))
        assertEquals(LoggedIds.CAPACITY, logged.size)
        assertFalse(logged.add(1))
        // Full: a new ID empties the record first, so the record never passes the capacity.
        assertTrue(logged.add(LoggedIds.CAPACITY + 1L))
        assertEquals(1, logged.size)
        assertTrue(logged.add(1))
    }

    private fun linesNaming(id: Long): Int =
        ShadowLog.getLogsForTag(OahuMounts.LOG_TAG).count {
            it.type == android.util.Log.WARN && it.msg == OahuMounts.unresolvedMessage(id)
        }

    private fun assertNothingIsDrawn() {
        ui.onNodeWithTag("mount").onChildren().assertCountEquals(0)
        ui.onNodeWithTag("mount").assertWidthIsEqualTo(0.dp).assertHeightIsEqualTo(0.dp)
    }

    @Test
    fun mountIdsDoNotStartFromTheSameSmallNumberInEachProcess() {
        val handle = OahuComposeScreen(ui.activity, {}) {}
        ui.runOnIdle {
            val id = OahuMounts.register(handle)
            try {
                // The start is drawn from 2^62 values. A counter from zero stays far below this bound.
                assertTrue("Mount ID $id is in the sequential range.", id > 1_000_000_000L)
            } finally {
                handle.close()
            }
        }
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
    fun aScreenClosedFromStartDuringAttachStaysDestroyed() {
        val handle = OahuComposeScreen(ui.activity, {}) {}
        ui.runOnIdle {
            val host = FrameLayout(ui.activity)
            ui.activity.setContentView(host)
            val view = handle.view
            val lifecycle = checkNotNull(view.findViewTreeLifecycleOwner()).lifecycle
            lifecycle.addObserver(LifecycleEventObserver { _, event ->
                if (event == Lifecycle.Event.ON_START) handle.close()
            })
            host.addView(view)
            host.removeView(view)
            assertEquals(Lifecycle.State.DESTROYED, lifecycle.currentState)
            assertThrows(IllegalStateException::class.java) { handle.view }
        }
    }

    @Test
    fun cachedViewNoLongerDrawsProviderContentAfterClose() {
        val handle = OahuComposeScreen(ui.activity, {}) { BasicText("provider content") }
        val cached = ui.runOnIdle { handle.view as ComposeView }
        // Exercise the content retained by the view independently of its destroyed lifecycle.
        var draw by mutableStateOf(true)
        ui.setContent { if (draw) cached.Content() }
        ui.onNodeWithText("provider content").assertExists()
        ui.runOnIdle {
            handle.close()
            draw = false
        }
        ui.onNodeWithText("provider content").assertDoesNotExist()
        ui.runOnIdle { draw = true }
        ui.onNodeWithText("provider content").assertDoesNotExist()
    }

    @Test
    fun cachedViewDrawnInAnotherViewWithTheSameIdLeavesThatViewsSavedState() {
        val id = android.R.id.text1
        val handle = OahuComposeScreen(ui.activity, {}) { BasicText("provider content") }
        val cached = ui.runOnIdle { (handle.view as ComposeView).also { it.id = id } }
        fun hostView(initial: Int, drawCached: Boolean) =
            ComposeView(ui.activity).apply {
                this.id = id
                setContent {
                    var value by rememberSaveable { mutableIntStateOf(initial) }
                    BasicText("host $value", Modifier.clickable { value++ })
                    if (drawCached) cached.Content()
                }
            }
        ui.runOnIdle { ui.activity.setContentView(hostView(10, drawCached = true)) }
        ui.onNodeWithText("provider content").assertExists()
        ui.onNodeWithText("host 10").performClick()
        ui.onNodeWithText("host 11").assertExists()
        ui.runOnIdle { handle.close() }
        ui.activityRule.scenario.recreate()
        ui.runOnIdle { ui.activity.setContentView(hostView(-1, drawCached = false)) }
        ui.onNodeWithText("host 11").assertExists()
    }

    @Test
    fun closeReportsBothFailuresAndRunsModelCleanupOnce() {
        val lifecycleFailure = IllegalStateException("lifecycle observer")
        val modelFailure = IllegalArgumentException("model close")
        var attempts = 0
        lateinit var handle: OahuComposeScreen
        handle = OahuComposeScreen(ui.activity, {
            attempts++
            handle.close()
            throw modelFailure
        }) {}
        ui.runOnIdle {
            val lifecycle = checkNotNull(handle.view.findViewTreeLifecycleOwner()).lifecycle
            lifecycle.addObserver(LifecycleEventObserver { _, event ->
                if (event == Lifecycle.Event.ON_DESTROY) throw lifecycleFailure
            })
            val failure = assertThrows(IllegalStateException::class.java) { handle.close() }
            assertSame(lifecycleFailure, failure)
            assertEquals(listOf(modelFailure), failure.suppressed.toList())
            handle.close()
            assertEquals(1, attempts)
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
