import Foundation

/// One screen's connection to its port: the sink that receives every stream, and the calls the model makes.
///
/// Create it on the main thread and use it there. The host owns the port until the screen closes; the connection
/// holds it weakly, because the managed exporter owns the sink. Each message is decoded whole, with its end checked,
/// before it is applied. A message that arrives while another is being applied is decoded at once and applied after
/// that one returns, in arrival order.
///
/// A broken rule of the seam is a fault. The connection reports it to the port once, synchronously on the thread
/// where it detected it, and then stops the process there with `fatalError`, without unwinding.
@MainActor
public final class OahuConnection: NSObject, OahuSink {
    private let faultLine: FaultLine
    private var registrations: [Int32: Registration] = [:]
    // Subscription order, which close unsubscribes in.
    private var order: [Int32] = []
    private var pending: [PendingApply] = []
    private var applying = false
    private var closed = false

    /// Connects to the port, which receives this connection as the screen's sink.
    public convenience init(port: OahuPort) {
        self.init(port: port, stop: { message in fatalError(message) })
    }

    /// `stop` runs after a fault has been reported. A test passes one that returns; the connection stays faulted.
    init(port: OahuPort, stop: @escaping @Sendable (String) -> Void) {
        faultLine = FaultLine(port: port, stop: stop)
        super.init()
        port.connect(self)
    }

    /// Whether the screen has closed or the connection has faulted. Either way, it calls the port no more.
    public var isClosed: Bool { closed || faultLine.isFaulted }

    /// Registers `handler` for the stream and subscribes it. The handler is in place before the port is called,
    /// so a replay delivered during the call is received.
    ///
    /// When `requiresReplay` is true, a subscribe during which no message for this stream arrived is a fault, and so
    /// is opening after close. Opening a stream that is already open is a fault. Returns whether the stream opened
    /// and, if required, received its replay; it returns false after a fault only when the stop returns, as in a
    /// test. After close or once the port is gone, an open that needs no replay does nothing and returns false.
    @discardableResult
    func open(stream: Int32, requiresReplay: Bool, handler: StreamHandler) -> Bool {
        guard !faultLine.isFaulted else { return false }
        guard registrations[stream] == nil else {
            fault("Stream \(stream) was opened while it is already open.")
            return false
        }
        if !closed, let port = faultLine.port {
            let registration = Registration(stream: stream, handler: handler)
            registrations[stream] = registration
            order.append(stream)
            port.subscribe(stream)
            guard !faultLine.isFaulted else { return false }
            if !requiresReplay || registration.received { return true }
        } else if !requiresReplay {
            return false
        }
        fault("Stream \(stream) received no current value during subscribe.")
        return false
    }

    /// Runs a member with the argument that `write` encodes. Each call encodes into its own buffer, so a nested call
    /// cannot overwrite an outer call's argument. After close, after a fault or once the port is gone, it does
    /// nothing. A refused write is a fault in the codec: the member does not run.
    public func run(_ member: Int32, _ write: (inout OahuWriter) throws(OahuWriteError) -> Void) {
        guard !isClosed, faultLine.port != nil else { return }
        let argument: [UInt8]
        do throws(OahuWriteError) {
            argument = try OahuWriter.encode(write)
        } catch {
            fault("Member \(member) has an argument the wire format refuses: \(error).")
            return
        }
        // The codec may have closed the screen.
        guard !isClosed, let port = faultLine.port else { return }
        argument.withUnsafeBytes { port.run(member, bytes: $0.baseAddress, length: $0.count) }
    }

    /// Ends the stream's handler at once, then detaches the stream from the port. A message that arrives for the
    /// stream while the port detaches it is ignored. Unsubscribing a stream that is not open does nothing.
    public func unsubscribe(_ stream: Int32) {
        guard !closed, let registration = registrations[stream], registration.isLive else { return }
        registration.isLive = false
        // A faulted connection calls the port no more, but its handlers still end.
        if !faultLine.isFaulted { faultLine.port?.unsubscribe(stream) }
        remove(registration)
        registration.handler.finish()
    }

    /// Closes the screen. The handlers end at once, then each stream's finishing step runs, then each stream is
    /// unsubscribed in the order it was subscribed, and the port is dropped. A second call does nothing.
    public func close() {
        guard !closed else { return }
        closed = true
        // A stream being unsubscribed when close begins is finished by that unsubscribe.
        let ending = order.compactMap { registrations[$0] }.filter(\.isLive)
        for registration in ending { registration.isLive = false }
        for registration in ending { registration.handler.finish() }
        if !faultLine.isFaulted, let port = faultLine.port {
            for registration in ending { port.unsubscribe(registration.stream) }
        }
        for registration in ending { remove(registration) }
        faultLine.dropPort()
    }

