import Foundation
@testable import OahuRuntime
import Testing

extension OahuConnection {
    func openIntEvents(_ stream: Int32) -> OahuEvents<Int32> {
        openEvents(stream) { reader throws(OahuFormatError) in try reader.readInt() }
    }
}

/// Counts what happened on any task, and lets a test wait, without sleeping, until a count is reached. A wait ends
/// when its task is cancelled, as a test's time limit cancels it, and then records an issue, so a count that is never
/// reached fails the test instead of stalling the run.
final class Tally: @unchecked Sendable {
    private let lock = NSLock()
    private var count = 0
    private var nextWait = 0
    private var waiters: [Int: (target: Int, continuation: CheckedContinuation<Void, Never>)] = [:]
    // Waits whose task was cancelled before they were registered.
    private var abandoned: Set<Int> = []

    func add() {
        let ready = lock.withLock { () -> [CheckedContinuation<Void, Never>] in
            count += 1
            let ready = waiters.filter { $0.value.target <= count }
            for id in ready.keys { waiters[id] = nil }
            return ready.values.map(\.continuation)
        }
        for waiter in ready { waiter.resume() }
    }

    func reach(_ target: Int, sourceLocation: SourceLocation = #_sourceLocation) async {
        let id = lock.withLock { () -> Int in
            defer { nextWait += 1 }
            return nextWait
        }
        await withTaskCancellationHandler {
            await withCheckedContinuation { continuation in
                let ready = lock.withLock { () -> Bool in
                    guard count < target, !abandoned.contains(id) else { return true }
                    waiters[id] = (target, continuation)
                    return false
                }
                if ready { continuation.resume() }
            }
        } onCancel: {
            let waiter = lock.withLock { () -> CheckedContinuation<Void, Never>? in
                abandoned.insert(id)
                return waiters.removeValue(forKey: id)?.continuation
            }
            waiter?.resume()
        }
        let reached = lock.withLock { count >= target }
        if !reached { Issue.record("The count never reached \(target).", sourceLocation: sourceLocation) }
    }
}

/// Carries an iterator made on the test's task into the task that uses it, so the collector starts at a known point.
final class Carried<Value>: @unchecked Sendable {
    var value: Value
    init(_ value: Value) { self.value = value }
}

extension Task where Failure == Never {
    /// The task's result. Cancelling the waiting test, as its time limit does, cancels the task, so a collector that
    /// never ends fails the test instead of hanging the run.
    var result: Success {
        get async { await withTaskCancellationHandler { await value } onCancel: { cancel() } }
    }
}

extension OahuEvents {
    /// Starts a collector now and reads it on a new task until the stream ends, calling `received` on the main actor
    /// with each occurrence. The task runs on the main actor, or on no actor when `detached` is true.
    func collect(
        detached: Bool = false, _ received: @escaping @Sendable @MainActor (Element) -> Void = { _ in }
    ) -> Task<[Element], Never> {
        let iterator = Carried(makeAsyncIterator())
        if detached {
            return Task.detached {
                var seen: [Element] = []
                while let value = await iterator.value.next() {
                    seen.append(value)
                    await received(value)
                }
                return seen
            }
        }
        return Task { @MainActor in
            var seen: [Element] = []
            while let value = await iterator.value.next() {
                seen.append(value)
                received(value)
            }
            return seen
        }
    }

    func next(_ iterator: inout Iterator, count: Int) async -> [Element] {
        var values: [Element] = []
        for _ in 0..<count {
            guard let value = await iterator.next() else { break }
            values.append(value)
        }
        return values
    }
}

/// An occurrence that, when it is released, makes an iterator of the stream that held it, as an object's deinit can.
final class Reentrant: Sendable {
    final class Stream: @unchecked Sendable {
        weak var events: OahuEvents<Reentrant>?
    }

    let stream: Stream
    let log: ConnectionLog

    init(_ stream: Stream, _ log: ConnectionLog) {
        self.stream = stream
        self.log = log
    }

