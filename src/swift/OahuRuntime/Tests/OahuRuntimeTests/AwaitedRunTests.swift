import Foundation
@testable import OahuRuntime
import Testing

/// A value the main actor reads when an awaited call returns.
@MainActor
private final class Latest {
    var value: Int32 = 0
}

/// `runAwaited(_:_:)`: when a call returns, by which id, and what ends its wait. Each call runs in a task of its own,
/// which logs `returned` and the member when the call returns, and the test lets the main actor run the tasks that are
/// ready before it looks, so a call that waits when it should not, or does not when it should, fails the test rather
/// than parking it.
@MainActor
struct AwaitedRunTests {
    let log = ConnectionLog()
    let port: ConnectionPort
    let connection: OahuConnection

    init() {
        port = ConnectionPort(log)
        connection = connect(port)
    }

    /// Runs `member` awaited, with the member's number as its int argument, in a task that logs when the call returns.
    @discardableResult
    private func start(_ member: Int32) -> Task<Void, Never> {
        Task { [connection, log] in
            await connection.runAwaited(member) { writer in writer.writeInt(member) }
            log.add("returned \(member)")
        }
    }

    /// Lets the main actor run every task that is ready, and those they make ready.
    private func settle() async {
        for _ in 0..<100 { await Task.yield() }
    }

    /// Lets the main actor run tasks until `done` holds, for what another thread does. If ten seconds pass first, it
    /// records an issue naming `what` and returns false, so a wait that would never end fails the test rather than
    /// hanging it.
    private func yield(until done: () -> Bool, _ what: String) async -> Bool {
        let deadline = ContinuousClock.now.advanced(by: .seconds(10))
        while !done() {
            guard ContinuousClock.now < deadline else {
                Issue.record("Waited ten seconds for \(what).")
                return false
            }
            await Task.yield()
        }
        return true
    }

    private var returned: [String] { log.all.filter { $0.hasPrefix("returned") } }

    private var runs: [String] { log.all.filter { $0.hasPrefix("run") } }

    private var cancels: [String] { log.all.filter { $0.hasPrefix("cancel") } }

    /// Runs `member` awaited as ``start(_:)`` does, in a task that is cancelled before it calls.
    @discardableResult
    private func startCancelled(_ member: Int32) -> Task<Void, Never> {
        Task { [connection, log] in
            withUnsafeCurrentTask { $0?.cancel() }
            await connection.runAwaited(member) { writer in writer.writeInt(member) }
            log.add("returned \(member)")
        }
    }

    @Test func aCallThePortAnswersTrueForReturnsWithoutACompletion() async {
        start(5)
        await settle()
        #expect(Array(log.all.dropFirst()) == ["run 5 call 1 [10]", "returned 5"])
        // Nothing is left waiting, so a completion for the call is a broken seam.
        port.complete(1)
        #expect(log.faults == ["fault Call 1 completed, but no call with that id is waiting."])
    }

    // A call the port answers at once does not suspend: the continuation is resumed inside its own body, so the code
    // after the await runs in the same turn, before a main-actor task queued earlier.
    @Test func aCallThePortAnswersTrueForReturnsWithoutSuspending() async {
        Task { [log] in log.add("queued task ran") }
        await connection.runAwaited(5) { writer in writer.writeInt(5) }
        log.add("returned 5")
        await settle()
        #expect(Array(log.all.dropFirst()) == ["run 5 call 1 [10]", "returned 5", "queued task ran"])
    }

    // So a call started inside a delivery, as Task.immediate can, and answered at once returns before that delivery
    // has finished: what the member changed is applied when the delivery ends, as for run. Task.immediate needs a
    // Swift 6.2 compiler and macOS or iOS 26: an older compiler leaves the test out, and an older system reports it
    // skipped.
    #if compiler(>=6.2)
    @available(macOS 26.0, iOS 26.0, *)
    @Test func aCallStartedInsideADeliveryAndAnsweredAtOnceReturnsBeforeTheMembersChangeIsApplied() async {
        let latest = Latest()
        connection.openInts(1, log: log, onApply: { [connection, log] value in
            latest.value = value
            guard value == 1 else { return }
            Task.immediate {
                await connection.runAwaited(5) { _ in }
                log.add("returned seeing \(latest.value)")
            }
        })
        // The member's change arrives during the call, inside the delivery of 1.
        port.onRunAwaited = { [weak port] _, _ in
            port?.sendInt(1, 2)
            return true
        }
        port.sendInt(1, 1)
        #expect(returned == ["returned seeing 1"])
        #expect(latest.value == 2)
    }
    #endif

