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

internal fun <T> OahuConnection.subscribeState(stream: Int, read: (OahuReader) -> T): StateFlow<T> =
    subscribeCurrent(stream, read) { _, value -> value }

/**
 * A null holder means the first message has not arrived. The replayed value itself may be null.
 * Reduce only after the sink has checked the entire message, including the last byte.
 */
internal fun <M, T> OahuConnection.subscribeCurrent(
    stream: Int,
    read: (OahuReader) -> M,
    published: ((M, T) -> Unit)? = null,
    reduce: (StateFlow<T>?, M) -> T,
): StateFlow<T> {
    var state: MutableStateFlow<T>? = null
    openSubscription(stream, read, hasReplay = { state != null }) { message, isActive ->
        val current = state
        val next = reduce(current, message)
        if (!isActive()) return@openSubscription
        if (current == null) state = MutableStateFlow(next) else current.value = next
        // A synchronous flow collector may have ended or replaced this subscription.
        if (published != null && isActive()) published(message, next)
    }
    return checkNotNull(state).asStateFlow()
}
