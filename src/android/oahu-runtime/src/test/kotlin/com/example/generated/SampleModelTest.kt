@file:OptIn(OahuGeneratedApi::class)

package com.example.generated

import com.adamessenmacher.oahu.abi.OahuPort
import com.adamessenmacher.oahu.runtime.ListOp
import com.adamessenmacher.oahu.runtime.OahuConnection
import com.adamessenmacher.oahu.runtime.OahuGeneratedApi
import com.adamessenmacher.oahu.runtime.OahuPreviewPort
import com.adamessenmacher.oahu.runtime.OahuReader
import com.adamessenmacher.oahu.runtime.OahuWriter
import com.adamessenmacher.oahu.runtime.subscribeKeyedList
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
import org.junit.Assert.assertThrows
import org.junit.Test

/** Drives a model from another package over the preview port, as a generated typed preview does. */
class SampleModelTest {
    @Test
    fun aModelOutsideTheRuntimeUsesStateEditableEventsKeyedListAndMethods() {
        val port = OahuPreviewPort()
        var count = 1
        port.setState(0) { it.writeInt(count) }
        port.setState(1) { it.writeString("Draft") }
        port.onEdit(0, 1, OahuReader::readString, OahuWriter::writeString) { it.trim() }
        port.setList(3, listOf(Task("a", "First")), { it.key }, TaskCodec::read, TaskCodec::write)
        port.onMethod(1) { reader ->
            val prefix = reader.readString()
            return@onMethod {
                count++
                port.setState(0) { it.writeInt(count) }
                port.setState(1) { it.writeString(prefix + "Draft") }
                port.publish(2) { it.writeString("Renamed") }
            }
        }

        val model = SampleModel(port)
        assertEquals(1, model.count)
        assertEquals("Draft", model.title)
        assertEquals(listOf("a"), model.tasks.map { it.key })

        model.title = "  Revised  "
        assertEquals("Revised", model.title)

        model.rename("New ")
        assertEquals(2, model.count)
        assertEquals("New Draft", model.title)
        assertEquals("Renamed", runBlocking { model.saved.first() })
        // The preview port answers an awaited call at once, so it returns without a main dispatcher.
        runBlocking { model.awaitRename("Next ") }
        assertEquals(3, model.count)
        assertEquals("Next Draft", model.title)

        port.setList(3, listOf(Task("a", "First"), Task("b", "Second")), { it.key }, TaskCodec::read, TaskCodec::write)
        assertEquals(listOf("First", "Second"), model.tasks.map { it.title })
        port.updateList(3, listOf(ListOp.Replace(1, Task("b", "Third"))))
        assertEquals(listOf("First", "Third"), model.tasks.map { it.title })

        model._close()
        assertEquals(0, port.liveSubscriptions)
        assertNull(port.reportedFault)
        assertEquals(listOf(0, 1, 1), port.calls.map { it.member })
    }

    @Test
    fun aKeyedListBatchReachesTheModelAsListOperations() {
        val port = OahuPreviewPort()
        port.setList(3, listOf(Task("a", "First")), { it.key }, TaskCodec::read, TaskCodec::write)
        val batches = mutableListOf<List<ListOp<Task>>>()
        OahuConnection(port).use { connection ->
            connection.subscribeKeyedList(3, { it.key }, TaskCodec::read) { operations, _ -> batches += operations }
        }
        val replay = batches.single()
        assertEquals(ListOp.Clear, replay[0])
        assertEquals("a", (replay[1] as ListOp.Insert<Task>).item.key)
    }

    @Test
    fun aModelWhoseEventFailsToOpenLeavesNoStreamAttached() {
        val preview = OahuPreviewPort()
        preview.setState(0) { it.writeInt(1) }
        preview.setState(1) { it.writeString("Draft") }
        val failure = IllegalStateException("Event subscribe failed")
        // Both states replay, then the event's subscribe throws. The model adds no cleanup of its own.
        val port = object : OahuPort by preview {
            override fun subscribe(stream: Int) {
                if (stream == 2) throw failure
                preview.subscribe(stream)
            }
        }

        assertSame(failure, assertThrows(IllegalStateException::class.java) { SampleModel(port) })

        assertEquals(0, preview.liveSubscriptions)
        assertNull(preview.reportedFault)
    }
}
