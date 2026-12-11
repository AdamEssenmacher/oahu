package com.adamessenmacher.oahu.runtime

import com.adamessenmacher.oahu.abi.OahuPort
import com.adamessenmacher.oahu.abi.OahuSink
import java.lang.ref.WeakReference
import java.nio.Buffer
import java.nio.ByteBuffer
import java.util.concurrent.atomic.AtomicBoolean

/**
 * One connection per screen, constructed on the UI thread. The host owns the port for the
 * screen's lifetime. The weak edge back to it breaks the reference cycle across the runtimes.
 */
@OahuGeneratedApi
public class OahuConnection(host: OahuPort) : OahuSink, AutoCloseable {
    private val owner = Thread.currentThread()
    private val port = WeakReference(host)
    // A native preview has no managed host to keep the exporter alive.
    private var preview = host as? OahuPreviewPort
    // A null handler reserves the stream until the port confirms detach by returning.
    private val subscriptions = linkedMapOf<Int, Subscription<*, *>?>()
    private val detaching = mutableSetOf<Int>()
    private var closing = false
    private val faulted = AtomicBoolean()
    private val queue = ArrayDeque<Pending>()
    private var applying = false
    @Volatile private var closed = false

    internal val isClosed: Boolean get() = closed || faulted.get() || preview?.reportedFault != null

    init {
        host.connect(this)
    }

    /** One callback per occurrence, including consecutive equal events. */
    public fun <T> subscribe(stream: Int, read: (OahuReader) -> T, apply: (T) -> Unit) {
        openSubscription(stream, read, { it }, requiresReplay = false) { value, _ -> apply(value) }
    }

    /**
     * Installs the handler and subscribes. [accept] runs inside the sink call that delivered the message,
     * after the whole message decoded, and may refuse it by throwing. [apply] runs once no other message
     * is being applied, in arrival order, and only while this subscription is still current.
     * A stream with [requiresReplay] must receive a message during the port's subscribe, or the
     * connection faults.
     *
     * An open that fails once its handler is installed closes the connection before its exception leaves:
     * the port throws from subscribe, for any kind of stream, or a required replay is missing (reported as a
     * fault first), or the subscription ends or the screen closes during replay. Closing ends every
     * subscription and attempts to detach every stream unless the connection faulted. Its failures are
     * suppressed on the open's exception. One failure leaves the connection open: if a handler replaces this
     * stream's subscription during its replay and the port's subscribe returns, this open throws
     * [IllegalStateException] and the replacement keeps the stream. Generated handlers open no streams, so
     * a generated model never reaches that case. [finish] runs once when the subscription ends. On close and on a
     * failed open it runs after the connection stopped calling the port, so a call it makes is ignored.
     * On unsubscribe it runs after the port's detach, while the connection stays open.
     */
    public fun <T, A> openSubscription(
        stream: Int,
        read: (OahuReader) -> T,
        accept: (T) -> A,
        requiresReplay: Boolean,
        finish: () -> Unit = {},
        apply: (A, isActive: () -> Boolean) -> Unit,
    ) {
        checkOwner()
        check(!isClosed) { "Cannot subscribe after the screen closed." }
        val host = checkNotNull(port.get()) { "The screen no longer has a port." }
        check(stream !in subscriptions) {
            if (subscriptions[stream] == null) pendingDetach(stream) else "Stream $stream already has a subscription."
        }

        // Replay can call back into any member, end this subscription or close the screen.
        val subscription = Subscription(stream, read, accept, apply, finish)
        subscriptions[stream] = subscription
        try {
            host.subscribe(stream)
        } catch (failure: Throwable) {
            // Whatever the port attached before it threw is detached with the other streams.
            closeAfterFailedOpen(failure)
        }

        if (!requiresReplay) return
        val current = subscriptions[stream]
        val reason = when {
            isClosed -> "The screen closed during replay."
            current == null -> "The subscription ended during replay."
            current !== subscription -> error("Stream $stream was replaced during replay.")
            subscription.received -> return
            else -> null
        }
        if (reason != null) closeAfterFailedOpen(IllegalStateException("Stream $stream could not start. $reason"))

        // The port broke the contract. A host ends the process inside the report; a test port can return.
        // The fault stops every port call before any finish callback runs.
        val message = "Stream $stream received no current value during subscribe."
        fault(host, message)
        closeAfterFailedOpen(IllegalStateException(message))
    }

    private fun closeAfterFailedOpen(failure: Throwable): Nothing {
        try {
            close()
        } catch (cleanup: Throwable) {
            if (cleanup !== failure) failure.addSuppressed(cleanup)
        }
        throw failure
    }

    internal fun unsubscribe(stream: Int) {
        checkOwner()
        if (isClosed) {
            // A faulted screen stops calling the port, but its collectors still end here.
            subscriptions[stream]?.let {
                subscriptions[stream] = null
                it.finish()
            }
            return
        }
        preview?.checkOutsideValueCode()
        if (stream !in subscriptions) return
        detach(stream, port.get())
    }

    private fun pendingDetach(stream: Int) =
        "Stream $stream is pending detach. If unsubscribe failed, retry it before subscribing again."

