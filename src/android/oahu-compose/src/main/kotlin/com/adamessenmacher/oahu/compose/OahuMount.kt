package com.adamessenmacher.oahu.compose

import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.State
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.saveable.LocalSaveableStateRegistry
import androidx.compose.runtime.saveable.Saver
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

    val parent = rememberUpdatedState(registry)
    // Keep the holder registered in the same local registry when the host switches registries.
    val mountRegistry = rememberSaveable(saver = MountRegistrySaver) {
        SaveableStateRegistry(restoredValues = null) { true }
    }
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
            holder.SaveableStateProvider(stateKey) {
                val holderRegistry = checkNotNull(LocalSaveableStateRegistry.current)
                val screenRegistry = remember(holderRegistry) { ScreenSaveableStateRegistry(holderRegistry, parent) }
                CompositionLocalProvider(LocalSaveableStateRegistry provides screenRegistry) { entry.content() }
            }
        } else {
            SideEffect { activeId = id }
        }
    }
}

// Compose evaluates a Saver during registration as well as during saving. Return no payload
// if the current parent cannot store it, while leaving the holder and its live state intact.
private val MountRegistrySaver = Saver<SaveableStateRegistry, Map<String, List<Any?>>>(
    save = { registry ->
        val saved = registry.performSave()
        val canSaveSlots = saved.values.all { values ->
            values.all { value -> value == null || canBeSaved(value) }
        }
        saved.takeIf { it.isNotEmpty() && canSaveSlots && canBeSaved(it) }
    },
    restore = { SaveableStateRegistry(it) { true } },
)

private class ScreenSaveableStateRegistry(
    private val registry: SaveableStateRegistry,
    private val parent: State<SaveableStateRegistry?>,
) : SaveableStateRegistry by registry {
    override fun canBeSaved(value: Any): Boolean = parent.value?.canBeSaved(value) != false

    override fun consumeRestored(key: String): Any? = registry.consumeRestored(key)?.takeIf(::canBeSaved)

    override fun registerProvider(key: String, valueProvider: () -> Any?): SaveableStateRegistry.Entry =
        registry.registerProvider(key) { valueProvider()?.takeIf(::canBeSaved) }
}
