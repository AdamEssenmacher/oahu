package com.adamessenmacher.oahu.compose

import android.view.View
import android.widget.FrameLayout
import androidx.activity.ComponentActivity
import androidx.compose.foundation.clickable
import androidx.compose.foundation.text.BasicText
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.saveable.Saver
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.lifecycle.Lifecycle.Event
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.findViewTreeLifecycleOwner
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleRegistry
import androidx.savedstate.SavedStateRegistryController
import androidx.savedstate.SavedStateRegistryOwner
import androidx.savedstate.setViewTreeSavedStateRegistryOwner
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [28, 36])
class ContainerSavedStateTest {
    @get:Rule val ui = createAndroidComposeRule<ComponentActivity>()

    private fun host() = FrameLayout(ui.activity).also { ui.activity.setContentView(it) }

    private fun counter(label: String, initial: Int, id: Int) =
        OahuComposeScreen(ui.activity, {}) {
            var value by rememberSaveable { mutableIntStateOf(initial) }
            BasicText("$label $value", Modifier.clickable { value++ })
        }.also { it.view.id = id }

    @Test
    fun siblingsRestoreByPlacementWhenRecreatedInReverseOrder() {
        val firstId = android.R.id.text1
        val secondId = android.R.id.text2
        val original = ui.runOnIdle {
            val host = host()
            listOf(counter("first", 1, firstId), counter("second", 10, secondId))
                .onEach { host.addView(it.view) }
        }
        ui.onNodeWithText("first 1").performClick()
        ui.onNodeWithText("second 10").performClick()
        ui.activityRule.scenario.recreate()
        val restored = ui.runOnIdle {
            original.forEach { it.close() }
            val host = host()
            listOf(counter("second", -1, secondId), counter("first", -1, firstId))
                .onEach { host.addView(it.view) }
        }
        ui.onNodeWithText("first 2").assertExists()
        ui.onNodeWithText("second 11").assertExists()
        ui.runOnIdle { restored.forEach { it.close() } }
    }

    @Test
    fun replacementRestoresWhenPreviousRootClosesAfterTheSwap() {
        val host = ui.runOnIdle { host() }
        val first = ui.runOnIdle { counter("first", 1, android.R.id.text1).also { host.addView(it.view) } }
        ui.onNodeWithText("first 1").assertExists()
        val next = ui.runOnIdle {
            val replacement = counter("next", 10, android.R.id.text2)
            host.removeView(first.view)
            host.addView(replacement.view)
            first.close()
            replacement
        }
        ui.onNodeWithText("next 10").performClick()
        ui.onNodeWithText("next 11").assertExists()
        ui.activityRule.scenario.recreate()
        val restored = ui.runOnIdle {
            next.close()
            counter("next", -1, android.R.id.text2).also { ui.activity.setContentView(it.view) }
        }
        ui.onNodeWithText("next 11").assertExists()
        ui.runOnIdle { restored.close() }
    }

    @Test
    fun replacementUnderTheSameIdRestoresAfterAThrowingDisposal() {
        val failure = IllegalStateException("dispose")
        val later = IllegalStateException("model")
        var closes = 0
        replaceUnderTheSameId(
            disposal = { throw failure },
            onClose = { closes++; throw later },
            closeFirst = { first ->
                assertSame(failure, assertThrows(IllegalStateException::class.java) { first.close() })
                assertTrue(failure.suppressed.contains(later))
                assertEquals(1, closes)
            },
        )
        assertEquals(1, closes)
    }

    @Test
    fun replacementUnderTheSameIdRestoresAfterACleanClose() {
        var disposals = 0
        replaceUnderTheSameId(disposal = { disposals++ }, closeFirst = { it.close() })
        assertEquals(1, disposals)
    }

    @Test
    fun replacementUnderTheSameIdRestoresWhenTheModelCloseThrowsAfterACleanDisposal() {
        val failure = IllegalStateException("model")
        var disposals = 0
        replaceUnderTheSameId(
            disposal = { disposals++ },
            onClose = { throw failure },
            closeFirst = { first ->
                assertSame(failure, assertThrows(IllegalStateException::class.java) { first.close() })
            },
        )
        assertEquals(1, disposals)
    }

