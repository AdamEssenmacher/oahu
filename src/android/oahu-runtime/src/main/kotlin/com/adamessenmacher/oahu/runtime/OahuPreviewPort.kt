package com.adamessenmacher.oahu.runtime

import com.adamessenmacher.oahu.abi.OahuPort
import com.adamessenmacher.oahu.abi.OahuSink
import java.nio.ByteBuffer
import java.util.concurrent.atomic.AtomicReference

/** An in-process exporter for a single screen. Configure on the UI thread before connecting. */
public class OahuPreviewPort : OahuPort {
    /** One member call, with a copy of its argument bytes. */
    public data class Call(val member: Int, val arguments: List<Byte>)

    // A new identity on every subscribe keeps a pending event from reaching a replacement observer.
    // A list seed replaces the source, codecs included, under the same observer.
    private class Observer(val stream: Int, var source: PreviewStream)

    private enum class Phase { Idle, Call, Replay, Drain }

    private val owner = Thread.currentThread()
    private val streams = mutableMapOf<Int, PreviewStream>()
    private val observers = mutableMapOf<Int, Observer>()
    private val queued = linkedSetOf<Int>()
    private val methods = mutableMapOf<Int, (OahuReader) -> () -> Unit>()
    private val history = mutableListOf<Call>()
    private val failures = mutableListOf<Exception>()
    private val fault = AtomicReference<IllegalStateException?>()
    private var sink: OahuSink? = null
    private var closed = false
    private var phase = Phase.Idle
    private var readingMember: Int? = null
    private var publishingStream: Int? = null
    private var encodingStream: Int? = null
    private var deliveries = 0
    private var listOperations = 0L

    public val calls: List<Call> get() = history.toList()
    public val reportedFailures: List<Exception> get() = failures.toList()
    public val liveSubscriptions: Int get() = observers.size
    public val reportedFault: String? get() = fault.get()?.message

    @OahuGeneratedApi
    public fun setState(stream: Int, write: (OahuWriter) -> Unit): Unit = turn {
        val source = seedable(stream) ?: PreviewState()
        require(source is PreviewState) { "Stream $stream is not state." }
        publish(stream, source, write)
    }

    /**
     * Supply both row codecs so later encoded deltas also update the rows used for replay. Each
     * successful seed replaces the rows and their codecs. A failed seed leaves both unchanged.
     */
    @OahuGeneratedApi
    public fun <T : Any> setList(
        stream: Int,
        items: List<T>,
        keyOf: (T) -> String,
        readRow: (OahuReader) -> T,
        writeRow: (OahuWriter, T) -> Unit,
    ): Unit = turn {
        val previous = seedable(stream)
        require(previous == null || previous is PreviewRows<*>) { "Stream $stream is not a list." }
        val source = PreviewRows(keyOf, readRow, writeRow, previous)
        publish(stream, source) { it.writeBatch(replayOperations(items), keyOf, writeRow) }
    }

    /**
     * Publish one batch of [operations] on a keyed list that [setList] seeded, written with the row codecs that seed
     * gave. A list seeded with no rows can be updated; a stream never seeded throws, and so does a state or a
     * subscribed events stream, each with a message that says which. The port checks the batch against its rows as `publish` does for any batch: one that breaks a rule throws
     * and leaves the rows and their replay unchanged. An accepted batch changes the rows later subscribers replay and,
     * while the stream is subscribed, is delivered when the outermost call settles, with any other operations queued
     * in that call. An empty batch does nothing.
     */
    @OahuGeneratedApi
    public fun <T : Any> updateList(stream: Int, operations: List<ListOp<T>>): Unit = turn {
        if (operations.isEmpty()) return@turn
        // An events stream with no observer holds nothing, so setList may still seed it, as it may a stream never seeded.
        val source = seedable(stream)
        require(source is PreviewRows<*>) {
            when (source) {
                null -> "Stream $stream has no rows to update: give its rows with setList first."
                is PreviewState -> "Stream $stream is a state, so it has a value, not rows."
                else -> "Stream $stream is a subscribed events stream, so it has occurrences, not rows."
            }
        }
        // Erased: rows of another type than the seed's fail in its key accessor or row writer, which publish reports.
        @Suppress("UNCHECKED_CAST")
        val rows = source as PreviewRows<T>
        publish(stream, rows) { rows.writeBatch(it, operations) }
    }

