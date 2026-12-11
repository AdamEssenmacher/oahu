package com.adamessenmacher.oahu.compose

import android.os.Bundle
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.MutableState
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.LocalSaveableStateRegistry
import androidx.compose.runtime.saveable.SaveableStateRegistry
import androidx.compose.runtime.saveable.Saver
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.saveable.rememberSaveableStateHolder
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshots.Snapshot
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleRegistry
import androidx.savedstate.SavedStateRegistry
import androidx.savedstate.SavedStateRegistryController
import androidx.savedstate.SavedStateRegistryOwner
import androidx.savedstate.compose.LocalSavedStateRegistryOwner
import com.adamessenmacher.oahu.abi.OahuMounts
import java.util.UUID

private object UseRegistrationKey

/**
 * Render [id] in the caller's composition. A new registration starts with fresh state by default.
 * To restore across registrations, supply a distinct, Bundle-saveable [destinationKey] that
 * compares equal when restored, such as a persisted navigation entry ID. With a key the parent
 * cannot save, state starts fresh after recreation and whenever the mount leaves composition.
 * The mount keeps its state
 * in a saveable state holder, so the parent's saved-state registry must accept what a holder
 * saves, as an Android activity's registry does. A parent that refuses it fails the mount as it
 * fails a holder.
 */
@Composable
public fun OahuMount(id: Long, destinationKey: Any = UseRegistrationKey) {
    // An outgoing destination can finish its exit animation after its ID is unregistered.
    val entry = remember(id, destinationKey) { OahuMounts.resolve(id) } ?: return
    val registry = LocalSaveableStateRegistry.current
    val stateKey = when {
        destinationKey === UseRegistrationKey -> entry.stateKey
        registry?.canBeSaved(destinationKey) == false -> remember(destinationKey) { UUID.randomUUID().toString() }
        else -> destinationKey
    }

    val holder = rememberSaveableStateHolder()
    // This placement owns one destination. Discard the previous entry, including after restoration.
    var previousKey by rememberSaveable(saver = PreviousKeySaver) { mutableStateOf(stateKey) }
    if (previousKey != stateKey) SideEffect {
        holder.removeState(previousKey)
        previousKey = stateKey
    }
    // The destination's provider stays while its registration changes, so the replacement draws in
    // the same frame as the outgoing screen's last one and takes over the values that screen holds.
    val handoff = remember(stateKey) { RegistrationHandoff() }
    holder.SaveableStateProvider(stateKey) {
        key(RegistrationGroup(id)) { RegistrationContent(handoff, entry.content) }
    }
}

// A registration starts its own remembered values and effects. Saveable values are keyed by a hash
// of the enclosing group keys, so every registration's group has the same hash.
private class RegistrationGroup(private val id: Long) {
    override fun equals(other: Any?): Boolean = other is RegistrationGroup && other.id == id

    override fun hashCode(): Int = 0
}

// The registration installed in the destination's provider, if any.
private class RegistrationHandoff {
    var current: RegistrationState? = null
}

private const val RegistrationSavedState = "oahu.savedstate"

/**
 * One registration's saveable values and AndroidX saved state, nested in the destination's provider.
 *
 * A state holder keeps, per destination, the values its screen provides and the restored values
 * the screen has not consumed; a provider overrides an unconsumed value under its key. Here a
 * registration starts from the values the destination restored, or from those an outgoing
 * registration hands over. While installed, it registers with the destination's registry each
 * provider and each handed-over value not consumed and not overridden, so the destination saves the
 * same set, in the same shape, as the holder would. [performSave] gives a replacement that set.
 * Values the destination restored and nobody consumed stay in the destination, where a
 * replacement still finds them.
 */
