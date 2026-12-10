package com.adamessenmacher.oahu.runtime

import java.nio.ByteBuffer
import java.util.concurrent.FutureTask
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

    @Test
    fun readsTheWholeValueAtBothNestingLimits() {
        val message = chain(64)
        val read = FutureTask {
            val reader = OahuReader(ByteBuffer.wrap(message))
            readNode(reader).also { reader.expectEnd() }
        }
        Thread(null, read, "Kotlin decoder conformance", 512L * 1024).start()
        var node = read.get()
        for (number in 1 until 64) {
            assertEquals(number, node.number)
            node = node.children.onlyItem().onlyItem()
        }
        assertEquals(64, node.number)
        assertTrue(node.children.isEmpty())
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
