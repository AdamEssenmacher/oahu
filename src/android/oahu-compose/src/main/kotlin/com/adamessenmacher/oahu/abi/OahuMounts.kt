package com.adamessenmacher.oahu.abi

import androidx.compose.runtime.Composable
import com.adamessenmacher.oahu.compose.OahuComposeScreen
import com.adamessenmacher.oahu.compose.checkScreenThread
import java.util.UUID

/** Process-wide mount IDs for the Android host. Registration and removal run on the UI thread. */
public object OahuMounts {
    private var lastId = 0L
    private val entries = mutableMapOf<Long, Entry>()

    internal class Entry(val content: @Composable () -> Unit) {
        // A restarted process can reuse a lookup ID. Give saved state its own registration identity.
        val stateKey: UUID = UUID.randomUUID()
    }

    @JvmStatic
    public fun register(handle: OahuScreenHandle): Long {
        checkScreenThread()
        require(handle is OahuComposeScreen) { "The screen has no Compose content to mount." }
        check(lastId < Long.MAX_VALUE) { "No mount IDs remain." }
        val id = ++lastId
        entries[id] = Entry(handle.claimMount(id))
        return id
    }

    /** Removing an ID prevents a new placement from resolving it. The host closes its screen next. */
    @JvmStatic
    public fun unregister(id: Long) {
        checkScreenThread()
        entries.remove(id)
    }

    internal fun resolve(id: Long): Entry? {
        checkScreenThread()
        return entries[id]
    }
}
