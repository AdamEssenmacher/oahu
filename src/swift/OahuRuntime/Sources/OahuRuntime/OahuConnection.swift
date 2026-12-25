import Foundation

/// One screen's connection to its port: the sink that receives every stream, and the calls the model makes.
///
/// Create it on the main thread and use it there. The host owns the port until the screen closes; the connection
/// holds it weakly, because the managed exporter owns the sink. A preview port has no host, so the connection holds
/// it strongly until the screen closes, and the preview port holds the connection weakly. Each message is decoded whole, with its end checked,
/// before it is applied. A message that arrives while another is being applied is decoded at once and applied after
/// that one returns, in arrival order.
///
/// A broken rule of the seam is a fault. The connection reports it to the port once, synchronously on the thread
/// where it detected it, and then ends the process there with `abort()`, without unwinding. So does a fault a
/// codec stops on while the connection runs it, to decode a message or to write a member's argument.
///
/// A call run with ``runAwaited(_:_:)`` waits until the port says its work has completed, the screen closes, or a
/// fault's stop returns, whichever comes first, and nothing else ends the wait. Cancelling the task that awaits asks
/// the port to cancel the call, and does not end the wait.
@MainActor
public final class OahuConnection: NSObject, OahuSink {
    private let faultLine: FaultLine
    private var registrations: [Int32: Registration] = [:]
    // Subscription order, which close unsubscribes in.
    private var order: [Int32] = []
    // Messages in arrival order. Each takes its slot before it is decoded, so one delivered by a decoder applies
    // after the message being decoded.
    // Slots before `head` have been taken; the queue compacts as a drain goes and when it ends.
    private var pending: [Slot?] = []
    private var head = 0
    private var applying = false
    // Whether a delivery is running, and how many messages its outermost call has applied. A sink call and a held
    // value's apply each start one, or join the one in progress.
    private var delivering = false
    private var taken = 0
    private var closed = false
    // The id of the last call run awaited. Ids start at 1 and are never reused.
    private var lastCall: Int64 = 0
    // A preview has no host to own its port, so the connection keeps it until close. The port holds this connection
    // weakly, so the model alone keeps both.
    private var previewPort: OahuPreviewPort?

    /// Connects to the port, which receives this connection as the screen's sink.
    public convenience init(port: OahuPort) {
        self.init(port: port, stop: { message in endProcess(message) })
    }

    /// Connects to a preview port, which receives this connection as the screen's sink. The connection keeps the
    /// port alive until the screen closes. A fault is reported to the port, which keeps it, and then ends the process
    /// with its message.
    public convenience init(previewPort: OahuPreviewPort) {
        self.init(port: previewPort, stop: previewPort.stop)
    }

    /// `stop` runs after a fault has been reported. A test passes one that returns; the connection stays faulted.
    init(port: OahuPort, stop: @escaping @Sendable (String) -> Void) {
        faultLine = FaultLine(port: port, stop: stop)
        previewPort = port as? OahuPreviewPort
        super.init()
        CodecRun.unmarked { port.connect(self) }
    }

    /// The length of the queue's storage, taken slots included, for tests of its compaction.
    var queueStorageCount: Int { pending.count }

    /// Whether the screen has closed or the connection has faulted. After close the connection calls the port only
    /// to report a fault, and after a fault not at all.
    public var isClosed: Bool { closed || faultLine.isFaulted }