    deinit {
        if let events = stream.events { _ = events.makeAsyncIterator() }
        log.add("released")
    }
}

/// An occurrence's deinit runs after the stream's lock is released, on every path that lets one go.
struct ReleaseTests {
    let log = ConnectionLog()
    let stream = Reentrant.Stream()
    let events = OahuEvents<Reentrant>()

    init() { stream.events = events }

    func publish(_ count: Int) {
        for _ in 0..<count { events.publish(Reentrant(stream, log)) }
    }

    var released: Int { log.all.count }

    @Test func aFullStartupBufferReleasesItsOldestAfterTheLock() {
        publish(65)
        // The released occurrence's iterator was the first collector: it took the other 64 and went away with them.
        #expect(released == 65)
        #expect(events.held == nil)
        #expect(events.buffered == [])
    }

    @Test func aFullCollectorBufferReleasesItsOldestAfterTheLock() {
        let iterator = events.makeAsyncIterator()
        publish(65)
        #expect(released == 1)
        #expect(events.buffered == [64])
        withExtendedLifetime(iterator) {}
    }

    @Test func endingReleasesTheStartupBufferAfterTheLock() {
        publish(3)
        events.finish()
        #expect(released == 3)
        #expect(events.held == nil)
    }

    @Test func anIteratorThatGoesAwayReleasesItsBufferAfterTheLock() {
        do {
            let iterator = events.makeAsyncIterator()
            publish(2)
            #expect(released == 0)
            withExtendedLifetime(iterator) {}
        }
        #expect(released == 2)
        #expect(events.buffered == [])
    }

    @Test func aCancelledCollectorReleasesItsBufferAfterTheLock() async {
        let iterator = Carried(events.makeAsyncIterator())
        publish(2)
        let cancelled = Task.detached {
            withUnsafeCurrentTask { $0?.cancel() }
            return await iterator.value.next() == nil
        }
        #expect(await cancelled.value)
        #expect(released == 2)
        #expect(events.buffered == [])
    }
}

// A read that waits for an occurrence that never comes fails the test instead of hanging the run.
@MainActor
@Suite(.timeLimit(.minutes(1)))
struct EventsTests {
    let log = ConnectionLog()
    let port: ConnectionPort
    let connection: OahuConnection

    init() {
        port = ConnectionPort(log)
        connection = connect(port)
    }

    func send(_ value: Int32) { port.sendInt(1, value) }

    // Kotlin: startupKeepsTheNewest64ForOnlyTheFirstCollector.
    @Test func theFirstCollectorAloneInheritsTheNewest64SinceSubscribe() async {
        port.replay = { [port] stream in for value: Int32 in 0..<70 { port.sendInt(stream, value) } }
        let events = connection.openIntEvents(1)
        #expect(events.held == 64)
        var first = events.makeAsyncIterator()
        var second = events.makeAsyncIterator()
        #expect(events.held == nil)
        #expect(await events.next(&first, count: 64) == Array(6..<70))
        send(7)
        send(7)
        #expect(await events.next(&first, count: 2) == [7, 7])
        #expect(await events.next(&second, count: 2) == [7, 7])
    }

    // Kotlin: failedDetachFinishesCollectorsBeforeThePortRetry. A Swift port cannot throw, so what remains is that
    // unsubscribe ends the collectors, ignores a message during the detach and leaves later iterations ended.
    @Test func unsubscribeEndsTheCollectorsAndIgnoresAMessageDuringTheDetach() async {
        let events = connection.openIntEvents(1)
        let collector = events.collect()
        send(1)
        port.onUnsubscribe = { [port] stream in port.sendInt(stream, 2) }
        connection.unsubscribe(1)
        #expect(await collector.result == [1])
        var later = events.makeAsyncIterator()
        #expect(await later.next() == nil)
        #expect(log.faults.isEmpty)
    }

