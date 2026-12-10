package com.adamessenmacher.oahu.abi

import java.nio.ByteBuffer

/** One screen's managed exporter, after the host has checked the contract hash. */
internal interface OahuPort {
    /** Attach the screen's single sink before subscribing to any stream. */
    fun connect(sink: OahuSink)

    /** Current values and rows are delivered through the sink within this call. */
    fun subscribe(stream: Int)

    /** Detach the stream. A retry after an exception must succeed if the stream is already detached. */
    fun unsubscribe(stream: Int)

    /** Consume the remaining bytes before returning. A member may cause nested delivery. */
    fun run(member: Int, argument: ByteBuffer)

    /**
     * Report a terminal fault synchronously on the calling thread, even for a thread violation.
     * The host ends the process inside this call. A test port can record the fault and return.
     * No implementation may throw across this boundary.
     */
    fun reportFault(message: String)
}

/** The bytes belong to the sender until receive returns. A null JVM buffer is a terminal fault. */
internal fun interface OahuSink {
    fun receive(stream: Int, message: ByteBuffer?)
}
