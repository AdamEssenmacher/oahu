package com.adamessenmacher.oahu.runtime

import java.nio.ByteBuffer

/** Fields whose contract equality can differ from equality of their wire bytes. */
internal data class PreviewField(val start: Int, val end: Int, val value: Any)

internal class PreviewMessage(val bytes: ByteArray, private val fields: List<PreviewField>) {
    fun sameValue(other: PreviewMessage?): Boolean {
        if (other == null || bytes.size != other.bytes.size || fields != other.fields) return false
        if (fields.isEmpty()) return bytes.contentEquals(other.bytes)

        // The fields compared equal. Compare the wire bytes between them (tags, lengths and other values).
        var start = 0
        for (field in fields) {
            for (i in start until field.start) if (bytes[i] != other.bytes[i]) return false
            start = field.end
        }
        return (start until bytes.size).all { bytes[it] == other.bytes[it] }
    }
}

/** Each source has at most one subscriber because a preview port belongs to one screen. */
internal sealed interface PreviewStream {
    /** Return the number of queued list operations, or null if the source did not change. */
    fun publish(message: PreviewMessage, subscribed: Boolean): Int?
    fun replay(): ByteArray?
    fun takePending(): List<ByteArray>
    fun discardPending()
}

internal class PreviewEvents : PreviewStream {
    private var pending = mutableListOf<ByteArray>()

    override fun publish(message: PreviewMessage, subscribed: Boolean): Int {
        if (subscribed) pending.add(message.bytes)
        return 0
    }
    override fun replay(): ByteArray? = null
    override fun takePending(): List<ByteArray> = pending.also { pending = mutableListOf() }
    override fun discardPending() = pending.clear()
}

internal class PreviewState : PreviewStream {
    private var current: PreviewMessage? = null
    private var delivered: PreviewMessage? = null

    override fun publish(message: PreviewMessage, subscribed: Boolean): Int? {
        if (message.sameValue(current)) return null
        current = message
        return 0
    }

    override fun replay(): ByteArray? = current.also { delivered = it }?.bytes
    override fun takePending(): List<ByteArray> =
        if (current?.sameValue(delivered) == true) emptyList() else listOfNotNull(replay())

    override fun discardPending() { delivered = null }
}

internal class PreviewRows<T : Any>(
    private val keyOf: (T) -> String,
    private val readRow: (OahuReader) -> T,
    private val writeRow: (OahuWriter, T) -> Unit,
) : PreviewStream {
    private var rows: List<T>? = null
    private val pending = mutableListOf<ListOp<T>>()

    override fun publish(message: PreviewMessage, subscribed: Boolean): Int {
        val reader = OahuReader(ByteBuffer.wrap(message.bytes))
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
