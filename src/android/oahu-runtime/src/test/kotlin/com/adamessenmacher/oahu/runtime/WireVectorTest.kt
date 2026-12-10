package com.adamessenmacher.oahu.runtime

import com.google.gson.JsonObject
import com.google.gson.JsonParser
import java.nio.ByteBuffer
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
        private val file = checkNotNull(WireVectorTest::class.java.getResourceAsStream("/vectors.json"))
            .bufferedReader().use { JsonParser.parseReader(it).asJsonObject }
        private val codec = VectorCodec(file["types"].asJsonArray)

        @JvmStatic
        @Parameterized.Parameters(name = "{0}")
        fun cases(): List<Array<Any>> = file["vectors"].asJsonArray
            .map { it.asJsonObject }
            .filterNot { it["type"].asString.startsWith("batch<") }
            .map { arrayOf(it["name"].asString, it) }
            .also { check(it.isNotEmpty()) }
    }

    @Test
    fun matchesWireFormat() {
        val type = vector["type"].asString
        fun decode() = OahuReader(ByteBuffer.wrap(vector["hex"].asString.hexToByteArray())).let { reader ->
            val result = codec.read(reader, type)
            reader.expectEnd()
            result
        }

        fun encode() = OahuWriter.encode { codec.write(it, type, vector["value"]) }

        when (val kind = vector["kind"].asString) {
            "round-trip", "decode-only", "encode-only" -> {
                val expected = if (kind == "encode-only") vector["reads"] else vector["value"]
                assertEquals(name, expected, decode())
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
