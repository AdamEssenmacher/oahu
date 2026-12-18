package com.example.seambench

import com.example.seambench.peered.Peered
import com.example.seambench.peered.PeeredHandler
import kotlinx.coroutines.delay
import kotlinx.coroutines.yield

/**
 * Times each case over both transports, from the native side, as a screen's own code calls its model.
 *
 * A sample is a batch of calls and its time. A call has returned when what it changed is in the native model: the Oahu
 * call delivers before it returns, and the peered handler has set the native model's members. For the list and the
 * document a sample also times one read of every character of what arrived. Both transports give a Java string, so
 * one read serves, where the Swift driver times two.
 *
 * Each case runs its transports in turn, in four blocks each, with a managed collection before every block and a few
 * samples that are not kept at its start, so that neither a warm device nor one transport's garbage counts against
 * the other. After the collection the processor is kept busy for a moment, so that the block starts on one at speed.
 *
 * The cases run twice, and the first pass's samples are named apart from the second's: .NET recompiles the code a run
 * uses most while the first pass runs, so the second is the one a summary reports. After the cases, [Memory] counts
 * what each case's calls allocate and what the collectors do, and [Split] times the parts of an Oahu call apart.
 */
object Driver {
    private class Transport(val name: String, val step: () -> Unit, val read: (() -> Long)? = null)

    /**
     * [batch] is the calls in one sample, and [samples] the samples of each transport, a multiple of the blocks.
     * [warmup] is the calls of each transport before its first block, and [preroll] the samples at the start of each
     * block that are not kept. Every transport makes an even number of calls in all, so that each stream ends on the
     * same one of its two values on both sides.
     */
    private class Case(
        val name: String, val batch: Int, val samples: Int, val warmup: Int, val preroll: Int, val transports: List<Transport>,
    )

    private const val BLOCKS = 4

    suspend fun run(model: SeamBenchViewModel, progress: (String) -> Unit) {
        val handler = checkNotNull(Peered.getHandler()) { "The app gave the driver no handler." }
        val peered = PeeredState()
        handler.attach(peered)
        val lines = StringBuilder("info,driver,kotlin\n")
        // Lets the launch finish before anything is timed.
        delay(2000)

        val cases = listOf(
            Case("noop", 100, 200, 20000, 10, listOf(
                Transport("oahu", { model.noop() }),
                Transport("peered", { handler.noop() }),
            )),
            Case("count", 100, 200, 20000, 10, listOf(
                Transport("oahu", { model.increment() }),
                Transport("peered", { handler.increment() }),
            )),
            Case("status", 100, 200, 20000, 10, listOf(
                Transport("oahu", { model.nextStatus() }),
                Transport("peered-properties", { handler.nextStatusByProperties() }),
                Transport("peered-call", { handler.nextStatusByCall() }),
            )),
            Case("rows", 1, 60, 20, 3, listOf(
                Transport("oahu", { model.nextRows() }) {
                    var total = 0L
                    for (row in model.rows) total += sum(row.key) + sum(row.text) + if (row.done) 1 else 0
                    total
                },
                Transport("peered", { handler.nextRows() }) {
                    var total = 0L
                    for (row in peered.rows.value) total += sum(row.key) + sum(row.text) + if (row.done) 1 else 0
                    total
                },
            )),
            Case("document", 1, 40, 10, 2, listOf(
                Transport("oahu", { model.nextDocument() }) { sum(model.document) },
                Transport("peered", { handler.nextDocument() }) { sum(peered.document.value) },
            )),
        )

        var failed = false
        passes@ for (pass in 0..1) {
            for (each in cases) {
                progress("Running ${each.name}")
                yield()
                measure(each, handler, lines, if (pass == 0) "first-" else "")
                val difference = difference(model, peered)
                if (difference != null) {
                    lines.append("fail,").append(each.name).append(',').append(difference).append('\n')
                    failed = true
                    break@passes
                }
                if (pass == 1) lines.append("check,").append(each.name).append(",both models hold the same values\n")
            }
        }
        // The memory count runs after every case's time is taken: it collects nothing by hand inside a block, and one
        // of its blocks leaves peers to the collectors.
        if (!failed) {
            Memory.run(model, handler, lines, progress)
            val difference = difference(model, peered)
            if (difference != null) {
                lines.append("fail,memory,").append(difference).append('\n')
                failed = true
            } else {
                lines.append("check,memory,both models hold the same values\n")
            }
        }
        // The split runs last, so that nothing it makes is there while the cases are measured. Its whole calls are
        // the Oahu model's alone, so the two models are not compared after it.
        if (!failed) Split.run(model, handler, lines, progress)
        progress("Done")
        handler.finished(lines.toString())
    }

    private fun measure(each: Case, handler: PeeredHandler, lines: StringBuilder, prefix: String) {
        var sink = 0L
        for (transport in each.transports) {
            repeat(each.warmup) { transport.step() }
            transport.read?.let { sink += it() }
        }
        val collections = IntArray(each.transports.size)
        val perBlock = each.samples / BLOCKS
        val delivered = LongArray(perBlock)
        val read = LongArray(perBlock)
        for (block in 0 until BLOCKS) {
            for ((index, transport) in each.transports.withIndex()) {
                handler.settle()
                Processor.spin()
                val readAll = transport.read
                val step = transport.step
                repeat(each.preroll * each.batch) { step() }
                val before = handler.collections()
                for (sample in 0 until perBlock) {
                    val start = System.nanoTime()
                    for (call in 0 until each.batch) step()
                    val arrived = System.nanoTime()
                    delivered[sample] = arrived - start
                    read[sample] = 0
                    if (readAll != null) {
                        sink += readAll()
                        read[sample] = System.nanoTime() - arrived
                    }
                }
                collections[index] += handler.collections() - before
                for (sample in 0 until perBlock) {
                    lines.append("sample,").append(each.name).append(',').append(prefix).append(transport.name).append(',').append(block).append(',')
                        .append(sample).append(',').append(each.batch).append(',').append(delivered[sample]).append(',')
                        .append(read[sample]).append(",0\n")
                }
            }
        }
        for ((index, transport) in each.transports.withIndex()) {
            lines.append("gc,").append(each.name).append(',').append(prefix).append(transport.name).append(',').append(collections[index]).append('\n')
        }
        // The reads' sum is used, so that no read is compiled away.
        lines.append("info,readSum.").append(prefix).append(each.name).append(',').append(sink).append('\n')
    }

    /** Every character of the text, read once. */
    private fun sum(text: String): Long {
        var total = 0L
        for (index in text.indices) total += text[index].code
        return total
    }

    /** What the two models hold differently, or null when they hold the same values. */
    private fun difference(model: SeamBenchViewModel, peered: PeeredState): String? {
        if (model.count != peered.count.value) return "count ${model.count} and ${peered.count.value}"
        val status = model.status
        if (status.title != peered.title.value || status.count != peered.statusCount.value ||
            status.busy != peered.busy.value || status.progress != peered.progress.value
        ) {
            return "status ${status.title} and ${peered.title.value}"
        }
        val rows = model.rows
        val others = peered.rows.value
        if (rows.size != others.size) return "${rows.size} rows and ${others.size}"
        for (index in rows.indices) {
            val row = rows[index]
            val other = others[index]
            if (row.key != other.key || row.text != other.text || row.done != other.done) return "row ${row.key} and ${other.key}"
        }
        if (model.document != peered.document.value) return "documents of ${model.document.length} and ${peered.document.value.length} characters"
        return null
    }
}
