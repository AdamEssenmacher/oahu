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
import androidx.compose.ui.platform.ViewCompositionStrategy
import androidx.savedstate.SavedStateRegistry
import androidx.savedstate.compose.LocalSavedStateRegistryOwner
import java.util.UUID
import com.adamessenmacher.oahu.abi.OahuMounts
import com.adamessenmacher.oahu.abi.OahuScreenHandle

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

    /** Saved with each of this container's compositions, so close can tell its own saved-state providers apart. */
    private val marker = UUID.randomUUID().toString()

    /** The host registries and keys this container's compositions were registered under. */
    private val slots = LinkedHashSet<Pair<SavedStateRegistry, String>>()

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
                    // Remembered before the screen's content, so it is forgotten after it, and a throwing effect
                    // in the content leaves the marker in this composition's saved state.
                    remember(saveable, host) { saveable?.let { ContainerMarker(it, host, slotKey(view)) } }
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
     * provider. Unregister each provider still in a slot this container used whose saved state carries its marker.
     * A provider of another view, or one whose save throws, stays.
     */
    private fun releaseOwnSlots() {
        val used = slots.toList()
        slots.clear()
        for ((registry, key) in used) {
            val provider = registry.getSavedStateProvider(key) ?: continue
            val saved = try {
                provider.saveState()
            } catch (_: Throwable) {
                continue
            }
            if (saved.getStringArrayList(MARKER_KEY)?.contains(marker) == true) registry.unregisterSavedStateProvider(key)
        }
    }

    /** Registers the marker in one composition's saveable registry while that composition holds it. */
    private inner class ContainerMarker(
        private val saveable: SaveableStateRegistry,
        private val host: SavedStateRegistry,
        private val key: String,
    ) : RememberObserver {
        private var entry: SaveableStateRegistry.Entry? = null

        override fun onRemembered() {
            // A marker restored from an earlier container in this slot is not this one's. Consume it.
            saveable.consumeRestored(MARKER_KEY)
            entry = saveable.registerProvider(MARKER_KEY) { marker }
            slots += host to key
        }

        override fun onForgotten() {
            entry?.unregister()
            entry = null
        }

        override fun onAbandoned() = Unit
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
