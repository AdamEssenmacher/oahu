package com.adamessenmacher.oahu.runtime

import com.adamessenmacher.oahu.abi.OahuPort
import com.adamessenmacher.oahu.abi.OahuSink
import java.lang.ref.WeakReference
import java.nio.ByteBuffer
import java.util.concurrent.atomic.AtomicBoolean

/**
 * One connection per screen, constructed on the UI thread. The host owns the port for the
 * screen's lifetime. The weak edge back to it breaks the reference cycle across the runtimes.
 */
internal class OahuConnection(host: OahuPort) : OahuSink, AutoCloseable {
    private val owner = Thread.currentThread()
    private val port = WeakReference(host)
    // A native preview has no managed host to keep the exporter alive.
    private var preview = host as? OahuPreviewPort
    private val subscriptions = linkedMapOf<Int, Subscription<*>>()
    private val faulted = AtomicBoolean()
    @Volatile private var closed = false

    val isClosed: Boolean get() = closed || faulted.get() || preview?.reportedFault != null

    init {
        host.connect(this)
    }

    /** One callback per occurrence, including consecutive equal events. */
    fun <T> subscribe(stream: Int, read: (OahuReader) -> T, apply: (T) -> Unit) {
        openSubscription(stream, read, hasReplay = null) { value, _ -> apply(value) }
    }

    /** A current-value stream must still own its registration and have a value when the port returns. */
    fun <T> openSubscription(
        stream: Int,
        read: (OahuReader) -> T,
        hasReplay: (() -> Boolean)?,
        finish: () -> Unit = {},
        apply: (T, isActive: () -> Boolean) -> Unit,
    ) {
        checkOwner()
        check(!isClosed) { "Cannot subscribe after the screen closed." }
        val host = checkNotNull(port.get()) { "The screen no longer has a port." }
        check(stream !in subscriptions) { "Stream $stream already has a subscription." }

        // Replay can call back into any member, end this subscription or close the screen.
        val subscription = Subscription(stream, read, apply, finish)
        subscriptions[stream] = subscription
        try {
            host.subscribe(stream)
        } catch (failure: Throwable) {
            if (subscriptions[stream] === subscription) {
                subscriptions.remove(stream)
                subscription.finish()
            }
            if (hasReplay != null && stream !in subscriptions) closeAfterFailedOpen(failure)
            throw failure
        }

        if (hasReplay == null) return
        val current = subscriptions[stream]
        val reason = when {
            isClosed -> "The screen closed during replay."
            current == null -> "The subscription ended during replay."
            current !== subscription -> error("Stream $stream was replaced during replay.")
            hasReplay() -> return
            else -> "No current value arrived during subscribe."
        }
        closeAfterFailedOpen(IllegalStateException("Stream $stream could not start. $reason"))
    }

    private fun closeAfterFailedOpen(failure: Throwable): Nothing {
        try {
            close()
        } catch (cleanup: Throwable) {
            if (cleanup !== failure) failure.addSuppressed(cleanup)
        }
        throw failure
    }

    fun unsubscribe(stream: Int) {
        checkOwner()
        if (isClosed) return
        preview?.checkOutsideValueCode()
        val subscription = subscriptions.remove(stream) ?: return
        try {
            port.get()?.unsubscribe(stream)
        } finally {
            subscription.finish()
        }
    }

    fun <T> bindEdit(stream: Int, member: Int, write: (OahuWriter, T) -> Unit): (T) -> Unit {
        checkOwner()
        val isActive = subscriptions.getValue(stream).isActive
        return { value -> callWhile(member, isActive) { writer -> write(writer, value) } }
    }

    fun call(member: Int, write: (OahuWriter) -> Unit = {}) =
        callWhile(member, { !isClosed }, write)

    private fun callWhile(member: Int, isActive: () -> Boolean, write: (OahuWriter) -> Unit) {
        checkOwner()
        if (!isActive()) return
        val host = port.get() ?: return
        val bytes = OahuWriter.encode(write)
        if (!isActive()) return
        // Each live call owns its arguments, including a nested call made during delivery.
        val argument = ByteBuffer.allocateDirect(bytes.size).put(bytes).flip()
        host.run(member, argument)
    }

    override fun receive(stream: Int, message: ByteBuffer?) {
        if (isClosed) return
        val host = port.get() ?: return
        if (Thread.currentThread() !== owner) {
            fault(host, "Stream $stream arrived off the connection's UI thread.")
            return
        }
        if (message == null) {
            fault(host, "Stream $stream arrived with a null message buffer.")
            return
        }
        val subscription = subscriptions[stream]
        if (subscription == null) {
            fault(host, "Received a message for unsubscribed stream $stream.")
            return
        }
        try {
            subscription.deliver(OahuReader(message))
        } catch (failure: Throwable) {
            // Only inspect messages produced by the runtime. A custom Throwable can run code in getMessage().
            val detail = when (failure) {
                is OahuFormatException -> failure.message
                is BatchRejection -> failure.message
                else -> failure.javaClass.name
            }
            fault(host, "Stream $stream failed during delivery: $detail")
        }
    }

    private inner class Subscription<T>(
        val stream: Int,
        val read: (OahuReader) -> T,
        val apply: (T, isActive: () -> Boolean) -> Unit,
        val finish: () -> Unit,
    ) {
        val isActive = { !isClosed && subscriptions[stream] === this }

        fun deliver(reader: OahuReader) {
            val value = read(reader)
            reader.expectEnd()
            if (isActive()) apply(value, isActive)
        }
    }

    private fun fault(host: OahuPort, message: String) {
        // Stop before calling out. A reporting hook can reenter the sink or return in a test.
        // A callback that closes the screen and then throws still has a fault to report.
        if (!faulted.compareAndSet(false, true)) return
        try {
            host.reportFault(message)
        } catch (_: Throwable) {
            // A broken fatal handler must never unwind through the managed caller.
            Runtime.getRuntime().halt(1)
        }
    }

    override fun close() {
        checkOwner()
        if (closed) return
        preview?.disconnect() // May refuse teardown while a preview codec is running.
        closed = true
        val host = port.get()
        port.clear()
        val ending = subscriptions.values.toList()
        subscriptions.clear()
        preview = null
        ending.forEach { it.finish() }
        if (host is OahuPreviewPort || faulted.get() || host == null) return

        var first: Throwable? = null
        for (subscription in ending) {
            try {
                host.unsubscribe(subscription.stream)
            } catch (failure: Throwable) {
                if (first == null) first = failure else if (failure !== first) first.addSuppressed(failure)
            }
        }
        if (first != null) throw first
    }

    private fun checkOwner() {
        if (Thread.currentThread() === owner) return
        val message = "Use the connection on its UI thread."
        if (!isClosed) port.get()?.let { fault(it, message) }
        // If the test port returns, still keep this thread out of the connection's state.
        throw IllegalStateException(message)
    }
}
