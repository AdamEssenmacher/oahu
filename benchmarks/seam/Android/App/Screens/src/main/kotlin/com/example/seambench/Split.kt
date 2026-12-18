package com.example.seambench

import com.adamessenmacher.oahu.abi.OahuPort
import com.adamessenmacher.oahu.abi.OahuSink
import com.example.seambench.peered.PeeredHandler
import java.nio.ByteBuffer
import kotlinx.coroutines.yield

/**
 * Times the parts of an Oahu call apart, to say where a whole call's time goes.
 *
 * A whole call encodes its argument in Kotlin and calls the port, crosses into C#, runs the exporter, which changes
 * the view model and encodes a message, crosses back with the message, and decodes it in Kotlin into the model. Three
 * of those can run with nothing else:
 *
 * - `call`: the generated model's method over a port that does nothing. Kotlin's encoding and its call of the port.
 * - `csharp`: the exporter's run in C#, with a sink that does nothing, timed in C#. Dispatch, change and encoding.
 * - `receive`: the generated model's connection given a message's bytes. Kotlin's decoding and the change of state.
 *
 * `whole` is the call as the cases time it. What it takes beyond the three is the crossing, both ways, with what the
 * binding does at each: no part here times it, so the summary gets it by subtraction.
 *
 * The bytes `receive` decodes are the exporter's own, captured from a second exporter in C# that nothing native is
 * connected to, which is also the one `csharp` times. The second Kotlin model is the generated one, over [ReplayPort].
 */
internal object Split {
    /**
     * A port with no C# behind it. It gives each stream the message the exporter sent at its subscribe, and takes a
     * call without running it.
     */
    private class ReplayPort(private val handler: PeeredHandler) : OahuPort {
        var sink: OahuSink? = null
        var runs = 0L
        var fault: String? = null

        override fun connect(sink: OahuSink) {
            this.sink = sink
        }

        override fun subscribe(stream: Int) {
            checkNotNull(sink).receive(stream, direct(handler.splitReplay(stream)))
        }

        override fun unsubscribe(stream: Int) {
        }

        override fun run(member: Int, argument: ByteBuffer) {
            runs++
        }

        override fun runAwaited(member: Int, call: Long, argument: ByteBuffer): Boolean = true

        override fun cancel(call: Long) {
        }

        override fun reportFault(message: String) {
            if (fault == null) fault = message
        }
    }

    /** [member] and [stream] are their numbers in the contract. [whole] and [call] make the same call of each model. */
    private class Case(
        val name: String, val member: Int, val stream: Int?, val batch: Int, val samples: Int, val warmup: Int, val preroll: Int,
        val whole: () -> Unit, val call: () -> Unit,
    )

    /** [sample] makes a batch of calls and gives its nanoseconds. */
    private class Part(val name: String, val sample: (batch: Int) -> Long)

    private const val BLOCKS = 4

    suspend fun run(model: SeamBenchViewModel, handler: PeeredHandler, lines: StringBuilder, progress: (String) -> Unit) {
        try {
            // The connection holds its port weakly, as it holds a host's, so the port is kept here until the end.
            val port = ReplayPort(handler)
            val replayed = SeamBenchViewModel(port)
            val sink = checkNotNull(port.sink) { "The replayed model did not connect." }
            val cases = listOf(
                Case("noop", 0, null, 100, 200, 20000, 10, { model.noop() }, { replayed.noop() }),
                Case("count", 1, 0, 100, 200, 20000, 10, { model.increment() }, { replayed.increment() }),
                Case("status", 2, 1, 100, 200, 20000, 10, { model.nextStatus() }, { replayed.nextStatus() }),
                Case("rows", 3, 2, 1, 60, 20, 3, { model.nextRows() }, { replayed.nextRows() }),
                Case("document", 4, 3, 1, 40, 10, 2, { model.nextDocument() }, { replayed.nextDocument() }),
                Case("blob", 5, 4, 1, 40, 10, 2, { model.nextBlob() }, { replayed.nextBlob() }),
            )
            for (each in cases) {
                progress("Splitting ${each.name}")
                yield()
                measure(each, parts(each, handler, sink), handler, lines)
            }
            val failure = port.fault
                ?: "the port took no call".takeIf { port.runs == 0L }
                ?: "the replayed model holds ${replayed.rows.size} rows".takeIf { replayed.rows.size != 1000 }
                ?: "the replayed model holds ${replayed.document.length} characters".takeIf { replayed.document.length != 1 shl 20 }
                ?: "the replayed model holds ${replayed.blob.size} bytes".takeIf { replayed.blob.size != 1 shl 20 }
            if (failure != null) {
                lines.append("fail,split,").append(clean(failure)).append('\n')
            } else {
                lines.append("check,split,the replayed model holds the rows; the document and the blob\n")
            }
        } catch (failure: Exception) {
            lines.append("fail,split,").append(clean(failure.toString())).append('\n')
        }
    }

    private fun parts(each: Case, handler: PeeredHandler, sink: OahuSink): List<Part> {
        val timed = { step: () -> Unit ->
            { batch: Int ->
                val start = System.nanoTime()
                for (call in 0 until batch) step()
                System.nanoTime() - start
            }
        }
        val parts = mutableListOf(
            Part("whole", timed(each.whole)),
            Part("call", timed(each.call)),
            Part("csharp") { batch -> handler.splitTime(each.member, batch) },
        )
        val stream = each.stream ?: return parts
        // Two messages in turn, as the cases change each stream between two values. Each is a direct, read-only
        // buffer, as the Android host gives a message, and a delivery gets a view of its own, made before it is timed.
        val messages = Array(2) { direct(handler.splitMessage(each.member)).asReadOnlyBuffer() }
        val views = arrayOfNulls<ByteBuffer>(each.batch)
        // Counted across samples: a sample of one delivery must not give the message the last one gave, or the
        // model would compare two equal values where a whole call never does.
        var next = 0
        parts += Part("receive") { batch ->
            for (index in 0 until batch) views[index] = messages[next++ and 1].duplicate()
            val start = System.nanoTime()
            for (index in 0 until batch) sink.receive(stream, views[index])
            System.nanoTime() - start
        }
        return parts
    }

    private fun measure(each: Case, parts: List<Part>, handler: PeeredHandler, lines: StringBuilder) {
        for (part in parts) repeat(maxOf(1, each.warmup / each.batch)) { part.sample(each.batch) }
        val perBlock = each.samples / BLOCKS
        val taken = LongArray(perBlock)
        for (block in 0 until BLOCKS) {
            for (part in parts) {
                handler.settle()
                Processor.spin()
                repeat(each.preroll) { part.sample(each.batch) }
                for (sample in 0 until perBlock) taken[sample] = part.sample(each.batch)
                for (sample in 0 until perBlock) {
                    lines.append("sample,").append(each.name).append(",split-").append(part.name).append(',').append(block).append(',')
                        .append(sample).append(',').append(each.batch).append(',').append(taken[sample]).append(",0,0\n")
                }
            }
        }
    }

    private fun direct(bytes: ByteArray): ByteBuffer {
        val buffer = ByteBuffer.allocateDirect(bytes.size)
        buffer.put(bytes)
        buffer.flip()
        return buffer
    }

    private fun clean(text: String): String = text.replace(',', ';').replace('\n', ' ')
}
