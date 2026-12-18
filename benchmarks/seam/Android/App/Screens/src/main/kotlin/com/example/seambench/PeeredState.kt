package com.example.seambench

import androidx.compose.runtime.mutableStateOf
import com.example.seambench.peered.PeeredModel
import com.example.seambench.peered.PeeredRow

/**
 * What a screen would observe on the peered side: the counterpart of the generated Oahu model, in the same Compose
 * snapshot state, which each member that C# calls stores into.
 */
class PeeredState : PeeredModel {
    val count = mutableStateOf(0)
    val title = mutableStateOf("")
    val statusCount = mutableStateOf(0)
    val busy = mutableStateOf(false)
    val progress = mutableStateOf(0.0)
    val rows = mutableStateOf<List<PeeredRow>>(emptyList())
    val document = mutableStateOf("")
    val blob = mutableStateOf(ByteArray(0))

    override fun setCount(value: Int) {
        count.value = value
    }

    override fun setTitle(value: String) {
        title.value = value
    }

    override fun setStatusCount(value: Int) {
        statusCount.value = value
    }

    override fun setBusy(value: Boolean) {
        busy.value = value
    }

    override fun setProgress(value: Double) {
        progress.value = value
    }

    override fun setStatus(title: String, count: Int, busy: Boolean, progress: Double) {
        this.title.value = title
        statusCount.value = count
        this.busy.value = busy
        this.progress.value = progress
    }

    override fun setRows(rows: Array<PeeredRow>) {
        this.rows.value = rows.asList()
    }

    override fun setDocument(value: String) {
        document.value = value
    }

    override fun setBlob(value: ByteArray) {
        blob.value = value
    }
}
