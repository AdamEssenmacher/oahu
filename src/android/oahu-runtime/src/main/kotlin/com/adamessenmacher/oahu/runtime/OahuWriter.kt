package com.adamessenmacher.oahu.runtime

import java.io.ByteArrayOutputStream
import java.nio.CharBuffer
import java.nio.charset.CodingErrorAction

/** A value the wire format cannot represent. */
internal class OahuEncodingException(val reason: String) : IllegalArgumentException(reason)

/** Writes one message. Only a successful encode gives the caller the completed bytes. */
internal class OahuWriter private constructor() {
    private val output = ByteArrayOutputStream()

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

    fun writeBool(value: Boolean) = output.write(if (value) 1 else 0)

    fun writeInt(value: Int) = writeLong(value.toLong())

    fun writeLong(value: Long) = writeVarUInt(((value shl 1) xor (value shr 63)).toULong())

    fun writeDouble(value: Double) {
        val bits = value.toRawBits()
        for (shift in 0 until 64 step 8) output.write((bits ushr shift).toInt())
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

    companion object {
        fun encode(write: (OahuWriter) -> Unit): ByteArray {
            val writer = OahuWriter()
            write(writer)
            return writer.output.toByteArray()
        }
    }
}
