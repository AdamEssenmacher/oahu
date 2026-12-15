import Foundation
@testable import OahuRuntime
import Testing

/// The limit on messages one outermost sink call applies, ported from the Kotlin connection's tests.
@MainActor
struct ApplyLimitTests {
    /// Records only faults, so a million subscribes leave no log behind. Replays one int when `replays` is set.
    final class LimitPort: NSObject, OahuPort, @unchecked Sendable {
        var sink: OahuSink?
        var replays = false
        var faults: [String] = []
        var onRun: (Int32) -> Void = { _ in }

        func connect(_ sink: OahuSink) { self.sink = sink }
        func subscribe(_ stream: Int32) { if replays { sendInt(stream, 1) } }
        func unsubscribe(_ stream: Int32) {}
        func run(_ member: Int32, bytes: UnsafeRawPointer?, length: Int) { onRun(member) }
        func run(_ member: Int32, call: Int64, bytes: UnsafeRawPointer?, length: Int) -> Bool {
            onRun(member)
            return true
        }
        func cancel(_ call: Int64) {}
        func reportFault(_ message: String) { faults.append(message) }

        func sendInt(_ stream: Int32, _ value: Int32) {
            let message = try! OahuWriter.encode { writer in writer.writeInt(value) }
            message.withUnsafeBytes { sink!.receive(stream, bytes: $0.baseAddress, length: $0.count) }
        }
    }

    let port = LimitPort()
    let connection: OahuConnection

    init() {
        connection = OahuConnection(port: port, stop: { _ in })
    }

    /// Opens `stream`, whose each message is applied with `apply`.
    func openInts(_ stream: Int32, apply: @escaping @MainActor (Int32) -> Void) {
        connection.open(
            stream: stream, requiresReplay: false,
            handler: StreamHandler(decode: { reader throws(StreamDecodeFailure) in
                let value = try StreamDecodeFailure.reading { () throws(OahuFormatError) in try reader.readInt() }
                return { apply(value) }
            }))
    }

    /// Counts how values held by applies are released, and whether the fault had been reported by then.
    final class Releases {
        var beforeFault = 0
        var afterFault = 0
    }

    final class Held {
        let release: @MainActor @Sendable () -> Void
        init(_ release: @escaping @MainActor @Sendable () -> Void) { self.release = release }
        deinit {
            let release = self.release
            MainActor.assumeIsolated { release() }
        }
    }

    /// Opens `stream` so that the port replays it on every subscribe, and each apply runs `onApply`.
    func openReplaying(
        _ stream: Int32, releases: Releases? = nil, onApply: @escaping @MainActor () -> Void
    ) {
        let port = port
        let held = releases.map { releases in
            { @MainActor @Sendable in
                if port.faults.isEmpty { releases.beforeFault += 1 } else { releases.afterFault += 1 }
            }
        }
        connection.open(
            stream: stream, requiresReplay: true,
            handler: StreamHandler(decode: { reader throws(StreamDecodeFailure) in
                _ = try StreamDecodeFailure.reading { () throws(OahuFormatError) in try reader.readInt() }
                let value = held.map(Held.init)
                return {
                    _ = value
                    onApply()
                }
            }))
    }

    /// Kotlin's test uses a keyed list's batch callback; the Swift keyed list comes later, so a replaying stream
    /// stands in for it, as the limit counts every message whatever its stream's kind.
    @Test func aBatchCallbackThatReopensItsStreamOnEveryReplayFaultsAtTheDeliveryLimit() {
        port.replays = true
        let releases = Releases()
        var callbacks = 0
        func open() {
            openReplaying(3, releases: releases) { [connection] in
                callbacks += 1
                // Bounded, so a connection without the limit ends the test instead of running forever.
                guard callbacks <= 1_000_010 else { return }
                connection.unsubscribe(3)
                open()
            }
        }
        open()
        #expect(callbacks == 1_000_000)
        #expect(port.faults == ["Stream 3 exceeded the limit of 1,000,000 messages applied in one delivery."])
        #expect(connection.isClosed)
        // The message the limit refused is dropped, and released only after the fault was reported.
        #expect(releases.afterFault == 1)
        #expect(connection.queueStorageCount == 0)
    }

    @Test func theLimitFaultReadsAsKotlinsForTheCurrentLimit() {
        let kotlin = "Stream 3 exceeded the limit of 1,000,000 messages applied in one delivery."
        #expect(maxAppliesPerDelivery == 1_000_000)
        #expect(applyLimitMessage(stream: 3) == kotlin)
    }

