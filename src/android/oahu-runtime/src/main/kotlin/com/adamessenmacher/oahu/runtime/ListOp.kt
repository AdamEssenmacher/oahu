package com.adamessenmacher.oahu.runtime

/** A wire operation. Its indices and row identity are checked against the list when the batch is applied. */
internal sealed interface ListOp<out T : Any> {
    data class Insert<T : Any>(val index: Int, val item: T) : ListOp<T>
    data class Remove(val index: Int) : ListOp<Nothing>
    data class Move(val from: Int, val to: Int) : ListOp<Nothing>
    data class Replace<T : Any>(val index: Int, val item: T) : ListOp<T>
    data object Clear : ListOp<Nothing>
}
