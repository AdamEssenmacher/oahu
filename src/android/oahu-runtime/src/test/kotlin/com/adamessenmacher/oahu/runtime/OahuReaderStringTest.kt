package com.adamessenmacher.oahu.runtime

import java.nio.ByteBuffer
import java.nio.charset.CharacterCodingException
import java.util.Random
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Assert.fail
import org.junit.Test

/** `readString` on text of every shape, in a heap buffer and in a read-only window of a direct one. */
class OahuReaderStringTest {
    private fun bytes(vararg values: Int) = ByteArray(values.size) { values[it].toByte() }

    /** What the JDK's reporting decoder makes of the bytes, or null where it reports an error. */
    private fun strictly(text: ByteArray): String? = try {
        Charsets.UTF_8.newDecoder().decode(ByteBuffer.wrap(text)).toString()
    } catch (_: CharacterCodingException) {
        null
    }

    // A bool, the string, then a field of continuation bytes, which a sequence cut short by the string's end must not
    // borrow. The string's count starts at offset 1.
    private val next = bytes(0x80, 0xbf, 0x80)

    private fun message(text: ByteArray): ByteArray =
        byteArrayOf(1) + OahuWriter.encode { it.writeCount(text.size) } + text + next

    private fun readers(message: ByteArray): List<OahuReader> {
        val direct = ByteBuffer.allocateDirect(message.size + 2)
            .put(99).put(message).put(99).position(1).limit(message.size + 1).asReadOnlyBuffer()
        return listOf(OahuReader(ByteBuffer.wrap(message)), OahuReader(direct))
    }

    /** The reader gives the expected string, or for null refuses the text at the string's start and stays there. */
    private fun check(text: ByteArray, expected: String? = strictly(text)) {
        val message = message(text)
        val name = hex(text)
        for (reader in readers(message)) {
            assertEquals(true, reader.readBool())
            if (expected != null) {
                val value = reader.readString()
                if (value != expected) fail("$name reads as another string than expected.")
                assertEquals(name, next.size, reader.remaining)
            } else {
                val failure = assertThrows(name, OahuFormatException::class.java) { reader.readString() }
                assertEquals(name, "string-utf8", failure.reason)
                assertEquals(name, 1, failure.offset)
                assertEquals(name, message.size - 1, reader.remaining)
            }
        }
    }

    private fun hex(text: ByteArray) =
        if (text.size > 48) "${text.size} bytes" else text.joinToString(" ") { "%02x".format(it) }

    private val illFormed = listOf(
        // A continuation byte with nothing to continue, and bytes that start nothing.
        bytes(0x80), bytes(0xbf), bytes(0xf8, 0x88, 0x80, 0x80, 0x80), bytes(0xfe), bytes(0xff),
        // Overlong forms of U+0000, U+007F, U+07FF and U+FFFF.
        bytes(0xc0, 0x80), bytes(0xc1, 0xbf), bytes(0xe0, 0x80, 0x80), bytes(0xe0, 0x9f, 0xbf),
        bytes(0xf0, 0x80, 0x80, 0x80), bytes(0xf0, 0x8f, 0xbf, 0xbf),
        // The surrogates U+D800 and U+DFFF, and a pair of them for U+1F34D.
        bytes(0xed, 0xa0, 0x80), bytes(0xed, 0xbf, 0xbf), bytes(0xed, 0xa0, 0xbc, 0xed, 0xbd, 0x8d),
        // U+110000 and beyond.
        bytes(0xf4, 0x90, 0x80, 0x80), bytes(0xf5, 0x80, 0x80, 0x80), bytes(0xf7, 0xbf, 0xbf, 0xbf),
        // Sequences the end of the string cuts short.
        bytes(0xc3), bytes(0xe2), bytes(0xe2, 0x82), bytes(0xf0), bytes(0xf0, 0x9f), bytes(0xf0, 0x9f, 0x8d),
        // A lead byte followed by something other than a continuation byte.
        bytes(0xc3, 0x41), bytes(0xc3, 0xc3, 0xa9), bytes(0xe2, 0x41, 0xac), bytes(0xe2, 0x82, 0x41),
        bytes(0xf0, 0x41, 0x8d, 0x8d), bytes(0xf0, 0x9f, 0x41, 0x8d), bytes(0xf0, 0x9f, 0x8d, 0x41),
    )