    @Test func aCallThePortAnswersFalseForWaitsForItsOwnCompletion() async {
        port.onRunAwaited = { _, _ in false }
        start(5)
        await settle()
        #expect(runs == ["run 5 call 1 [10]"])
        #expect(returned.isEmpty)
        port.complete(1)
        // The code after the await runs in a later turn, not inside the completion.
        #expect(returned.isEmpty)
        await settle()
        #expect(returned == ["returned 5"])
        #expect(log.faults.isEmpty)
    }

    @Test func whatArrivedBeforeTheCompletionIsThereWhenTheCallReturns() async {
        let latest = Latest()
        connection.openInts(1, log: log) { latest.value = $0 }
        port.onRunAwaited = { _, _ in false }
        Task { [connection, log] in
            await connection.runAwaited(5) { _ in }
            log.add("returned seeing \(latest.value)")
        }
        await settle()
        port.sendInt(1, 7)
        port.complete(1)
        await settle()
        #expect(returned == ["returned seeing 7"])
    }

    @Test(arguments: [false, true])
    func overlappingCallsReturnByTheirOwnIds(_ laterFirst: Bool) async {
        port.onRunAwaited = { _, _ in false }
        start(5)
        await settle()
        start(6)
        await settle()
        #expect(runs == ["run 5 call 1 [10]", "run 6 call 2 [12]"])
        port.complete(laterFirst ? 2 : 1)
        await settle()
        #expect(returned == [laterFirst ? "returned 6" : "returned 5"])
        port.complete(laterFirst ? 1 : 2)
        await settle()
        #expect(returned == (laterFirst ? ["returned 6", "returned 5"] : ["returned 5", "returned 6"]))
        #expect(log.faults.isEmpty)
    }

    @Test func idsCountFromOneAndAreNeverReused() async {
        // Calls 2 and 4 complete at once; 1 and 3 wait.
        port.onRunAwaited = { _, call in call % 2 == 0 }
        for member: Int32 in [5, 6, 7] {
            start(member)
            await settle()
        }
        port.complete(3)
        await settle()
        port.complete(1)
        await settle()
        // Nothing waits now, and the next call still takes a new id.
        start(8)
        await settle()
        #expect(runs == ["run 5 call 1 [10]", "run 6 call 2 [12]", "run 7 call 3 [14]", "run 8 call 4 [16]"])
        #expect(returned == ["returned 6", "returned 7", "returned 5", "returned 8"])
        #expect(log.faults.isEmpty)
    }

    @Test func closeReturnsEveryWaitingCallOnceAndALaterCompletionIsIgnored() async {
        port.onRunAwaited = { _, _ in false }
        start(5)
        start(6)
        await settle()
        connection.close()
        connection.close()
        await settle()
        // Each returns once. The order in which their tasks then run is the main actor's.
        #expect(returned.sorted() == ["returned 5", "returned 6"])
        // Late, as a message to a closed screen is.
        port.complete(1)
        port.complete(2)
        port.complete(9)
        await settle()
        #expect(returned.count == 2)
        #expect(log.faults.isEmpty)
    }

    @Test func aCallAfterCloseReturnsAtOnceAndDoesNotReachThePort() async {
        connection.close()
        Task { [connection, log] in
            await connection.runAwaited(5) { _ in log.add("encoded") }
            log.add("returned 5")
        }
        await settle()
        #expect(returned == ["returned 5"])
        #expect(!log.all.contains("encoded"))
        #expect(runs.isEmpty)
    }

    @Test func aCallOnceThePortIsGoneReturnsAtOnce() async {
        let log = ConnectionLog()
        let connection: OahuConnection = autoreleasepool { connect(ConnectionPort(log)) }
        Task {
            await connection.runAwaited(5) { _ in log.add("encoded") }
            log.add("returned 5")
        }
        await settle()
        #expect(log.all == ["connect", "returned 5"])
    }

