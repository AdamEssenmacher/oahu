package com.adamessenmacher.oahu.runtime

import java.io.ByteArrayOutputStream
import java.nio.CharBuffer
import java.nio.charset.CodingErrorAction
import java.time.Instant
import java.time.LocalDate
import java.time.LocalTime

/** A value the wire format cannot represent. */
@PublishedApi
internal class OahuEncodingException(val reason: String) : IllegalArgumentException(reason)

/** Writes one message. Only a successful encode gives the caller the completed bytes. */
@OahuGeneratedApi
public class OahuWriter private constructor(private val previewFields: MutableList<PreviewField>? = null) {
    @PublishedApi internal val output: ByteArrayOutputStream = ByteArrayOutputStream()
    @PublishedApi internal var depth: Int = 0
    @PublishedApi internal var openComposites: Int = 0
    @PublishedApi internal var readingAccessor: Boolean = false
    @PublishedApi internal var failure: Throwable? = null

    // A codec can catch a refusal or callback exception after part of a value has been written.
    @PublishedApi internal inline fun writing(block: () -> Unit) {
        failure?.let { throw it }
        try {
            check(!readingAccessor) { "A collection or key accessor cannot write to the message." }
            block()
        } catch (error: Throwable) {
            failure = error
            throw error
        }
    }

    @PublishedApi internal inline fun <T> readAccessor(read: () -> T): T {
        failure?.let { throw it }
        readingAccessor = true
        try {
            val result = read()
            failure?.let { throw it } // The accessor may have caught a refused write.
            return result
        } finally {
            readingAccessor = false
        }
    }

    internal fun writeVarUInt(value: ULong) = writing {
        var bits = value
        while (bits >= 0x80uL) {
            output.write((bits.toInt() and 0x7f) or 0x80)
            bits = bits shr 7
        }
        output.write(bits.toInt())
    }

    @PublishedApi internal fun writeCount(value: Int): Unit = writing {
        if (value < 0) throw OahuEncodingException("negative-count")
        writeVarUInt(value.toULong())
    }

    public fun writeIndex(index: Int, count: Int): Unit = writing {
        require(index in 0 until count) { "Invalid index $index for $count cases." }
        writeCount(index)
    }

    public fun writeBool(value: Boolean): Unit = writing { output.write(if (value) 1 else 0) }

    public fun writeInt(value: Int): Unit = writeLong(value.toLong())

    public fun writeLong(value: Long): Unit = writeVarUInt(((value shl 1) xor (value shr 63)).toULong())

    public fun writeDouble(value: Double): Unit = writing {
        // Only signed zeros and NaNs have equal values with different double encodings.
        if (previewFields != null && (value == 0.0 || value.isNaN())) {
            val start = output.size()
            previewFields.add(PreviewField(start, start + 8, if (value == 0.0) 0.0 else Double.NaN))
        }
        val bits = value.toRawBits()
        for (shift in 0 until 64 step 8) output.write((bits ushr shift).toInt())
    }

    public fun writeInstant(value: Instant): Unit = writing {
        // Check seconds first. Instant.MIN and Instant.MAX overflow toEpochMilli().
        if (value.epochSecond !in instantMilliseconds.first / 1000..instantMilliseconds.last / 1000) {
            throw OahuEncodingException("instant-range")
        }
        val start = output.size()
        writeLong(value.toEpochMilli())
        // C# compares instants by 100 ns tick. Keep the ticks the wire drops within the millisecond.
        val ticks = value.nano / 100
        if (previewFields != null && ticks % 10_000 != 0) {
            previewFields.add(PreviewField(start, output.size(), Instant.ofEpochSecond(value.epochSecond, ticks * 100L)))
        }
    }

    public fun writeDurationTicks(ticks: Long): Unit = writeLong(ticks)

    /** Writes a day as days since 1970-01-01. Refuses a day outside years 0001 through 9999. */
    public fun writeDay(value: LocalDate): Unit = writing {
        val days = value.toEpochDay()
        if (days !in epochDays) throw OahuEncodingException("day-range")
        writeInt(days.toInt())
    }

    /** Writes a time of day as 100 ns ticks since midnight, rounding a part of a tick down. */
    public fun writeTime(value: LocalTime): Unit = writeLong(value.toNanoOfDay() / 100)

    public fun writeColor(value: OahuColor): Unit = writing {
        output.write(value.red)
        output.write(value.green)
        output.write(value.blue)
        output.write(value.alpha)
    }

    public fun writeString(value: String): Unit = writing {
        // Oahu replaces each lone surrogate with U+FFFD. The JVM's default replacement is '?'.
        val bytes = Charsets.UTF_8.newEncoder()
            .onMalformedInput(CodingErrorAction.REPLACE)
            .replaceWith("\uFFFD".toByteArray())
            .encode(CharBuffer.wrap(value))
        val start = output.size()
        writeCount(bytes.remaining())
        if (bytes.hasArray()) {
            output.write(bytes.array(), bytes.arrayOffset() + bytes.position(), bytes.remaining())
        } else {
            while (bytes.hasRemaining()) output.write(bytes.get().toInt())
        }
        // The wire replaces lone surrogates. Keep the original UTF-16 for preview state equality.
        if (previewFields != null && value.any(Char::isSurrogate)) {
            previewFields.add(PreviewField(start, output.size(), value))
        }
    }

