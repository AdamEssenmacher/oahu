package com.adamessenmacher.oahu.runtime

import java.nio.ByteBuffer
import java.util.Base64

/**
 * Decodes the values a generated preview catalog carries: the replays a C# preview fixture's view model gave when its
 * previews were captured, each as the base64 of its bytes, decoded with the generated codecs. A value's base64 is given
 * in pieces, each one string constant of a class file, which holds no more than 65,535 bytes; the pieces are joined.
 *
 * A value that does not decode throws [IllegalStateException]: the catalog was generated from the contract its codecs
 * read, so this is a capture that does not match it.
 */
@OahuGeneratedApi
public object OahuCaptured {
    /** The whole message of a state's or an editable's replay, read with [read]. */
    public fun <T> value(vararg base64: String, read: (OahuReader) -> T): T {
        val reader = OahuReader(ByteBuffer.wrap(bytes(base64)))
        try {
            val value = read(reader)
            reader.expectEnd()
            return value
        } catch (failure: OahuFormatException) {
            throw IllegalStateException("A preview's value does not decode: ${failure.message}", failure)
        }
    }

    /** The rows of a keyed list's replay, a clear and then an insert of each row at the end, read with [readRow]. */
    public fun <T : Any> rows(vararg base64: String, readRow: (OahuReader) -> T): List<T> {
        val operations = value(*base64) { reader -> reader.readBatch(readRow) }
        check(operations.firstOrNull() == ListOp.Clear) { NOT_A_REPLAY }
        return operations.drop(1).mapIndexed { index, operation ->
            check(operation is ListOp.Insert && operation.index == index) { NOT_A_REPLAY }
            operation.item
        }
    }

    private fun bytes(pieces: Array<out String>): ByteArray =
        try {
            Base64.getDecoder().decode(pieces.joinToString(""))
        } catch (failure: IllegalArgumentException) {
            throw IllegalStateException("A preview's value is not base64.", failure)
        }

    private const val NOT_A_REPLAY = "A preview's keyed list is not a replay: a clear, then an insert of each row at the end."
}
