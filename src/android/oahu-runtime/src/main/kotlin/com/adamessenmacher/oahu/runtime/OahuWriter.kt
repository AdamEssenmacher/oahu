package com.adamessenmacher.oahu.runtime

import java.io.ByteArrayOutputStream
import java.nio.CharBuffer
import java.nio.charset.CodingErrorAction
import java.time.Instant

/** A value the wire format cannot represent. */
internal class OahuEncodingException(val reason: String) : IllegalArgumentException(reason)

/** Writes one message. Only a successful encode gives the caller the completed bytes. */
internal class OahuWriter private constructor() {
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
        val bits = value.toRawBits()
        for (shift in 0 until 64 step 8) output.write((bits ushr shift).toInt())
    }

    fun writeInstant(value: Instant) {
        // Check seconds first. Instant.MIN and Instant.MAX overflow toEpochMilli().
        if (value.epochSecond !in instantMilliseconds.first / 1000..instantMilliseconds.last / 1000) {
            throw OahuEncodingException("instant-range")
        }
        writeLong(value.toEpochMilli())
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
        writeCount(bytes.remaining())
        if (bytes.hasArray()) {
            output.write(bytes.array(), bytes.arrayOffset() + bytes.position(), bytes.remaining())
        } else {
            while (bytes.hasRemaining()) output.write(bytes.get().toInt())
        }
    }

    fun <T : Any> writeNullable(value: T?, write: (OahuWriter, T) -> Unit) {
        writeBool(value != null)
        if (value != null) write(this, value)
    }

    fun <T> writeList(items: List<T>, write: (OahuWriter, T) -> Unit) {
        val count = items.size
        writeCount(count)
        for (index in 0 until count) {
            val before = output.size()
            write(this, items[index])
            check(output.size() > before) { "A list item must occupy at least one byte." }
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
        fun encode(write: (OahuWriter) -> Unit): ByteArray {
            val writer = OahuWriter()
            write(writer)
            return writer.output.toByteArray()
        }
    }
}
