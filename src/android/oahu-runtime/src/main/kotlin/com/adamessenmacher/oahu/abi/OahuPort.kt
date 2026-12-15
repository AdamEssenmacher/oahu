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
     * Run the member as [run] does, for a call the screen awaits, and answer whether its work was over when this
     * returns. True: no completion follows. False: the method's `Task` is still running, and the sink's
     * [OahuSink.complete] follows once with [call], in a later pass of the UI thread's run loop, never inside this call,
     * unless the screen's close begins or the loop ends first. The screen gives each call its own [call], counting from 1,
     * and never gives it again.
     */
    public fun runAwaited(member: Int, call: Long, argument: ByteBuffer): Boolean

    /**
     * Ask to cancel a call [runAwaited] answered false for, which the screen still waits for. A C# method that takes a
     * cancellation token sees its call's own token cancelled within this call; the completion still follows when its
     * `Task` ends. An id that names no call that can be cancelled is ignored, since a cancel can cross the call's
     * completion. A member may cause nested delivery.
     */
    public fun cancel(call: Long)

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
public interface OahuSink {
    public fun receive(stream: Int, message: ByteBuffer?)

    /**
     * Is told, on the UI thread, that the call [OahuPort.runAwaited] ran with this id, and answered false for, has
     * completed, after the messages that carry what the method changed before its `Task` ended.
     */
    public fun complete(call: Long)
}