    // Kotlin: cancellationDropsTheGapBeforeRecollection.
    @Test func occurrencesWithNoCollectorAfterTheFirstAreDropped() async {
        let events = connection.openIntEvents(1)
        let parked = Tally()
        events.onPark { parked.add() }
        let first = events.collect()
        await parked.reach(1)
        first.cancel()
        #expect(await first.result == [])
        send(1)
        #expect(events.buffered == [])
        #expect(events.held == nil)
        var second = events.makeAsyncIterator()
        send(2)
        #expect(await second.next() == 2)
        #expect(log.all.filter { $0.hasPrefix("unsubscribe") }.isEmpty)
    }

    // Kotlin: slowCollectorDrainsItsOwnNewest64OnClose.
    @Test func aSlowCollectorDrainsItsOwnNewest64OnClose() async {
        let events = connection.openIntEvents(1)
        var slow = events.makeAsyncIterator()
        var fast = events.makeAsyncIterator()
        var fastSeen: [Int32] = []
        send(0)
        #expect(await slow.next() == 0)
        fastSeen += await events.next(&fast, count: 1)
        for value: Int32 in 1..<80 {
            send(value)
            fastSeen += await events.next(&fast, count: 1)
        }
        connection.close()
        #expect(await events.next(&slow, count: 100) == Array(16..<80))
        #expect(fastSeen == Array(0..<80))
        #expect(await fast.next() == nil)
        var later = events.makeAsyncIterator()
        #expect(await later.next() == nil)
    }

    // Kotlin: unsubscribeDiscardsUnclaimedEventsAndAllowsAFreshStream.
    @Test func unsubscribeDiscardsUnclaimedOccurrencesAndAllowsAFreshStream() async {
        let old = connection.openIntEvents(1)
        send(1)
        connection.unsubscribe(1)
        let next = connection.openIntEvents(1)
        send(2)
        var oldIterator = old.makeAsyncIterator()
        var nextIterator = next.makeAsyncIterator()
        #expect(await oldIterator.next() == nil)
        #expect(await nextIterator.next() == 2)
        connection.close()
    }

    // Kotlin: rejectedMessageIsNeverBufferedAndCloseAfterFaultCompletesCollectors and
    // unsubscribeAfterFaultCompletesCollectorsWithoutCallingThePort.
    @Test(arguments: [true, false])
    func aRefusedMessageIsNeverBufferedAndEndingAfterTheFaultEndsTheCollectors(_ closes: Bool) async {
        let events = connection.openIntEvents(1)
        let collector = events.collect()
        send(4)
        port.send(1) { writer in
            writer.writeInt(5)
            writer.writeBool(true)
        }
        #expect(log.faults == ["fault Stream 1 received a message that does not decode: leftoverBytes at byte 1."])
        if closes { connection.close() } else { connection.unsubscribe(1) }
        #expect(await collector.result == [4])
        var later = events.makeAsyncIterator()
        #expect(await later.next() == nil)
        #expect(!log.all.contains { $0.hasPrefix("unsubscribe") })
    }

    // Kotlin: nullAndDuplicateOccurrencesRemainDistinct.
    @Test func nilAndEqualOccurrencesStayDistinct() async {
        let events = connection.openEvents(1) { reader throws(OahuFormatError) in
            try reader.readNullable { reader throws(OahuFormatError) in try reader.readString() }
        }
        var iterator = events.makeAsyncIterator()
        for _ in 0..<2 {
            port.send(1) { writer throws(OahuWriteError) in
                try writer.writeNullable(nil as String?) { writer, value throws(OahuWriteError) in
                    try writer.writeString(value)
                }
            }
        }
        let first = await iterator.next()
        let second = await iterator.next()
        #expect(first == .some(nil))
        #expect(second == .some(nil))
        #expect(events.buffered == [0])
    }

