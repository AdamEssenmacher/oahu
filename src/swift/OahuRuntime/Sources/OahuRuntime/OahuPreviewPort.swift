import Foundation

/// A port with no C# behind it: it plays one screen's exporter from values the preview gives, for a SwiftUI preview
/// or an app's test.
///
/// Give each state its value and each keyed list its rows, and answer the members that should do something, then
/// create the screen's connection with ``OahuConnection/init(previewPort:)``. The connection keeps the port alive
/// until the screen closes, and the port holds the connection weakly, so the model alone keeps both.
///
/// Every value goes through the sink as the exporter's would: the port writes it with the same codecs and delivers
/// the bytes through ``OahuSink/receive(_:bytes:length:)``, synchronously, so the screen decodes, checks and applies
/// it as it does in an app. On subscribe the port replays what it has for the stream within the call: a state's
/// value, or a keyed list's rows as a clear followed by an insert of each row at the end. An events stream has no
/// replay. A state or keyed list the preview gave nothing for gets no replay, which the connection reports as a
/// fault naming the stream.
///
/// A value given while its stream is subscribed is delivered at once; one given while it is not is kept for the
/// next subscribe, and an occurrence is dropped. After the stream is unsubscribed or the screen closes, the screen
/// receives nothing more, as from an exporter whose late message the screen ignores.
///
/// A state value whose bytes equal the stream's current value's changes nothing and is not delivered, as C# delivers
/// no value equal to the last. C# compares values with `EqualityComparer<T>.Default`, and the port compares bytes,
/// which differ only here: a double's 0.0 and -0.0, and two NaNs with different bits, are equal in C# but have
/// different bytes, so the port delivers the change where C# would not; two instants in the same millisecond are
/// different `Date`s with the same bytes, so the port delivers nothing where C# would deliver a message the screen
/// already has. Strings (ordinal in C#, with no lone surrogate in Swift), colors, booleans, integers, records, unions,
/// lists and nullable values compare the same both ways, field by field. Occurrences are always delivered, and an
/// empty batch is never sent, as in C#.
///
/// The port learns a stream's kind from what it is given: a value from ``setState(_:_:)``, rows from
/// ``setRows(_:_:writeRow:)``, and nothing for an events stream. So until a stream has a value or rows, the port
/// cannot tell an events stream from a state: ``setState(_:_:)`` on a subscribed events stream is delivered as an
/// occurrence, and ``emit(_:_:)`` on a state given no value, while it is not subscribed, is dropped. A generated
/// preview handle calls each stream only by its kind, so neither can happen through one.
///
/// A fault the connection detects is reported here: the port keeps the first report in ``reportedFault`` and
/// returns, and the connection then stops with `fatalError`, so the preview shows the message rather than going
/// on without a value. A broken rule the port detects in what the preview gives it, such as a keyed-list batch that
/// breaks a batch rule or a value the wire format refuses, goes through the connection's fault path once the port
/// is connected, so the connection is stopped too, and is reported and stops the same way. A preview writer, row key
/// or member reader that calls the port is a fault, and nothing it wrote is used. After a fault the port does
/// nothing more.
///
/// Use it on the main actor. A port belongs to one screen.
@MainActor
public final class OahuPreviewPort: NSObject, @preconcurrency OahuPort {
    // Weak: the connection holds this port strongly, so a strong sink would keep both alive.
    private weak var sink: OahuSink?
    private var connected = false
    private var values: [Int32: PreviewValue] = [:]
    private var subscribed: Set<Int32> = []
    private var members: [Int32: PreviewMember] = [:]
    private var history: [OahuPreviewCall] = []
    // What preview code is running inside the port: a writer, or a member's reader. It must not call the port.
    private var running: String?
    private let fault = PreviewFault()
    /// Runs after a fault has been reported, for the port's own faults and for the faults of a connection created
    /// with ``OahuConnection/init(previewPort:)``.
    nonisolated let stop: @Sendable (String) -> Void

    /// A port that holds nothing yet. A fault stops the process with `fatalError`.
    public convenience override init() {
        self.init(stop: { message in fatalError(message) })
    }

    /// `stop` runs after a fault has been reported. A test passes one that returns; the port stays faulted.
    init(stop: @escaping @Sendable (String) -> Void) {
        self.stop = stop
        super.init()
    }

    /// The first fault reported to the port, by the connection or by the port itself, or nil if there has been none.
    nonisolated public var reportedFault: String? { fault.message }

