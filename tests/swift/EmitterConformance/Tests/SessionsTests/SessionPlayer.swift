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

    func reportFault(_ message: String) {
        MainActor.assumeIsolated { player?.faults.append(message) }
    }
}

/// Plays one recorded session through the generated `SessionViewModel` on a ``ScriptedPort``, and checks what the
/// session README's "What a player checks" lists. Every wait is a bounded number of yields, so a message or a call that
/// does not come fails at once instead of parking the test.
@MainActor
final class SessionPlayer {
    let file: SessionFile
    let port = ScriptedPort()
    var faults: [String] = []
    private(set) var problems: [String] = []
    /// The next step to play.
    private(set) var cursor = 0
    private var model: SessionViewModel?
    /// Messages delivered while the model was opening, checked once it exists.
    private var opening: [SessionStep] = []
    private var collectors: [Task<Void, Never>] = []
    private(set) var notices: [Notice] = []
    private(set) var pings = 0

    init(_ file: SessionFile) {
        self.file = file
        port.player = self
    }

    private var steps: [SessionStep] { file.steps }

    private func problem(_ text: String) {
        problems.append(text)
    }

    /// Plays the whole file: opens the model, then each step in order.
    func play() async {
        // A model subscribes every stream as it opens, in the order of their numbers: the file's first steps.
        let model = SessionViewModel(connection: OahuConnection(port: port, stop: { _ in }))
        self.model = model
        if Set(opening.compactMap(\.stream)).count != opening.count {
            problem("the opening delivers two messages of one stream, so the model's value after it is not each one's")
        }
        for step in opening {
            check(step)
        }

        while cursor < steps.count, problems.isEmpty {
            let step = steps[cursor]
            switch (step.direction, step.action) {
            case ("view-model", _):
                cursor += 1
            case ("native", "collect"):
                cursor += 1
                collect(step.stream ?? -1)
            case ("to-native", "message") where step.inside == nil:
                cursor += 1
                deliver(step)
                // A call recorded inside this delivery is made by a collector of the events it brought.
                if cursor < steps.count, steps[cursor].inside == step.index {
                    let call = steps[cursor]
                    if await !settle({ self.cursor > call.index }) {
                        problem("step \(call.index): no collector made the call recorded inside the delivery of step \(step.index)")
                    }
                }
            case ("to-csharp", "call") where step.inside == nil:
                perform(step)
                if cursor <= step.index {
                    problem("step \(step.index): the model did not run member \(step.member ?? -1)")
                }
            case ("to-csharp", "close"):
                cursor += 1
                model._close()
            default:
                problem("step \(step.index): \(step.direction) \(step.action) came when the model made no call for it")
            }
        }

        // What the collectors receive arrives on later turns of the main actor.
        let expectedNotices = steps.filter { $0.isMessage && $0.stream == 2 }.count
        let expectedPings = steps.filter { $0.isMessage && $0.stream == 3 }.count
        _ = await settle { self.notices.count >= expectedNotices && self.pings >= expectedPings }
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
        model._close()
        for collector in collectors {
            collector.cancel()
        }
    }

    /// A call the model made on the port: it must be the next step.
    func portCall(_ action: String, stream: Int32? = nil, member: Int32? = nil, bytes: [UInt8] = []) {
        guard cursor < steps.count else {
            problem("the model made \(action) \(stream ?? member ?? -1) after the session's last step")
            return
        }
        let step = steps[cursor]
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
        step.bytes.withUnsafeBytes { sink.receive(stream, bytes: $0.baseAddress, length: $0.count) }
        if model == nil {
            opening.append(step)
        } else {
            check(step)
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

    /// Starts the first collector of an events stream. The collector of the notices makes each call the file records
    /// inside the delivery of a notice, when it receives that notice.
    private func collect(_ stream: Int32) {
        guard let model else { return }
        switch stream {
        case 2:
            let messages = steps.filter { $0.isMessage && $0.stream == 2 }
            collectors.append(Task { @MainActor in
                for await notice in model.notices {
                    let message = messages[min(notices.count, messages.count - 1)]
                    notices.append(notice)
                    if let call = steps.first(where: { $0.direction == "to-csharp" && $0.action == "call" && $0.inside == message.index }) {
                        perform(call)
                    }
                }
            })
        case 3:
            collectors.append(Task { @MainActor in
                for await _ in model.pings {
                    pings += 1
                }
            })
        default:
            problem("no events stream \(stream)")
        }
    }

    /// Yields the main actor until the condition holds, at most a few hundred times: a turn that never comes fails.
    private func settle(_ done: () -> Bool) async -> Bool {
        for _ in 0..<500 where !done() {
            await Task.yield()
        }
        return done()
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
