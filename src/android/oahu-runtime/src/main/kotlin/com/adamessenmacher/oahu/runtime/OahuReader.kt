package com.adamessenmacher.oahu.runtime

import java.nio.ByteBuffer

/** A malformed message. The offset is relative to the start of the message. */
internal class OahuFormatException(val reason: String, val offset: Int) :
    IllegalArgumentException("$reason at byte offset $offset")

/**
 * Reads the remaining bytes of one borrowed message, including a direct JNI buffer.
 * The caller's position and limit stay unchanged. Discard the reader before returning the buffer.
 */
internal class OahuReader(message: ByteBuffer) {
    private val input = message.slice()

    val remaining: Int get() = input.remaining()

    fun expectEnd() {
        if (input.hasRemaining()) throw OahuFormatException("leftover-bytes", input.position())
    }

    fun readVarUInt(): ULong {
        val start = input.position()
        var value = 0uL
        for (index in 0 until 9) {
            if (index >= remaining) throw OahuFormatException("varuint-truncated", start)
            val byte = input.get(start + index).toInt() and 0xff
            value = value or ((byte and 0x7f).toULong() shl (7 * index))
            if (byte < 0x80) {
                input.position(start + index + 1)
                return value
            }
        }

        // The tenth byte must terminate the integer and can carry only bit 63.
        if (remaining < 10) throw OahuFormatException("varuint-truncated", start)
        val last = input.get(start + 9).toInt() and 0xff
        if (last >= 0x80) throw OahuFormatException("varuint-too-long", start)
        if (last > 1) throw OahuFormatException("varuint-overflow", start)
        input.position(start + 10)
        return value or (last.toULong() shl 63)
    }

    fun readCount(): Int {
        val start = input.position()
        val count = readVarUInt()
        if (count > Int.MAX_VALUE.toULong()) {
            input.position(start)
            throw OahuFormatException("count-too-large", start)
        }
        return count.toInt()
    }
}
