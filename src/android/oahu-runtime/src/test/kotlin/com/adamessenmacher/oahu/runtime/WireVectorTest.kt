package com.adamessenmacher.oahu.runtime

import com.google.gson.JsonElement
import com.google.gson.JsonObject
import com.google.gson.JsonParser
import java.nio.ByteBuffer
import java.time.Instant
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Test
import org.junit.runner.RunWith
import org.junit.runners.Parameterized

/** One test per supported vector in the same file the C# codecs use. */
@RunWith(Parameterized::class)
class WireVectorTest(private val name: String, private val vector: JsonObject) {
    companion object {
        private val supported = setOf(
            "varuint", "count", "bool", "int", "long", "double", "string", "instant", "duration", "color", "unit",
        )

        @JvmStatic
        @Parameterized.Parameters(name = "{0}")
        fun cases(): List<Array<Any>> {
            val stream = checkNotNull(WireVectorTest::class.java.getResourceAsStream("/vectors.json"))
            val file = stream.bufferedReader().use { JsonParser.parseReader(it).asJsonObject }
            val vectors = file["vectors"].asJsonArray.map { it.asJsonObject }
                .filter { it["type"].asString in supported }
            check(vectors.map { it["type"].asString }.toSet() == supported) {
                "Missing wire vectors for a supported type."
            }
            return vectors.map { arrayOf(it["name"].asString, it) }
        }
    }

    @Test
    fun matchesWireFormat() {
        when (val type = vector["type"].asString) {
            "varuint" -> verify(OahuReader::readVarUInt, OahuWriter::writeVarUInt) { it.asString.toULong() }
            "count" -> verify(OahuReader::readCount, OahuWriter::writeCount) { it.asInt }
            "bool" -> verify(OahuReader::readBool, OahuWriter::writeBool) { it.asBoolean }
            "int" -> verify(OahuReader::readInt, OahuWriter::writeInt) { it.asInt }
            "long" -> verify(OahuReader::readLong, OahuWriter::writeLong) { it.asString.toLong() }
            // Compare the raw bits, including signed zero and the payload of a NaN.
            "double" -> verify(
                { it.readDouble().toRawBits() },
                { writer, bits -> writer.writeDouble(Double.fromBits(bits)) },
            ) { it.asString.hexToLong() }
            "string" -> verify(OahuReader::readString, OahuWriter::writeString) { text ->
                if (text.isJsonArray) text.asJsonArray.map { it.asInt.toChar() }.joinToString("")
                else text.asString
            }
            "instant" -> verify(OahuReader::readInstant, OahuWriter::writeInstant) {
                Instant.ofEpochMilli(it.asString.toLong())
            }
            "duration" -> verify(OahuReader::readDurationTicks, OahuWriter::writeDurationTicks) {
                it.asString.toLong()
            }
            "color" -> verify(OahuReader::readColor, OahuWriter::writeColor) {
                with(it.asJsonObject) {
                    OahuColor(get("red").asInt, get("green").asInt, get("blue").asInt, get("alpha").asInt)
                }
            }
            // Unit has no fields. A nonempty message still fails expectEnd().
            "unit" -> verify({ Unit }, { _, _ -> }) { check(it.isJsonNull) }
            else -> error("No codec for $type")
        }
    }

    private fun <T> verify(read: (OahuReader) -> T, write: (OahuWriter, T) -> Unit, value: (JsonElement) -> T) {
        fun decode(): T {
            val reader = OahuReader(ByteBuffer.wrap(vector["hex"].asString.hexToByteArray()))
            val result = read(reader)
            reader.expectEnd()
            return result
        }

        fun encode(): ByteArray = OahuWriter.encode { write(it, value(vector["value"])) }

        when (val kind = vector["kind"].asString) {
            "round-trip", "decode-only", "encode-only" -> {
                val expected = if (kind == "encode-only") vector["reads"] else vector["value"]
                assertEquals(name, value(expected), decode())
                if (kind == "decode-only" && !vector.has("writes")) return
                val bytes = if (kind == "decode-only") vector["writes"] else vector["hex"]
                assertArrayEquals(name, bytes.asString.hexToByteArray(), encode())
            }
            "reject" -> {
                val failure = assertThrows(OahuFormatException::class.java) { decode() }
                assertEquals(name, vector["reason"].asString, failure.reason)
            }
            "refuse" -> {
                val failure = assertThrows(OahuEncodingException::class.java) { encode() }
                assertEquals(name, vector["reason"].asString, failure.reason)
            }
            else -> error("Unknown vector kind $kind")
        }
    }
}
