package com.adamessenmacher.oahu.runtime

import kotlinx.coroutines.channels.BufferOverflow
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.flow

/** The screen subscribes once, even if the UI starts, stops and restarts collection. */
@OahuGeneratedApi
public fun <T> OahuConnection.subscribeEvents(stream: Int, read: (OahuReader) -> T): Flow<T> {
    val events = EventStream<T>()
    openSubscription(stream, read, { it }, requiresReplay = false, finish = events::finish) { value, _ ->
        events.publish(value)
    }
    return events.flow
}

private const val EVENT_CAPACITY = 64

private fun <T> inbox() = Channel<T>(EVENT_CAPACITY, BufferOverflow.DROP_OLDEST)

/**
 * The first collector inherits the startup buffer. After that, every collector owns its own
 * buffer and occurrences between collectors disappear. Only the connection publishes or ends
 * the stream, on its UI thread. Collectors can attach and cancel on other threads.
 */
private class EventStream<T> {
    private val lock = Any()
    private var startup: Channel<T>? = inbox()
    private var listeners = emptyList<Channel<T>>()
    private var ended = false
    // Only the owner publishes and finishes. Queue reentrant work behind the current broadcast.
    private val pending = ArrayDeque<() -> Unit>()
    private var broadcasting = false

    val flow: Flow<T> = flow {
        val channel = synchronized(lock) {
            if (ended) return@flow
            val next = startup ?: inbox<T>()
            startup = null
            listeners += next
            next
        }
        try {
            for (value in channel) emit(value)
        } finally {
            synchronized(lock) { listeners -= channel }
            channel.cancel()
        }
    }

    fun publish(value: T) {
        val targets = synchronized(lock) {
            // Nobody can be suspended on this channel until the first collector takes it.
            startup?.let {
                it.trySend(value)
                return
            }
            listeners
        }
        // A send can resume a collector inline, including one that unregisters itself.
        inOrder { for (channel in targets) channel.trySend(value) }
    }

    fun finish() {
        val targets = synchronized(lock) {
            ended = true
            startup = null
            listeners.also { listeners = emptyList() }
        }
        inOrder { for (channel in targets) channel.close() }
    }

    private fun inOrder(action: () -> Unit) {
        if (broadcasting) {
            pending.addLast(action)
            return
        }
        broadcasting = true
        try {
            action()
            while (pending.isNotEmpty()) pending.removeFirst()()
        } finally {
            broadcasting = false
        }
    }
}
