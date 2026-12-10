package com.adamessenmacher.oahu.abi

import java.nio.ByteBuffer

/** One screen's managed exporter, after the host has checked the contract hash. */
public interface OahuPort {
    /** Attach the screen's single sink before subscribing to any stream. */
    public fun connect(sink: OahuSink)

    /** Current values and rows are delivered through the sink within this call. */
    public fun subscribe(stream: Int)

    /** Detach the stream. A retry after an exception must succeed if the stream is already detached. */
    public fun unsubscribe(stream: Int)

    /** Read the remaining bytes before returning, preserving the argument's position. A member may cause nested delivery. */
    public fun run(member: Int, argument: ByteBuffer)

    /**
     * Report a terminal fault synchronously on the calling thread, even for a thread violation.
     * The host ends the process inside this call. A test port can record the fault and return.
     * No implementation may throw across this boundary.
     */
    public fun reportFault(message: String)
}

/**
 * The message buffer and any views of it are valid only during [receive].
 * To use the bytes later, copy them before returning.
 *
 * The buffer may be read-only. A null JVM buffer is a terminal fault.
 */
public fun interface OahuSink {
    public fun receive(stream: Int, message: ByteBuffer?)
}