    /** An event stream with no observer holds nothing, so a seed may still make it state or a list. */
    private fun seedable(stream: Int): PreviewStream? =
        streams[stream]?.takeUnless { it is PreviewEvents && stream !in observers }

    /** Unseeded streams are events. State and list updates also change what a later subscriber sees. */
    @OahuGeneratedApi
    public fun publish(stream: Int, write: (OahuWriter) -> Unit): Unit = turn {
        val source = streams.getOrPut(stream) { PreviewEvents() }
        publish(stream, source, write)
    }

    private fun publish(stream: Int, source: PreviewStream, write: (OahuWriter) -> Unit) {
        val subscribed = stream in observers
        if (source is PreviewEvents && !subscribed) return
        publishingStream = stream
        val added = try {
            val message = OahuWriter.encodePreview(source is PreviewState, write)
            throwIfFaulted() // A writer may catch a refused call and finish the message.
            source.publish(message, subscribed)
        } finally {
            publishingStream = null
            throwIfFaulted() // Row readers and key accessors also run during publication.
        } ?: return
        // Commit a new list source only after its seed succeeds.
        streams[stream] = source
        observers[stream]?.source = source
        if (phase == Phase.Replay || phase == Phase.Drain) {
            listOperations += added
            if (listOperations > MAX_PER_TURN) stop("Preview exceeded the list operation limit on stream $stream.")
        }
        if (subscribed) queued += stream
    }

    /** Decode arguments now and return the action to take once the entire message has been checked. */
    @OahuGeneratedApi
    public fun onMethod(member: Int, read: (OahuReader) -> () -> Unit) {
        checkOpen()
        methods[member] = read
    }

    /** Accept by default. A handler may normalize the proposal or return the current value to refuse it. */
    @OahuGeneratedApi
    public fun <T> onEdit(
        member: Int,
        stream: Int,
        read: (OahuReader) -> T,
        write: (OahuWriter, T) -> Unit,
        settle: (T) -> T = { it },
    ): Unit = onMethod(member) { reader ->
        val proposal = read(reader)
        return@onMethod {
            val accepted = settle(proposal)
            setState(stream) { write(it, accepted) }
        }
    }

    override fun connect(sink: OahuSink) {
        checkOpen()
        check(this.sink == null) { "A preview port belongs to one screen." }
        this.sink = sink
    }

    override fun subscribe(stream: Int): Unit = turn {
        check(sink != null && stream !in observers) { "Stream $stream cannot subscribe." }
        val source = streams.getOrPut(stream) { PreviewEvents() }
        val observer = Observer(stream, source)
        observers[stream] = observer
        try {
            source.replay { encode -> deliver(observer, encode) }
        } catch (failure: Throwable) {
            if (observers[stream] === observer) detach(observer)
            throw failure
        }
    }

    override fun unsubscribe(stream: Int) {
        checkOwner()
        checkOutsideValueCode()
        observers[stream]?.let(::detach)
    }

    private fun detach(observer: Observer) {
        observers.remove(observer.stream)
        // A queued source keeps its position if another observer subscribes before the drain.
        observer.source.discardPending()
    }

    override fun run(member: Int, argument: ByteBuffer): Unit = turn {
        check(sink != null) { "Connect the screen before calling a member." }
        val bytes = ByteArray(argument.remaining())
        argument.duplicate().get(bytes)
        history += Call(member, buildList(bytes.size) { bytes.forEach { add(it) } })
        val read = methods[member] ?: return@turn
        val action = readAction(member, bytes, read)
        checkOpen() // A reader can catch a refused call and still return an action.
        try {
            action()
        } catch (failure: Exception) {
            if (failure !== fault.get()) failures += failure
        }
        throwIfFaulted() // The action may have caught a terminal fault from a nested call.
    }

    /**
     * Runs the member as [run] does and answers true: the preview never completes a call later, so a call the screen
     * awaits returns once the member's handler has returned, and never waits.
     */
    override fun runAwaited(member: Int, call: Long, argument: ByteBuffer): Boolean {
        run(member, argument)
        return true
    }

