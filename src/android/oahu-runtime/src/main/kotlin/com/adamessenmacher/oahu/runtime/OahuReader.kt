package com.adamessenmacher.oahu.runtime

import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.nio.charset.CharacterCodingException
import java.time.Instant

// The range of DateTimeOffset, down to whole UTC milliseconds.
internal val instantMilliseconds = -62_135_596_800_000L..253_402_300_799_999L

/** A malformed message. The offset is relative to the start of the message. */
internal class OahuFormatException(val reason: String, val offset: Int) :
    IllegalArgumentException("$reason at byte offset $offset")

/**
 * Reads the remaining bytes of one borrowed message, including a direct JNI buffer.
 * The caller's position and limit stay unchanged. Discard the reader before returning the buffer.
 */
internal class OahuReader(message: ByteBuffer) {
    private val input = message.slice().order(ByteOrder.LITTLE_ENDIAN)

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

    private fun readBounded(max: ULong, reason: String): Int {
        val start = input.position()
        val value = readVarUInt()
        if (value > max) {
            input.position(start)
            throw OahuFormatException(reason, start)
        }
        return value.toInt()
    }

    fun readCount(): Int = readBounded(Int.MAX_VALUE.toULong(), "count-too-large")

    fun readInt(): Int {
        val bits = readBounded(UInt.MAX_VALUE.toULong(), "int-overflow")
        return (bits ushr 1) xor -(bits and 1)
    }

    fun readLong(): Long {
        val bits = readVarUInt().toLong()
        return (bits ushr 1) xor -(bits and 1L)
    }

    fun readBool(): Boolean {
        val start = input.position()
        if (remaining == 0) throw OahuFormatException("bool-or-double-truncated", start)
        val byte = input.get(start).toInt()
        if (byte != 0 && byte != 1) throw OahuFormatException("bool-invalid", start)
        input.position(start + 1)
        return byte == 1
    }

    fun readDouble(): Double {
        if (remaining < 8) throw OahuFormatException("bool-or-double-truncated", input.position())
        return Double.fromBits(input.long)
    }

    fun readInstant(): Instant {
        val start = input.position()
        val milliseconds = readLong()
        if (milliseconds !in instantMilliseconds) {
            input.position(start)
            throw OahuFormatException("instant-range", start)
        }
        return Instant.ofEpochMilli(milliseconds)
    }

    /** A signed count of 100 ns ticks. Kotlin Duration loses precision for large values. */
    fun readDurationTicks(): Long = readLong()

    fun readColor(): OahuColor {
        if (remaining < 4) throw OahuFormatException("color-truncated", input.position())
        fun channel() = input.get().toInt() and 0xff
        return OahuColor(channel(), channel(), channel(), channel())
    }

    fun readString(): String {
        val start = input.position()
        val length = readCount()
        if (length > remaining) {
            input.position(start)
            throw OahuFormatException("string-length-exceeds-bytes", start)
        }
        // A decoder reports malformed sequences. The String constructor would silently repair them.
        val bytes = input.slice().limit(length)
        val value = try {
            Charsets.UTF_8.newDecoder().decode(bytes).toString()
        } catch (_: CharacterCodingException) {
            input.position(start)
            throw OahuFormatException("string-utf8", start)
        }
        input.position(input.position() + length)
        return value
    }
}