    // Kotlin: closingFromAnInlineCollectorFinishesTheCurrentBroadcast. A Swift collector resumes after the sink call,
    // so every collector already holds the occurrence when one of them closes the screen.
    @Test func aCollectorThatClosesTheScreenLeavesTheOccurrenceWithTheOthers() async {
        let events = connection.openIntEvents(1)
        let parked = Tally()
        events.onPark { parked.add() }
        let first = events.collect { [connection] _ in connection.close() }
        let second = events.collect()
        await parked.reach(2)
        send(42)
        #expect(await first.result == [42])
        #expect(await second.result == [42])
        var later = events.makeAsyncIterator()
        #expect(await later.next() == nil)
    }

    // Kotlin: nestedPublicationKeepsTheSameOrderForBothCollectors.
    @Test func anOccurrenceACollectorCausesKeepsTheSameOrderForEveryCollector() async {
        let events = connection.openIntEvents(1)
        let parked = Tally()
        let sent = Tally()
        events.onPark { parked.add() }
        let first = events.collect { [port] value in
            guard value == 1 else { return }
            port.sendInt(1, 2)
            sent.add()
        }
        let second = events.collect()
        await parked.reach(2)
        send(1)
        await sent.reach(1)
        connection.unsubscribe(1)
        #expect(await first.result == [1, 2])
        #expect(await second.result == [1, 2])
    }

    @Test func anOccurrenceSentInsideARunThatACollectorMakesReachesEveryCollector() async {
        let events = connection.openIntEvents(1)
        port.onRun = { [port] member, _, _ in if member == 9 { port.sendInt(1, 100) } }
        let parked = Tally()
        let ran = Tally()
        events.onPark { parked.add() }
        let first = events.collect { [connection] value in
            guard value == 1 else { return }
            connection.run(9) { _ in }
            ran.add()
        }
        let second = events.collect()
        await parked.reach(2)
        send(1)
        await ran.reach(1)
        connection.close()
        #expect(await first.result == [1, 100])
        #expect(await second.result == [1, 100])
        #expect(log.all.contains("run 9 []"))
    }

    @Test func twoCollectorsOnOtherTasksEachReceiveEveryOccurrence() async {
        let events = connection.openIntEvents(1)
        let parked = Tally()
        events.onPark { parked.add() }
        let first = events.collect(detached: true)
        let second = events.collect(detached: true)
        await parked.reach(2)
        for value: Int32 in 1...10 { send(value) }
        connection.close()
        #expect(await first.result == Array(1...10))
        #expect(await second.result == Array(1...10))
    }

    @Test func aCollectorOnAnotherTaskWaitsAndResumes() async {
        let events = connection.openIntEvents(1)
        let parked = Tally()
        events.onPark { parked.add() }
        let collector = events.collect(detached: true)
        for value: Int32 in 1...3 {
            await parked.reach(Int(value))
            send(value)
        }
        await parked.reach(4)
        connection.unsubscribe(1)
        #expect(await collector.result == [1, 2, 3])
    }

    @Test(arguments: [64, 65])
    func aFullBufferReplacesItsOldestOccurrence(_ sent: Int) async {
        let events = connection.openIntEvents(1)
        // Before the first collector, and after it.
        for value in 0..<sent { send(Int32(value)) }
        #expect(events.held == 64)
        var iterator = events.makeAsyncIterator()
        for value in 0..<sent { send(Int32(1000 + value)) }
        #expect(events.buffered == [64])
        let expected = (sent - 64)..<sent
        #expect(await events.next(&iterator, count: 64) == expected.map { Int32(1000 + $0) })
    }

    @Test func aStartupBufferOverflowKeepsTheNewest64() async {
        let events = connection.openIntEvents(1)
        for value: Int32 in 0..<65 { send(value) }
        var iterator = events.makeAsyncIterator()
        #expect(await events.next(&iterator, count: 64) == Array(1..<65))
        #expect(events.buffered == [0])
    }

