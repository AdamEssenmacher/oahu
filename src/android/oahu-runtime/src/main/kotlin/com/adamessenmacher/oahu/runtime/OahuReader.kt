package com.adamessenmacher.oahu.runtime

import java.nio.Buffer
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.time.Instant
import java.time.LocalDate
import java.time.LocalTime

// The range of DateTimeOffset, down to whole UTC milliseconds.
internal val instantMilliseconds = -62_135_596_800_000L..253_402_300_799_999L
// The days from 0001-01-01 to 9999-12-31, and the 100 ns ticks of one day, as in C# DateOnly and TimeOnly.
internal val epochDays = -719_162L..2_932_896L
internal val timeTicks = 0L..863_999_999_999L
@PublishedApi internal const val MAX_NESTING_DEPTH: Int = 64
private const val MIN_STRING_SCRATCH = 64
private val NO_BYTES = ByteArray(0)
private val NO_CHARS = CharArray(0)

/** A malformed message. The offset is relative to the start of the message. */
public class OahuFormatException @PublishedApi internal constructor(public val reason: String, public val offset: Int) :
    IllegalArgumentException("$reason at byte offset $offset")

/** A generated codec broke the reader's rules. The message is fixed text from this runtime. */
@PublishedApi
internal class OahuCodecMisuse(message: String) : IllegalStateException(message)

/**
 * Reads the remaining bytes of one borrowed message, including a direct JNI buffer.
 * The caller's position and limit stay unchanged. Discard the reader before returning the buffer.
 */
@OahuGeneratedApi
public class OahuReader internal constructor(message: ByteBuffer) {
    @PublishedApi internal val input: ByteBuffer = message.slice().order(ByteOrder.LITTLE_ENDIAN)
    // Use the Buffer descriptors also available on older Android runtimes.
    private val cursor: Buffer get() = input
    @PublishedApi internal var depth: Int = 0
    @PublishedApi internal var openCallbacks: Int = 0
    // What readString copies a string's bytes to and decodes them into, kept for the next string of the message.
    private var stringBytes: ByteArray = NO_BYTES
    private var stringChars: CharArray = NO_CHARS

    @PublishedApi internal val remaining: Int get() = input.remaining()

    internal fun expectEnd() {
        if (openCallbacks != 0) throw OahuCodecMisuse("A codec left a composite value unfinished.")
        if (input.hasRemaining()) throw OahuFormatException("leftover-bytes", input.position())
    }

