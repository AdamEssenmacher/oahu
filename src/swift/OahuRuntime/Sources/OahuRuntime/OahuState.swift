import Foundation

extension OahuConnection {
    /// Opens a state or editable stream and returns its current value, which the port replays within this call.
    ///
    /// `read` decodes one whole value. The replay is the stream's first message to arrive: its value is
    /// ``OahuOpened/initial``, taken when the replay is decoded, so an open made while another stream's change is being
    /// applied has its value although the replay is applied after `openState` returns. The replay never calls the
    /// function that ``OahuOpened/onChange(_:)`` registers; each later value does, in arrival order. A value that
    /// arrives while the replay is being read, as when `read` runs a member that sends one, is a later value even
    /// though its decode finishes first: it is applied after the replay, and if the model has not registered yet, it
    /// is the value passed on when it does.
    ///
    /// A missing replay, a stream that ends or a screen that closes during it, and a value that does not decode are
    /// faults, as for every stream. In an app a fault stops the process, so `openState` returns only with a value. If a
    /// fault has stopped the connection when the port returns, which happens only where a test's stop returns, it
    /// traps.
    public func openState<V>(
        _ stream: Int32, read: @escaping (inout OahuReader) throws(OahuFormatError) -> V
    ) -> OahuOpened<V> {
        openCurrent(stream) { reader throws(StreamDecodeFailure) in
            let value = try StreamDecodeFailure.reading { () throws(OahuFormatError) in try read(&reader) }
            return { value }
        }
    }

    /// Opens a stream that has a current value, a state or a keyed list. The first message to arrive is the replay,
    /// fixed before `decode` runs, which may deliver another; each later one is a change.
    ///
    /// `decode` reads one message and returns how to get its value. The replay's must give it as soon as `decode`
    /// returns, as it is the opener's initial value. A change's is called when the change is applied, after every
    /// message that arrived before it has been decoded, so a value that depends on those, as a keyed list's rows do,
    /// can be worked out once they are. `finish` runs when the stream ends, after the target lets go of what it holds.
    func openCurrent<Value>(
        _ stream: Int32, finish: @escaping @MainActor () -> Void = {},
        decode: @escaping @MainActor (inout OahuReader) throws(StreamDecodeFailure) -> @MainActor () -> Value
    ) -> OahuOpened<Value> {
        let target = StateTarget<Value>(stream: stream, connection: self)
        open(
            stream: stream, requiresReplay: true,
            handler: StreamHandler(
                decode: { reader throws(StreamDecodeFailure) in
                    // The replay is the first message to arrive, fixed before `decode` runs, which may deliver another.
                    let isReplay = target.reserveReplay()
                    let value = try decode(&reader)
                    // The replay is the value the opener returns. Applying it changes nothing.
                    guard !isReplay else {
                        target.receiveInitial(value())
                        return {}
                    }
                    return { target.change(value()) }
                },
                finish: {
                    target.finish()
                    finish()
                }))
        // A fault during this open, or before it, leaves the connection stopped; only a test's stop returns here.
        guard !isClosed, let initial = target.takeInitial() else {
            fatalError(
                "Stream \(stream) has no current value: the connection had stopped on a fault when it was opened.")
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
    /// one is passed to `apply` within this call, applied as the connection applies a message. A message that arrives
    /// while it is applied, as when `apply` runs a member, is applied after it returns. Registered during another
    /// stream's change, the held value is applied at once, ahead of the messages that arrived after that change. Once
    /// the stream's unsubscribe has begun, or the screen has closed, `apply` is not called again, not even with the
    /// held value. The connection keeps `apply` until then, so it should capture its model weakly. Registering a second
    /// function for the same stream is a programming error and traps.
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
    // Whether a message has arrived: the first is the replay. Set when its decode starts, before `read` runs.
    private var replayReserved = false
    // The replay's value, kept only until the opener takes it. Value may itself be optional, so nil means only that
    // none is kept.
    private var initial: Value?
    private var apply: (@MainActor (Value) -> Void)?
    private var registered = false
    // The newest value applied before the model registered.
    private var held: Value?
    private var ended = false

    // Weak: the connection owns this target through the stream's handler.
    private weak var connection: OahuConnection?

    init(stream: Int32, connection: OahuConnection) {
        self.stream = stream
        self.connection = connection
    }

    /// Whether the message whose decode is starting is the replay: true for the first call only.
    func reserveReplay() -> Bool {
        defer { replayReserved = true }
        return !replayReserved
    }

    func receiveInitial(_ value: Value) {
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
        guard let value = held else { return }
        held = nil
        // Under the connection's apply ordering, so a value delivered while this one is applied, as by a member it
        // runs, is applied after it instead of being overwritten by it. The connection also skips it once the stream
        // has begun to end, before this target's finish has run; with no connection, no stream is open.
        connection?.runAsApply(stream) { apply(value) }
    }

    func finish() {
        ended = true
        apply = nil
        held = nil
    }
}