    /// Each member the screen ran, in order, with its argument bytes, whether or not a handler answered it.
    public var calls: [OahuPreviewCall] { history }

    // MARK: Values

    /// Gives a state or editable stream its value, which `write` encodes as one whole message. The value is the
    /// stream's replay from now on, and if the stream is subscribed it is delivered at once. A value whose bytes equal
    /// the stream's current value's changes nothing and is not delivered, as C# delivers no equal value; the type's
    /// notes list where byte equality and C# equality differ.
    public func setState(_ stream: Int32, _ write: (inout OahuWriter) throws(OahuWriteError) -> Void) {
        guard enter("setting stream \(stream)") else { return }
        if let value = values[stream], case .rows = value {
            return fail("Stream \(stream) is a keyed list, so it has rows, not a state value.")
        }
        guard let message = encode(stream, write) else { return }
        // An equal value changes nothing, as in C#. Equal here means the same bytes; see the type's notes.
        if case .state(let held) = values[stream], held == message { return }
        values[stream] = .state(message)
        if subscribed.contains(stream) { deliver(stream, message) }
    }

    /// Sends one occurrence of an events stream, which `write` encodes as one whole message, if the stream is
    /// subscribed. With no subscriber the occurrence is dropped and `write` does not run.
    public func emit(_ stream: Int32, _ write: (inout OahuWriter) throws(OahuWriteError) -> Void) {
        guard enter("emitting on stream \(stream)") else { return }
        if values[stream] != nil {
            return fail("Stream \(stream) has a current value, so it is not an events stream.")
        }
        guard subscribed.contains(stream), let message = encode(stream, write) else { return }
        deliver(stream, message)
    }

    /// Gives a keyed list its rows, which `writeRow` encodes. The rows are the stream's replay from now on, and if
    /// the stream is subscribed they are delivered at once as one batch: a clear, then an insert of each row at the
    /// end. Rows of another type replace the ones before.
    public func setRows<Row: OahuKeyedRow>(
        _ stream: Int32, _ rows: [Row], writeRow: @escaping (inout OahuWriter, Row) throws(OahuWriteError) -> Void
    ) {
        guard enter("setting stream \(stream)") else { return }
        if let value = values[stream], case .state = value {
            return fail("Stream \(stream) is a state, so it has a value, not rows.")
        }
        let target = PreviewRows<Row>(writeRow: writeRow)
        let current = (values[stream]?.rows as? PreviewRows<Row>)?.list
        send(replayOperations(rows), on: stream, to: target, from: current)
    }

    /// Sends one batch of a keyed list, checked against the rows the port holds with the connection's batch rules,
    /// in order, the way the connection checks it. `writeRow` encodes the inserted and replacing rows.
    ///
    /// An accepted batch changes the rows the port replays and, if the stream is subscribed, is delivered at once.
    /// A batch that breaks a rule changes nothing of the port's rows. If the stream is subscribed and the batch can
    /// be written, it is delivered as it is, so the connection refuses it, reports it and stops, as in an app;
    /// otherwise the port reports the same refusal, in the same words, and stops. An empty batch does nothing.
    public func updateRows<Row: OahuKeyedRow>(
        _ stream: Int32, _ operations: [ListOp<Row>],
        writeRow: @escaping (inout OahuWriter, Row) throws(OahuWriteError) -> Void
    ) {
        guard enter("updating stream \(stream)") else { return }
        guard !operations.isEmpty else { return }
        guard let value = values[stream] else {
            return fail("Stream \(stream) has no rows to update: give its rows first.")
        }
        guard let target = value.rows as? PreviewRows<Row> else {
            return fail(value.rows == nil
                ? "Stream \(stream) is a state, so it has a value, not rows."
                : "Stream \(stream) holds rows of another type than \(Row.self).")
        }
        send(operations, on: stream, to: PreviewRows(writeRow: writeRow), from: target.list)
    }

