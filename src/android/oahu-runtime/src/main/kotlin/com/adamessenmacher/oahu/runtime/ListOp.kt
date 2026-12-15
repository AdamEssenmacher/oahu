package com.adamessenmacher.oahu.runtime

/**
 * One operation of a batch on a keyed list, as the wire carries it. Its indices and row identity are checked against the
 * list when the batch is applied. A preview changes a list with a batch of them, as a generated `updateX` takes.
 */
public sealed interface ListOp<out T : Any> {
    public data class Insert<T : Any>(val index: Int, val item: T) : ListOp<T>
    public data class Remove(val index: Int) : ListOp<Nothing>
    public data class Move(val from: Int, val to: Int) : ListOp<Nothing>
    public data class Replace<T : Any>(val index: Int, val item: T) : ListOp<T>
    public data object Clear : ListOp<Nothing>
}

// Replacing a lone surrogate or a NUL on either platform could merge two distinct keys.
internal fun String.isValidRowKey(): Boolean {
    var index = 0
    while (index < length) {
        val char = this[index++]
        if (char == '\u0000' || char.isLowSurrogate()) return false
        if (char.isHighSurrogate()) {
            if (index == length || !this[index].isLowSurrogate()) return false
            index++
        }
    }
    return true
}
