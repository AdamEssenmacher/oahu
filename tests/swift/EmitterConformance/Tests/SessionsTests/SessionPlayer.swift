import Foundation
@testable import OahuRuntime
@testable import Sessions

/// The port a session's model is opened on: it stands in for the C# exporter and plays the file. Each call the model
/// makes must be the file's next step, with the same number and bytes; the messages recorded inside that step are then
/// delivered through the sink before the call returns, as the exporter sends them.
final class ScriptedPort: NSObject, OahuPort, @unchecked Sendable {
    // Set before the model opens; the port and the player live on the main actor, where the model calls them.
    nonisolated(unsafe) weak var player: SessionPlayer?
    nonisolated(unsafe) weak var sink: OahuSink?

    func connect(_ sink: OahuSink) {
        self.sink = sink
    }

    func subscribe(_ stream: Int32) {
        MainActor.assumeIsolated { player?.portCall("subscribe", stream: stream) }
    }

    func unsubscribe(_ stream: Int32) {
        MainActor.assumeIsolated { player?.portCall("unsubscribe", stream: stream) }
    }

    func run(_ member: Int32, bytes: UnsafeRawPointer?, length: Int) {
        let argument = length == 0 ? [] : [UInt8](UnsafeRawBufferPointer(start: bytes, count: length))
        MainActor.assumeIsolated { player?.portCall("call", member: member, bytes: argument) }
    }

    // No recorded session runs a member awaited: the call is played as a plain run, which has then completed.
    func run(_ member: Int32, call: Int64, bytes: UnsafeRawPointer?, length: Int) -> Bool {
        run(member, bytes: bytes, length: length)
        return true
    }

    // Every call has completed when its run returns, so none is waiting to be cancelled.
    func cancel(_ call: Int64) {}

    func reportFault(_ message: String) {
        MainActor.assumeIsolated { player?.faults.append(message) }
    }
}

/// Plays one recorded session through the generated `SessionViewModel` on a ``ScriptedPort``, and checks what the
/// session README's "What a player checks" lists. A call inside a delivery is made by the port before the delivery step
/// ends, as the README says, not by a collector. Nothing waits but the collectors, which are read after the model has
/// closed and so ended their streams: a message or a call that does not come fails at once instead of parking the test.
@MainActor
final class SessionPlayer {
    let file: SessionFile
    let port = ScriptedPort()
    var faults: [String] = []
    private(set) var problems: [String] = []
    /// The next step to play.
    private(set) var cursor = 0
    /// What the player is doing, which decides the one port entry the model may make now.
    private var performing = Performing.nothing
    private var model: SessionViewModel?
    /// Messages delivered while the model was opening, checked once it exists.
    private var opening: [SessionStep] = []
    private(set) var notices: [Notice] = []
    private(set) var pings = 0

    init(_ file: SessionFile) {
        self.file = file
        port.player = self
    }

    private var steps: [SessionStep] { file.steps }

    /// What the player is doing now. Every subscribe, unsubscribe and run the model makes on the port must be the file's
    /// next step, and must also be one the player started, or one the model makes by design inside what the player
    /// started:
    ///
    /// | Port entry    | Who starts it                                    | Admitted while the player performs        |
    /// |---------------|--------------------------------------------------|-------------------------------------------|
    /// | `subscribe`   | the model, of itself, as it opens                | the opening, a step inside nothing        |
    /// | `run`         | the player, which runs the member for that step   | that call step alone, `call(step)`        |
    /// | `unsubscribe` | the model, of itself, as the player closes it     | the close, a step recorded inside it      |
    ///
    /// Nothing else reaches the port unasked: a run the model makes of itself, during a delivery, another call or the
    /// close, fails even when it is the file's next step with its bytes, as a call recorded inside a delivery is the
    /// port's to make; so do a subscribe after the opening and anything when the player performs nothing.
    private enum Performing {
        /// Nothing: no port entry is the model's to make.
        case nothing
        /// The model opens: it subscribes each stream, steps inside nothing.
        case opening
        /// The player runs a call's member: the call's own step is the only entry.
        case call(Int)
        /// A step is under way, after its own entry: only an unsubscribe recorded inside it, which the close makes.
        case inside(Int)
    }

