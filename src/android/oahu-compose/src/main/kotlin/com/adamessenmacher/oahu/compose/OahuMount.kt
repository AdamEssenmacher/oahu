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

private const val RegistrationValues = "oahu.registration"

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
 * One registration's saveable values and AndroidX saved state, as a state holder's provider keeps
 * them for a destination. The saved-state registry saves its bundle among the saveable values, so
 * a replacement restores both from one save.
 */
private class RegistrationState(
    restored: Map<String, List<Any?>>?,
    canBeSaved: (Any) -> Boolean,
) : SaveableStateRegistry by SaveableStateRegistry(restored, canBeSaved), SavedStateRegistryOwner {
    override val lifecycle: Lifecycle = LifecycleRegistry.createUnsafe(this)
    private val controller = SavedStateRegistryController.create(this)
    override val savedStateRegistry: SavedStateRegistry get() = controller.savedStateRegistry

    init {
        controller.performRestore(consumeRestored(RegistrationSavedState) as? Bundle)
        registerProvider(RegistrationSavedState) {
            Bundle().also(controller::performSave).takeUnless { it.isEmpty }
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
        @Suppress("UNCHECKED_CAST")
        val restored = Snapshot.withoutReadObservation { handoff.current?.performSave() }
            ?: destination.consumeRestored(RegistrationValues) as Map<String, List<Any?>>?
        RegistrationState(restored, destination::canBeSaved)
    }
    DisposableEffect(registry) {
        handoff.current = registry
        // Save nothing for a screen with nothing to save, as a state holder does.
        val saved = destination.registerProvider(RegistrationValues) {
            registry.performSave().takeUnless { it.isEmpty() }
        }
        onDispose {
            saved.unregister()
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