    @Test func aLaterCollectorStartsWithTheNextOccurrence() async {
        let events = connection.openIntEvents(1)
        send(0)
        var first = events.makeAsyncIterator()
        send(1)
        var second = events.makeAsyncIterator()
        send(2)
        #expect(events.buffered == [3, 1])
        #expect(await events.next(&first, count: 3) == [0, 1, 2])
        #expect(await events.next(&second, count: 1) == [2])
    }

    @Test(arguments: [true, false])
    func endingLetsEachCollectorDrainThenEnds(_ closes: Bool) async {
        let events = connection.openIntEvents(1)
        let parked = Tally()
        events.onPark { parked.add() }
        let waiting = events.collect(detached: true)
        var holding = events.makeAsyncIterator()
        await parked.reach(1)
        send(1)
        send(2)
        await parked.reach(2)
        if closes { connection.close() } else { connection.unsubscribe(1) }
        #expect(await waiting.result == [1, 2])
        #expect(await events.next(&holding, count: 3) == [1, 2])
        #expect(await holding.next() == nil)
        #expect(events.buffered == [])
    }

    @Test func aCancelledCollectorEndsAndFreesItsBuffer() async {
        let events = connection.openIntEvents(1)
        let parked = Tally()
        events.onPark { parked.add() }
        let waiting = events.collect(detached: true)
        await parked.reach(1)
        let holding = events.makeAsyncIterator()
        send(1)
        #expect(events.buffered == [0, 1])
        await parked.reach(2)
        #expect(events.buffered == [0, 1])
        waiting.cancel()
        #expect(await waiting.result == [1])
        #expect(events.buffered == [1])

        // A collector holding occurrences ends at its next read once its task is cancelled, and frees what it holds.
        let carried = Carried(holding)
        let cancelled = Task.detached {
            withUnsafeCurrentTask { $0?.cancel() }
            return await carried.value.next()
        }
        #expect(await cancelled.result == nil)
        #expect(events.buffered == [])
        send(2)
        #expect(events.buffered == [])
        _ = holding
    }

    @Test func anIteratorThatGoesAwayRemovesItsCollector() async {
        let events = connection.openIntEvents(1)
        send(1)
        do {
            var iterator = events.makeAsyncIterator()
            #expect(await iterator.next() == 1)
            send(2)
            #expect(events.buffered == [1])
        }
        #expect(events.buffered == [])
    }

    @Test func noCycleKeepsTheConnectionOrTheEventsAlive() async {
        let log = ConnectionLog()
        let port = ConnectionPort(log)
        weak var weakConnection: OahuConnection?
        weak var weakEvents: OahuEvents<Int32>?
        var kept: OahuEvents<Int32>?
        do {
            let connection = connect(port)
            let events = connection.openIntEvents(1)
            weakConnection = connection
            weakEvents = events
            port.sendInt(1, 1)
            var iterator = events.makeAsyncIterator()
            #expect(await iterator.next() == 1)
            kept = events
        }
        // The port keeps its sink, as the managed exporter does; drop it as the exporter's release would.
        port.sink = nil
        #expect(weakConnection == nil)
        #expect(weakEvents != nil)
        kept = nil
        #expect(weakEvents == nil)
        _ = kept
    }

    @Test func aFaultDuringTheSubscribeGivesAnEndedStream() async {
        port.replay = { [port] stream in
            port.sendInt(stream, 1)
            port.send(stream) { writer in
                writer.writeInt(2)
                writer.writeBool(true)
            }
        }
        let events = connection.openIntEvents(1)
        #expect(log.faults == ["fault Stream 1 received a message that does not decode: leftoverBytes at byte 1."])
        // What arrived during the subscribe is discarded, and an iteration ends at once rather than wait for close.
        #expect(events.held == nil)
        var iterator = events.makeAsyncIterator()
        #expect(await iterator.next() == nil)
    }