    // Whether the step may be the model's entry now, and what the player is doing once it is.
    private func admits(_ step: SessionStep) -> Performing? {
        switch performing {
        case .opening where step.action == "subscribe" && step.inside == nil: .opening
        case .call(let index) where step.index == index && step.action == "call": .inside(index)
        case .inside(let index) where step.inside == index && step.action == "unsubscribe": performing
        default: nil
        }
    }

    private var doing: String {
        switch performing {
        case .nothing: "no step"
        case .opening: "the opening"
        case .call(let index), .inside(let index): "step \(index)"
        }
    }

    // Runs the work with the player doing what is given, and then what it did before.
    private func during(_ doing: Performing, _ work: () -> Void) {
        let before = performing
        performing = doing
        work()
        performing = before
    }

    private func problem(_ text: String) {
        problems.append(text)
    }

    /// Plays the whole file: opens the model, then each step in order.
    func play() async {
        // A model subscribes every stream as it opens, in the order of their numbers: the file's first steps.
        var opened: SessionViewModel?
        during(.opening) { opened = SessionViewModel(connection: OahuConnection(port: port, stop: { _ in })) }
        guard let model = opened else { return }
        self.model = model
        if Set(opening.compactMap(\.stream)).count != opening.count {
            problem("the opening delivers two messages of one stream, so the model's value after it is not each one's")
        }
        for step in opening {
            check(step)
        }

        var noticesCollector: OahuEvents<Notice>.Iterator?
        var pingsCollector: OahuEvents<Void>.Iterator?
        while cursor < steps.count, problems.isEmpty {
            let step = steps[cursor]
            switch (step.direction, step.action) {
            case ("view-model", _):
                cursor += 1
            case ("native", "collect"):
                // The first collector makes its iterator at the step, so it collects from there on; it is read once the
                // model has closed.
                cursor += 1
                switch step.stream {
                case 2: noticesCollector = model.notices.makeAsyncIterator()
                case 3: pingsCollector = model.pings.makeAsyncIterator()
                default: problem("step \(step.index): no events stream \(step.stream ?? -1)")
                }
            case ("to-native", "message") where step.inside == nil:
                cursor += 1
                deliver(step)
            case ("to-csharp", "call") where step.inside == nil:
                during(.call(step.index)) { perform(step) }
                if cursor <= step.index {
                    problem("step \(step.index): the model did not run member \(step.member ?? -1)")
                }
            case ("to-csharp", "close"):
                cursor += 1
                during(.inside(step.index)) { model._close() }
            default:
                problem("step \(step.index): \(step.direction) \(step.action) came when the model made no call for it")
            }
        }

        // Closing ended the events streams, so each collector gives what it received and then nil: an event that did not
        // arrive fails here at once instead of waiting.
        model._close()
        if var collector = noticesCollector {
            while let notice = await collector.next() {
                notices.append(notice)
            }
        }
        if var collector = pingsCollector {
            while await collector.next() != nil {
                pings += 1
            }
        }
        let expectedPings = steps.filter { $0.isMessage && $0.stream == 3 }.count
        let sent = steps.filter { $0.isMessage && $0.stream == 2 }.map { step in
            Self.decode(step.bytes) { (reader: inout OahuReader) throws(OahuFormatError) in try SessionViewModel._readStream2(&reader) }
        }
        if notices != sent.compactMap({ $0 }) {
            problem("the notices collected are \(notices), and the file sent \(sent)")
        }
        if pings != expectedPings {
            problem("\(pings) pings were collected, and the file sent \(expectedPings)")
        }
        if cursor != steps.count {
            problem("the session stopped at step \(cursor) of \(steps.count)")
        }
    }

    /// A call the model made on the port: it must be the next step.
    func portCall(_ action: String, stream: Int32? = nil, member: Int32? = nil, bytes: [UInt8] = []) {
        guard cursor < steps.count else {
            problem("the model made \(action) \(stream ?? member ?? -1) after the session's last step")
            return
        }
        let step = steps[cursor]
        guard let next = admits(step) else {
            problem("step \(step.index): the model made \(action) \(stream ?? member ?? -1) while the player was performing \(doing), of which step \(step.index) is not a part")
            return
        }
        guard step.direction == "to-csharp", step.action == action, step.stream == stream, step.member == member, step.bytes == bytes else {
            problem("step \(step.index): expected \(step.direction) \(step.action) \(step.stream ?? step.member ?? -1) \(step.bytes), and the model made \(action) \(stream ?? member ?? -1) \(bytes)")
            // A stream subscribed out of order still gets its recorded replay, so the model opens and the test reports
            // the order instead of stopping on a stream with no value.
            if action == "subscribe", let subscribe = steps.first(where: { $0.action == "subscribe" && $0.stream == stream }) {
                for message in steps where message.isMessage && message.inside == subscribe.index {
                    deliver(message)
                }
            }
            return
        }
        cursor += 1
        performing = next
        // The messages recorded inside this call follow it in the file, and are delivered before it returns.
        while cursor < steps.count, steps[cursor].isMessage, steps[cursor].inside == step.index {
            let message = steps[cursor]
            cursor += 1
            deliver(message)
        }
    }