    @Test(arguments: [(1, "1"), (999, "999"), (1_000, "1,000"), (2_500, "2,500"), (12_345_678, "12,345,678")])
    func theLimitFaultTakesItsNumberFromTheLimit(_ limit: Int, _ written: String) {
        #expect(applyLimitMessage(stream: 7, limit: limit)
            == "Stream 7 exceeded the limit of \(written) messages applied in one delivery.")
    }

    @Test func aLargeNestedBurstBelowTheLimitAppliesInArrivalOrder() {
        var seen: [Int32] = []
        for stream: Int32 in [5, 6] { openInts(stream) { seen.append($0) } }
        openInts(0) { [port] _ in
            for value in 0..<Int32(200_000) { port.sendInt(5 + value % 2, value) }
        }
        port.sendInt(0, 0)
        #expect(seen == Array(0..<Int32(200_000)))
        #expect(port.faults.isEmpty)
    }

    @Test func aDeliveryOfExactlyTheLimitApplies() {
        var callbacks = 0
        var largestStorage = 0
        func open() {
            openReplaying(3) { [connection] in
                callbacks += 1
                largestStorage = max(largestStorage, connection.queueStorageCount)
                guard callbacks < 999_999 else { return }
                connection.unsubscribe(3)
                open()
            }
        }
        // The chain starts from a message for stream 0, so no open outside a delivery sees its stream end. The
        // delivery takes that message and 999,999 replays: exactly the limit.
        openInts(0) { _ in open() }
        port.replays = true
        port.sendInt(0, 0)
        #expect(callbacks == 999_999)
        #expect(port.faults.isEmpty)
        // The drain drops taken slots as it goes, so a long drain does not keep a slot for every message.
        #expect(largestStorage <= 2 * 1_024)
    }

    @Test func theCountStartsAgainWithEachOutermostDelivery() {
        var applied = 0
        openInts(5) { _ in applied += 1 }
        // Each outermost delivery takes its own message and 599,999 more.
        openInts(0) { [port] _ in
            for value in 0..<Int32(599_999) { port.sendInt(5, value) }
        }
        port.sendInt(0, 0)
        port.sendInt(0, 0)
        #expect(applied == 1_199_998)
        #expect(port.faults.isEmpty)
    }

    /// Opens state `stream`, whose replay is 0, and gives it a change the model has not registered for yet.
    func openHeldState(_ stream: Int32) -> OahuOpened<Int32> {
        port.replays = true
        let opened = connection.openState(stream) { reader throws(OahuFormatError) in try reader.readInt() }
        port.replays = false
        port.sendInt(stream, 1)
        return opened
    }

    /// Registers a change that runs member `stream`, whose port answers with the next value of the same stream, until
    /// `last` changes have been applied, or a few past the limit, so a connection without it ends the test.
    func feedBack(_ opened: OahuOpened<Int32>, _ stream: Int32, last: Int = 1_000_010) -> () -> Int {
        Self.feedBack(port, connection, opened, stream, last: last)
    }

    static func feedBack(
        _ port: LimitPort, _ connection: OahuConnection, _ opened: OahuOpened<Int32>, _ stream: Int32,
        last: Int = 1_000_010
    ) -> () -> Int {
        var changes = 0
        // Unowned: the port holds the first closure and the connection's target the second, and the suite owns both.
        port.onRun = { [unowned port] member in port.sendInt(member, 2) }
        opened.onChange { [unowned connection] _ in
            changes += 1
            guard changes < last else { return }
            connection.run(stream) { _ in }
        }
        return { changes }
    }

    // Issue 632: the drain a held value's apply starts is one delivery, so feedback from it reaches the limit.
    @Test func feedbackFromAHeldValueOutsideASinkCallFaultsAtTheDeliveryLimit() {
        let opened = openHeldState(1)
        let changes = feedBack(opened, 1)
        // The held value's apply and 999,999 changes: the next is refused.
        #expect(changes() == 1_000_000)
        #expect(port.faults == ["Stream 1 exceeded the limit of 1,000,000 messages applied in one delivery."])
        #expect(connection.isClosed)
        #expect(connection.queueStorageCount == 0)
    }

    @Test func aHeldValueAndItsFeedbackWithinTheLimitApply() {
        let opened = openHeldState(1)
        let changes = feedBack(opened, 1, last: 1_000_000)
        #expect(changes() == 1_000_000)
        #expect(port.faults.isEmpty)
    }

    @Test func theCountStartsAgainWithEachDeliveryAHeldValueStarts() {
        let first = openHeldState(1)
        let second = openHeldState(2)
        let firstChanges = feedBack(first, 1, last: 600_000)
        let secondChanges = feedBack(second, 2, last: 600_000)
        #expect(firstChanges() == 600_000)
        #expect(secondChanges() == 600_000)
        #expect(port.faults.isEmpty)
    }

    @Test func aHeldValueAppliedInsideASinkCallCountsTowardThatDelivery() {
        let opened = openHeldState(1)
        var changes: () -> Int = { 0 }
        // The sink call's own message counts one, the held value one, and 999,998 changes reach the limit.
        // Unowned, and not through the suite: the connection holds this handler, and the suite holds the connection.
        openInts(0) { [unowned port, unowned connection] _ in
            changes = Self.feedBack(port, connection, opened, 1)
        }
        port.sendInt(0, 0)
        #expect(changes() == 999_999)
        #expect(port.faults == ["Stream 1 exceeded the limit of 1,000,000 messages applied in one delivery."])
    }
}
