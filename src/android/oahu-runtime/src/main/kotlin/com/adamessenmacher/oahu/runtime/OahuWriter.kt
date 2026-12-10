package com.adamessenmacher.oahu.runtime

import java.io.ByteArrayOutputStream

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

    companion object {
        fun encode(write: (OahuWriter) -> Unit): ByteArray {
            val writer = OahuWriter()
            write(writer)
            return writer.output.toByteArray()
        }
    }
}