    private func deliver(_ step: SessionStep) {
        guard let sink = port.sink, let stream = step.stream else {
            problem("step \(step.index): no sink to deliver to")
            return
        }
        during(.inside(step.index)) { step.bytes.withUnsafeBytes { sink.receive(stream, bytes: $0.baseAddress, length: $0.count) } }
        guard model != nil else {
            opening.append(step)
            return
        }
        check(step)
        // A call recorded inside this delivery is made before the delivery ends, as the native side made it while the
        // message was delivered. A collector may run only after the sink returns, so the port makes it, not a collector;
        // what the collectors receive is checked apart.
        while cursor < steps.count, steps[cursor].direction == "to-csharp", steps[cursor].action == "call", steps[cursor].inside == step.index {
            let call = steps[cursor]
            during(.call(call.index)) { perform(call) }
            if cursor <= call.index {
                problem("step \(call.index): the model did not run member \(call.member ?? -1) inside the delivery of step \(step.index)")
                return
            }
        }
    }

    /// After a message: no fault but at a refused batch, which faults once; a state or editable written again gives
    /// the message's bytes; a keyed list holds the rows the file records.
    private func check(_ step: SessionStep) {
        guard let model else { return }
        let expectedFaults = steps[...step.index].filter { $0.refusedOperation != nil }.count
        if faults.count != expectedFaults {
            problem("step \(step.index): \(faults.count) faults reported, \(expectedFaults) expected: \(faults)")
        }
        switch step.stream {
        case 0:
            let again = Self.encode { (writer: inout OahuWriter) throws(OahuWriteError) in try SessionViewModel._writeStream0(&writer, model.level) }
            if again != step.bytes { problem("step \(step.index): Level written again is \(again), the message was \(step.bytes)") }
        case 1:
            let again = Self.encode { (writer: inout OahuWriter) throws(OahuWriteError) in try SessionViewModel._writeStream1(&writer, model.title) }
            if again != step.bytes { problem("step \(step.index): Title written again is \(again), the message was \(step.bytes)") }
        case 4:
            let held = model.entries.map { SessionStep.Row(key: $0.key, text: $0.text, rank: $0.rank) }
            if held != step.rows { problem("step \(step.index): the list holds \(held), the file records \(step.rows ?? [])") }
        default:
            break
        }
    }

    /// Runs the member the step calls on the model, with its argument read from the step's bytes.
    private func perform(_ step: SessionStep) {
        guard let model else { return }
        switch step.member {
        case 0:
            if let value = Self.decode(step.bytes, { (reader: inout OahuReader) throws(OahuFormatError) in try SessionViewModel._readStream1(&reader) }) {
                model.title = value
            }
        case 1:
            model.reset()
        case 2:
            if let value = Self.decode(step.bytes, { (reader: inout OahuReader) throws(OahuFormatError) in try SessionViewModel._readMember2(&reader) }) {
                model.choose(value)
            }
        case 3:
            if let value = Self.decode(step.bytes, { (reader: inout OahuReader) throws(OahuFormatError) in try SessionViewModel._readMember3(&reader) }) {
                model.load(value)
            }
        case 4:
            model.fail()
        default:
            problem("step \(step.index): no member \(step.member ?? -1)")
        }
    }

    private static func encode(_ write: (inout OahuWriter) throws(OahuWriteError) -> Void) -> [UInt8] {
        (try? OahuWriter.encode(write)) ?? []
    }

    private static func decode<T>(_ bytes: [UInt8], _ read: (inout OahuReader) throws(OahuFormatError) -> T) -> T? {
        var reader = OahuReader(bytes)
        guard let value = try? read(&reader), (try? reader.ensureEnd()) != nil else { return nil }
        return value
    }
}