    private fun detach(stream: Int, host: OahuPort?) {
        if (!detaching.add(stream)) return
        val subscription = subscriptions.put(stream, null)
        var failure = try {
            host?.unsubscribe(stream)
            subscriptions.remove(stream)
            if (closed && subscriptions.isEmpty()) port.clear()
            null
        } catch (detachFailure: Throwable) {
            detachFailure
        } finally {
            detaching.remove(stream)
        }
        // The subscription ends even if the port threw. Its callback's failure follows the port's.
        if (subscription != null) failure = collect(failure) { subscription.finish() }
        failure?.let { throw it }
    }

    /** Each proposal is a member call. Proposals are ignored once this subscription of [stream] ends. */
    public fun <T> bindEdit(stream: Int, member: Int, write: (OahuWriter, T) -> Unit): (T) -> Unit {
        checkOwner()
        val subscription = checkNotNull(subscriptions[stream]) {
            if (stream in subscriptions) pendingDetach(stream) else "Stream $stream has no subscription to bind an edit to."
        }
        val isActive = subscription.isActive
        return { value -> callWhile(member, isActive) { writer -> write(writer, value) } }
    }

    /** Runs [member] with the argument bytes [write] produces. Ignored once the screen closes. */
    public fun call(member: Int, write: (OahuWriter) -> Unit = {}): Unit =
        callWhile(member, { !isClosed }, write)

    private fun callWhile(member: Int, isActive: () -> Boolean, write: (OahuWriter) -> Unit) {
        checkOwner()
        if (!isActive()) return
        val host = port.get() ?: return
        val bytes = OahuWriter.encode(write)
        if (!isActive()) return
        // Each live call owns its arguments, including a nested call made during delivery.
        val argument = ByteBuffer.allocateDirect(bytes.size).put(bytes)
        // Older Android runtimes expose flip() with the return type declared by Buffer.
        (argument as Buffer).flip()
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
            if (stream !in subscriptions) fault(host, "Received a message for unsubscribed stream $stream.")
            return
        }
        try {
            // The buffer is only valid during this call, so decode and check the message now.
            queue.addLast(subscription.decode(OahuReader(message)))
        } catch (failure: Throwable) {
            fault(host, "Stream $stream failed during delivery: ${describe(failure)}")
            return
        }
        // A message that arrives while another is being applied waits for it, in arrival order.
        if (applying) return
        applying = true
        var taken = 0
        try {
            while (!isClosed) {
                val next = queue.removeFirstOrNull() ?: break
                // Bounds feedback, such as a handler that reopens its stream on every replay, as a delivery turn does.
                if (++taken > MAX_APPLIES_PER_DRAIN) {
                    fault(host, "Stream ${next.stream} exceeded the limit of 1,000,000 messages applied in one delivery.")
                    break
                }
                try {
                    next.apply()
                } catch (failure: Throwable) {
                    fault(host, "Stream ${next.stream} failed during delivery: ${describe(failure)}")
                }
            }
        } finally {
            applying = false
            queue.clear()
        }
    }

    // Only inspect messages produced by the runtime. A custom Throwable can run code in getMessage().
    private fun describe(failure: Throwable) = when (failure) {
        is OahuFormatException -> failure.message
        is BatchRejection -> failure.message
        is OahuCodecMisuse -> failure.message
        else -> failure.javaClass.name
    }

    /** A decoded message waiting for the messages that arrived before it. */
    private class Pending(val stream: Int, val apply: () -> Unit)

    private inner class Subscription<T, A>(
        val stream: Int,
        val read: (OahuReader) -> T,
        val accept: (T) -> A,
        val apply: (A, isActive: () -> Boolean) -> Unit,
        val finish: () -> Unit,
    ) {
        val isActive = { !isClosed && subscriptions[stream] === this }
        var received = false

        fun decode(reader: OahuReader): Pending {
            val value = read(reader)
            reader.expectEnd()
            val accepted = accept(value)
            received = true
            // Dropped if the stream ends or the screen closes before its turn.
            return Pending(stream) { if (isActive()) apply(accepted, isActive) }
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
        // A reentrant close leaves the current pass in charge. A later close retries failed detaches.
        if (closing) return
        preview?.disconnect() // May refuse teardown while a preview codec is running.
        closed = true
        val host = port.get()
        preview = null
        val ending = subscriptions.values.filterNotNull()
        subscriptions.replaceAll { _, _ -> null }
        var first: Throwable? = null
        closing = true
        try {
            // Every subscription ends once, and every stream detaches, even if a callback throws.
            for (subscription in ending) first = collect(first) { subscription.finish() }
            if (subscriptions.isEmpty() || host is OahuPreviewPort || faulted.get() || host == null) {
                subscriptions.clear()
                port.clear()
            } else {
                for (stream in subscriptions.keys.toList()) first = collect(first) { detach(stream, host) }
            }
        } finally {
            closing = false
        }
        if (first != null) throw first
    }

    /** Runs [action] and returns the first failure, with any later one attached to it as suppressed. */
    private inline fun collect(first: Throwable?, action: () -> Unit): Throwable? {
        try {
            action()
        } catch (failure: Throwable) {
            if (first == null) return failure
            if (failure !== first) first.addSuppressed(failure)
        }
        return first
    }

    private fun checkOwner() {
        if (Thread.currentThread() === owner) return
        val message = "Use the connection on its UI thread."
        if (!isClosed) port.get()?.let { fault(it, message) }
        // If the test port returns, still keep this thread out of the connection's state.
        throw IllegalStateException(message)
    }

    private companion object {
        // The managed loop's limit on observer deliveries in one turn.
        const val MAX_APPLIES_PER_DRAIN = 1_000_000
    }
}