    /// Installs `handler` for the stream and subscribes it. The handler is in place before the port is called,
    /// so a replay delivered during the call is received.
    ///
    /// These are faults: opening after the screen closed, opening a stream that is already open or still ending,
    /// opening after the port was released, and, when `requiresReplay` is true, a subscribe during which no message
    /// for the stream arrived or after whose replay the stream had ended or the screen had closed.
    ///
    /// In an app a fault stops the process, so `open` returns only with the stream open and, if required, its
    /// replay received. It returns after a fault only when the stop returns, as in a test, and a typed opener must
    /// then end the process itself rather than go on without a value. A handler that `open` does not install, after a
    /// fault or because of one, is finished before `open` returns. A handler installed before a fault is finished by a
    /// later `unsubscribe(_:)` or `close()`.
    func open(stream: Int32, requiresReplay: Bool, handler: StreamHandler) {
        CodecRun.unmarked {
            guard !faultLine.isFaulted else { return handler.finish() }
            // Closed first: a finishing step that close runs may reopen its own stream, which is still registered.
            if closed {
                fault("Stream \(stream) was opened after the screen closed.")
                return handler.finish()
            }
            if let existing = registrations[stream] {
                fault(existing.isLive
                    ? "Stream \(stream) was opened while it is already open."
                    : "Stream \(stream) was opened while it is still ending.")
                return handler.finish()
            }
            guard let port = faultLine.port else {
                fault("Stream \(stream) was opened after its port was released.")
                return handler.finish()
            }
            let registration = Registration(stream: stream, handler: handler)
            registrations[stream] = registration
            order.append(stream)
            port.subscribe(stream)
            guard requiresReplay, !faultLine.isFaulted else { return }
            if closed {
                fault("The screen closed during stream \(stream)'s replay.")
            } else if !registration.isLive {
                fault("Stream \(stream) ended during its replay.")
            } else if !registration.received {
                fault("Stream \(stream) received no current value during subscribe.")
            }
        }
    }

    /// Runs a member with the argument that `write` encodes. Each call encodes into its own buffer, so a nested call
    /// cannot overwrite an outer call's argument. After close, after a fault or once the port is gone, it does
    /// nothing. A refused write is a fault in the codec: the member does not run.
    public func run(_ member: Int32, _ write: (inout OahuWriter) throws(OahuWriteError) -> Void) {
        CodecRun.unmarked {
            guard !isClosed, faultLine.port != nil else { return }
            let argument: [UInt8]
            do throws(OahuWriteError) {
                argument = try CodecRun.marking(self, .encoding(member: member)) { () throws(OahuWriteError) in
                    try OahuWriter.encode(write)
                }
            } catch {
                fault("Member \(member) has an argument the wire format refuses: \(error).")
                return
            }
            // The codec may have closed the screen or caused a fault.
            guard !isClosed, let port = faultLine.port else { return }
            argument.withUnsafeBytes { port.run(member, bytes: $0.baseAddress, length: $0.count) }
        }
    }

