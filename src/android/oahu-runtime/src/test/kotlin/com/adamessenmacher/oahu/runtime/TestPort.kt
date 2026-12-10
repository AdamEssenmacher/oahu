package com.adamessenmacher.oahu.runtime

import com.adamessenmacher.oahu.abi.OahuPort
import com.adamessenmacher.oahu.abi.OahuSink
import java.nio.ByteBuffer

/** A synchronous exporter double. Hooks run inside port calls, including subscribe. */
internal class TestPort : OahuPort {
    lateinit var sink: OahuSink
        private set
    val active = linkedSetOf<Int>()
    val ended = mutableListOf<Int>()
    val faults = mutableListOf<String>()
    var replay: (Int) -> Unit = {}
    var onRun: (Int, ByteBuffer) -> Unit = { _, _ -> error("Unexpected member call.") }
    var onEnd: (Int) -> Unit = {}
    var onFault: () -> Unit = {}

    override fun connect(sink: OahuSink) {
        check(!this::sink.isInitialized)
        this.sink = sink
    }

    override fun subscribe(stream: Int) {
        check(active.add(stream))
        try {
            replay(stream)
        } catch (failure: Throwable) {
            active.remove(stream)
            throw failure
        }
    }

    override fun unsubscribe(stream: Int) {
        check(active.remove(stream))
        ended += stream
        onEnd(stream)
    }

    override fun run(member: Int, argument: ByteBuffer) = onRun(member, argument)

    override fun reportFault(message: String) {
        faults += message
        onFault()
    }

    fun send(stream: Int, write: (OahuWriter) -> Unit = {}) {
        sink.receive(stream, ByteBuffer.wrap(OahuWriter.encode(write)))
    }
}
