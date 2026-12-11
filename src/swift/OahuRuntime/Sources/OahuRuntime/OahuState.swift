import Foundation

extension OahuConnection {
    /// Opens a state or editable stream and returns its current value, which the port replays within this call.
    ///
    /// `read` decodes one whole value. The replay is the stream's first message: its value is ``OahuOpened/initial``,
    /// taken when the replay is decoded, so an open made while another stream's change is being applied has its value
    /// although the replay is applied after `openState` returns. The replay never calls the function that
    /// ``OahuOpened/onChange(_:)`` registers; each later value does, in arrival order.
    ///
    /// A missing replay, a stream that ends or a screen that closes during it, and a value that does not decode are
    /// faults, as for every stream. In an app a fault stops the process, so `openState` returns only with a value. If a
    /// fault has stopped the connection when the port returns, which happens only where a test's stop returns, it
    /// traps.
    public func openState<V>(
        _ stream: Int32, read: @escaping (inout OahuReader) throws(OahuFormatError) -> V
    ) -> OahuOpened<V> {
        openCurrent(stream) { reader throws(StreamDecodeFailure) in
            try StreamDecodeFailure.reading { () throws(OahuFormatError) in try read(&reader) }
        }
    }

    /// Opens a stream that has a current value, a state or a keyed list, whose replay `decode` gives as the initial
    /// value and each later message as a change. `finish` runs when the stream ends, after the target lets go of what
    /// it holds.
    func openCurrent<Value>(
        _ stream: Int32, finish: @escaping @MainActor () -> Void = {},
        decode: @escaping @MainActor (inout OahuReader) throws(StreamDecodeFailure) -> Value
    ) -> OahuOpened<Value> {
        let target = StateTarget<Value>(stream: stream)
        open(
            stream: stream, requiresReplay: true,
            handler: StreamHandler(
                decode: { reader throws(StreamDecodeFailure) in
                    let value = try decode(&reader)
                    // The first message is the replay, the value the opener returns. Applying it changes nothing.
                    guard target.hasInitial else {
                        target.receiveInitial(value)
                        return {}
                    }
                    return { target.change(value) }
                },
                finish: {
                    target.finish()
                    finish()
                }))
        // A fault during this open, or before it, leaves the connection stopped; only a test's stop returns here.
        guard !isClosed, let initial = target.takeInitial() else {
            fatalError("Stream \(stream) has no current value: the connection stopped on a fault while opening it.")
        }
        return OahuOpened(initial: initial, target: target)
    }
}

/// A state's or keyed list's value when it was opened, and the way to hear of each later value.
public struct OahuOpened<Value> {
    /// The value the port replayed when the stream was opened.
    public let initial: Value
    private let target: StateTarget<Value>

    init(initial: Value, target: StateTarget<Value>) {
        self.initial = initial
        self.target = target
    }

    /// Registers the function that receives each value after ``initial``, in arrival order, on the main actor.
    ///
    /// Register it once, as soon as the model can store a value. A value applied before then is not lost: the newest
    /// one is passed to `apply` within this call. After the stream is unsubscribed or the screen closes, `apply` is not
    /// called again. The connection keeps `apply` until then, so it should capture its model weakly. Registering a
    /// second function for the same stream is a programming error and traps.
    @MainActor
    public func onChange(_ apply: @escaping @MainActor (Value) -> Void) {
        target.register(apply)
    }
}

/// Where the values of one stream with a current value, a state or a keyed list, go: held until the model registers,
/// then passed on.
@MainActor
final class StateTarget<Value> {
    let stream: Int32
    // Whether the replay has been decoded. Its value is kept only until the opener takes it.
    private(set) var hasInitial = false
    // Value may itself be optional, so nil means only that none is kept.
    private var initial: Value?
    private var apply: (@MainActor (Value) -> Void)?
    private var registered = false
    // The newest value applied before the model registered.
    private var held: Value?
    private var ended = false

    init(stream: Int32) {
        self.stream = stream
    }

    func receiveInitial(_ value: Value) {
        hasInitial = true
        initial = value
    }

    /// The replayed value, which the target then lets go, so the model alone keeps it.
    func takeInitial() -> Value? {
        defer { initial = nil }
        return initial
    }

    func change(_ value: Value) {
        guard !ended else { return }
        if let apply {
            apply(value)
        } else {
            held = value
        }
    }

    func register(_ apply: @escaping @MainActor (Value) -> Void) {
        // fatalError, not precondition, so an optimized build still says why it stopped.
        guard !registered else { fatalError("onChange was registered twice for stream \(stream).") }
        registered = true
        guard !ended else { return }
        self.apply = apply
        // In place before the held value goes out, so a value that arrives while it is applied is not held again.
        if let value = held {
            held = nil
            apply(value)
        }
    }

    func finish() {
        ended = true
        apply = nil
        held = nil
    }
}