    /// Runs a member as ``run(_:_:)`` does, and returns once its work has completed.
    ///
    /// The member's work is over when the port says so: at once for a method that returns nothing, an edit, a method
    /// that threw, a `Task` that had already ended and a call the exporter refused as a fault, and otherwise when the
    /// method's `Task` ends, after what it changed before then has been delivered. The one exception is a C# event
    /// source that holds occurrences for its first observer: what it holds, and what it publishes while it waits to
    /// release them, arrive after its release, which can come after the completion. The call returns, without waiting,
    /// in every case where ``run(_:_:)`` does nothing: after close, after a fault, once the port is gone, and after a
    /// refused write, which is a fault. It also returns, without the member having completed, when the screen closes
    /// while it waits, and when a fault's stop returns, as in a test, except after a fault a codec stops on, such as
    /// one in this call's argument's writer, which the codec follows by ending the process even when the stop returns.
    /// It says nothing about the outcome: a method that failed has completed too, and its failure is the host's to
    /// hear.
    ///
    /// Where the code after the `await` runs depends on whether the call waited. When it did not, because the port
    /// answered that the work was already over or the call did nothing, it returns without suspending, after the port
    /// call has returned, and the code after the `await` can run in the same turn of the main actor. So a call
    /// started inside a delivery, as with `Task.immediate`, that the port answers at once returns before that delivery
    /// has finished, and what the member changed arrives when the delivery ends, as for ``run(_:_:)``. When the call
    /// waited, the code after the `await` runs in a later turn, never inside the call that completed it or the close
    /// that ended it. By then more may have been delivered, and the screen may have closed.
    ///
    /// Cancelling the task that awaits asks the port to cancel the call, with ``OahuPort/cancel(_:)``, once, in a
    /// later turn of the main actor, never inside the cancel. The call goes on waiting until it completes or the
    /// screen closes, as above: a C# method that takes a cancellation token sees its token cancelled and decides when
    /// its `Task` ends, and a method that takes none is not affected. No cancel is sent for a call that has completed
    /// or returned by that turn, on a closed screen, after a fault, or once the port is gone. A task already cancelled
    /// when it calls still runs the member, and the cancel follows if the call waits. A waiting call keeps the
    /// connection alive until it returns; a cancel on its way keeps neither the connection nor the port.
    public func runAwaited(_ member: Int32, _ write: (inout OahuWriter) throws(OahuWriteError) -> Void) async {
        // Both scopes run synchronously, before the call can suspend, so each puts back the mark it found before the
        // `await` can return: no mark is held across it.
        let started = CodecRun.unmarked { () -> (argument: [UInt8], call: Int64)? in
            guard !isClosed, faultLine.port != nil else { return nil }
            let argument: [UInt8]
            do throws(OahuWriteError) {
                argument = try CodecRun.marking(self, .encoding(member: member)) { () throws(OahuWriteError) in
                    try OahuWriter.encode(write)
                }
            } catch {
                fault("Member \(member) has an argument the wire format refuses: \(error).")
                return nil
            }
            // The codec may have closed the screen or caused a fault.
            guard !isClosed, faultLine.port != nil else { return nil }
            lastCall += 1
            return (argument, lastCall)
        }
        guard let (argument, call) = started else { return }
        // The handler runs once, on the thread that cancels the task, or here, before the operation, for a task
        // already cancelled. It only hops to the main actor, always, even from the main thread: a cancel sent at once
        // could reach C# inside a SwiftUI update, a decode, an apply, or the port's own run of this call. The main
        // actor runs the hop after the job that runs this, unless a nested turn of the main run loop runs it sooner,
        // so a task already cancelled has its member run first, and the hop finds the call waiting if the port
        // answered false. The hop holds the connection weakly and takes the port only when it runs, so a cancel on its
        // way keeps neither alive.
        await withTaskCancellationHandler(
            operation: {
                await withCheckedContinuation { (continuation: CheckedContinuation<Void, Never>) in
                    CodecRun.unmarked {
                        // The port is taken only here, so the waiting call does not keep it alive, as the connection
                        // does not. Registered before the port is called, so a close, a fault or a completion during
                        // the call finds it. A waiter is resumed only by whoever takes it out of the table, so it is
                        // resumed once.
                        guard let port = faultLine.port, faultLine.wait(call, continuation) else {
                            return continuation.resume()
                        }
                        let completed = argument.withUnsafeBytes {
                            port.run(member, call: call, bytes: $0.baseAddress, length: $0.count)
                        }
                        if completed { faultLine.takeWaiter(call)?.resume() }
                    }
                }
            },
            onCancel: { @Sendable [weak self] in
                Task { @MainActor [weak self] in self?.cancelIfWaiting(call) }
            },
            isolation: #isolation)
    }

    /// Asks the port to cancel `call`, if it is still waiting: not after it has completed or returned, on a closed
    /// screen, after a fault, or once the port is gone. The waiter stays in the table, and the call goes on waiting.
    /// The hop of a cancelled task's call makes this entry in a turn of its own; a nested turn of the main run loop, as
    /// a modal one runs, can make it inside other work, which is why it clears the codec mark as every entry does.
    func cancelIfWaiting(_ call: Int64) {
        CodecRun.unmarked {
            guard !isClosed, let port = faultLine.port, faultLine.isWaiting(call) else { return }
            port.cancel(call)
        }
    }

    /// Ends the stream's handler at once, then detaches the stream from the port. A message that arrives for the
    /// stream while the port detaches it is ignored. Unsubscribing a stream that is not open does nothing.
    public func unsubscribe(_ stream: Int32) {
        CodecRun.unmarked {
            guard !closed, let registration = registrations[stream], registration.isLive else { return }
            registration.isLive = false
            // A faulted connection calls the port no more, but its handlers still end.
            if !faultLine.isFaulted { faultLine.port?.unsubscribe(stream) }
            remove(registration)
            registration.handler.finish()
        }
    }

    /// Closes the screen. The handlers end at once, then each stream's finishing step runs, then each stream is
    /// unsubscribed in the order it was subscribed. After that the port is called only to report a fault, such as
    /// an open after close. A second call does nothing.
    public func close() {
        CodecRun.unmarked {
            guard !closed else { return }
            closed = true
            faultLine.markClosed()
            // A stream being unsubscribed when close begins is finished by that unsubscribe.
            let ending = order.compactMap { registrations[$0] }.filter(\.isLive)
            for registration in ending { registration.isLive = false }
            for registration in ending { registration.handler.finish() }
            if !faultLine.isFaulted, let port = faultLine.port {
                for registration in ending { port.unsubscribe(registration.stream) }
            }
            for registration in ending { remove(registration) }
            // Messages decoded but not yet applied, of every stream, are dropped with their registrations.
            clearPending()
            // Whoever else holds a preview port keeps it, and the fault path still reaches it then.
            previewPort = nil
            // Calls still waiting return. One that suspended runs its code in a later turn; one whose port call this
            // close is inside goes on when that port call returns. Either way this close has finished by then.
            faultLine.resumeWaiters()
        }
    }

    /// Receives one message. Called on any other thread than the main thread, it is a fault.
    nonisolated public func receive(_ stream: Int32, bytes: UnsafeRawPointer?, length: Int) {
        guard Thread.isMainThread else {
            // Only the lock-guarded state can be read here. A closed screen ignores the call.
            faultLine.raiseIfConnected("Stream \(stream) arrived off the main thread.")
            return
        }
        // The bytes are valid only during this call, so the copy that decoding reads is made here. A length beyond
        // the buffer breaks the caller's side of the sink's contract and cannot be detected.
        let message = length >= 0 && (bytes != nil || length == 0)
            ? Array(UnsafeRawBufferPointer(start: bytes, count: length)) : nil
        MainActor.assumeIsolated { CodecRun.unmarked { deliver(stream, message: message, length: length) } }
    }

    /// Is told that a call run with ``runAwaited(_:_:)`` has completed, and lets it return. Called on any other thread
    /// than the main thread, it is a fault. On a closed screen, or once the port is gone, it is ignored, as a late
    /// message is. A completion for an id that is not waiting is a fault.
    nonisolated public func complete(_ call: Int64) {
        guard Thread.isMainThread else {
            // Only the lock-guarded state can be read here. A closed screen ignores the call.
            faultLine.raiseIfConnected("Call \(call) completed off the main thread.")
            return
        }
        MainActor.assumeIsolated { CodecRun.unmarked { completed(call) } }
    }

    private func completed(_ call: Int64) {
        guard !isClosed, faultLine.port != nil else { return }
        guard let waiter = faultLine.takeWaiter(call) else {
            return fault("Call \(call) completed, but no call with that id is waiting.")
        }
        waiter.resume()
    }

    private func deliver(_ stream: Int32, message: [UInt8]?, length: Int) {
        guard !isClosed, faultLine.port != nil else { return }
        let started = beginDelivery()
        defer { endDelivery(started) }
        guard let message else {
            fault(length < 0
                ? "Stream \(stream) arrived with a negative length, \(length)."
                : "Stream \(stream) arrived with null bytes and a length of \(length).")
            return
        }
        guard let registration = registrations[stream] else {
            fault("Stream \(stream) received a message but is not open.")
            return
        }
        // A stream being unsubscribed ignores its messages.
        guard registration.isLive else { return }

        guard enqueue(message, for: registration) else { return }
        guard !applying else { return }
        applyPending()
    }

    /// Takes the message's slot in arrival order, then decodes the message into it, or abandons the slot. Returns
    /// false after a fault. A separate function, so that while the queue runs only the queue holds the slot and
    /// its decoded apply, and a value the apply holds is released when the drain takes it or drops the queue.
    private func enqueue(_ message: [UInt8], for registration: Registration) -> Bool {
        let slot = Slot(registration)
        pending.append(slot)
        // A refusal is reported here, inside the delivery that carried the message, even when it is nested.
        var reader = OahuReader(message)
        let apply: StreamApply
        do throws(StreamDecodeFailure) {
            // A codec fault the decode stops on is reported through this connection; see CodecFaults.swift.
            let purpose = CodecRun.Purpose.decoding(stream: registration.stream)
            apply = try CodecRun.marking(self, purpose) { () throws(StreamDecodeFailure) in
                try registration.handler.decode(&reader)
            }
            try StreamDecodeFailure.reading { () throws(OahuFormatError) in try reader.ensureEnd() }
        } catch {
            switch error {
            case .format(let error):
                let place = "\(error.reason) at byte \(error.offset)"
                fault("Stream \(registration.stream) received a message that does not decode: \(place).")
            case .refused(let detail):
                fault("Stream \(registration.stream) refused a message: \(detail)")
            }
            return false
        }
        // A fault during the decode has already emptied the queue.
        guard !faultLine.isFaulted else { return false }
        if registration.isLive {
            registration.received = true
            slot.apply = apply
        } else {
            // The decoder ended its stream or closed the screen. Messages queued behind this one must not wait for it.
            slot.isAbandoned = true
        }
        return true
    }

    /// Runs `apply` for `stream` as the connection runs a message's apply, for a value a typed opener holds until the
    /// model registers. A message that arrives while it runs is decoded at once and applied after it returns, in
    /// arrival order. Called during another apply, it runs at once, inside that one, ahead of the messages queued
    /// behind it, which arrived later.
    ///
    /// It does nothing once the stream has begun to end, as an apply waiting in the queue is then skipped: during its
    /// unsubscribe, after it, and once the screen has closed or the connection has faulted. The stream's handler may
    /// not have been finished yet, as while the port detaches it. A stream number names one opening here, because a
    /// stream cannot be opened again until its handler has been finished.
    ///
    /// The held value's apply is a delivery, as a sink call is: called outside one it starts a delivery, and it counts
    /// as one message toward the limit on messages one delivery applies.
    func runAsApply(_ stream: Int32, _ apply: StreamApply) {
        CodecRun.unmarked {
            guard !isClosed, registrations[stream]?.isLive == true else { return }
            let started = beginDelivery()
            defer { endDelivery(started) }
            guard countApply(of: stream) else { return }
            guard !applying else { return apply() }
            applying = true
            apply()
            applying = false
            applyPending()
        }
    }

    /// Starts a delivery, unless one is in progress, which this call then joins. The limit on applied messages counts
    /// per outermost delivery, as the managed loop counts per turn, so only a call that starts one resets the count.
    /// Every entry point that can apply messages, a sink call or a held value's apply, begins with it. Returns whether
    /// this call started the delivery, to pass to ``endDelivery(_:)``.
    private func beginDelivery() -> Bool {
        guard !delivering else { return false }
        delivering = true
        taken = 0
        return true
    }

    private func endDelivery(_ started: Bool) {
        if started { delivering = false }
    }

    /// Counts one applied message of `stream` toward the delivery's limit. Past the limit, it faults, naming the
    /// stream, and returns false. Bounds feedback, such as a handler that reopens its stream on every replay, as a
    /// delivery turn does.
    private func countApply(of stream: Int32) -> Bool {
        taken += 1
        guard taken > maxAppliesPerDelivery else { return true }
        fault(applyLimitMessage(stream: stream))
        return false
    }

    /// Applies from the front of the queue until it is empty or its front is still being decoded further down the
    /// stack; the delivery decoding that message applies the queue when its decode returns.
    private func applyPending() {
        applying = true
        defer {
            applying = false
            compactPending()
        }
        while head < pending.count, let slot = pending[head] {
            guard !faultLine.isFaulted else { return clearPending() }
            // A fault empties the queue, so an empty slot that was not abandoned is still being decoded.
            guard slot.apply != nil || slot.isAbandoned else { return }
            // Every message taken counts, a replay or one whose stream has ended included.
            guard countApply(of: slot.registration.stream) else { return }
            pending[head] = nil
            head += 1
            // Taken slots hold nothing, so dropping them here runs no deinitializer.
            if head >= minCompaction, head * 2 >= pending.count {
                pending.removeFirst(head)
                head = 0
            }
            // Unsubscribe and close mark a registration dead before removing it, so this covers a stream that ended,
            // was reopened, or whose screen closed since the message arrived.
            guard slot.registration.isLive, let apply = slot.apply else { continue }
            apply()
        }
    }

    // Drops the taken slots once they are at least half the queue, so each slot is moved a bounded number of times.
    private func compactPending() {
        if head == pending.count {
            clearPending()
        } else if head * 2 >= pending.count {
            pending.removeFirst(head)
            head = 0
        }
    }

    /// Empties the queue. The dropped slots are released only after the queue is consistent again, so a
    /// deinitializer they run that calls back in finds an empty queue, not one being changed.
    private func clearPending() {
        let dropped = pending
        pending = []
        head = 0
        withExtendedLifetime(dropped) {}
    }

    private func remove(_ registration: Registration) {
        guard registrations[registration.stream] === registration else { return }
        registrations[registration.stream] = nil
        order.removeAll { $0 == registration.stream }
    }

    /// Raises a fault its preview port found, as the connection raises its own: latched, reported to the port, then
    /// stopped, once.
    func raisePreviewFault(_ message: String) {
        fault(message)
    }

    /// Raises a fault a codec this connection runs stopped on, as the connection raises its own: latched, reported to
    /// the port, then stopped, once. The codec ends the process after it if the stop returns.
    func raiseCodecFault(_ message: String) {
        fault(message)
    }

    /// Stops this connection because its preview port refused it, which the port has recorded itself: latched and
    /// stopped once, as for any fault, but not reported, so the port's own screen is not taken to have faulted.
    func stopRefusedByPreviewPort(_ message: String) {
        fault(message, reportingToPort: false)
    }

    private func fault(_ message: String, reportingToPort: Bool = true) {
        CodecRun.unmarked {
            faultLine.raise(message, reportingToPort: reportingToPort)
            // Only now, latched and reported, does the queue release its values: a deinitializer that runs a member or
            // otherwise calls back in finds the connection refusing calls, and the port has had the report first.
            clearPending()
        }
    }
}

/// The managed loop's limit on observer deliveries in one turn, applied to the messages of one outermost sink call.
let maxAppliesPerDelivery = 1_000_000

/// The fault for a delivery that would apply more than `limit` messages, in the text Kotlin's connection reports.
func applyLimitMessage(stream: Int32, limit: Int = maxAppliesPerDelivery) -> String {
    "Stream \(stream) exceeded the limit of \(groupedThousands(limit)) messages applied in one delivery."
}

/// Writes a count with a comma between each group of three digits, as 1,000,000, whatever the device's locale.
func groupedThousands(_ count: Int) -> String {
    let digits = String(count.magnitude)
    var grouped = ""
    for (index, digit) in digits.enumerated() {
        if index > 0, (digits.count - index) % 3 == 0 { grouped.append(",") }
        grouped.append(digit)
    }
    return count < 0 ? "-" + grouped : grouped
}

// The fewest taken slots worth dropping while a drain runs.
private let minCompaction = 1_024

/// Applies one decoded message. It runs after every message that arrived before it, and cannot refuse it.
typealias StreamApply = @MainActor () -> Void

/// Why a handler could not decode a message: the bytes were malformed, or the handler refused the value.
enum StreamDecodeFailure: Error {
    case format(OahuFormatError)
    /// Positions, counts and reasons that identify the refusal, never the content of a value.
    case refused(String)