    internal fun readVarUInt(): ULong {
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

    @PublishedApi internal fun readBounded(max: ULong, reason: String): Int {
        val start = input.position()
        val value = readVarUInt()
        if (value > max) {
            cursor.position(start)
            throw OahuFormatException(reason, start)
        }
        return value.toInt()
    }

    internal fun readCount(): Int = readBounded(Int.MAX_VALUE.toULong(), "count-too-large")

    public fun readIndex(count: Int): Int {
        require(count > 0)
        return readBounded((count - 1).toULong(), "index-range")
    }

    public fun readInt(): Int {
        val bits = readBounded(UInt.MAX_VALUE.toULong(), "int-overflow")
        return (bits ushr 1) xor -(bits and 1)
    }

    public fun readLong(): Long {
        val bits = readVarUInt().toLong()
        return (bits ushr 1) xor -(bits and 1L)
    }

    @PublishedApi internal fun readFlag(truncated: String, invalid: String): Boolean {
        val start = input.position()
        if (remaining == 0) throw OahuFormatException(truncated, start)
        val byte = input.get(start).toInt()
        if (byte != 0 && byte != 1) throw OahuFormatException(invalid, start)
        cursor.position(start + 1)
        return byte == 1
    }

    public fun readBool(): Boolean = readFlag("bool-or-double-truncated", "bool-invalid")

    public fun readDouble(): Double {
        if (remaining < 8) throw OahuFormatException("bool-or-double-truncated", input.position())
        return Double.fromBits(input.long)
    }

    public fun readInstant(): Instant {
        val start = input.position()
        val milliseconds = readLong()
        if (milliseconds !in instantMilliseconds) {
            cursor.position(start)
            throw OahuFormatException("instant-range", start)
        }
        return Instant.ofEpochMilli(milliseconds)
    }

    /** A signed count of 100 ns ticks. Kotlin Duration loses precision for large values. */
    public fun readDurationTicks(): Long = readLong()

    /** A day of the proleptic Gregorian calendar, from 0001-01-01 to 9999-12-31. */
    public fun readDay(): LocalDate {
        val start = input.position()
        val days = readInt()
        if (days.toLong() !in epochDays) {
            cursor.position(start)
            throw OahuFormatException("day-range", start)
        }
        return LocalDate.ofEpochDay(days.toLong())
    }

    /** A time of day, from 100 ns ticks since midnight. */
    public fun readTime(): LocalTime {
        val start = input.position()
        val ticks = readLong()
        if (ticks !in timeTicks) {
            cursor.position(start)
            throw OahuFormatException("time-range", start)
        }
        return LocalTime.ofNanoOfDay(ticks * 100)
    }

    public fun readColor(): OahuColor {
        if (remaining < 4) throw OahuFormatException("color-truncated", input.position())
        fun channel() = input.get().toInt() and 0xff
        return OahuColor(channel(), channel(), channel(), channel())
    }

    public fun readString(): String {
        val start = input.position()
        val length = readCount()
        if (length > remaining) {
            cursor.position(start)
            throw OahuFormatException("string-length-exceeds-bytes", start)
        }
        // One bulk copy, also out of a direct buffer, where reading byte by byte costs far more than the copy.
        var bytes = stringBytes
        if (bytes.size < length) {
            bytes = ByteArray(maxOf(length, MIN_STRING_SCRATCH))
            stringBytes = bytes
        }
        input.get(bytes, 0, length)
        // Each ASCII byte is its own char, which is how this constructor reads every byte.
        if (isAscii(bytes, length)) return String(bytes, 0, length, Charsets.ISO_8859_1)
        var chars = stringChars
        if (chars.size < length) {
            // UTF-8 never decodes to more chars than it has bytes.
            chars = CharArray(maxOf(length, MIN_STRING_SCRATCH))
            stringChars = chars
        }
        val count = decodeUtf8(bytes, length, chars)
        if (count < 0) {
            cursor.position(start)
            throw OahuFormatException("string-utf8", start)
        }
        return String(chars, 0, count)
    }

    /**
     * A bytes value, in an array of its own: the value does not keep the message's buffer. The length is read as a
     * count first, then compared with the bytes left.
     */
    public fun readBytes(): OahuBytes {
        val start = input.position()
        val length = readCount()
        if (length > remaining) {
            cursor.position(start)
            throw OahuFormatException("bytes-length-exceeds-bytes", start)
        }
        val bytes = ByteArray(length)
        input.get(bytes)
        return OahuBytes.adopt(bytes)
    }

    // Inline composite callbacks so a recursive codec can call DeepRecursiveScope.callRecursive
    // while a field, item or row is being read. Each callback must consume its whole value
    // and return to the reader. Only a non-local exit is detected: it skips the decrement,
    // so expectEnd rejects the message even if a later field consumes the remaining bytes.
    // A callback that returns normally after reading too little is not detected here.
    @PublishedApi internal inline fun <T> readCallback(read: () -> T): T {
        openCallbacks++
        val result = read()
        openCallbacks--
        return result
    }

    public inline fun <T : Any> readNullable(read: (OahuReader) -> T): T? =
        if (readFlag("presence-invalid", "presence-invalid")) readCallback { read(this) } else null

    @PublishedApi internal fun readSequenceCount(batch: Boolean): Int {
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

    @PublishedApi internal inline fun <T> readItem(read: (OahuReader) -> T): T {
        val before = remaining
        val item = readCallback { read(this) }
        if (remaining >= before) throw OahuCodecMisuse("A list item must consume at least one byte.")
        return item
    }

    public inline fun <T> readList(read: (OahuReader) -> T): List<T> {
        val count = readSequenceCount(batch = false)
        return buildList(count) { repeat(count) { add(readItem(read)) } }
    }

    internal inline fun <T : Any> readBatch(readRow: (OahuReader) -> T): List<ListOp<T>> {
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
    public inline fun <T> nested(read: () -> T): T {
        if (depth == MAX_NESTING_DEPTH) throw OahuFormatException("too-deep", input.position())
        depth++
        try {
            return readCallback(read)
        } finally {
            depth--
        }
    }
}
