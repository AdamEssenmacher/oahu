package com.adamessenmacher.oahu.compose

import android.content.Context
import android.os.Looper
import android.view.View
import androidx.compose.runtime.Composable
import androidx.compose.ui.platform.ComposeView
import androidx.compose.ui.platform.ViewCompositionStrategy
import androidx.savedstate.SavedStateRegistry
import androidx.savedstate.compose.LocalSavedStateRegistryOwner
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
            val lifecycle = ContainerLifecycle(view)
            try {
                view.setViewCompositionStrategy(ViewCompositionStrategy.DisposeOnLifecycleDestroyed(lifecycle))
                // A host can retain the view after close. Read the content through its clearable owner.
                view.setContent {
                    if (savedStateSlot == null) {
                        savedStateSlot = SavedStateSlot(LocalSavedStateRegistryOwner.current.savedStateRegistry, view.id)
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
 * The saved-state provider in the container's slot when its content first composes. Compose registers the provider
 * under this key before the content runs, and its own disposal unregisters it unless an effect throws first.
 */
private class SavedStateSlot(private val registry: SavedStateRegistry, viewId: Int) {
    private val key = "SaveableStateRegistry:$viewId"
    private val provider = registry.getSavedStateProvider(key)

    /** Free the slot for a replacement with the same ID, unless a different provider holds it now. */
    fun release() {
        if (provider != null && registry.getSavedStateProvider(key) === provider) registry.unregisterSavedStateProvider(key)
    }
}

internal fun checkScreenThread() {
    check(Looper.myLooper() === Looper.getMainLooper()) { "Present or close a screen on the Android UI thread." }
}
