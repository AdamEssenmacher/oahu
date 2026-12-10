package com.adamessenmacher.oahu.compose

import androidx.compose.runtime.Composable
import androidx.compose.runtime.key
import androidx.compose.runtime.remember
import com.adamessenmacher.oahu.abi.OahuMounts

/**
 * Render [id] in the caller's composition. Use a distinct [destinationKey] for each destination
 * whose state should survive recreation, with the same value and hash code when restored.
 */
@Composable
public fun OahuMount(id: Long, destinationKey: Any = id) {
    key(destinationKey) {
        // An outgoing destination can finish its exit animation after its ID is unregistered.
        val content = remember(id) { OahuMounts.resolve(id) }
        content?.invoke()
    }
}
