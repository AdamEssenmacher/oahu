package com.adamessenmacher.oahu.compose

import android.content.Context
import android.os.Looper
import android.view.View
import androidx.compose.runtime.Composable
import androidx.compose.runtime.RememberObserver
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.LocalSaveableStateRegistry
import androidx.compose.runtime.saveable.SaveableStateRegistry
import androidx.compose.ui.R
import androidx.compose.ui.platform.ComposeView
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.platform.ViewCompositionStrategy
import androidx.savedstate.SavedStateRegistry
import androidx.savedstate.compose.LocalSavedStateRegistryOwner
import java.lang.ref.WeakReference
import java.util.UUID
import com.adamessenmacher.oahu.compose.abi.OahuMounts
import com.adamessenmacher.oahu.compose.abi.OahuScreenHandle

/**
 * A provider builds one handle around its connected model and supplies the model's close action.
 * The container creates a view on first access. A mount draws the content in its parent's composition.
 */
public class OahuComposeScreen(
    context: Context,
    onClose: () -> Unit,
    content: @Composable () -> Unit,
) : OahuScreenHandle {
    private var viewContext: Context? = context
    private var draw: (@Composable () -> Unit)? = content
    private var closeModel: (() -> Unit)? = onClose
    private var container: ComposeView? = null
    private var owner: ContainerLifecycle? = null
    private var mountId: Long? = null

    /** Identifies this container's compositions in their saved state while each starts. */
    private val marker = UUID.randomUUID().toString()

    /** The saved-state providers this container's compositions registered and may still hold. */
    private val slots = mutableListOf<OwnSlot>()

    /** The number of providers kept, for tests. */
    internal val ownSlotCount: Int get() = slots.size

    override val view: View
        get() {
            checkScreenThread()
            checkNotNull(draw) { "This screen is closed." }
            check(mountId == null) { "This screen already has a mount." }
            container?.let { return it }
            val view = ComposeView(checkNotNull(viewContext))
            val lifecycle = ContainerLifecycle(view)
            try {
                view.setViewCompositionStrategy(ViewCompositionStrategy.DisposeOnLifecycleDestroyed(lifecycle))
                // A host can retain the view after close. Read the content through its clearable owner.
                view.setContent {
                    val saveable = LocalSaveableStateRegistry.current
                    val host = LocalSavedStateRegistryOwner.current.savedStateRegistry
                    // Compose keys a composition's provider by the parent of its owner view. Look for a provider
                    // only when that parent is this container, not when another view draws its content.
                    val composing = LocalView.current.parent === view
                    // Remembered before the screen's content, so it is remembered before any of the content's
                    // saveable values register, and finding the marker runs none of the screen's savers.
                    remember(saveable, host, composing) {
                        saveable?.takeIf { composing }?.let { OwnSlotFinder(it, host, slotKey(view)) }
                    }
                    draw?.invoke()
                }
            } catch (failure: Throwable) {
                lifecycle.close()
                throw failure
            }
            container = view
            owner = lifecycle
            viewContext = null
            return view
        }

    internal fun claimMount(id: Long): @Composable () -> Unit {
        checkScreenThread()
        val content = checkNotNull(draw) { "This screen is closed." }
        check(container == null && mountId == null) { "This screen already has a presentation." }
        mountId = id
        viewContext = null
        return content
    }

    override fun close() {
        checkScreenThread()
        val finish = closeModel ?: return
        closeModel = null
        draw = null
        viewContext = null
        val id = mountId
        mountId = null
        val view = container
        val lifecycle = owner
        container = null
        owner = null
        var failure: Throwable? = null
        fun attempt(action: () -> Unit) {
            try {
                action()
            } catch (error: Throwable) {
                val first = failure
                if (first == null) failure = error else if (first !== error) first.addSuppressed(error)
            }
        }
        if (id != null) attempt { OahuMounts.unregister(id) }
        if (view != null) attempt(view::disposeComposition)
        attempt(::releaseOwnSlots)
        if (lifecycle != null) attempt(lifecycle::close)
        attempt(finish)
        failure?.let { throw it }
    }

    /**
     * A disposal that throws, during close or an earlier detach, stops before Compose unregisters that composition's
     * provider. Unregister each provider this container's compositions registered that still holds its slot.
     */
    private fun releaseOwnSlots() {
        val own = slots.toList()
        slots.clear()
        for (slot in own) slot.release()
    }

    /**
     * When a composition starts, find whether the provider in its slot is the one Compose registered for it. Register
     * the marker in the composition's saveable registry and save the provider in the slot: only this composition's
     * provider returns the marker. The screen's own saveable values register after this, so their savers do not run.
     */
    private inner class OwnSlotFinder(
        private val saveable: SaveableStateRegistry,
        private val host: SavedStateRegistry,
        private val key: String,
    ) : RememberObserver {
        override fun onRemembered() {
            val provider = host.getSavedStateProvider(key) ?: return
            val entry = saveable.registerProvider(MARKER_KEY) { marker }
            val saved = try {
                provider.saveState()
            } catch (_: Throwable) {
                // Another view's provider, whose save fails. This composition's would save only the marker.
                return
            } finally {
                entry.unregister()
            }
            if (saved.getStringArrayList(MARKER_KEY)?.contains(marker) != true) return
            slots.removeAll { !it.held() }
            slots += OwnSlot(host, key, provider)
        }

        override fun onForgotten() = Unit

        override fun onAbandoned() = Unit
    }

    /**
     * A provider one of this container's compositions registered. Weak references let a host registry and a provider
     * it no longer holds be collected. A provider cannot return to a slot once unregistered, so an entry whose slot no
     * longer holds it is done.
     */
    private class OwnSlot(registry: SavedStateRegistry, private val key: String, provider: SavedStateRegistry.SavedStateProvider) {
        private val registry = WeakReference(registry)
        private val provider = WeakReference(provider)

        fun held(): Boolean {
            val provider = provider.get() ?: return false
            return registry.get()?.getSavedStateProvider(key) === provider
        }

        fun release() {
            if (held()) registry.get()?.unregisterSavedStateProvider(key)
        }
    }

    private companion object {
        const val MARKER_KEY = "com.adamessenmacher.oahu.compose.container"

        /**
         * The key Compose registers a container's composition under. This copies a Compose internal: in ui 1.11.3,
         * `DisposableSaveableStateRegistry` uses "SaveableStateRegistry:" and then the view's
         * `compose_view_saveable_id_tag` string, or its ID when no tag is set. If that changes, the tests that replace
         * a container after a throwing disposal fail.
         */
        fun slotKey(view: View) =
            "SaveableStateRegistry:" + ((view.getTag(R.id.compose_view_saveable_id_tag) as? String) ?: view.id.toString())
    }
}

internal fun checkScreenThread() {
    check(Looper.myLooper() === Looper.getMainLooper()) { "Present or close a screen on the Android UI thread." }
}