    /** Ignored: the preview never leaves a call waiting, so the connection never has one to cancel. */
    override fun cancel(call: Long) {}

    private fun readAction(member: Int, bytes: ByteArray, read: (OahuReader) -> () -> Unit): () -> Unit {
        readingMember = member
        try {
            val reader = OahuReader(ByteBuffer.wrap(bytes))
            val action = read(reader)
            reader.expectEnd()
            return action
        } catch (failure: Throwable) {
            val detail = if (failure is OahuFormatException) failure.message else failure.javaClass.name
            stop("Member $member failed during argument decoding: $detail")
        } finally {
            readingMember = null
        }
    }

    // A preview has no managed fatal handler. Record the first fault without unwinding the sink.
    override fun reportFault(message: String) { fault.compareAndSet(null, IllegalStateException(message)) }

    private fun stop(message: String): Nothing {
        reportFault(message)
        throw checkNotNull(fault.get())
    }

    private fun encodeDelivery(stream: Int, encode: () -> ByteArray): ByteArray {
        encodingStream = stream
        try {
            val message = encode()
            throwIfFaulted() // A row codec may catch a refused call and finish writing.
            return message
        } catch (failure: Throwable) {
            stop("Stream $stream failed during delivery encoding: ${failure.javaClass.name}")
        } finally {
            encodingStream = null
        }
    }

    private fun deliver(observer: Observer, encode: () -> ByteArray) {
        if (observers[observer.stream] !== observer) return
        if (phase == Phase.Drain && ++deliveries > MAX_PER_TURN) {
            stop("Preview exceeded the delivery limit on stream ${observer.stream}.")
        }
        val bytes = encodeDelivery(observer.stream, encode)
        // Replay can nest before the drain and shares the drain's list-operation allowance.
        val previous = phase
        if (phase == Phase.Call) phase = Phase.Replay
        try {
            sink?.receive(observer.stream, ByteBuffer.wrap(bytes).asReadOnlyBuffer())
        } finally {
            phase = previous
        }
        throwIfFaulted()
    }

    private fun turn(action: () -> Unit) {
        checkOpen()
        if (phase != Phase.Idle) return action()
        phase = Phase.Call
        deliveries = 0
        listOperations = 0
        try {
            // An action can change state before throwing. Settle those changes in this turn too.
            val failure = runCatching(action).exceptionOrNull()
            try {
                drain()
            } catch (drainFailure: Throwable) {
                // Keep the action's failure as the cause the driver sees, as try-with-resources does.
                if (failure == null) throw drainFailure
                if (drainFailure !== failure) failure.addSuppressed(drainFailure)
            }
            failure?.let { throw it }
        } finally {
            phase = Phase.Idle
        }
    }

    private fun drain() {
        phase = Phase.Drain
        var rounds = 0
        while (queued.isNotEmpty() && !closed && fault.get() == null) {
            if (++rounds > 100) stop("Preview feedback exceeded 100 rounds on stream ${queued.first()}.")
            for (stream in queued.toList()) {
                queued.remove(stream)
                val observer = observers[stream] ?: continue
                observer.source.drain { encode -> deliver(observer, encode) }
            }
        }
    }

    /** Called by the owning connection, including after a preview fault. */
    internal fun disconnect() {
        checkOwner()
        checkOutsideValueCode()
        closed = true
        sink = null
        queued.clear()
        observers.clear()
        streams.clear()
        methods.clear()
    }

    private fun checkOwner() = check(Thread.currentThread() === owner) { "Use the preview port on its UI thread." }

    private fun checkOpen() {
        checkOwner()
        throwIfFaulted()
        check(!closed) { "The preview screen is closed." }
        checkOutsideValueCode()
    }

    internal fun checkOutsideValueCode() {
        readingMember?.let { stop("Cannot enter the preview port while decoding member $it.") }
        publishingStream?.let { stop("Cannot enter the preview port while publishing stream $it.") }
        encodingStream?.let { stop("Cannot enter the preview port while encoding stream $it.") }
    }

    private fun throwIfFaulted() {
        fault.get()?.let { throw it }
    }

    private companion object {
        const val MAX_PER_TURN = 1_000_000
    }
}
