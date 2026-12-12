package com.adamessenmacher.oahu.compose.abi

import androidx.compose.runtime.Composable
import com.adamessenmacher.oahu.compose.OahuComposeScreen
import com.adamessenmacher.oahu.compose.checkScreenThread
import java.util.UUID
import kotlin.random.Random

/** Process-wide mount IDs for the Android host. Registration and removal run on the UI thread. */
public object OahuMounts {
    // Start each process at a random point so an ID kept from an earlier process rarely resolves to a screen.
    private var lastId = Random.nextLong(1L shl 62)
    private val entries = mutableMapOf<Long, Entry>()

    internal class Entry(val content: @Composable () -> Unit) {
        // A restarted process can reuse a lookup ID. Give saved state its own registration identity.
        // A string, because a parent's saved-state registry can refuse other types.
        val stateKey: String = UUID.randomUUID().toString()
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

    /**
     * Whether a new placement can resolve this ID right now. Call on the UI thread and check again
     * after deferring a placement. This neither reserves the ID nor reports whether it is visible.
     */
    public fun isRegistered(id: Long): Boolean {
        checkScreenThread()
        return entries.containsKey(id)
    }

    internal fun resolve(id: Long): Entry? {
        checkScreenThread()
        return entries[id]
    }
}
