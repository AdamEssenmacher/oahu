import Foundation
@testable import OahuRuntime
@testable import Sessions
import Testing

/// A port for the generated model's awaited calls. It plays the view model on a preview port it wraps, so the model
/// opens with its values, records by which selector each member arrived, and answers an awaited run as the test sets:
/// completed, or still running until the test completes it through the sink.
@MainActor
final class AwaitingPort: NSObject, @preconcurrency OahuPort {
    let preview = OahuPreviewPort(stop: { _ in })
    /// What an awaited run answers: true when the member's work is over, false when the test completes it later.
    var completes = true
    /// Each run, as `run 3` for the plain selector and `run 3 call 1` for the awaited one.
    private(set) var runs: [String] = []
    /// The ids of the awaited runs, in order.
    private(set) var calls: [Int64] = []
    /// The ids of the calls the screen asked to cancel, in order.
    private(set) var cancels: [Int64] = []
    private(set) weak var sink: OahuSink?
    nonisolated(unsafe) private(set) var faults: [String] = []

    func connect(_ sink: OahuSink) {
        self.sink = sink
        preview.connect(sink)
    }

    func subscribe(_ stream: Int32) {
        preview.subscribe(stream)
    }

    func unsubscribe(_ stream: Int32) {
        preview.unsubscribe(stream)
    }

    func run(_ member: Int32, bytes: UnsafeRawPointer?, length: Int) {
        runs.append("run \(member)")
        preview.run(member, bytes: bytes, length: length)
    }

    func run(_ member: Int32, call: Int64, bytes: UnsafeRawPointer?, length: Int) -> Bool {
        runs.append("run \(member) call \(call)")
        calls.append(call)
        preview.run(member, bytes: bytes, length: length)
        return completes
    }

    func cancel(_ call: Int64) {
        cancels.append(call)
    }

    nonisolated func reportFault(_ message: String) {
        faults.append(message)
    }

    /// Tells the screen that the call has completed, as C# does in a later pass of the run loop.
    func complete(_ call: Int64) {
        sink?.complete(call)
    }
}

/// Whether an awaited call has returned.
@MainActor
final class Returned {
    var value = false
}

/// The generated `SessionViewModel`'s `Load`, a method that returns a `Task`, has a function the screen awaits beside
/// the one it calls and leaves; a call with `await` runs the member awaited, and one without it runs it plainly.
@MainActor
struct AwaitedCallTests {
    let query = Query(text: "news", limit: 3)

    static func reading(_ count: Int32) -> Reading {
        Reading(
            count: count, total: 0, ratio: 0, label: "", at: Date(timeIntervalSince1970: 0), took: .zero,
            due: OahuDay(year: 1970, month: 1, day: 1)!, opens: OahuTime(hour: 0, minute: 0)!, content: Data(),
            tint: OahuColor(red: 0, green: 0, blue: 0), on: false, shade: nil, tags: [])
    }

    // A model on the port, which replays a level of 1, a title and no entries.
    static func model(_ port: AwaitingPort) -> SessionViewModel {
        port.preview.setState(0) { (writer: inout OahuWriter) throws(OahuWriteError) in
            try SessionViewModel._writeStream0(&writer, reading(1))
        }
        port.preview.setState(1) { (writer: inout OahuWriter) throws(OahuWriteError) in
            try SessionViewModel._writeStream1(&writer, "title")
        }
        port.preview.setRows(4, [Entry](), writeRow: Entry._write)
        return SessionViewModel(connection: OahuConnection(port: port, stop: { _ in }))
    }

    // Lets the task run until the port has received its awaited run, without ever parking the test.
    static func untilCalled(_ port: AwaitingPort, _ count: Int = 1) async throws {
        for _ in 0..<1000 where port.calls.count < count {
            await Task.yield()
        }
        try #require(port.calls.count == count)
    }

    static func argument(_ query: Query) throws -> [UInt8] {
        try OahuWriter.encode { (writer: inout OahuWriter) throws(OahuWriteError) in try SessionViewModel._writeMember3(&writer, query) }
    }

    @Test func anAwaitedCallReturnsAtOnceWhenThePortSaysItCompleted() async throws {
        let port = AwaitingPort()
        let model = Self.model(port)

        await model.load(query)

        #expect(port.runs == ["run 3 call 1"])
        #expect(port.preview.calls.map(\.member) == [3])
        #expect(port.preview.calls.map(\.argument) == [try Self.argument(query)])
        #expect(port.faults == [])
    }

    @Test func anAwaitedCallWaitsForItsCompletion() async throws {
        let port = AwaitingPort()
        port.completes = false
        let model = Self.model(port)
        let returned = Returned()

        let task = Task { await model.load(query); returned.value = true }
        try await Self.untilCalled(port)
        for _ in 0..<100 { await Task.yield() }
        #expect(!returned.value)

        port.complete(port.calls[0])
        await task.value

        #expect(returned.value)
        #expect(port.runs == ["run 3 call 1"])
        #expect(port.faults == [])
    }

    // A state the view model delivers before the call completes is on the model when the await returns.
    @Test func whatTheMethodChangedIsOnTheModelWhenTheAwaitReturns() async throws {
        let port = AwaitingPort()
        port.completes = false
        let model = Self.model(port)

        let task = Task { await model.load(query); return model.level.count }
        try await Self.untilCalled(port)
        port.preview.setState(0) { (writer: inout OahuWriter) throws(OahuWriteError) in
            try SessionViewModel._writeStream0(&writer, Self.reading(2))
        }
        port.complete(port.calls[0])

        #expect(await task.value == 2)
        #expect(port.faults == [])
    }

    @Test func closingTheModelReturnsAWaitingCall() async throws {
        let port = AwaitingPort()
        port.completes = false
        let model = Self.model(port)

        let task = Task { await model.load(query) }
        try await Self.untilCalled(port)
        model._close()
        await task.value

        #expect(port.runs == ["run 3 call 1"])
        #expect(port.faults == [])
    }

    @Test func theSynchronousCallRunsTheMemberPlainly() throws {
        let port = AwaitingPort()
        let model = Self.model(port)

        model.load(query)

        #expect(port.runs == ["run 3"])
        #expect(port.calls == [])
        #expect(port.preview.calls.map(\.argument) == [try Self.argument(query)])
    }

    // In an async function a call needs `await` to pick the async function, but a closure whose body has no `await`
    // is synchronous, so a call in it picks the other, as in `Task {}`, `.task {}` or `.refreshable {}`.
    @Test func aCallWithoutAwaitInAClosurePicksTheSynchronousFunction() async {
        let port = AwaitingPort()
        let model = Self.model(port)

        await Task { model.load(query) }.value
        let plain = { model.load(query) }
        plain()
        await Task { await model.load(query) }.value

        #expect(port.runs == ["run 3", "run 3", "run 3 call 1"])
    }
}
