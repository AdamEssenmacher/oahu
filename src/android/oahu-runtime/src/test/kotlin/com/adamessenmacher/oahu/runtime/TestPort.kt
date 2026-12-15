package com.adamessenmacher.oahu.runtime

import com.adamessenmacher.oahu.abi.OahuPort
import com.adamessenmacher.oahu.abi.OahuSink
import java.nio.ByteBuffer

/** A synchronous exporter double. Hooks run inside port calls, including subscribe. */
internal class TestPort : OahuPort {
    lateinit var sink: OahuSink
        private set
    private val subscriptions = linkedMapOf<Int, Any>()
    val active: Set<Int> get() = subscriptions.keys
    val ended = mutableListOf<Int>()
    val faults = mutableListOf<String>()
    var replay: (Int) -> Unit = {}
    var onRun: (Int, ByteBuffer) -> Unit = { _, _ -> error("Unexpected member call.") }
    /** Answers an awaited call: true when its work was over. Each call is logged in [awaited] first. */
    var onRunAwaited: (member: Int, call: Long, ByteBuffer) -> Boolean = { _, _, _ -> error("Unexpected awaited call.") }
    val awaited = mutableListOf<Pair<Int, Long>>()
    var beforeEnd: (Int) -> Unit = {}
    var onEnd: (Int) -> Unit = {}
    var onFault: () -> Unit = {}

    override fun connect(sink: OahuSink) {
        check(!this::sink.isInitialized)
        this.sink = sink
    }

    override fun subscribe(stream: Int) {
        val subscription = Any()
        check(subscriptions.putIfAbsent(stream, subscription) == null)
        try {
            replay(stream)
        } catch (failure: Throwable) {
            subscriptions.remove(stream, subscription)
            throw failure
        }
    }

    override fun unsubscribe(stream: Int) {
        beforeEnd(stream)
        if (subscriptions.remove(stream) == null) return
        ended += stream
        onEnd(stream)
    }

    override fun run(member: Int, argument: ByteBuffer) = onRun(member, argument)

    override fun runAwaited(member: Int, call: Long, argument: ByteBuffer): Boolean {
        awaited += member to call
        return onRunAwaited(member, call, argument)
    }

    override fun reportFault(message: String) {
        faults += message
        onFault()
    }

    fun send(stream: Int, write: (OahuWriter) -> Unit = {}) {
        sink.receive(stream, ByteBuffer.wrap(OahuWriter.encode(write)))
    }
}
