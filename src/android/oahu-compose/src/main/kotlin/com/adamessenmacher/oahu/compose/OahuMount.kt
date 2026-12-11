package com.adamessenmacher.oahu.compose

import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.LocalSaveableStateRegistry
import androidx.compose.runtime.saveable.SaveableStateRegistry
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.saveable.rememberSaveableStateHolder
import androidx.compose.runtime.setValue
import com.adamessenmacher.oahu.abi.OahuMounts
import java.util.UUID

private object UseRegistrationKey

/**
 * Render [id] in the caller's composition. A new registration starts with fresh state by default.
 * To restore across registrations, supply a distinct, Bundle-saveable [destinationKey] that
 * compares equal when restored, such as a persisted navigation entry ID. If the parent registry
 * cannot store the mount's key or saved state, the screen still renders with transient state.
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
    val initialKey = remember(stateKey) { mutableStateOf(stateKey) }
    if (registry != null && (!registry.canBeSaved(stateKey) || !registry.canBeSaved(initialKey))) {
        // The parent cannot store the key or the MutableState that tracks the previous destination.
        key(entry, destinationKey) {
            CompositionLocalProvider(LocalSaveableStateRegistry provides null) { entry.content() }
        }
        return
    }

    val mountRegistry = remember(registry) { registry?.let(::MountSaveableStateRegistry) }
    CompositionLocalProvider(LocalSaveableStateRegistry provides mountRegistry) {
        val holder = rememberSaveableStateHolder()
        // This placement owns one destination. Discard the previous entry, including after restoration.
        var previousKey by rememberSaveable { initialKey }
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
}

// The holder writes its map only after it collects screen state. Check the actual payload before
// handing it to the parent, whose save policy may accept the key and reject the map.
private class MountSaveableStateRegistry(private val parent: SaveableStateRegistry) : SaveableStateRegistry by parent {
    override fun consumeRestored(key: String): Any? = parent.consumeRestored(key)?.takeIf(parent::canBeSaved)

    override fun registerProvider(key: String, valueProvider: () -> Any?): SaveableStateRegistry.Entry =
        parent.registerProvider(key) { valueProvider()?.takeIf(parent::canBeSaved) }
}
