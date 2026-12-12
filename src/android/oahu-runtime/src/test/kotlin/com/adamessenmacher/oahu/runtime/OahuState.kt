package com.adamessenmacher.oahu.runtime

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

// What a generated model does for a state and an editable, with a StateFlow in place of its snapshot state, so the
// connection's rules for streams that must replay can be tested here without Compose.

/** An edit is a proposal. Only the exporter's stream can change the visible value. */
internal class OahuEditable<T>(
    val flow: StateFlow<T>,
    private val propose: (T) -> Unit,
) {
    val value: T get() = flow.value

    fun set(value: T) = propose(value)
}

internal fun <T> OahuConnection.subscribeEditable(
    stream: Int,
    member: Int,
    read: (OahuReader) -> T,
    write: (OahuWriter, T) -> Unit,
): OahuEditable<T> {
    val flow = subscribeState(stream, read)
    return OahuEditable(flow, bindEdit(stream, member, write))
}

/**
 * A null holder means no replay yet. The replayed value itself may be null. A replay that waits behind
 * another message being applied still starts the flow, so the caller gets its current value.
 */
internal fun <T> OahuConnection.subscribeState(stream: Int, read: (OahuReader) -> T): StateFlow<T> {
    var state: MutableStateFlow<T>? = null
    openSubscription(
        stream,
        read,
        { value -> value.also { if (state == null) state = MutableStateFlow(it) } },
        requiresReplay = true,
    ) { value, _ -> checkNotNull(state).value = value }
    return checkNotNull(state).asStateFlow()
}
