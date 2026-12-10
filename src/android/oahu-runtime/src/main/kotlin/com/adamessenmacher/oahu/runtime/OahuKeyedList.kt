package com.adamessenmacher.oahu.runtime

import kotlinx.coroutines.flow.StateFlow

/** The diagnostic carries positions and counts only. Keys and other row contents stay on the device. */
internal class BatchRejection(position: Int, size: Int, reason: String) :
    IllegalArgumentException("Batch operation at position $position failed with list size $size. $reason")

internal fun <T : Any> OahuConnection.subscribeKeyedList(
    stream: Int,
    keyOf: (T) -> String,
    readRow: (OahuReader) -> T,
): StateFlow<List<T>> = subscribeKeyedList(stream, keyOf, readRow) { _, _ -> }

/** Delivers each accepted batch, including replay, with its complete snapshot inside the sink call. */
internal fun <T : Any> OahuConnection.subscribeKeyedList(
    stream: Int,
    keyOf: (T) -> String,
    readRow: (OahuReader) -> T,
    onBatch: (operations: List<ListOp<T>>, rows: List<T>) -> Unit,
): StateFlow<List<T>> = subscribeCurrent(stream, { it.readBatch(readRow) }, published = onBatch) { current, operations ->
    applyBatch(current?.value, operations, keyOf)
}

/**
 * Validate against the working list after each preceding operation. No mutation can reach the
 * previously published snapshot, including when an operation or the row key accessor fails.
 */
internal fun <T : Any> applyBatch(
    previous: List<T>?,
    operations: List<ListOp<T>>,
    keyOf: (T) -> String,
): List<T> = buildList {
    val keys = hashSetOf<String>()
    if (previous != null && operations.first() !== ListOp.Clear) {
        addAll(previous)
        previous.mapTo(keys, keyOf)
    }

    for ((position, op) in operations.withIndex()) {
        fun reject(reason: String): Nothing = throw BatchRejection(position, size, reason)

        // A replay is exactly Clear followed by consecutive inserts at the end.
        if (previous == null) {
            if (position == 0 && op !== ListOp.Clear) reject("Replay must start with Clear.")
            if (position > 0 && (op !is ListOp.Insert || op.index != size)) {
                reject("Replay must insert each row at the end.")
            }
        }

        when (op) {
            is ListOp.Insert -> {
                if (op.index !in 0..size) reject("Insert index ${op.index} is out of range.")
                val key = keyOf(op.item)
                if (!key.isValidRowKey()) reject("Insert has an invalid row key.")
                if (!keys.add(key)) reject("Insert repeats an existing key.")
                add(op.index, op.item)
            }
            is ListOp.Remove -> {
                if (op.index !in indices) reject("Remove index ${op.index} is out of range.")
                keys.remove(keyOf(removeAt(op.index)))
            }
            is ListOp.Move -> {
                if (op.from !in indices) reject("Move source ${op.from} is out of range.")
                if (op.to !in indices) reject("Move destination ${op.to} is out of range.")
                add(op.to, removeAt(op.from))
            }
            is ListOp.Replace -> {
                if (op.index !in indices) reject("Replace index ${op.index} is out of range.")
                if (keyOf(op.item) != keyOf(get(op.index))) reject("Replace changes the row key.")
                set(op.index, op.item)
            }
            ListOp.Clear -> {
                clear()
                keys.clear()
            }
        }
    }
}