    @Test
    fun closingAFailedContainerAgainLeavesTheReplacementRegistered() {
        val failure = IllegalStateException("dispose")
        var closes = 0
        replaceUnderTheSameId(
            disposal = { throw failure },
            onClose = { closes++ },
            closeFirst = { first ->
                assertSame(failure, assertThrows(IllegalStateException::class.java) { first.close() })
            },
            afterReplacement = { first -> first.close() },
        )
        assertEquals(1, closes)
    }

    @Test
    fun replacementUnderTheSameIdRestoresAfterAThrowingDisposalWhileDetached() {
        val failure = IllegalStateException("dispose")
        replaceUnderTheSameId(
            disposal = { throw failure },
            placement = Placement.Detached,
            closeFirst = { first ->
                assertSame(failure, assertThrows(IllegalStateException::class.java) { first.close() })
            },
        )
    }

    @Test
    fun replacementUnderTheSameIdRestoresAfterACloseBeforeTheFirstComposition() {
        var disposals = 0
        replaceUnderTheSameId(disposal = { disposals++ }, placement = Placement.NeverAttached, closeFirst = { it.close() })
        assertEquals(0, disposals)
    }

    @Test
    fun aThrowingCloseLeavesTheSlotOfALiveContainerWithTheSameId() {
        val id = android.R.id.text1
        val failure = IllegalStateException("dispose")
        val host = ui.runOnIdle { host() }
        val live = ui.runOnIdle { counter("live", 10, id).also { host.addView(it.view) } }
        ui.onNodeWithText("live 10").performClick()
        ui.onNodeWithText("live 11").assertExists()
        val duplicate = ui.runOnIdle { throwingScreen(id) { throw failure } }
        val duplicateView = ui.runOnIdle { duplicate.view.also { host.addView(it) } }
        ui.onNodeWithText("duplicate 1").assertExists()
        ui.runOnIdle {
            assertSame(failure, assertThrows(IllegalStateException::class.java) { duplicate.close() })
            host.removeView(duplicateView)
        }
        ui.activityRule.scenario.recreate()
        val restored = ui.runOnIdle {
            live.close()
            counter("live", -1, id).also { ui.activity.setContentView(it.view) }
        }
        ui.onNodeWithText("live 11").assertExists()
        ui.runOnIdle { restored.close() }
    }

    @Test
    fun aRecompositionAfterMovingDoesNotClaimTheSlotOfALiveContainerWithTheSameId() {
        val id = android.R.id.text1
        val failure = IllegalStateException("dispose")
        val host = ui.runOnIdle { host() }
        val elsewhere = ui.runOnIdle {
            FrameLayout(ui.activity).also { it.setViewTreeSavedStateRegistryOwner(DetachedOwner()); host.addView(it) }
        }
        // The tag moves this container's registration to another key, so its own slot claim records nothing.
        val tagged = ui.runOnIdle {
            throwingScreen(id) { throw failure }.also {
                it.view.setTag(androidx.compose.ui.R.id.compose_view_saveable_id_tag, "tagged")
                host.addView(it.view)
            }
        }
        val taggedView = ui.runOnIdle { tagged.view }
        val live = ui.runOnIdle { counter("live", 10, id).also { host.addView(it.view) } }
        ui.onNodeWithText("live 10").performClick()
        ui.onNodeWithText("live 11").assertExists()
        // Moving under another owner and back recomposes the tagged container while the live one holds the slot.
        ui.runOnIdle {
            host.removeView(taggedView)
            elsewhere.addView(taggedView)
        }
        ui.runOnIdle {
            elsewhere.removeView(taggedView)
            host.addView(taggedView)
        }
        ui.runOnIdle {
            assertSame(failure, assertThrows(IllegalStateException::class.java) { tagged.close() })
            host.removeView(taggedView)
            // Close found this container's provider under the tag's key and released it.
            assertNull(ui.activity.savedStateRegistry.getSavedStateProvider("SaveableStateRegistry:tagged"))
        }
        ui.activityRule.scenario.recreate()
        val restored = ui.runOnIdle {
            live.close()
            counter("live", -1, id).also { ui.activity.setContentView(it.view) }
        }
        ui.onNodeWithText("live 11").assertExists()
        ui.runOnIdle { restored.close() }
    }

    /** A saved-state owner other than the activity's, already restored. */
    private class DetachedOwner : SavedStateRegistryOwner {
        private val registry = LifecycleRegistry(this)
        private val controller = SavedStateRegistryController.create(this)

        init {
            controller.performAttach()
            controller.performRestore(null)
            registry.currentState = Lifecycle.State.RESUMED
        }