    @Test func aWaitingCallDoesNotKeepThePortAlive() async {
        let log = ConnectionLog()
        weak var released: ConnectionPort?
        var port: ConnectionPort? = ConnectionPort(log)
        port!.onRunAwaited = { _, _ in false }
        released = port
        let connection = connect(port!)
        Task {
            await connection.runAwaited(5) { _ in }
            log.add("returned 5")
        }
        await settle()
        #expect(log.all == ["connect", "run 5 call 1 []"])
        port = nil
        #expect(released == nil)
        // Only the close returns it now.
        connection.close()
        await settle()
        #expect(log.all.last == "returned 5")
    }

    @Test func aRefusedArgumentIsAFaultAndTheCallReturnsWithoutThePort() async {
        Task { [connection, log] in
            await connection.runAwaited(4) { writer throws(OahuWriteError) in try writer.writeCount(-1) }
            log.add("returned 4")
        }
        await settle()
        #expect(Array(log.all.dropFirst()) == [
            "fault Member 4 has an argument the wire format refuses: negativeCount.",
            "stop Member 4 has an argument the wire format refuses: negativeCount.",
            "returned 4",
        ])
    }

    @Test func aCodecThatClosesTheScreenSendsNothingAndTheCallReturns() async {
        Task { [connection, log] in
            await connection.runAwaited(4) { _ in connection.close() }
            log.add("returned 4")
        }
        await settle()
        #expect(returned == ["returned 4"])
        #expect(runs.isEmpty)
        #expect(log.faults.isEmpty)
    }

    @Test func aCompletionForNoWaitingCallIsAFault() async {
        port.complete(42)
        #expect(Array(log.all.dropFirst()) == [
            "fault Call 42 completed, but no call with that id is waiting.",
            "stop Call 42 completed, but no call with that id is waiting.",
        ])
        #expect(connection.isClosed)
    }

    @Test func aSecondCompletionOfOneCallIsAFault() async {
        port.onRunAwaited = { _, _ in false }
        start(5)
        await settle()
        port.complete(1)
        port.complete(1)
        await settle()
        #expect(returned == ["returned 5"])
        #expect(log.faults == ["fault Call 1 completed, but no call with that id is waiting."])
    }

    @Test func aCompletionOffTheMainThreadIsAFaultThereAndTheWaitingCallReturns() async throws {
        port.onRunAwaited = { _, _ in false }
        start(5)
        await settle()
        try onThread(stackSize: 1 << 19) { [connection] in connection.complete(1) }
        await settle()
        #expect(Array(log.all.dropFirst()) == [
            "run 5 call 1 [10]",
            "fault Call 1 completed off the main thread. [secondary thread]",
            "stop Call 1 completed off the main thread.",
            "returned 5",
        ])
        #expect(connection.isClosed)
    }

    @Test func aCompletionOffTheMainThreadAfterCloseIsIgnored() async throws {
        connection.close()
        try onThread(stackSize: 1 << 19) { [connection] in connection.complete(1) }
        #expect(log.all == ["connect"])
    }

    @Test func aFaultWhoseStopReturnsReturnsTheWaitingCalls() async {
        port.onRunAwaited = { _, _ in false }
        start(5)
        start(6)
        await settle()
        port.sendInt(77, 1)
        await settle()
        #expect(returned.sorted() == ["returned 5", "returned 6"])
        // The connection is latched: a later completion and a later call do nothing.
        port.complete(1)
        start(7)
        await settle()
        #expect(log.faults == ["fault Stream 77 received a message but is not open."])
        #expect(runs == ["run 5 call 1 [10]", "run 6 call 2 [12]"])
        #expect(returned.sorted() == ["returned 5", "returned 6", "returned 7"])
    }

    /// The port may complete the call, close the screen or fault inside the call that runs it; the call returns once.
    @Test(arguments: ["complete then false", "complete then true", "close", "fault"])
    func whatHappensDuringThePortCallReturnsTheCallOnce(_ during: String) async {
        port.onRunAwaited = { [port, connection] _, call in
            switch during {
            case "complete then false":
                port.complete(call)
                return false
            case "complete then true":
                port.complete(call)
                return true
            case "close":
                connection.close()
                return false
            default:
                port.sendInt(77, 1)
                return true
            }
        }
        start(5)
        await settle()
        #expect(returned == ["returned 5"])
        #expect(log.faults == (during == "fault" ? ["fault Stream 77 received a message but is not open."] : []))
    }

    // MARK: Cancelling the task that awaits

    @Test func cancellingTheTaskAsksThePortOnceInALaterTurnAndTheCallGoesOnWaiting() async {
        port.onRunAwaited = { _, _ in false }
        let task = start(5)
        await settle()
        task.cancel()
        // Never inside the cancel, even on the main thread.
        #expect(cancels.isEmpty)
        await settle()
        #expect(cancels == ["cancel 1"])
        #expect(returned.isEmpty)
        port.complete(1)
        await settle()
        #expect(Array(log.all.dropFirst()) == ["run 5 call 1 [10]", "cancel 1", "returned 5"])
        #expect(log.faults.isEmpty)
    }

    // The handler runs before the call's operation, and the hop lands after the job that runs it: the member runs, the
    // port answers, and only then is the call cancelled.
    @Test func aTaskCancelledBeforeItCallsRunsTheMemberAndThenCancelsItOnce() async {
        port.onRunAwaited = { _, _ in false }
        startCancelled(5)
        await settle()
        #expect(Array(log.all.dropFirst()) == ["run 5 call 1 [10]", "cancel 1"])
        port.complete(1)
        await settle()
        #expect(Array(log.all.dropFirst()) == ["run 5 call 1 [10]", "cancel 1", "returned 5"])
        #expect(log.faults.isEmpty)
    }

    // Task.immediate runs the call inside the caller's job, so the hop lands after that job too, whatever the caller
    // does after the call suspends. It needs a Swift 6.2 compiler and macOS or iOS 26, as above.
    #if compiler(>=6.2)
    @available(macOS 26.0, iOS 26.0, *)
    @Test func anImmediateTaskCancelledBeforeItCallsRunsTheMemberAndThenCancelsItOnce() async {
        port.onRunAwaited = { _, _ in false }
        Task.immediate { [connection, log] in
            withUnsafeCurrentTask { $0?.cancel() }
            await connection.runAwaited(5) { writer in writer.writeInt(5) }
            log.add("returned 5")
        }
        log.add("caller goes on")
        await settle()
        #expect(Array(log.all.dropFirst()) == ["run 5 call 1 [10]", "caller goes on", "cancel 1"])
        port.complete(1)
        await settle()
        #expect(returned == ["returned 5"])
    }
    #endif

    /// A call that did not wait has nothing to cancel, whether its task was cancelled before it called or after it
    /// returned.
    @Test(arguments: ["answered true", "closed", "faulted", "refused write", "port gone"])
    func aCallThatDidNotWaitIsNeverCancelled(_ why: String) async {
        let log = ConnectionLog()
        var port: ConnectionPort? = ConnectionPort(log)
        let connection = connect(port!)
        switch why {
        case "closed": connection.close()
        case "faulted": port!.sendInt(77, 1)
        case "port gone": port = nil
        default: break
        }
        let write: (inout OahuWriter) throws(OahuWriteError) -> Void = why == "refused write"
            ? { writer throws(OahuWriteError) in try writer.writeCount(-1) }
            : { writer in writer.writeInt(5) }
        let task = Task {
            withUnsafeCurrentTask { $0?.cancel() }
            await connection.runAwaited(5, write)
            log.add("returned 5")
        }
        await settle()
        task.cancel()
        let after = Task {
            await connection.runAwaited(5, write)
            log.add("returned 5")
        }
        await settle()
        after.cancel()
        await settle()
        #expect(log.all.filter { $0 == "returned 5" }.count == 2)
        #expect(!log.all.contains { $0.hasPrefix("cancel") })
        withExtendedLifetime(port) {}
    }

    @Test(arguments: ["completed", "closed", "faulted"])
    func aCancelThatTheCallsEndOvertakesSendsNothing(_ end: String) async {
        port.onRunAwaited = { _, _ in false }
        let task = start(5)
        await settle()
        task.cancel()
        switch end {
        case "completed": port.complete(1)
        case "closed": connection.close()
        default: port.sendInt(77, 1)
        }
        await settle()
        #expect(returned == ["returned 5"])
        #expect(cancels.isEmpty)
    }

    // A nested turn of the main run loop, as a modal one, could land a cancel inside the close, once the screen has
    // closed and before the waiting calls return. The test makes the cancel's entry from a stream's finishing step,
    // which the close runs then: it sends nothing.
    @Test func aCancelThatLandsInsideTheCloseSendsNothing() async {
        port.onRunAwaited = { _, _ in false }
        connection.open(
            stream: 1, requiresReplay: false,
            handler: StreamHandler(
                decode: { _ throws(StreamDecodeFailure) in {} },
                finish: { [connection, log] in
                    connection.cancelIfWaiting(1)
                    log.add("finish 1")
                }))
        start(5)
        await settle()
        connection.close()
        await settle()
        #expect(Array(log.all.dropFirst()) == ["subscribe 1", "run 5 call 1 [10]", "finish 1", "unsubscribe 1", "returned 5"])
    }

    @Test func aCancelAfterAFaultWhoseStopReturnedSendsNothing() async {
        port.onRunAwaited = { _, _ in false }
        let task = start(5)
        await settle()
        port.sendInt(77, 1)
        task.cancel()
        await settle()
        #expect(returned == ["returned 5"])
        #expect(cancels.isEmpty)
        #expect(log.faults == ["fault Stream 77 received a message but is not open."])
    }

    // A fault raised on another thread latches at once, and returns the waiting calls only once its report and stop
    // have returned there: a cancel that lands in between finds the call waiting, and sends nothing to the port.
    @Test func aCancelWhileAFaultOnAnotherThreadIsBeingReportedSendsNothing() async {
        port.onRunAwaited = { _, _ in false }
        let task = start(5)
        await settle()
        // The report holds the other thread until the test lets it go, which it does however the test ends: a signal
        // more than the waits leaves the semaphore above its start, which is allowed.
        let release = DispatchSemaphore(value: 0)
        defer { release.signal() }
        port.onFault = { release.wait() }
        Thread { [connection] in connection.complete(1) }.start()
        guard await yield(until: { !log.faults.isEmpty }, "the fault's report on the other thread") else { return }
        task.cancel()
        await settle()
        #expect(cancels.isEmpty)
        #expect(returned.isEmpty)
        release.signal()
        guard await yield(until: { returned.contains("returned 5") }, "the return after the stop") else { return }
        #expect(log.faults == ["fault Call 1 completed off the main thread. [secondary thread]"])
        #expect(cancels.isEmpty)
    }

    @Test func aPortReleasedBeforeTheCancelLandsGetsNothing() async {
        let log = ConnectionLog()
        weak var released: ConnectionPort?
        var port: ConnectionPort? = ConnectionPort(log)
        port!.onRunAwaited = { _, _ in false }
        released = port
        let connection = connect(port!)
        let task = Task {
            await connection.runAwaited(5) { _ in }
            log.add("returned 5")
        }
        await settle()
        task.cancel()
        port = nil
        #expect(released == nil)
        await settle()
        #expect(log.all == ["connect", "run 5 call 1 []"])
        connection.close()
        await settle()
        #expect(log.all == ["connect", "run 5 call 1 []", "returned 5"])
    }

    // All in one job, before the hop can land: a call answered at once whose task was cancelled before it called
    // leaves a hop on its way, which holds the connection weakly, so the connection goes when its last owner lets go.
    @Test func aCancelOnItsWayDoesNotKeepTheConnectionAlive() async {
        weak var released: OahuConnection?
        let releasedBeforeTheHop = await Task { [port] () -> Bool in
            withUnsafeCurrentTask { $0?.cancel() }
            do {
                let connection = connect(port)
                await connection.runAwaited(5) { _ in }
                released = connection
                // The port holds its sink, as the host's holds the connection until the screen closes.
                port.sink = nil
            }
            return released == nil
        }.value
        #expect(releasedBeforeTheHop)
        await settle()
        #expect(cancels.isEmpty)
    }

    @Test func onlyTheCancelledCallsIdIsSent() async {
        port.onRunAwaited = { _, _ in false }
        start(5)
        await settle()
        let second = start(6)
        await settle()
        second.cancel()
        await settle()
        #expect(cancels == ["cancel 2"])
        port.complete(2)
        port.complete(1)
        await settle()
        // Each call is a task of its own, and the order in which the main actor runs two tasks that are ready is not
        // the connection's to promise.
        #expect(returned.sorted() == ["returned 5", "returned 6"])
        #expect(cancels == ["cancel 2"])
    }

    @Test func aCancelOffTheMainThreadArrivesOnTheMainThreadOnce() async throws {
        port.onRunAwaited = { _, _ in false }
        let task = start(5)
        await settle()
        try onThread(stackSize: 1 << 19) { task.cancel() }
        await Task.detached { task.cancel() }.value
        await settle()
        #expect(cancels == ["cancel 1"])
        port.complete(1)
        await settle()
        #expect(returned == ["returned 5"])
        #expect(log.faults.isEmpty)
    }

    /// The port may deliver messages, or complete the call, inside the cancel; the call returns once.
    @Test(arguments: ["delivers", "completes", "delivers then completes"])
    func whatHappensDuringTheCancelReturnsTheCallOnce(_ during: String) async {
        let latest = Latest()
        connection.openInts(1, log: log) { latest.value = $0 }
        port.onRunAwaited = { _, _ in false }
        // Weakly: the port holds the hook and its sink, the connection, which would otherwise outlive the test.
        port.onCancel = { [weak port] call in
            if during.hasPrefix("delivers") { port?.sendInt(1, 9) }
            if during.hasSuffix("completes") { port?.complete(call) }
        }
        let task = Task { [connection, log] in
            await connection.runAwaited(5) { _ in }
            log.add("returned seeing \(latest.value)")
        }
        await settle()
        task.cancel()
        await settle()
        #expect(cancels == ["cancel 1"])
        #expect(latest.value == (during.hasPrefix("delivers") ? 9 : 0))
        if !during.hasSuffix("completes") {
            #expect(returned.isEmpty)
            port.complete(1)
            await settle()
        }
        #expect(returned == [during.hasPrefix("delivers") ? "returned seeing 9" : "returned seeing 0"])
        #expect(log.faults.isEmpty)
    }

    @Test func cancellingTwiceOrAfterTheCallReturnedSendsNothingMore() async {
        port.onRunAwaited = { _, _ in false }
        let task = start(5)
        await settle()
        task.cancel()
        task.cancel()
        await settle()
        port.complete(1)
        await settle()
        task.cancel()
        await settle()
        #expect(cancels == ["cancel 1"])
        #expect(returned == ["returned 5"])
    }

    @Test func aPreviewPortsCallFromACancelledTaskRunsAndIsNeverWaitingToBeCancelled() async {
        let log = ConnectionLog()
        let preview = OahuPreviewPort(stop: { log.add("stop \($0)") })
        preview.on(3) { _ in log.add("handled 3") }
        let connection = OahuConnection(previewPort: preview)
        Task {
            withUnsafeCurrentTask { $0?.cancel() }
            await connection.runAwaited(3) { _ in }
            log.add("returned 3")
        }
        await settle()
        #expect(log.all == ["handled 3", "returned 3"])
        #expect(preview.reportedFault == nil)
    }

    @Test func aPreviewPortCompletesACallWhenItsHandlerReturns() async {
        let log = ConnectionLog()
        let preview = OahuPreviewPort(stop: { log.add("stop \($0)") })
        preview.on(3) { _ in log.add("handled 3") }
        let connection = OahuConnection(previewPort: preview)
        Task {
            await connection.runAwaited(3) { _ in }
            log.add("returned 3")
        }
        await settle()
        #expect(log.all == ["handled 3", "returned 3"])
        #expect(preview.calls == [OahuPreviewCall(member: 3, argument: [])])
    }
}