    /// Checks `operations` against `current`, the stream's rows or nil if it has none, and on success makes `target`,
    /// holding the rows after the batch, the stream's rows.
    private func send<Row: OahuKeyedRow>(
        _ operations: [ListOp<Row>], on stream: Int32, to target: PreviewRows<Row>, from current: OahuKeyedList<Row>?
    ) {
        let write = { (writer: inout OahuWriter) throws(OahuWriteError) in
            try writer.writeBatch(operations, key: { $0.key }, target.writeRow)
        }
        let next: OahuKeyedList<Row>
        // The check reads each row's key, which is preview code too.
        running = "stream \(stream)'s row keys"
        let checked = Result { () throws(BatchRejection) in try applyBatch(operations, to: current) }
        running = nil
        guard !isFaulted else { return }
        do throws(BatchRejection) {
            next = try checked.get()
        } catch {
            // Delivered, the batch is refused by the connection, as in an app. A batch the writer refuses too, as
            // for a negative index, cannot be delivered; the port reports it in the connection's words.
            if subscribed.contains(stream), let message = encode(stream, write, reportingRefusal: false) {
                return deliver(stream, message)
            }
            return fail("Stream \(stream) refused a message: \(error.message)")
        }
        guard let message = encode(stream, write) else { return }
        target.list = next
        values[stream] = .rows(target)
        if subscribed.contains(stream) { deliver(stream, message) }
    }

    // MARK: Members

    /// Answers a member that takes a value: when the screen runs it, `read` decodes the whole argument, then
    /// `perform` runs with this port and the argument, before the screen's call returns, so a value it gives, such as
    /// an editable's settled value, arrives within that call. An argument that does not decode, or has bytes left
    /// over, is a fault. A second handler for the member replaces the first.
    ///
    /// `perform` gets the port as its first argument; capturing the port in it instead would keep the port alive
    /// through its own handler.
    public func on<Argument>(
        _ member: Int32, read: @escaping (inout OahuReader) throws(OahuFormatError) -> Argument,
        perform: @escaping @MainActor (OahuPreviewPort, Argument) -> Void
    ) {
        members[member] = PreviewMember { reader throws(OahuFormatError) in
            let argument = try read(&reader)
            return { port in perform(port, argument) }
        }
    }

    /// Answers a member that takes no value. An argument with any bytes is a fault.
    public func on(_ member: Int32, perform: @escaping @MainActor (OahuPreviewPort) -> Void) {
        members[member] = PreviewMember { _ throws(OahuFormatError) in perform }
    }

    // MARK: OahuPort

    // The connection calls these on the main thread. The conformance checks that at run time, except for
    // `reportFault(_:)`, which may come from another thread.

    public func connect(_ sink: OahuSink) {
        guard !isFaulted else { return }
        guard !connected else { return fail("A preview port belongs to one screen, and it is already connected.") }
        connected = true
        self.sink = sink
    }

    public func subscribe(_ stream: Int32) {
        guard !isFaulted, subscribed.insert(stream).inserted else { return }
        switch values[stream] {
        case .state(let message):
            deliver(stream, message)
        case .rows(let rows):
            guard let message = encode(stream, rows.writeReplay, refused: "rows") else { return }
            deliver(stream, message)
        case nil:
            // An events stream; or a state or keyed list the preview gave nothing for, which the connection reports
            // when the subscribe returns without a replay.
            break
        }
    }

    public func unsubscribe(_ stream: Int32) {
        subscribed.remove(stream)
    }

    public func run(_ member: Int32, bytes: UnsafeRawPointer?, length: Int) {
        guard enter("running member \(member)") else { return }
        guard length >= 0, bytes != nil || length == 0 else {
            return fail("Member \(member) ran with null bytes or a negative length, \(length).")
        }
        let argument = Array(UnsafeRawBufferPointer(start: bytes, count: length))
        history.append(OahuPreviewCall(member: member, argument: argument))
        guard let handler = members[member] else { return }
        var reader = OahuReader(argument)
        running = "member \(member)'s reader"
        let perform: @MainActor (OahuPreviewPort) -> Void
        do throws(OahuFormatError) {
            perform = try handler.decode(&reader)
            try reader.ensureEnd()
        } catch {
            running = nil
            return fail("Member \(member) has an argument that does not decode: \(error.reason) at byte \(error.offset).")
        }
        running = nil
        // A reader that called the port has faulted it; the member then does nothing.
        guard !isFaulted else { return }
        perform(self)
    }

    nonisolated public func reportFault(_ message: String) {
        fault.record(message)
    }

    // MARK: Delivery

    private var isFaulted: Bool { fault.message != nil }

    /// Whether a driver call may go on: not after a fault, and not from inside preview code the port is running.
    private func enter(_ action: String) -> Bool {
        guard !isFaulted else { return false }
        if let running {
            fail("The preview called the port, \(action), from inside \(running).")
            return false
        }
        return true
    }

