package com.adamessenmacher.oahu.compose

import android.content.Context
import android.os.Looper
import android.view.View
import androidx.compose.runtime.Composable
import androidx.compose.ui.platform.ComposeView
import androidx.compose.ui.platform.ViewCompositionStrategy
import androidx.savedstate.SavedStateRegistry
import androidx.savedstate.compose.LocalSavedStateRegistryOwner
import androidx.savedstate.findViewTreeSavedStateRegistryOwner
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
    private var savedStateSlot: SavedStateSlot? = null

    override val view: View
        get() {
            checkScreenThread()
            checkNotNull(draw) { "This screen is closed." }
            check(mountId == null) { "This screen already has a mount." }
            container?.let { return it }
            val view = ComposeView(checkNotNull(viewContext))
            // Set the content on first attach, after checking the slot, and before the lifecycle follows the host.
            view.addOnAttachStateChangeListener(
                object : View.OnAttachStateChangeListener {
                    override fun onViewAttachedToWindow(v: View) {
                        view.removeOnAttachStateChangeListener(this)
                        if (draw != null) compose(view)
                    }

                    override fun onViewDetachedFromWindow(v: View) = Unit
                },
            )
            val lifecycle = ContainerLifecycle(view)
            try {
                view.setViewCompositionStrategy(ViewCompositionStrategy.DisposeOnLifecycleDestroyed(lifecycle))
            } catch (failure: Throwable) {
                lifecycle.close()
                throw failure
            }
            container = view
            owner = lifecycle
            viewContext = null
            return view
        }

    private fun compose(view: ComposeView) {
        // Compose skips registering when the slot is taken, so only a slot free before composition is this one's.
        var claim = view.findViewTreeSavedStateRegistryOwner()?.savedStateRegistry?.let { SavedStateSlot.claim(it, view.id) }
        // A host can retain the view after close. Read the content through its clearable owner.
        view.setContent {
            // Only the first composition follows Compose's registration. Use the claim up then, whatever it finds.
            val pending = claim
            claim = null
            if (pending != null && pending.registry === LocalSavedStateRegistryOwner.current.savedStateRegistry) {
                savedStateSlot = pending.recorded()
            }
            draw?.invoke()
        }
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
        val slot = savedStateSlot
        container = null
        owner = null
        savedStateSlot = null
        var failure: Throwable? = null
        fun attempt(action: () -> Unit): Boolean =
            try {
                action()
                true
            } catch (error: Throwable) {
                val first = failure
                if (first == null) failure = error else if (first !== error) first.addSuppressed(error)
                false
            }
        if (id != null) attempt { OahuMounts.unregister(id) }
        if (view != null && !attempt(view::disposeComposition) && slot != null) attempt(slot::release)
        if (lifecycle != null) attempt(lifecycle::close)
        attempt(finish)
        failure?.let { throw it }
    }
}

/**
 * The saved-state provider Compose registered for a container. Compose registers it before the content runs, and its
 * own disposal unregisters it unless an effect throws first. The key copies a Compose internal: in ui 1.11.3,
 * `DisposableSaveableStateRegistry` uses "SaveableStateRegistry:" and then the view's
 * `R.id.compose_view_saveable_id_tag` string, or its ID when no tag is set. If that changes, the tests that replace a
 * container after a throwing disposal fail. If the host set the tag, Compose uses another key, nothing is recorded
 * under this one, and release does nothing.
 */
private class SavedStateSlot private constructor(val registry: SavedStateRegistry, private val key: String) {
    private var provider: SavedStateRegistry.SavedStateProvider? = null

    /** Record the provider now in the slot that was free before this container composed. */
    fun recorded(): SavedStateSlot? {
        provider = registry.getSavedStateProvider(key) ?: return null
        return this
    }

    /** Free the slot for a replacement with the same ID, unless a different provider holds it now. */
    fun release() {
        // Defensive: the provider holds the slot until its own disposal, which threw, unless the host edits the registry.
        if (registry.getSavedStateProvider(key) === provider) registry.unregisterSavedStateProvider(key)
    }

    companion object {
        /** A claim on the slot under [viewId], or null when another provider already holds it. */
        fun claim(registry: SavedStateRegistry, viewId: Int): SavedStateSlot? {
            val key = "SaveableStateRegistry:$viewId"
            return if (registry.getSavedStateProvider(key) == null) SavedStateSlot(registry, key) else null
        }
    }
}

internal fun checkScreenThread() {
    check(Looper.myLooper() === Looper.getMainLooper()) { "Present or close a screen on the Android UI thread." }
}
