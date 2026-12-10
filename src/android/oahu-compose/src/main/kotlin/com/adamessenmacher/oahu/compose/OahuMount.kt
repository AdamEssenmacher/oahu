package com.adamessenmacher.oahu.compose

import androidx.compose.runtime.Composable
import androidx.compose.runtime.key
import androidx.compose.runtime.remember
import com.adamessenmacher.oahu.abi.OahuMounts

/** Render an issued mount in the caller's composition, including its theme and navigation scopes. */
@Composable
public fun OahuMount(id: Long) {
    key(id) {
        // An outgoing destination can finish its exit animation after its ID is unregistered.
        val content = remember { OahuMounts.resolve(id) }
        content?.invoke()
    }
}