        override val lifecycle: Lifecycle get() = registry
        override val savedStateRegistry get() = controller.savedStateRegistry
    }

    @Test
    fun aThrowingCloseReleasesItsSlotWhenALiveContainerWithTheSameIdAttachedSecond() {
        val id = android.R.id.text1
        val failure = IllegalStateException("dispose")
        val host = ui.runOnIdle { host() }
        val first = ui.runOnIdle { throwingScreen(id) { throw failure } }
        val firstView = ui.runOnIdle { first.view.also { host.addView(it) } }
        // Compose skips registering the second container, since the first holds the slot.
        val second = ui.runOnIdle { counter("second", 10, id).also { host.addView(it.view) } }
        val secondView = ui.runOnIdle { second.view }
        ui.onNodeWithText("duplicate 1").assertExists()
        ui.onNodeWithText("second 10").assertExists()
        ui.runOnIdle {
            assertSame(failure, assertThrows(IllegalStateException::class.java) { first.close() })
            host.removeView(firstView)
            assertNull(ui.activity.savedStateRegistry.getSavedStateProvider("SaveableStateRegistry:$id"))
            second.close()
            host.removeView(secondView)
        }
        restoresAReplacement(host, id)
    }

    @Test
    fun aThrowingCloseLeavesTheSlotOfASameIdContainerAttachedFromItsAttachListener() {
        val id = android.R.id.text1
        val failure = IllegalStateException("dispose")
        val host = ui.runOnIdle { host() }
        val nested = ui.runOnIdle {
            val outer = throwingScreen(id) { throw failure }
            val inner = counter("inner", 10, id)
            val outerView = outer.view
            // The host attaches the inner container while the outer one attaches, before the outer one composes.
            outerView.addOnAttachStateChangeListener(
                object : View.OnAttachStateChangeListener {
                    override fun onViewAttachedToWindow(v: View) {
                        outerView.removeOnAttachStateChangeListener(this)
                        host.addView(inner.view)
                    }

                    override fun onViewDetachedFromWindow(v: View) = Unit
                },
            )
            host.addView(outerView)
            Triple(outer, outerView, inner)
        }
        val (outer, outerView, inner) = nested
        ui.onNodeWithText("inner 10").performClick()
        ui.onNodeWithText("inner 11").assertExists()
        ui.runOnIdle {
            assertSame(failure, assertThrows(IllegalStateException::class.java) { outer.close() })
            host.removeView(outerView)
        }
        ui.activityRule.scenario.recreate()
        val restored = ui.runOnIdle {
            inner.close()
            counter("inner", -1, id).also { ui.activity.setContentView(it.view) }
        }
        ui.onNodeWithText("inner 11").assertExists()
        ui.runOnIdle { restored.close() }
    }

    @Test
    fun aScreenClosedWhileItAttachesLeavesTheSlotFree() {
        val id = android.R.id.text1
        val host = ui.runOnIdle { host() }
        var closes = 0
        ui.runOnIdle {
            val screen = throwingScreen(id, onClose = { closes++ }) {}
            val view = screen.view
            view.findViewTreeLifecycleOwner()!!.lifecycle.addObserver(
                LifecycleEventObserver { _, event -> if (event == Event.ON_START) screen.close() },
            )
            host.addView(view)
            host.removeView(view)
        }
        ui.runOnIdle { assertEquals(1, closes) }
        restoresAReplacement(host, id)
    }

    @Test
    fun aSaverThatReplacesTheSlotDuringCloseKeepsTheReplacement() {
        val id = android.R.id.text1
        val failure = IllegalStateException("dispose")
        val host = ui.runOnIdle { host() }
        var replace: (() -> Unit)? = null
        val first = ui.runOnIdle {
            OahuComposeScreen(ui.activity, {}) {
                val saver = Saver<Int, Int>(save = { value -> replace?.also { replace = null }?.invoke(); value }, restore = { it })
                rememberSaveable(saver = saver) { 1 }
                DisposableEffect(Unit) { onDispose { throw failure } }
                BasicText("first")
            }.also { it.view.id = id }
        }
        val firstView = ui.runOnIdle { first.view.also { host.addView(it) } }
        ui.onNodeWithText("first").assertExists()
        val next = ui.runOnIdle {
            val next = counter("next", 10, id)
            // A saver that runs during close frees the slot and attaches a replacement with the same ID.
            replace = {
                ui.activity.savedStateRegistry.unregisterSavedStateProvider("SaveableStateRegistry:$id")
                host.removeView(firstView)
                host.addView(next.view)
            }
            assertSame(failure, assertThrows(IllegalStateException::class.java) { first.close() })
            // Close need not run the saver. Then attach the replacement here.
            replace?.also { replace = null }?.invoke()
            next
        }
        ui.onNodeWithText("next 10").performClick()
        ui.onNodeWithText("next 11").assertExists()
        ui.activityRule.scenario.recreate()
        val restored = ui.runOnIdle {
            next.close()
            counter("next", -1, id).also { ui.activity.setContentView(it.view) }
        }
        ui.onNodeWithText("next 11").assertExists()
        ui.runOnIdle { restored.close() }
    }

