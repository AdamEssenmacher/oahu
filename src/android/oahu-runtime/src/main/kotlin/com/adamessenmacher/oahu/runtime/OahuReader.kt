package com.adamessenmacher.oahu.runtime

import java.nio.Buffer
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.nio.charset.CharacterCodingException
import java.time.Instant

// The range of DateTimeOffset, down to whole UTC milliseconds.
internal val instantMilliseconds = -62_135_596_800_000L..253_402_300_799_999L
internal const val MAX_NESTING_DEPTH = 64

/** A malformed message. The offset is relative to the start of the message. */
internal class OahuFormatException(val reason: String, val offset: Int) :
    IllegalArgumentException("$reason at byte offset $offset")

/** A generated codec broke the reader's rules. The message is fixed text from this runtime. */
internal class OahuCodecMisuse(message: String) : IllegalStateException(message)

/**
 * Reads the remaining bytes of one borrowed message, including a direct JNI buffer.
 * The caller's position and limit stay unchanged. Discard the reader before returning the buffer.
 */
internal class OahuReader(message: ByteBuffer) {
    private val input = message.slice().order(ByteOrder.LITTLE_ENDIAN)
    // Use the Buffer descriptors also available on older Android runtimes.
    private val cursor: Buffer get() = input
    private var depth = 0
    private var openCallbacks = 0

    val remaining: Int get() = input.remaining()

    fun expectEnd() {
        if (openCallbacks != 0) throw OahuCodecMisuse("A codec left a composite value unfinished.")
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
                cursor.position(start + index + 1)
                return value
            }
        }

        // The tenth byte must terminate the integer and can carry only bit 63.
        if (remaining < 10) throw OahuFormatException("varuint-truncated", start)
        val last = input.get(start + 9).toInt() and 0xff
        if (last >= 0x80) throw OahuFormatException("varuint-too-long", start)
        if (last > 1) throw OahuFormatException("varuint-overflow", start)
        cursor.position(start + 10)
        return value or (last.toULong() shl 63)
    }

    private fun readBounded(max: ULong, reason: String): Int {
        val start = input.position()
        val value = readVarUInt()
        if (value > max) {
            cursor.position(start)
            throw OahuFormatException(reason, start)
        }
        return value.toInt()
    }

    fun readCount(): Int = readBounded(Int.MAX_VALUE.toULong(), "count-too-large")

    fun readIndex(count: Int): Int {
        require(count > 0)
        return readBounded((count - 1).toULong(), "index-range")
    }

    fun readInt(): Int {
        val bits = readBounded(UInt.MAX_VALUE.toULong(), "int-overflow")
        return (bits ushr 1) xor -(bits and 1)
    }

    fun readLong(): Long {
        val bits = readVarUInt().toLong()
        return (bits ushr 1) xor -(bits and 1L)
    }

    private fun readFlag(truncated: String, invalid: String): Boolean {
        val start = input.position()
        if (remaining == 0) throw OahuFormatException(truncated, start)
        val byte = input.get(start).toInt()
        if (byte != 0 && byte != 1) throw OahuFormatException(invalid, start)
        cursor.position(start + 1)
        return byte == 1
    }

    fun readBool(): Boolean = readFlag("bool-or-double-truncated", "bool-invalid")

    fun readDouble(): Double {
        if (remaining < 8) throw OahuFormatException("bool-or-double-truncated", input.position())
        return Double.fromBits(input.long)
    }

    fun readInstant(): Instant {
        val start = input.position()
        val milliseconds = readLong()
        if (milliseconds !in instantMilliseconds) {
            cursor.position(start)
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
            cursor.position(start)
            throw OahuFormatException("string-length-exceeds-bytes", start)
        }
        // A decoder reports malformed sequences. The String constructor would silently repair them.
        val bytes = input.slice()
        (bytes as Buffer).limit(length)
        val value = try {
            Charsets.UTF_8.newDecoder().decode(bytes).toString()
        } catch (_: CharacterCodingException) {
            cursor.position(start)
            throw OahuFormatException("string-utf8", start)
        }
        cursor.position(input.position() + length)
        return value
    }

    // Inline composite callbacks so a recursive codec can call DeepRecursiveScope.callRecursive
    // while a field, item or row is being read. Each callback must consume its whole value
    // and return to the reader. Only a non-local exit is detected: it skips the decrement,
    // so expectEnd rejects the message even if a later field consumes the remaining bytes.
    // A callback that returns normally after reading too little is not detected here.
    private inline fun <T> readCallback(read: () -> T): T {
        openCallbacks++
        val result = read()
        openCallbacks--
        return result
    }

    inline fun <T : Any> readNullable(read: (OahuReader) -> T): T? =
        if (readFlag("presence-invalid", "presence-invalid")) readCallback { read(this) } else null

    private fun readSequenceCount(batch: Boolean): Int {
        val start = input.position()
        val count = readCount()
        // Each item or operation needs at least one byte. Check before allocating.
        val reason = when {
            batch && count == 0 -> "batch-empty"
            count <= remaining -> return count
            batch -> "batch-count-exceeds-bytes"
            else -> "list-count-exceeds-bytes"
        }
        cursor.position(start)
        throw OahuFormatException(reason, start)
    }

    private inline fun <T> readItem(read: (OahuReader) -> T): T {
        val before = remaining
        val item = readCallback { read(this) }
        if (remaining >= before) throw OahuCodecMisuse("A list item must consume at least one byte.")
        return item
    }

    inline fun <T> readList(read: (OahuReader) -> T): List<T> {
        val count = readSequenceCount(batch = false)
        return buildList(count) { repeat(count) { add(readItem(read)) } }
    }

    inline fun <T : Any> readBatch(readRow: (OahuReader) -> T): List<ListOp<T>> {
        val count = readSequenceCount(batch = true)
        return buildList(count) {
            repeat(count) {
                val operation = when (readBounded(4uL, "tag-range")) {
                    0 -> ListOp.Insert(readCount(), readItem(readRow))
                    1 -> ListOp.Remove(readCount())
                    2 -> ListOp.Move(readCount(), readCount())
                    3 -> ListOp.Replace(readCount(), readItem(readRow))
                    else -> ListOp.Clear
                }
                add(operation)
            }
        }
    }

    /** One level for each record or union, including a record with no fields. */
    inline fun <T> nested(read: () -> T): T {
        if (depth == MAX_NESTING_DEPTH) throw OahuFormatException("too-deep", input.position())
        depth++
        try {
            return readCallback(read)
        } finally {
            depth--
        }
    }
}
