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
): OahuEditable<T> = OahuEditable(subscribeState(stream, read)) { value ->
    call(member) { writer -> write(writer, value) }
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
    reduce: (StateFlow<T>?, M) -> T,
): StateFlow<T> {
    var state: MutableStateFlow<T>? = null
    subscribe(stream, read) { message ->
        val current = state
        val next = reduce(current, message)
        if (isClosed) return@subscribe
        if (current == null) state = MutableStateFlow(next) else current.value = next
    }
    val replay = state
    if (replay != null && !isClosed) return replay.asStateFlow()

    // Refuse a partially constructed screen. Release earlier streams too and preserve the cause.
    val reason = if (isClosed) "The screen closed during replay." else "No current value arrived during subscribe."
    val failure = IllegalStateException("Stream $stream could not start. $reason")
    try {
        close()
    } catch (cleanup: Throwable) {
        failure.addSuppressed(cleanup)
    }
    throw failure
}
