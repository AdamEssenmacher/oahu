package com.adamessenmacher.oahu.runtime

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

/** The diagnostic carries positions and counts only. Keys and other row contents stay on the device. */
internal class BatchRejection(position: Int, size: Int, reason: String) :
    IllegalArgumentException("Batch operation at position $position failed with list size $size. $reason")

internal fun <T : Any> OahuConnection.subscribeKeyedList(
    stream: Int,
    keyOf: (T) -> String,
    readRow: (OahuReader) -> T,
): StateFlow<List<T>> = subscribeKeyedList(stream, keyOf, readRow) { _, _ -> }

/** Delivers accepted batches and their snapshots in order, including during replay and nested calls. */
internal fun <T : Any> OahuConnection.subscribeKeyedList(
    stream: Int,
    keyOf: (T) -> String,
    readRow: (OahuReader) -> T,
    onBatch: (operations: List<ListOp<T>>, rows: List<T>) -> Unit,
): StateFlow<List<T>> {
    var state: MutableStateFlow<List<T>>? = null
    val pending = ArrayDeque<Pair<List<ListOp<T>>, List<T>>>()
    openSubscription(stream, { it.readBatch(readRow) }, hasReplay = { state != null }) { operations, isActive ->
        // Validate inside this sink call, including when earlier batches still await publication.
        val next = applyBatch(pending.lastOrNull()?.second ?: state?.value, operations, keyOf)
        if (!isActive()) return@openSubscription
        pending.addLast(operations to next)
        if (pending.size > 1) return@openSubscription

        try {
            while (pending.isNotEmpty() && isActive()) {
                // Keep this entry in the queue while either observer can trigger another delivery.
                val (batch, rows) = pending.first()
                val current = state
                if (current == null) state = MutableStateFlow(rows) else current.value = rows
                if (isActive()) onBatch(batch, rows)
                pending.removeFirst()
            }
        } finally {
            pending.clear()
        }
    }
    return checkNotNull(state).asStateFlow()
}

// The first indexed insert shifts the whole affected suffix. Use individual bulk shifts
// when all later inserts together would move at most that many additional retained rows.
private fun List<ListOp.Insert<*>>.canShiftIndividually(rowCount: Int): Boolean {
    var remaining = rowCount - first().index
    for (offset in 1 until size) {
        // Earlier inserts are all before this index, so only retained rows move.
        val shifted = rowCount - (this[offset].index - offset)
        if (shifted > remaining) return false
        remaining -= shifted
    }
    return true
}

/**
 * Validate against the working list after each preceding operation. No mutation can reach the
 * previously published snapshot, including when an operation or the row key accessor fails.
 */
private fun <T : Any> applyBatch(
    previous: List<T>?,
    operations: List<ListOp<T>>,
    keyOf: (T) -> String,
): List<T> = buildList {
    if (previous != null && operations.first() !== ListOp.Clear) addAll(previous)
    var keys: MutableSet<String>? = null

    // Later inserts at increasing indices preserve the final index of every earlier insert.
    val inserted = ArrayList<ListOp.Insert<T>>()
    fun flushInserts() {
        if (inserted.isEmpty()) return
        var destination = inserted.first().index
        val hasGaps = inserted.last().index - destination > inserted.lastIndex
        if (inserted.size == 1 || (hasGaps && inserted.canShiftIndividually(size))) {
            for (insert in inserted) add(insert.index, insert.item)
            inserted.clear()
            return
        }
        addAll(destination, inserted.map { it.item })
        var retained = destination + inserted.size
        // The bulk shift put adjacent inserts in place. If there are gaps, fill them
        // from the shifted rows. Everything past the last insert is already in order.
        if (hasGaps) {
            for (insert in inserted) {
                while (destination < insert.index) {
                    this[destination++] = this[retained++]
                }
                this[destination++] = insert.item
            }
        }
        inserted.clear()
    }

    for ((position, op) in operations.withIndex()) {
        if (inserted.isNotEmpty() && (op !is ListOp.Insert || op.index <= inserted.last().index)) flushInserts()
        val workingSize = size + inserted.size
        fun reject(reason: String): Nothing = throw BatchRejection(position, workingSize, reason)

        // A replay is exactly Clear followed by consecutive inserts at the end.
        if (previous == null) {
            if (position == 0 && op !== ListOp.Clear) reject("Replay must start with Clear.")
            if (position > 0 && (op !is ListOp.Insert || op.index != workingSize)) {
                reject("Replay must insert each row at the end.")
            }
        }

        when (op) {
            is ListOp.Insert -> {
                if (op.index !in 0..workingSize) reject("Insert index ${op.index} is out of range.")
                val key = keyOf(op.item)
                if (!key.isValidRowKey()) reject("Insert has an invalid row key.")
                // Only insertion needs keys from the whole list. The first insert sees a
                // complete working list because no earlier rows have been staged yet.
                val existingKeys = keys ?: mapTo(HashSet(), keyOf).also { keys = it }
                if (!existingKeys.add(key)) reject("Insert repeats an existing key.")
                if (inserted.isEmpty() && op.index == workingSize) {
                    add(op.item)
                } else {
                    inserted.add(op)
                }
            }
            is ListOp.Remove -> {
                if (op.index !in indices) reject("Remove index ${op.index} is out of range.")
                val removed = removeAt(op.index)
                keys?.remove(keyOf(removed))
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
                keys?.clear()
            }
        }
    }
    flushInserts()
}
