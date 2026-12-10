package com.adamessenmacher.oahu.runtime

import com.google.gson.JsonParser
import java.nio.ByteBuffer
import java.util.concurrent.FutureTask
import java.util.concurrent.TimeUnit
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

private typealias FourLists<T> = List<List<List<List<T>>>>

class RecursiveReaderTest {
    private class Node(val number: Int, val children: FourLists<FourLists<Node>>)

    private inline fun <T> OahuReader.readFourLists(read: (OahuReader) -> T): FourLists<T> =
        readList { it.readList { it.readList { it.readList(read) } } }

    private val readNode = DeepRecursiveFunction<OahuReader, Node> { reader ->
        reader.nested {
            Node(reader.readInt(), reader.readFourLists { it.readFourLists { child -> callRecursive(child) } })
        }
    }

    // The last record has an empty outer list. Each earlier record has one child.
    private fun chain(levels: Int): ByteArray = OahuWriter.encode { writer ->
        for (number in 1..levels) {
            writer.writeInt(number)
            if (number == levels) writer.writeCount(0) else repeat(8) { writer.writeCount(1) }
        }
    }

    private fun <T> FourLists<T>.onlyItem(): T = single().single().single().single()

    private fun <T> onSmallStack(stackKiB: Long, operation: () -> T): T {
        val task = FutureTask { operation() }
        Thread(null, task, "Kotlin codec conformance", stackKiB * 1024).apply {
            isDaemon = true
            start()
        }
        try {
            return task.get(10, TimeUnit.SECONDS)
        } finally {
            task.cancel(true)
        }
    }

    // The reader inlines these callbacks, so even plain recursion here takes one frame per record
    // and fits on any thread. This test checks that callRecursive works inside the callbacks.
    // The VectorCodec test below is the one that checks the stack budget.
    @Test
    fun readsTheWholeValueAtTheRecordNestingLimit() {
        val reader = OahuReader(ByteBuffer.wrap(chain(64)))
        var node = readNode(reader)
        reader.expectEnd()
        for (number in 1 until 64) {
            assertEquals(number, node.number)
            node = node.children.onlyItem().onlyItem()
        }
        assertEquals(64, node.number)
        assertTrue(node.children.isEmpty())
    }

    @Test
    fun vectorCodecRoundTripsTheWholeValueAtTheRecordNestingLimit() {
        val childrenType = "list<".repeat(8) + "Node" + ">".repeat(8)
        val types = JsonParser.parseString(
            """[{"name": "Node", "record": [
                {"name": "number", "type": "int"},
                {"name": "children", "type": "$childrenType"}
            ]}]"""
        ).asJsonArray
        val codec = VectorCodec(types)
        val message = chain(64)
        // A plain-recursion VectorCodec can read this value on a requested 512 KiB stack on JDK 21.
        // On 256 KiB it overflows while reading and while writing, so keep the stack this small.
        var node = onSmallStack(stackKiB = 256) {
            val reader = OahuReader(ByteBuffer.wrap(message))
            val root = codec.read(reader, "Node")
            reader.expectEnd()
            assertArrayEquals(message, OahuWriter.encode { codec.write(it, "Node", root) })
            root.asJsonObject
        }
        for (number in 1 until 64) {
            assertEquals(number, node["number"].asInt)
            var child = node["children"]
            repeat(8) { child = child.asJsonArray.single() }
            node = child.asJsonObject
        }
        assertEquals(64, node["number"].asInt)
        assertTrue(node["children"].asJsonArray.isEmpty)
    }

    @Test
    fun rejectsTheNextRecordBeforeReadingItsFields() {
        val message = chain(65)
        val reader = OahuReader(ByteBuffer.wrap(message))
        val failure = assertThrows(OahuFormatException::class.java) { readNode(reader) }
        val lastRecordSize = OahuWriter.encode { it.writeInt(65); it.writeCount(0) }.size
        assertEquals("too-deep", failure.reason)
        assertEquals(message.size - lastRecordSize, failure.offset)
        assertEquals(lastRecordSize, reader.remaining)
    }
}