private class RegistrationState(
    private val destination: SaveableStateRegistry,
    handedOver: Map<String, List<Any?>>?,
) : SaveableStateRegistry, SavedStateRegistryOwner {
    private val unconsumed = handedOver.orEmpty().mapValuesTo(mutableMapOf()) { it.value.toMutableList() }
    private val providers = SaveableStateRegistry(null, destination::canBeSaved)
    private val providerCounts = mutableMapOf<String, Int>()
    private val forwarded = mutableListOf<Forwarded>()
    private val forwardedUnconsumed = mutableMapOf<String, List<SaveableStateRegistry.Entry>>()
    private var installed = false

    override val lifecycle: Lifecycle = LifecycleRegistry.createUnsafe(this)
    private val controller = SavedStateRegistryController.create(this)
    override val savedStateRegistry: SavedStateRegistry get() = controller.savedStateRegistry

    init {
        controller.performRestore(consumeRestored(RegistrationSavedState) as? Bundle)
        registerProvider(RegistrationSavedState) {
            Bundle().also(controller::performSave).takeUnless { it.isEmpty }
        }
    }

    override fun consumeRestored(key: String): Any? {
        val values = unconsumed[key] ?: return destination.consumeRestored(key)
        val value = values.removeAt(0)
        if (values.isEmpty()) unconsumed -= key
        forwardUnconsumed(key)
        return value
    }

    override fun canBeSaved(value: Any): Boolean = destination.canBeSaved(value)

    // As a registry saves: the unconsumed values, then each key's providers in their place.
    override fun performSave(): Map<String, List<Any?>> =
        unconsumed.mapValuesTo(mutableMapOf<String, List<Any?>>()) { it.value.toList() }
            .apply { putAll(providers.performSave()) }

    override fun registerProvider(key: String, valueProvider: () -> Any?): SaveableStateRegistry.Entry {
        val providerEntry = providers.registerProvider(key, valueProvider)
        providerCounts[key] = (providerCounts[key] ?: 0) + 1
        forwardUnconsumed(key)
        val entry = Forwarded(key, valueProvider)
        forwarded += entry
        if (installed) entry.register()
        return object : SaveableStateRegistry.Entry {
            override fun unregister() {
                providerEntry.unregister()
                forwarded -= entry
                entry.unregister()
                val count = providerCounts.getValue(key) - 1
                if (count == 0) providerCounts -= key else providerCounts[key] = count
                forwardUnconsumed(key)
            }
        }
    }

    fun install() {
        installed = true
        forwarded.forEach { it.register() }
        unconsumed.keys.toList().forEach(::forwardUnconsumed)
    }

    fun uninstall() {
        installed = false
        forwarded.forEach { it.unregister() }
        forwardedUnconsumed.keys.toList().forEach(::forwardUnconsumed)
    }

    // Register the key's unconsumed values while installed and no provider overrides them.
    private fun forwardUnconsumed(key: String) {
        forwardedUnconsumed.remove(key)?.forEach { it.unregister() }
        val values = unconsumed[key]
        if (installed && values != null && key !in providerCounts) {
            forwardedUnconsumed[key] = values.map { value -> destination.registerProvider(key) { value } }
        }
    }

    private inner class Forwarded(private val key: String, private val valueProvider: () -> Any?) {
        private var entry: SaveableStateRegistry.Entry? = null

        fun register() {
            if (entry == null) entry = destination.registerProvider(key, valueProvider)
        }

        fun unregister() {
            entry?.unregister()
            entry = null
        }
    }
}

/**
 * Give one registration its own registries inside the destination's provider. A replacement starts
 * from the values the outgoing registration holds while that registration is still composed; its
 * effects end before the replacement's start.
 */
@Composable
private fun RegistrationContent(handoff: RegistrationHandoff, content: @Composable () -> Unit) {
    val destination = checkNotNull(LocalSaveableStateRegistry.current)
    val registry = remember {
        val handedOver = Snapshot.withoutReadObservation { handoff.current?.performSave() }
        RegistrationState(destination, handedOver)
    }
    DisposableEffect(registry) {
        handoff.current = registry
        registry.install()
        onDispose {
            registry.uninstall()
            if (handoff.current === registry) handoff.current = null
        }
    }
    CompositionLocalProvider(
        LocalSaveableStateRegistry provides registry,
        LocalSavedStateRegistryOwner provides registry,
        content = content,
    )
}

// Save the key itself. A state holder does not ask its parent to save a MutableState. Compose also
// runs the saver when the parent registry changes, before the side effect has replaced an outgoing
// key. Save nothing for a key the new parent refuses.
private val PreviousKeySaver = Saver<MutableState<Any>, Any>(
    save = { state -> state.value.takeIf { canBeSaved(it) } },
    restore = { mutableStateOf(it) },
)
