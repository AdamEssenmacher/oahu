package com.adamessenmacher.oahu.compose.abi

import android.util.Log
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

    /** The IDs a new placement found not registered that logcat has named. */
    internal val unresolved = LoggedIds()

    /** Names [id] in logcat, the first time a new placement finds it not registered. */
    internal fun reportUnresolved(id: Long) {
        if (unresolved.add(id)) Log.w(LOG_TAG, unresolvedMessage(id))
    }

    /** The line logcat gets for an ID that a new placement found not registered. */
    internal fun unresolvedMessage(id: Long): String =
        "No screen is registered under mount ID $id, so the mount view draws nothing. Either the screen's close was " +
            "requested, which unregisters its ID, or this process never issued the ID, as with one kept from an " +
            "earlier process."

    /** The tag the .NET host logs under too. */
    internal const val LOG_TAG: String = "Oahu"
}

/**
 * IDs already named in the log, so that each is named once. It holds at most [CAPACITY]: when it is
 * full, the next ID empties it first, so an ID can be named again after that many others.
 */
internal class LoggedIds {
    private val ids = HashSet<Long>()

    val size: Int get() = ids.size

    operator fun contains(id: Long): Boolean = id in ids

    /** Records [id] and returns whether it is new. */
    fun add(id: Long): Boolean {
        if (id in ids) return false
        if (ids.size == CAPACITY) ids.clear()
        ids += id
        return true
    }

    companion object {
        const val CAPACITY: Int = 64
    }
}
