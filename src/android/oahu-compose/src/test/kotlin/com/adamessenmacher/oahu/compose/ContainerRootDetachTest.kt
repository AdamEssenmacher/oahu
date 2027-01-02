package com.adamessenmacher.oahu.compose

import android.os.Looper
import android.view.ViewGroup
import android.widget.FrameLayout
import androidx.activity.ComponentActivity
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.MutableIntState
import androidx.compose.runtime.MutableState
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleRegistry
import androidx.savedstate.SavedStateRegistryController
import androidx.savedstate.SavedStateRegistryOwner
import androidx.savedstate.setViewTreeSavedStateRegistryOwner
import java.time.Duration
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
import org.junit.Assert.assertThrows
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [28, 36])
class ContainerRootDetachTest {
    @Test
    fun rememberedEditSurvivesWhileTheActivityContentRootStaysAttached() {
        // Use the activity's window recomposer. A Compose test rule supplies its own.
        val controller = Robolectric.buildActivity(ComponentActivity::class.java).setup()
        try {
            checkDetach(controller.get(), keepRootAttached = true)
            checkDetach(controller.get(), keepRootAttached = false)
        } finally {
            controller.pause().stop().destroy()
        }
    }

    private fun checkDetach(activity: ComponentActivity, keepRootAttached: Boolean) {
        lateinit var draft: MutableState<String>
        var disposals = 0
        val handle = OahuComposeScreen(activity, {}) {
            val state = remember { mutableStateOf("") }
            SideEffect { draft = state }
            DisposableEffect(Unit) { onDispose { disposals++ } }
        }
        try {
            val view = handle.view
            view.id = android.R.id.text1
            if (keepRootAttached) {
                val root = FrameLayout(activity)
                activity.setContentView(root)
                root.addView(view)
            } else {
                activity.setContentView(view)
            }

            val main = shadowOf(Looper.getMainLooper())
            val frames = Duration.ofMillis(100)
            main.idleFor(frames)
            draft.value = "edited"
            val parent = view.parent as ViewGroup
            parent.removeView(view)
            main.idleFor(frames)
            parent.addView(view)
            main.idleFor(frames)

            assertEquals(if (keepRootAttached) "edited" else "", draft.value)
            assertEquals(if (keepRootAttached) 0 else 1, disposals)
        } finally {
            handle.close()
        }
    }

    @Test
    fun replacementRestoresWhenOnlyTheSecondCompositionThrowsOnDispose() {
        val controller = Robolectric.buildActivity(ComponentActivity::class.java).setup()
        try {
            val activity = controller.get()
            val failure = IllegalStateException("dispose")
            var compositions = 0
            val handle = OahuComposeScreen(activity, {}) {
                val composition = remember { ++compositions }
                DisposableEffect(Unit) { onDispose { if (composition == 2) throw failure } }
            }
            val view = handle.view
            view.id = id
            // Detaching the activity content root ends the first composition. Reattaching starts a second.
            activity.setContentView(view)
            idle()
            val parent = view.parent as ViewGroup
            parent.removeView(view)
            idle()
            parent.addView(view)
            idle()
            assertEquals(2, compositions)
            assertSame(failure, assertThrows(IllegalStateException::class.java) { handle.close() })
            parent.removeView(view)

            val edited = counter(activity, 10)
            edited.value.intValue = 11
            idle()
            controller.recreate()
            edited.handle.close()
            val restored = counter(controller.get(), -1)
            assertEquals(11, restored.value.intValue)
            restored.handle.close()
        } finally {
            controller.pause().stop().destroy()
        }
    }