    private val wellFormed = listOf(
        "\u0000", "\u007f", "\u0080", "é", "\u07ff", "\u0800", "€", "\ud7ff", "\ue000", "\ufeff", "\ufffd", "\uffff",
        "\ud800\udc00", "🍍", "\udbff\udfff",
    )

    // Before and after the text, to put it at each place in a run of eight bytes and at the end of the string.
    private val leads = 0..17
    private val tails = listOf(0, 1, 7, 8, 9)

    private fun ascii(count: Int) = ByteArray(count) { ('a'.code + it % 26).toByte() }

    @Test
    fun illFormedTextIsRefusedAtTheStartOfTheStringWhereverItSits() {
        for (text in illFormed) {
            assertEquals(hex(text), null, strictly(text))
            // ASCII completes nothing, so the text is ill-formed with any ASCII around it.
            for (lead in leads) {
                for (tail in tails) check(ascii(lead) + text + ascii(tail), expected = null)
            }
        }
    }

    @Test
    fun wellFormedTextReadsWhereverItSits() {
        for (text in wellFormed) {
            for (lead in leads) {
                for (tail in tails) {
                    val whole = String(ascii(lead), Charsets.US_ASCII) + text + String(ascii(tail), Charsets.US_ASCII)
                    check(whole.toByteArray(), expected = whole)
                }
            }
        }
    }

    @Test
    fun everySequenceOfOneOrTwoBytesReadsAsTheStrictDecoderOfTheJdkReadsIt() {
        for (first in 0..0xff) {
            check(bytes(first))
            for (second in 0..0xff) check(bytes(first, second))
        }
    }

    @Test
    fun randomBytesReadAsTheStrictDecoderOfTheJdkReadsThem() {
        val random = Random(20261218)
        // Mostly ASCII and well-formed sequences, so that many strings are accepted and many fail late.
        val pieces = wellFormed.map { it.toByteArray() } + illFormed + List(40) { ascii(1 + it % 11) }
        var accepted = 0
        repeat(20_000) {
            var text = ByteArray(0)
            repeat(random.nextInt(12)) {
                text += if (random.nextInt(40) == 0) bytes(random.nextInt(256)) else pieces[random.nextInt(pieces.size)]
            }
            val expected = strictly(text)
            if (expected != null) accepted++
            check(text, expected)
        }
        // Both outcomes are well represented.
        assertEquals(true, accepted in 2_000..18_000)
    }

    @Test
    fun stringsReadInTurnFromOneReaderDoNotSeeEachOther() {
        // Longer and shorter than what the reader kept from the string before, ASCII and not, and empty.
        val texts = listOf(
            "ab", "né", "x".repeat(300), "", "🍍".repeat(90), "short", "東京", "y".repeat(64), "é".repeat(65), "z",
            "€".repeat(700), "ASCII after a long one", "\u0000", "a€",
        )
        // Then a string of three bytes that ends inside a sequence, and one more field.
        val message = OahuWriter.encode { writer -> texts.forEach(writer::writeString) } +
            bytes(3, 0x41, 0xe2, 0x82) + bytes(1, 0x42)
        for (reader in readers(message)) {
            for (text in texts) assertEquals(text, reader.readString())
            // The string before left the sequence's last byte just past this string's end in what the reader keeps.
            val before = reader.remaining
            val failure = assertThrows(OahuFormatException::class.java) { reader.readString() }
            assertEquals("string-utf8", failure.reason)
            assertEquals(message.size - before, failure.offset)
            assertEquals(before, reader.remaining)
        }
    }

    @Test
    fun aLongStringReadsWholeOrIsRefusedForOneByte() {
        val length = 200_003
        val plain = ascii(length)
        val mixed = "Größe 東京 🍍 naïve, ".repeat(length / 30).toByteArray()
        for (text in listOf(plain, mixed)) {
            check(text, expected = String(text))
            for (index in listOf(0, 7, 8, text.size / 2, text.size - 9, text.size - 8, text.size - 1)) {
                val broken = text.copyOf()
                broken[index] = 0xff.toByte()
                check(broken, expected = null)
            }
            // An end that cuts the last sequence short.
            check(text + bytes(0xe2, 0x82), expected = null)
        }
    }
}
