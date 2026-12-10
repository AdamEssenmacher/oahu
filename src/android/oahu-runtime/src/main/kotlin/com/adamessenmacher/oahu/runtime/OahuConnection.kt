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

    val isClosed: Boolean get() = closed || faulted.get()

    init {
        host.connect(this)
    }

    /** One callback per occurrence, including consecutive equal events. */
    fun <T> subscribe(stream: Int, read: (OahuReader) -> T, apply: (T) -> Unit) =
        subscribe(stream, read, apply) {}

    fun <T> subscribe(stream: Int, read: (OahuReader) -> T, apply: (T) -> Unit, finish: () -> Unit) {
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
            throw failure
        }
    }

    fun unsubscribe(stream: Int) {
        checkOwner()
        if (isClosed) return
        val subscription = subscriptions.remove(stream) ?: return
        try {
            port.get()?.unsubscribe(stream)
        } finally {
            subscription.finish()
        }
    }

    fun call(member: Int, write: (OahuWriter) -> Unit = {}) {
        checkOwner()
        if (isClosed) return
        val host = port.get() ?: return
        val bytes = OahuWriter.encode(write)
        if (isClosed) return
        // Each live call owns its arguments, including a nested call made during delivery.
        val argument = ByteBuffer.allocateDirect(bytes.size).put(bytes).flip()
        host.run(member, argument)
    }

    override fun receive(stream: Int, message: ByteBuffer) {
        if (isClosed) return
        val host = port.get() ?: return
        if (Thread.currentThread() !== owner) {
            fault(host, "Stream $stream arrived off the connection's UI thread.")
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
        val apply: (T) -> Unit,
        val finish: () -> Unit,
    ) {
        fun deliver(reader: OahuReader) {
            val value = read(reader)
            reader.expectEnd()
            if (!isClosed && subscriptions[stream] === this) apply(value)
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
        closed = true
        val host = port.get()
        port.clear()
        val ending = subscriptions.values.toList()
        subscriptions.clear()
        preview?.disconnect()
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
        check(Thread.currentThread() === owner) { "Use the connection on its UI thread." }
    }
}
