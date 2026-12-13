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

/** The port checks observer identity and the delivery limit before asking for the message bytes. */
internal typealias PreviewDelivery = (encode: () -> ByteArray) -> Unit

/** Each source has at most one subscriber because a preview port belongs to one screen. */
internal sealed interface PreviewStream {
    /** Return the number of queued list operations, or null if the source did not change. */
    fun publish(message: PreviewMessage, subscribed: Boolean): Int?
    fun replay(deliver: PreviewDelivery)
    fun drain(deliver: PreviewDelivery)
    fun discardPending()
}

internal class PreviewEvents : PreviewStream {
    private var pending = mutableListOf<ByteArray>()

    override fun publish(message: PreviewMessage, subscribed: Boolean): Int {
        if (subscribed) pending.add(message.bytes)
        return 0
    }
    override fun replay(deliver: PreviewDelivery) {}
    override fun drain(deliver: PreviewDelivery) {
        val batch = pending
        pending = mutableListOf()
        for (bytes in batch) deliver { bytes }
    }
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

    override fun replay(deliver: PreviewDelivery) {
        val value = current ?: return
        delivered = value
        deliver { value.bytes }
    }

    override fun drain(deliver: PreviewDelivery) {
        if (current?.sameValue(delivered) == false) replay(deliver)
    }

    override fun discardPending() { delivered = null }
}

internal class PreviewRows<T : Any>(
    private val keyOf: (T) -> String,
    private val readRow: (OahuReader) -> T,
    private val writeRow: (OahuWriter, T) -> Unit,
    previous: PreviewRows<*>?,
) : PreviewStream {
    private class BatchPart(val size: Int, val write: (OahuWriter) -> Unit)

    private var rows: List<T>? = null
    // A reseed keeps the observer's queue. Each part writes its rows using their original codec.
    private val pending: MutableList<BatchPart> = previous?.pending ?: mutableListOf()

    override fun publish(message: PreviewMessage, subscribed: Boolean): Int {
        val reader = OahuReader(ByteBuffer.wrap(message.bytes))
        val operations = reader.readBatch(readRow)
        reader.expectEnd()
        rows = applyBatch(rows, operations, keyOf)
        if (!subscribed) return 0
        pending += BatchPart(operations.size) { it.writeBatchBody(operations, operations.size, keyOf, writeRow) }
        return operations.size
    }

    /** Writes [operations] as one batch with this source's codecs. */
    fun writeBatch(writer: OahuWriter, operations: List<ListOp<T>>) = writer.writeBatch(operations, keyOf, writeRow)

    override fun replay(deliver: PreviewDelivery) {
        val snapshot = rows ?: return
        deliver { encode(replayOperations(snapshot)) }
    }

    override fun drain(deliver: PreviewDelivery) {
        if (pending.isEmpty()) return
        val batch = pending.toList()
        pending.clear()
        deliver {
            OahuWriter.encode { writer ->
                writer.writeCount(Math.toIntExact(batch.sumOf { it.size.toLong() }))
                batch.forEach { it.write(writer) }
            }
        }
    }

    override fun discardPending() = pending.clear()

    private fun encode(ops: List<ListOp<T>>) = OahuWriter.encode { it.writeBatch(ops, keyOf, writeRow) }
}

internal fun <T : Any> replayOperations(rows: List<T>): List<ListOp<T>> = buildList {
    add(ListOp.Clear)
    rows.forEachIndexed { index, item -> add(ListOp.Insert(index, item)) }
}