    @Test
    fun aThrowingCloseReleasesTheSlotOfACompositionStartedUnderAnotherOwner() {
        val controller = Robolectric.buildActivity(ComponentActivity::class.java).setup()
        try {
            val activity = controller.get()
            val failure = IllegalStateException("dispose")
            var compositions = 0
            val handle = OahuComposeScreen(activity, {}) {
                val composition = remember { ++compositions }
                DisposableEffect(Unit) { onDispose { if (composition == 2) throw failure } }
            }
            val view = handle.view
            view.id = id
            activity.setContentView(view)
            idle()
            // A new content root under another owner ends the first composition and starts a second there.
            val other = SeparateOwner()
            activity.setContentView(FrameLayout(activity).also { it.setViewTreeSavedStateRegistryOwner(other) })
            idle()
            (view.parent as? ViewGroup)?.removeView(view)
            val root = activity.findViewById<ViewGroup>(android.R.id.content).getChildAt(0) as ViewGroup
            root.addView(view)
            idle()
            assertEquals(2, compositions)
            assertNull(activity.savedStateRegistry.getSavedStateProvider(key))
            assertNotNull(other.savedStateRegistry.getSavedStateProvider(key))
            assertSame(failure, assertThrows(IllegalStateException::class.java) { handle.close() })
            assertNull(other.savedStateRegistry.getSavedStateProvider(key))
        } finally {
            controller.pause().stop().destroy()
        }
    }

    @Test
    fun aCleanCloseReleasesTheProviderOfAnEarlierCompositionWhoseDisposalThrew() {
        val controller = Robolectric.buildActivity(ComponentActivity::class.java).setup()
        try {
            val activity = controller.get()
            val failure = IllegalStateException("dispose")
            var compositions = 0
            val handle = OahuComposeScreen(activity, {}) {
                val composition = remember { ++compositions }
                DisposableEffect(Unit) { onDispose { if (composition == 1) throw failure } }
            }
            val view = handle.view
            view.id = id
            activity.setContentView(view)
            idle()
            val first = activity.savedStateRegistry.getSavedStateProvider(key)
            assertNotNull(first)
            val parent = view.parent as ViewGroup
            parent.removeView(view)
            idle()
            // The first composition ends when the root reattaches, and its disposal throws to the host.
            val thrown = runCatching { parent.addView(view) }.exceptionOrNull()
            if (view.parent == null) parent.addView(view)
            idle()
            assertSame(failure, thrown)
            assertSame(first, activity.savedStateRegistry.getSavedStateProvider(key))
            handle.close()
            // A replacement can register now. The tests that replace after a throwing close show that it restores.
            assertNull(activity.savedStateRegistry.getSavedStateProvider(key))
        } finally {
            // The throw left the Compose view half attached, so detaching it fails inside Compose.
            runCatching { controller.pause().stop().destroy() }
        }
    }

    @Test
    fun aLaterCompositionDropsTheRecordOfACleanlyDisposedOne() {
        val controller = Robolectric.buildActivity(ComponentActivity::class.java).setup()
        try {
            val activity = controller.get()
            var compositions = 0
            val handle = OahuComposeScreen(activity, {}) {
                DisposableEffect(Unit) {
                    compositions++
                    onDispose {}
                }
            }
            val view = handle.view
            view.id = id
            activity.setContentView(view)
            idle()
            assertEquals(1, handle.ownSlotCount)
            // Detaching the activity content root ends the first composition cleanly. Reattaching starts a second.
            val parent = view.parent as ViewGroup
            parent.removeView(view)
            idle()
            parent.addView(view)
            idle()
            assertEquals(2, compositions)
            assertEquals(1, handle.ownSlotCount)
            handle.close()
            assertEquals(0, handle.ownSlotCount)
        } finally {
            controller.pause().stop().destroy()
        }
    }

    private class Counter(val handle: OahuComposeScreen, val value: MutableIntState)

    private fun counter(activity: ComponentActivity, initial: Int): Counter {
        lateinit var value: MutableIntState
        val handle = OahuComposeScreen(activity, {}) {
            val state = rememberSaveable { mutableIntStateOf(initial) }
            SideEffect { value = state }
        }
        handle.view.id = id
        activity.setContentView(handle.view)
        idle()
        return Counter(handle, value)
    }

    private fun idle() = shadowOf(Looper.getMainLooper()).idleFor(Duration.ofMillis(100))

    /** A saved-state owner other than the activity's, already restored. */
    private class SeparateOwner : SavedStateRegistryOwner {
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

    private companion object {
        const val id = android.R.id.text1
        const val key = "SaveableStateRegistry:$id"
    }
}
