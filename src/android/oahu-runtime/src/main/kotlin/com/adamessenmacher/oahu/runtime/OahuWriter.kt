package com.adamessenmacher.oahu.runtime

import java.io.ByteArrayOutputStream
import java.nio.CharBuffer
import java.nio.charset.CodingErrorAction
import java.time.Instant

/** A value the wire format cannot represent. */
internal class OahuEncodingException(val reason: String) : IllegalArgumentException(reason)

/** Writes one message. Only a successful encode gives the caller the completed bytes. */
internal class OahuWriter private constructor(private val previewFields: MutableList<PreviewField>? = null) {
    private val output = ByteArrayOutputStream()
    private var depth = 0

    fun writeVarUInt(value: ULong) {
        var bits = value
        while (bits >= 0x80uL) {
            output.write((bits.toInt() and 0x7f) or 0x80)
            bits = bits shr 7
        }
        output.write(bits.toInt())
    }

    fun writeCount(value: Int) {
        if (value < 0) throw OahuEncodingException("negative-count")
        writeVarUInt(value.toULong())
    }

    fun writeIndex(index: Int, count: Int) {
        require(index in 0 until count) { "Invalid index $index for $count cases." }
        writeCount(index)
    }

    fun writeBool(value: Boolean) = output.write(if (value) 1 else 0)

    fun writeInt(value: Int) = writeLong(value.toLong())

    fun writeLong(value: Long) = writeVarUInt(((value shl 1) xor (value shr 63)).toULong())

    fun writeDouble(value: Double) {
        // Only signed zeros and NaNs have equal values with different double encodings.
        if (previewFields != null && (value == 0.0 || value.isNaN())) {
            val start = output.size()
            previewFields.add(PreviewField(start, start + 8, if (value == 0.0) 0.0 else Double.NaN))
        }
        val bits = value.toRawBits()
        for (shift in 0 until 64 step 8) output.write((bits ushr shift).toInt())
    }

    fun writeInstant(value: Instant) {
        // Check seconds first. Instant.MIN and Instant.MAX overflow toEpochMilli().
        if (value.epochSecond !in instantMilliseconds.first / 1000..instantMilliseconds.last / 1000) {
            throw OahuEncodingException("instant-range")
        }
        val start = output.size()
        writeLong(value.toEpochMilli())
        if (previewFields != null && value.nano % 1_000_000 != 0) {
            previewFields.add(PreviewField(start, output.size(), value))
        }
    }

    fun writeDurationTicks(ticks: Long) = writeLong(ticks)

    fun writeColor(value: OahuColor) {
        output.write(value.red)
        output.write(value.green)
        output.write(value.blue)
        output.write(value.alpha)
    }

    fun writeString(value: String) {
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

    fun <T : Any> writeNullable(value: T?, write: (OahuWriter, T) -> Unit) {
        writeBool(value != null)
        if (value != null) write(this, value)
    }

    fun <T> writeList(items: List<T>, write: (OahuWriter, T) -> Unit) {
        val count = items.size
        writeCount(count)
        for (index in 0 until count) writeItem(items[index], write)
    }

    private fun <T> writeItem(item: T, write: (OahuWriter, T) -> Unit) {
        val before = output.size()
        write(this, item)
        check(output.size() > before) { "A list item must occupy at least one byte." }
    }

    fun <T : Any> writeBatch(operations: List<ListOp<T>>, key: (T) -> String, writeRow: (OahuWriter, T) -> Unit) {
        val count = operations.size
        if (count == 0) throw OahuEncodingException("empty-batch")
        writeCount(count)

        fun row(tag: Int, index: Int, item: T) {
            if (!key(item).isValidRowKey()) throw OahuEncodingException("row-key")
            output.write(tag)
            writeCount(index)
            writeItem(item, writeRow)
        }

        for (index in 0 until count) {
            when (val op = operations[index]) {
                is ListOp.Insert -> row(0, op.index, op.item)
                is ListOp.Remove -> {
                    output.write(1)
                    writeCount(op.index)
                }
                is ListOp.Move -> {
                    output.write(2)
                    writeCount(op.from)
                    writeCount(op.to)
                }
                is ListOp.Replace -> row(3, op.index, op.item)
                ListOp.Clear -> output.write(4)
            }
        }
    }

    fun nested(write: () -> Unit) {
        if (depth == MAX_NESTING_DEPTH) throw OahuEncodingException("too-deep")
        depth++
        try {
            write()
        } finally {
            depth--
        }
    }

    companion object {
        fun encodePreview(state: Boolean, write: (OahuWriter) -> Unit): PreviewMessage {
            if (!state) return PreviewMessage(encode(write), emptyList())
            val fields = mutableListOf<PreviewField>()
            val writer = OahuWriter(fields)
            write(writer)
            return PreviewMessage(writer.output.toByteArray(), fields)
        }

        fun encode(write: (OahuWriter) -> Unit): ByteArray {
            val writer = OahuWriter()
            write(writer)
            return writer.output.toByteArray()
        }
    }
}
