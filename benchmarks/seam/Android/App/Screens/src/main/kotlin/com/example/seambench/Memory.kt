package com.example.seambench

import android.os.Debug
import com.example.seambench.peered.PeeredHandler
import kotlinx.coroutines.yield

/**
 * Counts what each case's calls cost in memory, where the cases time them.
 *
 * A block is one transport's calls of one case, made one after another with nothing collected by hand between them,
 * as an app makes them. Both sides are collected before a block, so that it starts from the same state as the others,
 * and again after it, which is timed: it is what the block left the collectors to do. Around the calls the block
 * reads, and gives as one line each:
 *
 * - the time of all its calls, which unlike a sample's includes every collection the calls set off;
 * - from C#, the bytes allocated, the collections and the time they paused the app, and the JNI global references
 *   held before, after and at their highest;
 * - from ART, the bytes allocated, the collections and their time, and those that blocked a thread;
 * - the Java heap and the native heap in use before, after and at their highest, and the process's proportional
 *   set size before and after.
 *
 * The highest figures are read every few calls and not at each, so a peak between two reads is missed. Nothing read
 * inside a block allocates.
 *
 * The list has a third block, `peered-kept`: the peered handler making a peer for each row and disposing none, as code
 * that leaves its peers to the collectors does. The cases' own peered handler disposes each as soon as the model has
 * the rows. Android gives an app 51,200 global references, and .NET collects everything when nine tenths of them are
 * in use, so the block is long enough to get there.
 */
internal object Memory {
    /** [after] runs once the block's figures are read, an even number of calls that are no part of them. */
    private class Block(val name: String, val after: (() -> Unit)? = null, val step: () -> Unit)

    /** [calls] is each block's calls, an even number, and [stride] the calls between two reads of the highest figures. */
    private class Case(val name: String, val calls: Int, val stride: Int, val blocks: List<Block>)

    private val runtime = Runtime.getRuntime()

    suspend fun run(model: SeamBenchViewModel, handler: PeeredHandler, lines: StringBuilder, progress: (String) -> Unit) {
        val cases = listOf(
            Case("noop", 20000, 1000, listOf(
                Block("oahu") { model.noop() },
                Block("peered") { handler.noop() },
            )),
            Case("count", 20000, 1000, listOf(
                Block("oahu") { model.increment() },
                Block("peered") { handler.increment() },
            )),
            Case("status", 20000, 1000, listOf(
                Block("oahu") { model.nextStatus() },
                Block("peered-properties") { handler.nextStatusByProperties() },
                Block("peered-call") { handler.nextStatusByCall() },
            )),
            Case("rows", 200, 1, listOf(
                Block("oahu") { model.nextRows() },
                Block("peered") { handler.nextRows() },
                // The model holds the last rows it was given, and so their peers live on. Two calls that dispose
                // their peers put rows in their place, so that no peer is left for what runs next.
                Block("peered-kept", after = { repeat(2) { handler.nextRows() } }) { handler.nextRowsKept() },
            )),
            Case("document", 100, 1, listOf(
                Block("oahu") { model.nextDocument() },
                Block("peered") { handler.nextDocument() },
            )),
        )
        for (each in cases) {
            progress("Counting ${each.name}")
            yield()
            for (block in each.blocks) measure(each, block, handler, lines)
        }
    }

    private fun measure(each: Case, block: Block, handler: PeeredHandler, lines: StringBuilder) {
        settle(handler)
        spin()
        val step = block.step
        val calls = each.calls
        val stride = each.stride
        val pssBefore = Debug.getPss()
        val javaBefore = javaHeap()
        val nativeBefore = Debug.getNativeHeapAllocatedSize()
        var javaPeak = javaBefore
        var nativePeak = nativeBefore
        val collections = stat("art.gc.gc-count")
        val collecting = stat("art.gc.gc-time")
        val blocking = stat("art.gc.blocking-gc-count")
        val blocked = stat("art.gc.blocking-gc-time")
        handler.memoryStart()
        // Read last, so that what the reads above allocate is not counted.
        val allocated = stat("art.gc.bytes-allocated")
        val start = System.nanoTime()
        var call = 0
        while (call < calls) {
            step()
            call++
            if (call % stride == 0) {
                handler.memorySample()
                javaPeak = maxOf(javaPeak, javaHeap())
                nativePeak = maxOf(nativePeak, Debug.getNativeHeapAllocatedSize())
            }
        }
        val taken = System.nanoTime() - start
        val allocatedAfter = stat("art.gc.bytes-allocated")
        val managed = handler.memoryEnd()
        val javaAfter = javaHeap()
        val nativeAfter = Debug.getNativeHeapAllocatedSize()
        val figures = mutableListOf(
            "calls" to calls.toLong(),
            "takenNs" to taken,
            "artAllocatedBytes" to allocatedAfter - allocated,
            "artCollections" to stat("art.gc.gc-count") - collections,
            "artCollectingMs" to stat("art.gc.gc-time") - collecting,
            "artBlockingCollections" to stat("art.gc.blocking-gc-count") - blocking,
            "artBlockedMs" to stat("art.gc.blocking-gc-time") - blocked,
            "javaHeapBeforeBytes" to javaBefore,
            "javaHeapPeakBytes" to maxOf(javaPeak, javaAfter),
            "javaHeapAfterBytes" to javaAfter,
            "nativeHeapBeforeBytes" to nativeBefore,
            "nativeHeapPeakBytes" to maxOf(nativePeak, nativeAfter),
            "nativeHeapAfterBytes" to nativeAfter,
            "pssBeforeKb" to pssBefore,
            "pssAfterKb" to Debug.getPss(),
        )
        val settleStart = System.nanoTime()
        settle(handler)
        figures += "settleNs" to System.nanoTime() - settleStart
        figures += "grefsSettled" to handler.globalReferences().toLong()
        for (figure in managed.split(';')) {
            val (name, value) = figure.split('=')
            figures += name to value.toLong()
        }
        block.after?.let {
            it()
            settle(handler)
        }
        for ((name, value) in figures) {
            lines.append("memory,").append(each.name).append(',').append(block.name).append(',').append(name).append(',').append(value).append('\n')
        }
    }

    /** Collects on both sides: C# first, so that a peer it lets go of is there for ART to collect. */
    private fun settle(handler: PeeredHandler) {
        handler.settle()
        runtime.gc()
    }

    private var spun = 1L

    /**
     * Keeps the processor busy for a fifth of a second, allocating nothing. The collections before a block leave the
     * processor slowed, and a block that started on it would time that, where the timed cases' warm-up leaves it at
     * speed.
     */
    private fun spin() {
        val end = System.nanoTime() + 200_000_000
        var value = spun
        while (System.nanoTime() < end) {
            repeat(1000) { value = value * 6364136223846793005L + 1442695040888963407L }
        }
        spun = value
    }

    private fun javaHeap(): Long = runtime.totalMemory() - runtime.freeMemory()

    private fun stat(name: String): Long = Debug.getRuntimeStat(name).toLong()
}
