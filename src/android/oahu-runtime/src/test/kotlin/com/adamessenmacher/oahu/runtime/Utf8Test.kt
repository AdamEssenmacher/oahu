package com.adamessenmacher.oahu.runtime

import java.nio.ByteBuffer
import java.nio.CharBuffer
import java.nio.charset.CharsetDecoder
import org.junit.Assert.assertEquals
import org.junit.Assert.fail
import org.junit.Test

/** The runtime's own UTF-8 decoding, against the JDK's decoder set to report errors. */
class Utf8Test {
    // Bytes after the end that would complete a sequence the end cuts short, as the next field of a message could.
    private val past = 3
    private val bytes = ByteArray(4 + past) { 0x80.toByte() }
    private val chars = CharArray(4)
    private val strict: CharsetDecoder = Charsets.UTF_8.newDecoder()
    private val strictChars = CharBuffer.allocate(4)
    private var cases = 0

    /** What the JDK's reporting decoder makes of bytes[0, length): the count of chars in [strictChars], or -1. */
    private fun strictly(length: Int): Int {
        val input = ByteBuffer.wrap(bytes, 0, length)
        strictChars.clear()
        strict.reset()
        if (strict.decode(input, strictChars, true).isError || strict.flush(strictChars).isError) return -1
        return strictChars.position()
    }

    private fun compare(length: Int) {
        cases++
        val expected = strictly(length)
        val count = decodeUtf8(bytes, length, chars)
        val same = count == expected && (0 until maxOf(count, 0)).all { chars[it] == strictChars.get(it) }
        if (!same) {
            val hex = bytes.take(length).joinToString(" ") { "%02x".format(it) }
            fail("$hex: the JDK's decoder gives $expected chars and decodeUtf8 gives $count, or other chars.")
        }
    }

    @Test
    fun everySequenceOfUpToThreeBytesDecodesAsTheStrictDecoderOfTheJdkDecodesIt() {
        // What follows the end is set again before each shorter sequence, so that it could complete one the end cuts
        // short: a decoder that reads past the end then accepts what the JDK's refuses. 0x80 completes every lead
        // byte but 0xe0 and 0xf0, which need a higher second byte, and 0xbf completes those.
        for (after in intArrayOf(0x80, 0xbf)) {
            bytes.fill(after.toByte())
            for (first in 0..0xff) {
                bytes[0] = first.toByte()
                bytes[1] = after.toByte()
                bytes[2] = after.toByte()
                compare(1)
                for (second in 0..0xff) {
                    bytes[1] = second.toByte()
                    bytes[2] = after.toByte()
                    compare(2)
                    for (third in 0..0xff) {
                        bytes[2] = third.toByte()
                        compare(3)
                    }
                }
            }
        }
        assertEquals(2 * (0x100 + 0x1_0000 + 0x100_0000), cases)
    }

    @Test
    fun fourByteFormsDecodeAsTheStrictDecoderOfTheJdkDecodesThem() {
        // Every lead byte that could start four bytes, every second byte, and the edges of a continuation byte.
        val edges = intArrayOf(0x00, 0x7f, 0x80, 0x8f, 0x90, 0xa0, 0xbf, 0xc0, 0xff)
        for (first in 0xf0..0xff) {
            for (second in 0..0xff) {
                for (third in edges) {
                    for (fourth in edges) {
                        bytes[0] = first.toByte()
                        bytes[1] = second.toByte()
                        bytes[2] = third.toByte()
                        bytes[3] = fourth.toByte()
                        compare(4)
                    }
                }
            }
        }
        assertEquals(16 * 256 * 81, cases)
    }

    @Test
    fun everyScalarValueDecodesToItself() {
        val units = CharArray(2)
        for (scalar in 0..0x10ffff) {
            if (scalar in 0xd800..0xdfff) continue
            val text = String(units, 0, Character.toChars(scalar, units, 0))
            val encoded = text.toByteArray()
            encoded.copyInto(bytes)
            bytes.fill(0x80.toByte(), encoded.size)
            val count = decodeUtf8(bytes, encoded.size, chars)
            if (count != text.length || String(chars, 0, count) != text) {
                fail("U+%04X decodes to $count chars.".format(scalar))
            }
        }
    }

    @Test
    fun aByteOfEightyOrMoreAnywhereIsNotAscii() {
        for (length in 0..33) {
            val text = ByteArray(length + 2) { 0x41 }
            // Bytes past the length are not the string's.
            text[length] = 0xff.toByte()
            text[length + 1] = 0x80.toByte()
            assertEquals("length $length", true, isAscii(text, length))
            for (index in 0 until length) {
                for (other in intArrayOf(0x80, 0xc3, 0xff)) {
                    text[index] = other.toByte()
                    assertEquals("length $length, byte $index", false, isAscii(text, length))
                }
                text[index] = 0x7f
                assertEquals("length $length, byte $index", true, isAscii(text, length))
                text[index] = 0x41
            }
        }
    }
}
