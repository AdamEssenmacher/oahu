package com.adamessenmacher.oahu.runtime

import com.adamessenmacher.oahu.abi.OahuPort
import com.adamessenmacher.oahu.abi.OahuSink
import java.lang.ref.WeakReference
import java.nio.Buffer
import java.nio.ByteBuffer
import java.util.TreeMap
import java.util.concurrent.atomic.AtomicBoolean
import kotlin.coroutines.EmptyCoroutineContext
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.withContext

/**
 * One connection per screen, constructed on the UI thread. The host owns the port for the
 * screen's lifetime. The weak edge back to it breaks the reference cycle across the runtimes.
 *
 * A call made with [callAwaited] waits until the port says its work has completed, the screen closes, or a fault's
 * report returns, whichever comes first, and nothing else ends the wait. Cancelling the coroutine that waits asks the
 * port to cancel the call, and does not end the wait.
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
    // The id of the last call run awaited. Ids start at 1 and are never reused.
    private var lastCall = 0L
    // Calls run awaited that have not returned, in id order. Guarded by itself: a fault raised on another thread lets
    // them go. A waiter leaves the table before it is let go, so it is let go once.
    private val waiters = TreeMap<Long, Waiter>()

    /**
     * Where a waiting call resumes, and its cancel is sent: [Dispatchers.Main] unless a test sets another. Read only when
     * a wait ends or is cancelled.
     */
    internal var resumeDispatcher: CoroutineDispatcher? = null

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
        host.run(member, argument(bytes))
    }

    // Each live call owns its arguments, including a nested call made during delivery.
    private fun argument(bytes: ByteArray): ByteBuffer {
        val argument = ByteBuffer.allocateDirect(bytes.size).put(bytes)
        // Older Android runtimes expose flip() with the return type declared by Buffer.
        (argument as Buffer).flip()
        return argument
    }

    /**
     * Runs [member] as [call] does, and returns once its work has completed.
     *
     * The member's work is over when the port says so: at once for a method that returns nothing, an edit, a method
     * that threw, a `Task` that had already ended and a call the exporter refused as a fault, and otherwise when the
     * method's `Task` ends, after what it changed before then has been delivered. The one exception is a C# event
     * source that holds occurrences for its first observer: what it holds, and what it publishes while it waits to
     * release them, arrive after its release, which can come after the completion. The call returns, without waiting,
     * in every case where [call] does nothing: after close, after a fault and once the port is gone. A writer that
     * throws leaves the call as it leaves [call], before the member runs. It also returns, without the member having
     * completed, when the screen closes while it waits, and when a fault's report returns, as with a test port. It
     * says nothing about the outcome: a method that failed has completed too, and its failure is the host's to hear.
     *
     * The call is checked for its thread as [call] is, and gets an id that counts from 1 for this connection and is
     * never used again. It is registered as waiting before the port runs it. Where the code after the call runs depends
     * on whether it waited. When it did not, because the port answered that the work was already over or the call did
     * nothing, it returns without suspending, whatever the coroutine's dispatcher, and the code after it runs at once.
     * When it waited, it is let go in a later turn of the main thread, posted with [Dispatchers.Main], never inside the
     * sink call that completed it or the close that ended it. The coroutine's own dispatcher then decides where the code
     * after it runs: on the main thread for [Dispatchers.Main] or an unconfined dispatcher, and on a worker for a worker
     * dispatcher, even if the call began on the main thread, where its next call on this connection is a fault. By then
     * more may have been delivered, and the screen may have closed.
     *
     * A port whose `runAwaited` throws ends the call without a wait: it leaves the table and the exception leaves this
     * function. Its id stays used, so a later completion for it is a fault.
     *
     * Cancelling the coroutine while the call waits asks the port to cancel the call, with [OahuPort.cancel], once, in
     * a later turn of the main thread, posted as a resume is, never inside the cancel. A port whose `cancel` throws
     * there is a fault, reported through the port, and the calls still waiting return as for any fault whose report
     * returns. No cancel is sent for a call that has completed or returned by that turn, on a closed screen, after a
     * fault, or once the port is gone. The call goes on waiting, in a context that cannot be cancelled, until it
     * completes or the screen closes, as above, and then throws the coroutine's
     * [kotlinx.coroutines.CancellationException]: a C# method that takes a cancellation token sees its token cancelled
     * and decides when its `Task` ends, and a method that takes none is not affected. A coroutine already cancelled
     * when it calls still runs the member, and the cancel follows if the call waits. A call that did not wait returns
     * normally.
     */
    public suspend fun callAwaited(member: Int, write: (OahuWriter) -> Unit = {}) {
        checkOwner()
        if (isClosed || port.get() == null) return
        val bytes = OahuWriter.encode(write)
        // The writer may have closed the screen.
        if (isClosed) return
        val host = port.get() ?: return
        val argument = argument(bytes)
        val call = ++lastCall
        val waiter = Waiter()
        // Registered before the port is called, so a close, a fault or a completion during the call finds it.
        synchronized(waiters) {
            if (isClosed) return
            waiters[call] = waiter
        }
        val completed = try {
            host.runAwaited(member, call, argument)
        } catch (failure: Throwable) {
            // The call never waits, and its id stays used: a later completion for it is a fault. A close or a fault
            // inside the port's call has already taken it out of the table.
            synchronized(waiters) { if (waiters[call] === waiter) waiters.remove(call) }
            throw failure
        }
        val waits = synchronized(waiters) {
            when {
                completed -> {
                    waiters.remove(call)
                    false
                }
                // A completion, a close or a fault inside the port's call let it go before it could wait.
                waiters[call] !== waiter -> false
                else -> {
                    waiter.waiting = true
                    true
                }
            }
        }
        if (!waits) return
        try {
            waiter.released.join()
        } catch (cancelled: CancellationException) {
            // On the thread that cancelled the coroutine, or inline inside its cancel for a dispatcher that resumes
            // there: only a post, so the port is never called inside the cancel, a delivery or the port's own call.
            post { cancelIfWaiting(call) }
            withContext(NonCancellable) { waiter.released.join() }
            throw cancelled
        }
    }

    /**
     * Asks the port to cancel [call] if it is still waiting: not after it has completed or returned, on a closed screen,
     * after a fault, or once the port is gone. The waiter stays in the table, and the call goes on waiting. It runs in
     * a posted turn with no caller on the stack, so a port whose `cancel` throws is a fault, reported through the port.
     */
    private fun cancelIfWaiting(call: Long) {
        if (isClosed) return
        val host = port.get() ?: return
        if (!synchronized(waiters) { call in waiters }) return
        try {
            host.cancel(call)
        } catch (failure: Throwable) {
            fault(host, "Call $call failed during cancel: ${describe(failure)}")
        }
    }

    private fun post(action: () -> Unit) =
        (resumeDispatcher ?: Dispatchers.Main).dispatch(EmptyCoroutineContext, Runnable { action() })

    /**
     * Is told that a call made with [callAwaited] has completed, and lets it return. On a closed screen, or once the
     * port is gone, it is ignored, as a late message is. Called on another thread than the connection's, or for an id
     * that is not waiting, it is a fault.
     */
    override fun complete(call: Long) {
        if (isClosed) return
        val host = port.get() ?: return
        if (Thread.currentThread() !== owner) {
            fault(host, "Call $call completed off the connection's UI thread.")
            return
        }
        val waiter = synchronized(waiters) { waiters.remove(call) }
        if (waiter == null) {
            fault(host, "Call $call completed, but no call with that id is waiting.")
            return
        }
        release(listOf(waiter))
    }

    /** Takes every waiting call out of the table and lets them go, in the order their calls were made. */
    private fun releaseWaiters() {
        val taken = synchronized(waiters) { waiters.values.toList().also { waiters.clear() } }
        release(taken)
    }

    // A call still inside the port's run has not suspended, and returns when the port does. One that waits resumes in a
    // turn of the main thread, never inside the call that let it go: its coroutine's dispatcher could resume it inline.
    private fun release(taken: List<Waiter>) {
        val suspended = taken.filter { it.waiting }
        if (suspended.isEmpty()) return
        post { for (waiter in suspended) waiter.released.complete() }
    }

    /** A call run awaited. */
    private class Waiter {
        // Set under the table's lock once the port has answered false and the call is about to wait, never after the
        // waiter has left the table.
        @Volatile var waiting = false
        val released = Job()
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
        // A host ends the process inside the report. A test port returns, and the calls still waiting return.
        releaseWaiters()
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
        // Calls still waiting return in a later turn; one whose port call this close is inside goes on when that port
        // call returns. Either way this close has finished by then.
        releaseWaiters()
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