    /// Runs reader code, turning its format error into this failure.
    static func reading<Value>(
        _ read: () throws(OahuFormatError) -> Value
    ) throws(StreamDecodeFailure) -> Value {
        do throws(OahuFormatError) {
            return try read()
        } catch {
            throw .format(error)
        }
    }
}

/// What the connection calls for one stream: each typed opener builds one.
///
/// `decode` runs inside the `receive` call that carried the message, and `apply` later, after every message that
/// arrived before it. So a check that can refuse a message must run in `decode`, where a refusal is reported inside
/// that delivery. A handler that checks against state, as a keyed list checks a batch, checks against its own
/// projected copy: the applied state with every message it has decoded but not yet applied carried forward.
///
/// A typed opener takes a stream's initial value from `decode`, when the replay arrives, not from `apply`: an open
/// made during an apply returns before its replay is applied.
struct StreamHandler {
    /// Decodes one whole message and returns how to apply it. It must not change what the screen shows.
    let decode: @MainActor (inout OahuReader) throws(StreamDecodeFailure) -> StreamApply
    /// Runs once: when the stream is unsubscribed, when the screen closes, or when `open` does not install the
    /// handler. No apply follows it.
    let finish: @MainActor () -> Void

    init(
        decode: @escaping @MainActor (inout OahuReader) throws(StreamDecodeFailure) -> StreamApply,
        finish: @escaping @MainActor () -> Void = {}
    ) {
        self.decode = decode
        self.finish = finish
    }
}

/// One message's place in the queue, taken when its delivery begins and filled when its decode succeeds.
@MainActor
private final class Slot {
    let registration: Registration
    // Nil while the message is being decoded, and for good once it is abandoned.
    var apply: StreamApply?
    // Set when the decoder ended the message's stream or closed the screen, so the queue can pass the slot.
    var isAbandoned = false

