// Written as generated code is, in an app's own package, with a plain holder in place of Compose snapshot state.
// The generatedApiOptInCheck task compiles this file against the runtime JAR, with and without the opt-in below.
@file:OptIn(OahuGeneratedApi::class)

package com.example.generated

import com.adamessenmacher.oahu.abi.OahuPort
import com.adamessenmacher.oahu.runtime.OahuConnection
import com.adamessenmacher.oahu.runtime.OahuGeneratedApi
import com.adamessenmacher.oahu.runtime.OahuReader
import com.adamessenmacher.oahu.runtime.OahuWriter
import com.adamessenmacher.oahu.runtime.subscribeEvents
import com.adamessenmacher.oahu.runtime.subscribeKeyedList
import kotlinx.coroutines.flow.Flow

// record Task {Key: string, Title: string}
public class Task(@JvmField public val key: String, @JvmField public val title: String)

internal object TaskCodec {
    fun read(reader: OahuReader): Task = reader.nested { Task(reader.readString(), reader.readString()) }

    fun write(writer: OahuWriter, value: Task) = writer.nested {
        writer.writeString(value.key)
        writer.writeString(value.title)
    }
}

/** Stands in for `MutableState`: the value a composable would read. */
internal class Cell<T>(var value: T)

// state Count: int (0) · editable Title: string (1, edit member 0) · event Saved: string (2) · keyed list Tasks (3)
// method Rename(prefix: string) (member 1), also awaited
// Every stream opens in the constructor. If one fails to open, the connection closes and detaches the streams
// already open before the exception leaves, so the model needs no cleanup of its own.
public class SampleModel(port: OahuPort) {
    private val _connection = OahuConnection(port)
    private val _count: Cell<Int> = _state(0, OahuReader::readInt)
    private val _title: Cell<String> = _state(1, OahuReader::readString)
    private val _proposeTitle: (String) -> Unit = _connection.bindEdit(1, 0, OahuWriter::writeString)
    public val saved: Flow<String> = _connection.subscribeEvents(2, OahuReader::readString)
    private val _tasks: Cell<List<Task>> = run {
        var cell: Cell<List<Task>>? = null
        val flow = _connection.subscribeKeyedList(3, { it.key }, TaskCodec::read) { _, rows -> cell?.value = rows }
        Cell(flow.value).also { cell = it }
    }

    public val count: Int get() = _count.value
    public var title: String
        get() = _title.value
        set(value) = _proposeTitle(value)
    public val tasks: List<Task> get() = _tasks.value

    public fun rename(prefix: String) {
        _connection.call(1) { it.writeString(prefix) }
    }

    public suspend fun awaitRename(prefix: String) {
        _connection.callAwaited(1) { it.writeString(prefix) }
    }

    public fun _close() {
        _connection.close()
    }

    // The replay arrives during subscribe and creates the holder. Later messages set its value.
    private fun <T> _state(stream: Int, read: (OahuReader) -> T): Cell<T> {
        var cell: Cell<T>? = null
        _connection.openSubscription(
            stream,
            read,
            { value -> value.also { if (cell == null) cell = Cell(it) } },
            requiresReplay = true,
        ) { value, _ -> checkNotNull(cell).value = value }
        return checkNotNull(cell)
    }
}