    /** Writes a bytes value: its length as a count, then its bytes, unchanged. */
    public fun writeBytes(value: OahuBytes): Unit = writing {
        writeCount(value.size)
        value.writeTo(output)
    }

    // Inline the callbacks so recursive codecs can suspend in callRecursive. A non-local
    // return from a callback leaves the composite open and encode must refuse its bytes.
    @PublishedApi internal inline fun composite(block: () -> Unit): Unit = writing {
        openComposites++
        block()
        openComposites--
    }

    public inline fun <T : Any> writeNullable(value: T?, write: (OahuWriter, T) -> Unit): Unit = composite {
        writeBool(value != null)
        if (value != null) write(this, value)
    }

    /**
     * Writes the count, then each item with [write]. A list that iterates more or fewer items than its size is refused
     * with the reason `list-count-mismatch`, and the message with it.
     */
    public inline fun <T> writeList(items: List<T>, write: (OahuWriter, T) -> Unit): Unit = composite {
        val count = readAccessor { items.size }
        writeCount(count)
        val iterator = readAccessor { items.iterator() }
        repeat(count) { writeItem(nextCounted(iterator), write) }
        endCounted(iterator)
    }

    // The count is written before the items, so a collection that disagrees with its count is found only while it is
    // iterated. Each is called inside a composite, which records the refusal for the message.
    @PublishedApi internal fun <T> nextCounted(iterator: Iterator<T>): T {
        if (!readAccessor { iterator.hasNext() }) throw OahuEncodingException("list-count-mismatch")
        return readAccessor { iterator.next() }
    }

    @PublishedApi internal fun endCounted(iterator: Iterator<*>) {
        if (readAccessor { iterator.hasNext() }) throw OahuEncodingException("list-count-mismatch")
    }

    @PublishedApi internal inline fun <T> writeItem(item: T, write: (OahuWriter, T) -> Unit) {
        val before = output.size()
        write(this, item)
        check(output.size() > before) { "A list item must occupy at least one byte." }
    }

    /**
     * Writes a batch. A size of zero is refused with the reason `empty-batch` before any byte, whatever the operations
     * iterate. Operations that iterate more or fewer than a size above zero are refused as [writeList] refuses a list.
     */
    internal inline fun <T : Any> writeBatch(operations: List<ListOp<T>>, noinline key: (T) -> String, writeRow: (OahuWriter, T) -> Unit) = composite {
        val count = readAccessor { operations.size }
        if (count == 0) throw OahuEncodingException("empty-batch")
        writeCount(count)
        writeBatchBody(operations, count, key, writeRow)
    }

    internal inline fun <T : Any> writeBatchBody(
        operations: List<ListOp<T>>,
        count: Int,
        noinline key: (T) -> String,
        writeRow: (OahuWriter, T) -> Unit,
    ) = composite {
        val iterator = readAccessor { operations.iterator() }
        repeat(count) {
            when (val op = nextCounted(iterator)) {
                is ListOp.Insert -> writeBatchRow(0, op.index, op.item, key, writeRow)
                is ListOp.Remove -> {
                    output.write(1)
                    writeCount(op.index)
                }
                is ListOp.Move -> {
                    output.write(2)
                    writeCount(op.from)
                    writeCount(op.to)
                }
                is ListOp.Replace -> writeBatchRow(3, op.index, op.item, key, writeRow)
                ListOp.Clear -> output.write(4)
            }
        }
        endCounted(iterator)
    }

    private inline fun <T : Any> writeBatchRow(
        tag: Int, index: Int, item: T, key: (T) -> String, writeRow: (OahuWriter, T) -> Unit,
    ) {
        if (!readAccessor { key(item) }.isValidRowKey()) throw OahuEncodingException("row-key")
        output.write(tag)
        writeCount(index)
        writeItem(item, writeRow)
    }

    public inline fun nested(write: () -> Unit): Unit = composite {
        if (depth == MAX_NESTING_DEPTH) throw OahuEncodingException("too-deep")
        depth++
        try {
            write()
        } finally {
            depth--
        }
    }

    private fun encodeMessage(write: (OahuWriter) -> Unit): ByteArray {
        write(this)
        failure?.let { throw it }
        check(openComposites == 0) { "A codec left a composite value unfinished." }
        return output.toByteArray()
    }

    internal companion object {
        fun encodePreview(state: Boolean, write: (OahuWriter) -> Unit): PreviewMessage {
            if (!state) return PreviewMessage(encode(write), emptyList())
            val fields = mutableListOf<PreviewField>()
            val writer = OahuWriter(fields)
            return PreviewMessage(writer.encodeMessage(write), fields.toList())
        }

        fun encode(write: (OahuWriter) -> Unit): ByteArray = OahuWriter().encodeMessage(write)
    }
}
