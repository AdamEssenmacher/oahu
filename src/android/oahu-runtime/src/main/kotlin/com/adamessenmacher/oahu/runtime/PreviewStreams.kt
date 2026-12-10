package com.adamessenmacher.oahu.runtime

import java.nio.ByteBuffer

/** Each source has at most one subscriber because a preview port belongs to one screen. */
internal sealed interface PreviewStream {
    /** Return the number of queued list operations, or null if the source did not change. */
    fun publish(bytes: ByteArray, subscribed: Boolean): Int?
    fun replay(): ByteArray?
    fun takePending(): List<ByteArray>
    fun discardPending()
}

internal class PreviewEvents : PreviewStream {
    private var pending = mutableListOf<ByteArray>()

    override fun publish(bytes: ByteArray, subscribed: Boolean): Int {
        if (subscribed) pending.add(bytes)
        return 0
    }
    override fun replay(): ByteArray? = null
    override fun takePending(): List<ByteArray> = pending.also { pending = mutableListOf() }
    override fun discardPending() = pending.clear()
}

internal class PreviewState : PreviewStream {
    private var current: ByteArray? = null
    private var delivered: ByteArray? = null

    override fun publish(bytes: ByteArray, subscribed: Boolean): Int? {
        if (current.contentEquals(bytes)) return null
        current = bytes
        return 0
    }

    override fun replay(): ByteArray? = current.also { delivered = it }
    override fun takePending(): List<ByteArray> =
        if (delivered.contentEquals(current)) emptyList() else listOfNotNull(replay())

    override fun discardPending() { delivered = null }
}

internal class PreviewRows<T : Any>(
    private val keyOf: (T) -> String,
    private val readRow: (OahuReader) -> T,
    private val writeRow: (OahuWriter, T) -> Unit,
) : PreviewStream {
    private var rows: List<T>? = null
    private val pending = mutableListOf<ListOp<T>>()

    override fun publish(bytes: ByteArray, subscribed: Boolean): Int {
        val reader = OahuReader(ByteBuffer.wrap(bytes))
        val operations = reader.readBatch(readRow)
        reader.expectEnd()
        rows = applyBatch(rows, operations, keyOf)
        if (!subscribed) return 0
        pending.addAll(operations)
        return operations.size
    }

    override fun replay(): ByteArray? = rows?.let { encode(replayOperations(it)) }

    override fun takePending(): List<ByteArray> =
        if (pending.isEmpty()) emptyList() else listOf(encode(pending)).also { pending.clear() }

    override fun discardPending() = pending.clear()

    private fun encode(ops: List<ListOp<T>>) = OahuWriter.encode { it.writeBatch(ops, keyOf, writeRow) }
}

internal fun <T : Any> replayOperations(rows: List<T>): List<ListOp<T>> = buildList {
    add(ListOp.Clear)
    rows.forEachIndexed { index, item -> add(ListOp.Insert(index, item)) }
}