    init(_ registration: Registration) { self.registration = registration }
}

@MainActor
private final class Registration {
    let stream: Int32
    let handler: StreamHandler
    // False once unsubscribe or close has begun: its messages are then ignored and its applies skipped.
    var isLive = true
    // Whether a message for it has arrived, which the replay check reads.
    var received = false

    init(stream: Int32, handler: StreamHandler) {
        self.stream = stream
        self.handler = handler
    }
}

/// The state the fault path reads, which a call on another thread can reach: the port, the latch, whether the screen
/// has closed, and the calls waiting for their completion, which a fault's stop that returns lets go. The port stays
/// here after close so a later fault can still be reported.
private final class FaultLine: @unchecked Sendable {
    private let lock = NSLock()
    private weak var port_: OahuPort?
    private var faulted = false
    private var closed = false
    // Calls run awaited that have not returned, by id. A waiter leaves the table before it is resumed, under the lock,
    // and is resumed outside it, so it is resumed once, and never while the lock is held.
    private var waiters: [Int64: CheckedContinuation<Void, Never>] = [:]
    private let stop: @Sendable (String) -> Void

    init(port: OahuPort, stop: @escaping @Sendable (String) -> Void) {
        port_ = port
        self.stop = stop
    }

    var port: OahuPort? { lock.withLock { port_ } }