    /// Receives one message. Called on any other thread than the main thread, it is a fault.
    nonisolated public func receive(_ stream: Int32, bytes: UnsafeRawPointer?, length: Int) {
        guard Thread.isMainThread else {
            // Only the lock-guarded state can be read here. A closed screen has dropped its port.
            faultLine.raiseIfConnected("Stream \(stream) arrived off the main thread.")
            return
        }
        // The bytes are valid only during this call, so the copy that decoding reads is made here.
        let message = length >= 0 && (bytes != nil || length == 0)
            ? Array(UnsafeRawBufferPointer(start: bytes, count: length)) : nil
        MainActor.assumeIsolated { deliver(stream, message: message, length: length) }
    }

    private func deliver(_ stream: Int32, message: [UInt8]?, length: Int) {
        guard !isClosed, faultLine.port != nil else { return }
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

        var reader = OahuReader(message)
        let apply: StreamApply
        do throws(OahuFormatError) {
            apply = try registration.handler.decode(&reader)
            try reader.ensureEnd()
        } catch {
            fault("Stream \(stream) received a message that does not decode: \(error.reason) at byte \(error.offset).")
            return
        }
        registration.received = true
        pending.append(PendingApply(registration: registration, apply: apply))
        guard !applying else { return }
        applyPending()
    }

    private func applyPending() {
        applying = true
        defer {
            applying = false
            pending.removeAll(keepingCapacity: true)
        }
        var next = 0
        while next < pending.count {
            guard !faultLine.isFaulted else { return }
            let registration = pending[next].registration
            let apply = pending[next].apply
            next += 1
            // The stream may have been unsubscribed or the screen closed since the message arrived.
            guard !closed, registration.isLive, registrations[registration.stream] === registration else { continue }
            do throws(StreamApplyFailure) {
                try apply()
            } catch {
                fault("Stream \(registration.stream) could not apply a message: \(error.detail)")
                return
            }
        }
    }

    private func remove(_ registration: Registration) {
        guard registrations[registration.stream] === registration else { return }
        registrations[registration.stream] = nil
        order.removeAll { $0 == registration.stream }
    }

    private func fault(_ message: String) {
        faultLine.raise(message)
    }
}

/// Applies one decoded message. It runs after every message that arrived before it, and may refuse the message.
typealias StreamApply = @MainActor () throws(StreamApplyFailure) -> Void

/// A decoded message that cannot be applied, such as a keyed-list batch with an invalid operation.
struct StreamApplyFailure: Error {
    /// Positions and counts that identify the failure, never the content of a value.
    let detail: String
}

/// What the connection calls for one stream: each typed opener builds one.
struct StreamHandler {
    /// Decodes one whole message and returns how to apply it. It must not apply anything itself.
    let decode: @MainActor (inout OahuReader) throws(OahuFormatError) -> StreamApply
    /// Runs once when the stream is unsubscribed or the screen closes, after its last apply.
    let finish: @MainActor () -> Void

    init(
        decode: @escaping @MainActor (inout OahuReader) throws(OahuFormatError) -> StreamApply,
        finish: @escaping @MainActor () -> Void = {}
    ) {
        self.decode = decode
        self.finish = finish
    }
}

// A struct, not a tuple: a typed-throws function type as a generic argument needs macOS 15.
private struct PendingApply {
    let registration: Registration
    let apply: StreamApply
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

/// The state the fault path reads, which a call on another thread can reach: the port and the latch.
private final class FaultLine: @unchecked Sendable {
    private let lock = NSLock()
    private weak var port_: OahuPort?
    private var faulted = false
    private let stop: @Sendable (String) -> Void

    init(port: OahuPort, stop: @escaping @Sendable (String) -> Void) {
        port_ = port
        self.stop = stop
    }

    var port: OahuPort? { lock.withLock { port_ } }

    var isFaulted: Bool { lock.withLock { faulted } }

    func dropPort() { lock.withLock { port_ = nil } }

    /// Latches, reports to the port if there is one, then stops. A second fault does nothing.
    func raise(_ message: String) {
        let (first, port) = lock.withLock { () -> (Bool, OahuPort?) in
            defer { faulted = true }
            return (!faulted, port_)
        }
        guard first else { return }
        // Outside the lock: the port may call the sink back, and the host normally ends the process here.
        port?.reportFault(message)
        stop(message)
    }

    /// Raises the fault only while a port is connected, as a call to a closed screen is ignored.
    func raiseIfConnected(_ message: String) {
        let port = lock.withLock { () -> OahuPort? in
            guard !faulted, let port = port_ else { return nil }
            faulted = true
            return port
        }
        guard let port else { return }
        port.reportFault(message)
        stop(message)
    }
}
