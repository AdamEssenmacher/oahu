package com.adamessenmacher.oahu.compose

import androidx.compose.runtime.Composable
import androidx.compose.runtime.MutableState
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.LocalSaveableStateRegistry
import androidx.compose.runtime.saveable.Saver
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.saveable.rememberSaveableStateHolder
import androidx.compose.runtime.setValue
import com.adamessenmacher.oahu.compose.abi.OahuMounts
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
    // The holder saves a provider's values when it leaves composition. Let the old
    // registration leave before the replacement consumes the same destination's values.
    var activeId by remember(stateKey) { mutableLongStateOf(id) }
    if (activeId == id) {
        holder.SaveableStateProvider(stateKey) { entry.content() }
    } else {
        SideEffect { activeId = id }
    }
}

// Save the key itself. A state holder does not ask its parent to save a MutableState. Compose also
// runs the saver when the parent registry changes, before the side effect has replaced an outgoing
// key. Save nothing for a key the new parent refuses.
private val PreviousKeySaver = Saver<MutableState<Any>, Any>(
    save = { state -> state.value.takeIf { canBeSaved(it) } },
    restore = { mutableStateOf(it) },
)
