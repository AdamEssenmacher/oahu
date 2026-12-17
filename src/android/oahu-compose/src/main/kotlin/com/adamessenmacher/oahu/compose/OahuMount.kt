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
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshots.Snapshot
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleRegistry
import androidx.savedstate.SavedStateRegistry
import androidx.savedstate.SavedStateRegistryController
import androidx.savedstate.SavedStateRegistryOwner
import androidx.savedstate.compose.LocalSavedStateRegistryOwner
import com.adamessenmacher.oahu.compose.abi.OahuMounts
import java.util.UUID

private object UseRegistrationKey

/**
 * Render [id] in the caller's composition. A new placement of an ID that is not registered draws
 * nothing, and the first one of each ID writes one warning to logcat, under the tag `Oahu`, naming
 * the ID. A new registration starts with fresh state by default.
 * To restore across registrations, supply a distinct, Bundle-saveable [destinationKey] that
 * compares equal when restored, such as a persisted navigation entry ID. With a key the parent
 * cannot save, state starts fresh after recreation and whenever the mount leaves composition.
 * The mount keeps its state
 * as a saveable state holder does, so the parent's saved-state registry must accept what a holder
 * saves, as an Android activity's registry does. A parent that refuses it fails the mount as it
 * fails a holder.
 */
@Composable
public fun OahuMount(id: Long, destinationKey: Any = UseRegistrationKey) {
    // An outgoing destination can finish its exit animation after its ID is unregistered. The lookup
    // runs once per placement, so a placement that resolved its screen never logs, and one that found
    // nothing logs once, not on each recomposition.
    val entry = remember(id, destinationKey) {
        OahuMounts.resolve(id).also { if (it == null) OahuMounts.reportUnresolved(id) }
    } ?: return
    val registry = LocalSaveableStateRegistry.current
    val stateKey = when {
        destinationKey === UseRegistrationKey -> entry.stateKey
        registry?.canBeSaved(destinationKey) == false -> remember(destinationKey) { UUID.randomUUID().toString() }
        else -> destinationKey
    }

    val store = rememberSaveable(saver = DestinationStore.Saver) { DestinationStore(mutableMapOf()) }
    store.parent = registry
    // This placement owns one destination. Discard the previous entry, including after restoration.
    var previousKey by rememberSaveable(saver = PreviousKeySaver) { mutableStateOf(stateKey) }
    if (previousKey != stateKey) SideEffect {
        store.removeState(previousKey)
        previousKey = stateKey
    }
    key(RegistrationGroup(id, stateKey)) {
        val registration = remember { store.open(stateKey) }
        DisposableEffect(registration) {
            store.install(registration)
            onDispose { store.dispose(registration) }
        }
        CompositionLocalProvider(
            LocalSaveableStateRegistry provides registration,
            LocalSavedStateRegistryOwner provides registration,
            content = entry.content,
        )
    }
}

// A registration starts its own remembered values and effects. Saveable values are keyed by a hash
// of the enclosing group keys, so every registration's group has the same hash.
private class RegistrationGroup(private val id: Long, private val stateKey: Any) {
    override fun equals(other: Any?): Boolean =
        other is RegistrationGroup && other.id == id && other.stateKey == stateKey

    override fun hashCode(): Int = 0
}

/**
 * The saved state of this placement's destination, kept as a saveable state holder keeps it and
 * handed to the parent in the same shape. A holder saves a provider's registry when the provider
 * leaves and builds the next provider's registry from that save. A registration replaced in place
 * is still composed when its replacement is built, so the replacement's registry is built from the
 * outgoing registry's save at that point, and both screens draw in one frame.
 *
 * A registration that leaves is not saved again. Its screen's effects have ended by then, and no
 * save made at that point would be read: a replacement under the same key was built from the save
 * above, a different key's state is removed with the previous key, and a mount that leaves takes
 * this store with it after the parent has saved it.
 */
private class DestinationStore(private val savedStates: MutableMap<Any, Map<String, List<Any?>>>) {
    var parent: SaveableStateRegistry? = null
    private var installed: Registration? = null
    private val canBeSaved: (Any) -> Boolean = { parent?.canBeSaved(it) ?: true }

    fun open(key: Any): Registration {
        require(canBeSaved(key)) {
            "Type of the key $key is not supported. On Android you can only use types which can be " +
                "stored inside the Bundle."
        }
        val outgoing = installed?.takeIf { it.key == key }
        val restored = if (outgoing != null) Snapshot.withoutReadObservation { outgoing.performSave() } else savedStates[key]
        return Registration(key, SaveableStateRegistry(restored, canBeSaved))
    }

    fun install(registration: Registration) {
        savedStates -= registration.key
        installed = registration
    }

    fun dispose(registration: Registration) {
        if (installed === registration) installed = null
    }

    fun removeState(key: Any) {
        if (installed?.key == key) installed = null
        savedStates -= key
    }

    // As a holder saves: each registry under its key, and nothing for an empty one.
    private fun saveAll(): Map<Any, Map<String, List<Any?>>>? {
        val all = savedStates.toMutableMap()
        installed?.let { registration ->
            val saved = registration.performSave()
            if (saved.isEmpty()) all -= registration.key else all[registration.key] = saved
        }
        return all.ifEmpty { null }
    }

    companion object {
        val Saver = Saver<DestinationStore, Map<Any, Map<String, List<Any?>>>>(
            save = { it.saveAll() },
            restore = { DestinationStore(it.toMutableMap()) },
        )
    }
}

private const val SavedStateKey = "androidx.savedstate.SavedStateRegistry"

/**
 * One registration's saveable values and AndroidX saved state, as a state holder provides them: a
 * Compose registry that also owns a saved-state registry and saves its bundle among its values.
 */
private class Registration(
    val key: Any,
    registry: SaveableStateRegistry,
) : SaveableStateRegistry by registry, SavedStateRegistryOwner {
    override val lifecycle: Lifecycle = LifecycleRegistry.createUnsafe(this)
    private val controller = SavedStateRegistryController.create(this)
    override val savedStateRegistry: SavedStateRegistry get() = controller.savedStateRegistry

    init {
        controller.performRestore(consumeRestored(SavedStateKey) as? Bundle)
        registerProvider(SavedStateKey) {
            Bundle().also(controller::performSave).takeUnless { it.isEmpty }
        }
    }
}

// Save the key itself. A state holder does not ask its parent to save a MutableState. Compose also
// runs the saver when the parent registry changes, before the side effect has replaced an outgoing
// key. Save nothing for a key the new parent refuses.
private val PreviousKeySaver = Saver<MutableState<Any>, Any>(
    save = { state -> state.value.takeIf { canBeSaved(it) } },
    restore = { mutableStateOf(it) },
)