    var isFaulted: Bool { lock.withLock { faulted } }

    func markClosed() { lock.withLock { closed = true } }

    /// Adds a waiter for `call`, unless the screen has closed or the connection has faulted. Returns whether it did.
    func wait(_ call: Int64, _ waiter: CheckedContinuation<Void, Never>) -> Bool {
        lock.withLock {
            guard !faulted, !closed else { return false }
            waiters[call] = waiter
            return true
        }
    }

    /// Takes the waiter for `call` out of the table, for its caller to resume, or returns nil if there is none.
    func takeWaiter(_ call: Int64) -> CheckedContinuation<Void, Never>? {
        lock.withLock { waiters.removeValue(forKey: call) }
    }

    /// Whether `call` has a waiter in the table, which stays there.
    func isWaiting(_ call: Int64) -> Bool {
        lock.withLock { waiters[call] != nil }
    }

    /// Takes every waiter out of the table and resumes them, in the order their calls were made.
    func resumeWaiters() {
        let taken = lock.withLock { () -> [CheckedContinuation<Void, Never>] in
            defer { waiters = [:] }
            return waiters.sorted { $0.key < $1.key }.map(\.value)
        }
        for waiter in taken { waiter.resume() }
    }

    /// Latches, reports to the port if it is still alive, then stops. A second fault does nothing. If the stop
    /// returns, as in a test, the calls still waiting return.
    func raise(_ message: String, reportingToPort: Bool = true) {
        let (first, port) = lock.withLock { () -> (Bool, OahuPort?) in
            defer { faulted = true }
            return (!faulted, port_)
        }
        guard first else { return }
        // Outside the lock: the port may call the sink back, and the host normally ends the process here.
        if reportingToPort { port?.reportFault(message) }
        stop(message)
        resumeWaiters()
    }

    /// Raises the fault only while the screen is open and its port alive, as a message to a closed screen is ignored.
    func raiseIfConnected(_ message: String) {
        let port = lock.withLock { () -> OahuPort? in
            guard !faulted, !closed, let port = port_ else { return nil }
            faulted = true
            return port
        }
        guard let port else { return }
        port.reportFault(message)
        stop(message)
        resumeWaiters()
    }
}