    /// Encodes one message with preview code, or returns nil, having reported the refusal if `reportingRefusal`. A
    /// writer that calls the port is a fault, and then nothing it wrote is used.
    private func encode(
        _ stream: Int32, _ write: (inout OahuWriter) throws(OahuWriteError) -> Void, refused: String = "a value",
        reportingRefusal: Bool = true
    ) -> [UInt8]? {
        running = "stream \(stream)'s writer"
        let result = Result { () throws(OahuWriteError) in try OahuWriter.encode(write) }
        running = nil
        switch result {
        case .success(let message):
            // A writer that called the port has already been reported.
            return isFaulted ? nil : message
        case .failure(let error):
            if reportingRefusal { fail("Stream \(stream) has \(refused) the wire format refuses: \(error).") }
            return nil
        }
    }

    /// Delivers one message through the sink, synchronously, as the exporter does.
    private func deliver(_ stream: Int32, _ message: [UInt8]) {
        guard let sink else { return }
        message.withUnsafeBytes { sink.receive(stream, bytes: $0.baseAddress, length: $0.count) }
    }

    /// Raises a fault the port found. With a connection, it goes through the connection's fault path, so the
    /// connection is latched, its queue dropped and this port told through ``reportFault(_:)``, and its stop runs
    /// once. Before a connection, or once it is gone, the port records it and stops itself.
    private func fail(_ message: String) {
        if let connection = sink as? OahuConnection { return connection.raisePreviewFault(message) }
        guard fault.record(message) else { return }
        stop(message)
    }

    /// The bytes of a state's current value, for tests.
    func stateBytes(of stream: Int32) -> [UInt8]? {
        if case .state(let message) = values[stream] { return message }
        return nil
    }

    /// The rows the port holds for a keyed list, for tests.
    func rows<Row: OahuKeyedRow>(of stream: Int32, as type: Row.Type = Row.self) -> [Row]? {
        (values[stream]?.rows as? PreviewRows<Row>).map { Array($0.list) }
    }
}

/// One member the screen ran: its number and its argument bytes, in the wire format.
public struct OahuPreviewCall: Equatable, Sendable {
    /// The member's number in its contract.
    public let member: Int32
    /// The argument as the screen wrote it; empty for a member that takes no value.
    public let argument: [UInt8]

    /// Decodes the whole argument with `read`, the same function a handler for the member takes. Bytes left over are
    /// an error too.
    public func read<Argument>(
        _ read: (inout OahuReader) throws(OahuFormatError) -> Argument
    ) throws(OahuFormatError) -> Argument {
        var reader = OahuReader(argument)
        let value = try read(&reader)
        try reader.ensureEnd()
        return value
    }
}

/// A member's handler. A struct, as a typed-throws function type cannot be a generic argument before macOS 15.
private struct PreviewMember {
    /// Decodes the argument and returns what to run with it.
    let decode: @MainActor (inout OahuReader) throws(OahuFormatError) -> @MainActor (OahuPreviewPort) -> Void
}

/// What the port holds for a stream with a current value.
private enum PreviewValue {
    case state([UInt8])
    case rows(any PreviewRowsBox)

    var rows: (any PreviewRowsBox)? {
        if case .rows(let rows) = self { return rows }
        return nil
    }
}

@MainActor
private protocol PreviewRowsBox: AnyObject {
    /// Writes the rows as a replay: a clear, then an insert of each row at the end.
    func writeReplay(_ writer: inout OahuWriter) throws(OahuWriteError)
}

/// A keyed list's rows, with the codec that writes them.
@MainActor
private final class PreviewRows<Row: OahuKeyedRow>: PreviewRowsBox {
    let writeRow: (inout OahuWriter, Row) throws(OahuWriteError) -> Void
    var list = OahuKeyedList<Row>(rows: [], keys: [])

    init(writeRow: @escaping (inout OahuWriter, Row) throws(OahuWriteError) -> Void) {
        self.writeRow = writeRow
    }

    func writeReplay(_ writer: inout OahuWriter) throws(OahuWriteError) {
        try writer.writeBatch(replayOperations(Array(list)), key: { $0.key }, writeRow)
    }
}

private func replayOperations<Row>(_ rows: [Row]) -> [ListOp<Row>] {
    [.clear] + rows.enumerated().map { .insert(index: $0.offset, item: $0.element) }
}

/// The first fault, which the connection may report from another thread.
private final class PreviewFault: @unchecked Sendable {
    private let lock = NSLock()
    private var first: String?

    var message: String? { lock.withLock { first } }

    /// Keeps `message` if it is the first, and says whether it was.
    @discardableResult
    func record(_ message: String) -> Bool {
        lock.withLock {
            guard first == nil else { return false }
            first = message
            return true
        }
    }
}
