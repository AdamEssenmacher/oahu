package com.adamessenmacher.oahu.compose

import android.content.Context
import android.os.Looper
import android.view.View
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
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
    private var pendingClaim: SavedStateSlot? = null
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
                // Compose composes when the view's children attach, after this view's attach listeners run.
                view.addOnAttachStateChangeListener(slotClaims)
                // A host can retain the view after close. Read the content through its clearable owner.
                view.setContent {
                    val registry = LocalSavedStateRegistryOwner.current.savedStateRegistry
                    // Runs once for each composition, after Compose registered or skipped its provider. It yields
                    // the slot it recorded because lint rejects a remember that returns Unit.
                    remember {
                        val claim = pendingClaim
                        pendingClaim = null
                        claim?.takeIf { it.registry === registry }?.recorded().also { savedStateSlot = it }
                    }
                    draw?.invoke()
                }
            } catch (failure: Throwable) {
                view.removeOnAttachStateChangeListener(slotClaims)
                lifecycle.close()
                throw failure
            }
            container = view
            owner = lifecycle
            viewContext = null
            return view
        }

    /**
     * On each attach, before a new composition can register, claim the slot under the view ID if no provider holds it.
     * A composition that starts on this attach records the provider as its own. Overwrite any claim from an earlier
     * attach, under another owner or for a composition that never started.
     */
    private val slotClaims =
        object : View.OnAttachStateChangeListener {
            override fun onViewAttachedToWindow(v: View) {
                pendingClaim = v.findViewTreeSavedStateRegistryOwner()?.savedStateRegistry?.let { SavedStateSlot.claim(it, v.id) }
            }

            override fun onViewDetachedFromWindow(v: View) = Unit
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
        pendingClaim = null
        savedStateSlot = null
        view?.removeOnAttachStateChangeListener(slotClaims)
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
 * The saved-state provider one composition of a container registered. Compose registers it before the content runs,
 * and its own disposal unregisters it unless an effect throws first. Nothing is recorded, and release does nothing,
 * when another provider held the slot as the view attached, when the composition's registry is not the view tree's,
 * or when the host set `R.id.compose_view_saveable_id_tag`. The key copies a Compose internal: in ui 1.11.3,
 * `DisposableSaveableStateRegistry` uses "SaveableStateRegistry:" and then that tag's string, or the view's ID when
 * no tag is set. If that changes, the tests that replace a container after a throwing disposal fail.
 */
private class SavedStateSlot private constructor(val registry: SavedStateRegistry, private val key: String) {
    private var provider: SavedStateRegistry.SavedStateProvider? = null

    /** Record the provider now in the slot that was free before this composition started. */
    fun recorded(): SavedStateSlot? {
        provider = registry.getSavedStateProvider(key) ?: return null
        return this
    }

    /** Free the slot for a replacement with the same ID, unless a different provider holds it now. */
    fun release() {
        // A cleanly disposed earlier composition's provider is gone. The live one holds the slot until its disposal throws.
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
