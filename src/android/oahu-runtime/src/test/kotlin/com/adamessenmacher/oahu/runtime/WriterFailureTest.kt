package com.adamessenmacher.oahu.runtime

import java.nio.ByteBuffer
import java.util.LinkedList
import org.junit.Assert.assertEquals
import org.junit.Assert.assertSame
import org.junit.Assert.assertThrows
import org.junit.Test

class WriterFailureTest {
    private enum class Accessor { SIZE, ITERATOR, NEXT, KEY }

    @Test
    fun batchStopsAtAnAccessorEvenIfItCatchesTheRefusedWrite() {
        val insert = ListOp.Insert(0, "key")
        for (accessor in Accessor.entries) {
            var attempts = 0
            assertThrows(accessor.name, IllegalStateException::class.java) {
                OahuWriter.encode { writer ->
                    fun access(current: Accessor) {
                        if (current == accessor) {
                            attempts++
                            assertThrows(IllegalStateException::class.java) { writer.writeBool(true) }
                        }
                    }

                    val ops = object : AbstractList<ListOp<String>>() {
                        override val size: Int
                            get() {
                                access(Accessor.SIZE)
                                return 1
                            }
                        override fun get(index: Int): ListOp<String> = insert
                        override fun iterator(): Iterator<ListOp<String>> {
                            access(Accessor.ITERATOR)
                            val items = listOf(insert).iterator()
                            return object : Iterator<ListOp<String>> by items {
                                override fun next(): ListOp<String> {
                                    access(Accessor.NEXT)
                                    return items.next()
                                }
                            }
                        }
                    }
                    val keyOf: (String) -> String = { key ->
                        access(Accessor.KEY)
                        key
                    }
                    writer.writeBatch(ops, keyOf) { _, _ ->
                        throw AssertionError("The row codec ran after a write from $accessor")
                    }
                    throw AssertionError("The batch accepted a write from $accessor")
                }
            }
            assertEquals(accessor.name, 1, attempts)
        }
    }

    @Test
    fun catchingAnInvalidIndexCannotCompleteAPartiallyWrittenBatch() {
        val failure = assertThrows(OahuEncodingException::class.java) {
            OahuWriter.encode { writer ->
                assertThrows(OahuEncodingException::class.java) {
                    writer.writeBatch(listOf(ListOp.Insert(-1, "row")), { it }, OahuWriter::writeString)
                }
            }
        }
        assertEquals("negative-count", failure.reason)
    }

    @Test
    fun catchingAPrimitiveRefusalAlsoInvalidatesTheMessage() {
        val failure = assertThrows(OahuEncodingException::class.java) {
            OahuWriter.encode { writer ->
                writer.writeBool(true)
                assertThrows(OahuEncodingException::class.java) { writer.writeCount(-1) }
            }
        }
        assertEquals("negative-count", failure.reason)
    }

    @Test
    fun catchingAnItemCodecExceptionCannotCompleteTheList() {
        val original = IllegalStateException("item failed")
        val failure = assertThrows(IllegalStateException::class.java) {
            OahuWriter.encode { writer ->
                assertSame(original, assertThrows(IllegalStateException::class.java) {
                    writer.writeList(listOf("item")) { w, value ->
                        w.writeString(value)
                        throw original
                    }
                })
            }
        }
        assertSame(original, failure)
    }

    @Test
    fun anEarlyReturnFromACompositeCodecCannotPublishAnIncompleteValue() {
        fun nullable(writer: OahuWriter) {
            writer.writeNullable(1) { _, _ -> return }
        }
        fun list(writer: OahuWriter) {
            writer.writeList(listOf(1, 2)) { _, _ -> return }
        }
        fun batch(writer: OahuWriter) {
            writer.writeBatch(listOf(ListOp.Insert(0, "row")), { it }) { _, _ -> return }
        }
        fun record(writer: OahuWriter) {
            writer.nested { return }
        }
        for (write in listOf(::nullable, ::list, ::batch, ::record)) {
            val failure = assertThrows(write.name, IllegalStateException::class.java) { OahuWriter.encode(write) }
            assertEquals(write.name, "A codec left a composite value unfinished.", failure.message)
        }
    }

    // Indexed lookup walks a LinkedList. Its iterator traverses each node just once.
    private class SequentialList<T>(items: List<T>) : LinkedList<T>(items) {
        override fun get(index: Int): T = throw AssertionError("Indexed lookup at $index")
    }

    @Test
    fun sequentialListsAndBatchesRoundTripInOrder() {
        val items = SequentialList(listOf(5, 1, 4))
        val ops = SequentialList(listOf(ListOp.Insert(0, "a"), ListOp.Replace(0, "b"), ListOp.Clear))
        val bytes = OahuWriter.encode {
            it.writeList(items, OahuWriter::writeInt)
            it.writeBatch(ops, { key -> key }, OahuWriter::writeString)
        }
        val reader = OahuReader(ByteBuffer.wrap(bytes))
        assertEquals(items, reader.readList(OahuReader::readInt))
        assertEquals(ops, reader.readBatch(OahuReader::readString))
        reader.expectEnd()
    }
}