    @Test
    fun aThrowingCloseReleasesItsSlotWhenAScreenSaverAlsoThrows() {
        val id = android.R.id.text1
        val failure = IllegalStateException("dispose")
        val host = ui.runOnIdle { host() }
        var broken = false
        val first = ui.runOnIdle {
            OahuComposeScreen(ui.activity, {}) {
                val saver = Saver<Int, Int>(save = { value -> check(!broken) { "saver" }; value }, restore = { it })
                rememberSaveable(saver = saver) { 1 }
                DisposableEffect(Unit) { onDispose { throw failure } }
                BasicText("first")
            }.also { it.view.id = id }
        }
        val firstView = ui.runOnIdle { first.view.also { host.addView(it) } }
        ui.onNodeWithText("first").assertExists()
        ui.runOnIdle {
            // From here the screen's saver fails, as one reading a resource its effects released can.
            broken = true
            assertSame(failure, assertThrows(IllegalStateException::class.java) { first.close() })
            host.removeView(firstView)
            assertNull(ui.activity.savedStateRegistry.getSavedStateProvider("SaveableStateRegistry:$id"))
        }
        restoresAReplacement(host, id)
    }

    private fun restoresAReplacement(host: FrameLayout, id: Int) {
        val next = ui.runOnIdle { counter("next", 10, id).also { host.addView(it.view) } }
        ui.onNodeWithText("next 10").performClick()
        ui.onNodeWithText("next 11").assertExists()
        ui.activityRule.scenario.recreate()
        val restored = ui.runOnIdle {
            next.close()
            counter("next", -1, id).also { ui.activity.setContentView(it.view) }
        }
        ui.onNodeWithText("next 11").assertExists()
        ui.runOnIdle { restored.close() }
    }

    private enum class Placement { Attached, Detached, NeverAttached }

    private fun throwingScreen(id: Int, onClose: () -> Unit = {}, disposal: () -> Unit) =
        OahuComposeScreen(ui.activity, onClose) {
            var value by rememberSaveable { mutableIntStateOf(1) }
            DisposableEffect(Unit) { onDispose(disposal) }
            BasicText("duplicate $value", Modifier.clickable { value++ })
        }.also { it.view.id = id }

    private fun replaceUnderTheSameId(
        disposal: () -> Unit,
        onClose: () -> Unit = {},
        placement: Placement = Placement.Attached,
        closeFirst: (OahuComposeScreen) -> Unit,
        afterReplacement: (OahuComposeScreen) -> Unit = {},
    ) {
        val id = android.R.id.text1
        val host = ui.runOnIdle { host() }
        val first = ui.runOnIdle { throwingScreen(id, onClose, disposal) }
        val firstView = ui.runOnIdle { first.view }
        if (placement != Placement.NeverAttached) {
            ui.runOnIdle { host.addView(firstView) }
            ui.onNodeWithText("duplicate 1").assertExists()
            if (placement == Placement.Detached) ui.runOnIdle { host.removeView(firstView) }
        }
        val next = ui.runOnIdle {
            closeFirst(first)
            host.removeView(firstView)
            counter("next", 10, id).also { host.addView(it.view) }
        }
        ui.onNodeWithText("next 10").performClick()
        ui.onNodeWithText("next 11").assertExists()
        ui.runOnIdle { afterReplacement(first) }
        ui.activityRule.scenario.recreate()
        val restored = ui.runOnIdle {
            next.close()
            counter("next", -1, id).also { ui.activity.setContentView(it.view) }
        }
        ui.onNodeWithText("next 11").assertExists()
        ui.runOnIdle { restored.close() }
    }
}
