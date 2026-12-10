package com.adamessenmacher.oahu.runtime

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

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

/** A null holder means no replay yet. The replayed value itself may be null. */
internal fun <T> OahuConnection.subscribeState(stream: Int, read: (OahuReader) -> T): StateFlow<T> {
    var state: MutableStateFlow<T>? = null
    openSubscription(stream, read, hasReplay = { state != null }) { value, _ ->
        val current = state
        if (current == null) state = MutableStateFlow(value) else current.value = value
    }
    return checkNotNull(state).asStateFlow()
}