    @Test func aMainActorCollectorRunsOnlyAfterTheSinkCallReturns() async {
        port.replay = { [port] stream in if stream == 1 { port.sendInt(1, 0) } }
        let state = connection.openState(1) { reader throws(OahuFormatError) in try reader.readInt() }
        let events = connection.openIntEvents(2)
        state.onChange { [port, log] value in
            log.add("state \(value)")
            guard value == 1 else { return }
            port.sendInt(2, 42)
            port.sendInt(1, 2)
        }
        let parked = Tally()
        events.onPark { parked.add() }
        let collector = events.collect { [log] value in log.add("collected \(value)") }
        await parked.reach(1)
        port.sendInt(1, 1)
        log.add("returned")
        await parked.reach(2)
        connection.close()
        #expect(await collector.result == [42])
        #expect(log.all.filter { !$0.hasPrefix("subscribe") && !$0.hasPrefix("unsubscribe") }.suffix(4) == [
            "state 1", "state 2", "returned", "collected 42",
        ])
    }

    /// A collector may see the model with changes that came after the occurrence, but never without one before it.
    @Test(arguments: [false, true])
    func aCollectorNeverSeesTheModelBeforeAChangeThatPrecededTheOccurrence(_ detached: Bool) async {
        final class Model: @unchecked Sendable { var value: Int32 = -1 }
        let model = Model()
        port.replay = { [port] stream in if stream == 1 { port.sendInt(1, 0) } }
        let state = connection.openState(1) { reader throws(OahuFormatError) in try reader.readInt() }
        model.value = state.initial
        state.onChange { model.value = $0 }
        let events = connection.openIntEvents(2)
        let parked = Tally()
        events.onPark { parked.add() }
        let seen = Carried<[Int32]>([])
        let collector = events.collect(detached: detached) { _ in seen.value.append(model.value) }
        await parked.reach(1)
        port.sendInt(1, 5)
        port.sendInt(2, 42)
        port.sendInt(1, 6)
        await parked.reach(2)
        connection.close()
        #expect(await collector.result == [42])
        #expect(seen.value.count == 1)
        #expect(seen.value.allSatisfy { $0 == 5 || $0 == 6 })
    }

    @Test func anOccurrenceSentWhileAnotherIsReadIsBufferedAfterIt() async {
        port.onRun = { [port] member, _, _ in if member == 5 { port.sendInt(1, 2) } }
        let events = connection.openEvents(1) { [connection] reader throws(OahuFormatError) in
            let value = try reader.readInt()
            if value == 1 { connection.run(5) { _ in } }
            return value
        }
        var iterator = events.makeAsyncIterator()
        send(1)
        #expect(await events.next(&iterator, count: 2) == [1, 2])
    }

    /// While the port detaches the stream, messages are ignored, so nothing more is published; a collector started
    /// then reads what was held and ends with the stream.
    @Test func aCollectorStartedWhileTheStreamIsDetachedReadsWhatWasHeldAndEnds() async {
        let events = connection.openIntEvents(1)
        send(1)
        let carried = Carried<OahuEvents<Int32>.Iterator?>(nil)
        port.onUnsubscribe = { [port] stream in
            carried.value = events.makeAsyncIterator()
            port.sendInt(stream, 2)
        }
        connection.unsubscribe(1)
        var iterator = carried.value!
        #expect(await events.next(&iterator, count: 3) == [1])
        #expect(log.faults.isEmpty)
    }

    #if compiler(>=6.2) && os(macOS)
    @Test func oneIteratorUsedByTwoTasksAtOnceTraps() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            let events = OahuEvents<Int32>()
            let parked = Tally()
            events.onPark { parked.add() }
            let first = Carried(events.makeAsyncIterator())
            let second = Carried(first.value)
            Task.detached { _ = await first.value.next() }
            await parked.reach(1)
            _ = await second.value.next()
            StderrPort.write("returned\n")
        }
        let output = String(decoding: result?.standardErrorContent ?? [], as: UTF8.self)
        #expect(output.contains("An OahuEvents iterator was used by two tasks at once."))
        #expect(!output.contains("returned"))
    }
    #endif
}
