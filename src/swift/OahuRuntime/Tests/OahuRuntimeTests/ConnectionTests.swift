import Foundation
@testable import OahuRuntime
import Testing

/// What the port, the handlers and the stop saw, in order, from any thread.
final class ConnectionLog: @unchecked Sendable {
    private let lock = NSLock()
    private var entries: [String] = []

    func add(_ entry: String) { lock.withLock { entries.append(entry) } }

    var all: [String] { lock.withLock { entries } }

    var faults: [String] { all.filter { $0.hasPrefix("fault ") } }
}

/// A synchronous exporter double. Hooks run inside the port calls, so they can call the sink back.
final class ConnectionPort: NSObject, OahuPort, @unchecked Sendable {
    let log: ConnectionLog
    var sink: OahuSink?
    var replay: (Int32) -> Void = { _ in }
    var onUnsubscribe: (Int32) -> Void = { _ in }
    var onRun: (Int32, [UInt8], () -> [UInt8]) -> Void = { _, _, _ in }
    /// Answers an awaited run, inside the call, after it is logged: true when no completion follows.
    var onRunAwaited: (Int32, Int64) -> Bool = { _, _ in true }
    /// Runs inside a cancel, after it is logged.
    var onCancel: (Int64) -> Void = { _ in }
    var onFault: () -> Void = {}

    init(_ log: ConnectionLog) { self.log = log }

    func connect(_ sink: OahuSink) {
        log.add("connect")
        self.sink = sink
    }

    func subscribe(_ stream: Int32) {
        log.add("subscribe \(stream)")
        replay(stream)
    }

    func unsubscribe(_ stream: Int32) {
        log.add("unsubscribe \(stream)")
        onUnsubscribe(stream)
    }

    func run(_ member: Int32, bytes: UnsafeRawPointer?, length: Int) {
        let argument = Array(UnsafeRawBufferPointer(start: bytes, count: length))
        log.add("run \(member) \(argument)")
        // The hook can read the borrowed bytes again after it has called the sink back.
        onRun(member, argument) { Array(UnsafeRawBufferPointer(start: bytes, count: length)) }
    }

    func run(_ member: Int32, call: Int64, bytes: UnsafeRawPointer?, length: Int) -> Bool {
        let argument = Array(UnsafeRawBufferPointer(start: bytes, count: length))
        log.add("run \(member) call \(call) \(argument)")
        return onRunAwaited(member, call)
    }

    func cancel(_ call: Int64) {
        log.add("cancel \(call)\(Thread.isMainThread ? "" : " [secondary thread]")")
        onCancel(call)
    }

    func reportFault(_ message: String) {
        log.add("fault \(message)\(Thread.isMainThread ? "" : " [secondary thread]")")
        onFault()
    }

    func send(_ stream: Int32, _ write: (inout OahuWriter) throws(OahuWriteError) -> Void = { _ in }) {
        let message = try! OahuWriter.encode(write)
        message.withUnsafeBytes { sink!.receive(stream, bytes: $0.baseAddress, length: $0.count) }
    }

    func sendInt(_ stream: Int32, _ value: Int32) {
        send(stream) { writer in writer.writeInt(value) }
    }

    func complete(_ call: Int64) { sink!.complete(call) }
}

extension OahuConnection {
    /// Opens a stream of ints whose handler logs each decode, apply and finish, and refuses a value when `refuse`
    /// gives a reason.
    func openInts(
        _ stream: Int32, requiresReplay: Bool = false, log: ConnectionLog,
        onApply: @escaping @MainActor (Int32) -> Void = { _ in },
        refuse: @escaping @MainActor (Int32) -> String? = { _ in nil },
        onDecode: @escaping @MainActor (Int32) -> Void = { _ in }
    ) {
        open(
            stream: stream, requiresReplay: requiresReplay,
            handler: StreamHandler(
                decode: { reader throws(StreamDecodeFailure) in
                    let value = try StreamDecodeFailure.reading { () throws(OahuFormatError) in try reader.readInt() }
                    log.add("decode \(stream): \(value)")
                    onDecode(value)
                    if let reason = refuse(value) { throw .refused(reason) }
                    return {
                        log.add("apply \(stream): \(value)")
                        onApply(value)
                    }
                },
                finish: { log.add("finish \(stream)") }))
    }
}

/// A connection whose stop logs and returns, so the test can look at what happened.
@MainActor
func connect(_ port: ConnectionPort) -> OahuConnection {
    let log = port.log
    return OahuConnection(port: port, stop: { log.add("stop \($0)") })
}

@MainActor
struct ConnectionTests {
    let log = ConnectionLog()
    let port: ConnectionPort
    let connection: OahuConnection

    init() {
        port = ConnectionPort(log)
        connection = connect(port)
    }

    @Test func connectingGivesThePortTheConnectionAsItsSink() {
        #expect(log.all == ["connect"])
        #expect(port.sink === connection)
        #expect(!connection.isClosed)
    }

    @Test func aReplayIsAppliedWithinTheSubscribe() {
        port.replay = { [port] stream in port.sendInt(stream, 7) }
        connection.openInts(3, requiresReplay: true, log: log)
        log.add("opened")
        #expect(log.all == ["connect", "subscribe 3", "decode 3: 7", "apply 3: 7", "opened"])
    }

    @Test func eachMessageGoesToItsOwnStreamsHandler() {
        connection.openInts(1, log: log)
        connection.openInts(2, log: log)
        port.sendInt(2, 20)
        port.sendInt(1, 10)
        port.sendInt(2, 20)
        #expect(log.all.filter { $0.hasPrefix("apply") } == ["apply 2: 20", "apply 1: 10", "apply 2: 20"])
        #expect(log.faults.isEmpty)
    }

    @Test func aMessageIsDecodedWholeAndCheckedForItsEndBeforeItIsApplied() {
        connection.open(
            stream: 4, requiresReplay: false,
            handler: StreamHandler(decode: { [log] reader throws(StreamDecodeFailure) in
                let first = try StreamDecodeFailure.reading { () throws(OahuFormatError) in try reader.readInt() }
                log.add("decoded \(first)")
                let second = try StreamDecodeFailure.reading { () throws(OahuFormatError) in try reader.readInt() }
                log.add("decoded \(second)")
                return { log.add("apply \(first) \(second)") }
            }))
        port.send(4) { writer in
            writer.writeInt(1)
            writer.writeInt(2)
        }
        #expect(log.all.suffix(3) == ["decoded 1", "decoded 2", "apply 1 2"])

        // A third value is left over, so the two decoded values are never applied.
        port.send(4) { writer in
            writer.writeInt(3)
            writer.writeInt(4)
            writer.writeInt(5)
        }
        #expect(!log.all.contains("apply 3 4"))
        #expect(log.faults == ["fault Stream 4 received a message that does not decode: leftoverBytes at byte 2."])
    }

    @Test func aStreamBeingUnsubscribedOrClosedIgnoresItsMessages() {
        connection.openInts(1, log: log)
        connection.openInts(2, log: log)
        port.onUnsubscribe = { [port] stream in port.sendInt(stream, 99) }
        connection.unsubscribe(1)
        connection.close()
        port.sendInt(2, 98)
        #expect(!log.all.contains { $0.contains("99") || $0.contains("98") })
        #expect(log.faults.isEmpty)
    }

    @Test func aMessageForAStreamThatIsNotOpenIsAFault() {
        connection.openInts(1, log: log)
        connection.unsubscribe(1)
        // Once the port has detached the stream, as Kotlin's connection does, the stream is not open.
        port.sendInt(1, 5)
        #expect(log.faults == ["fault Stream 1 received a message but is not open."])
    }

    @Test func aStreamThatWasNeverOpenedFaults() {
        port.sendInt(77, 1)
        port.sendInt(78, 1)
        #expect(log.all == ["connect", "fault Stream 77 received a message but is not open.",
                            "stop Stream 77 received a message but is not open."])
        #expect(connection.isClosed)
    }

    @Test func aHandlerCanRunAMemberWhileApplying() {
        connection.openInts(1, log: log) { [connection] value in
            connection.run(9) { writer in writer.writeInt(value) }
        }
        port.sendInt(1, 3)
        #expect(log.all.suffix(3) == ["decode 1: 3", "apply 1: 3", "run 9 [6]"])
    }

    @Test func aMessageThatArrivesWhileApplyingIsAppliedAfterInArrivalOrder() {
        connection.openInts(2, log: log)
        connection.openInts(1, log: log) { [port, log] value in
            guard value == 1 else { return }
            port.sendInt(2, 20)
            port.sendInt(1, 2)
            log.add("sent")
        }
        port.sendInt(1, 1)
        #expect(log.all.suffix(7) == [
            "decode 1: 1", "apply 1: 1", "decode 2: 20", "decode 1: 2", "sent", "apply 2: 20", "apply 1: 2",
        ])
    }

    @Test func aMessageWaitingToApplyIsDroppedWhenItsStreamEnds() {
        connection.openInts(2, log: log)
        connection.openInts(3, log: log)
        connection.openInts(1, log: log) { [port, connection] _ in
            port.sendInt(2, 20)
            port.sendInt(3, 30)
            connection.unsubscribe(2)
            connection.close()
        }
        port.sendInt(1, 1)
        #expect(log.all.filter { $0.hasPrefix("apply") } == ["apply 1: 1"])
        #expect(log.faults.isEmpty)
    }

    @Test func aStreamReopenedWhileItsOldMessageWaitsDoesNotApplyTheOldMessage() {
        connection.openInts(2, log: log)
        connection.openInts(1, log: log) { [port, connection, log] _ in
            port.sendInt(2, 20)
            connection.unsubscribe(2)
            connection.openInts(2, log: log)
        }
        port.sendInt(1, 1)
        #expect(!log.all.contains("apply 2: 20"))
        port.sendInt(2, 21)
        #expect(log.all.last == "apply 2: 21")
    }

    @Test func aNestedRunCannotOverwriteTheOuterArgument() throws {
        connection.openInts(1, log: log) { [connection] value in
            connection.run(7) { writer in writer.writeInt(value) }
        }
        var outerAfterNesting: [UInt8]?
        port.onRun = { [port] member, argument, current in
            guard member == 6 else { return }
            port.sendInt(1, 63)
            outerAfterNesting = current()
            #expect(argument == current())
        }
        let outer = try OahuWriter.encode { writer throws(OahuWriteError) in try writer.writeString("outer") }
        connection.run(6) { writer throws(OahuWriteError) in try writer.writeString("outer") }
        connection.run(8) { _ in }
        #expect(outerAfterNesting == outer)
        #expect(log.all.filter { $0.hasPrefix("run") } == ["run 6 \(outer)", "run 7 [126]", "run 8 []"])
    }

    @Test func closeEndsHandlersThenFinishesThenUnsubscribesInOrderThenDropsThePort() {
        for stream: Int32 in [5, 1, 3] { connection.openInts(stream, log: log) }
        port.onUnsubscribe = { [port, connection] stream in
            port.sendInt(stream, 99)
            connection.close()
            connection.unsubscribe(1)
        }
        connection.close()
        #expect(log.all.suffix(6) == [
            "finish 5", "finish 1", "finish 3", "unsubscribe 5", "unsubscribe 1", "unsubscribe 3",
        ])
        #expect(connection.isClosed)

        let before = log.all
        connection.close()
        connection.unsubscribe(3)
        var encoded = false
        connection.run(2) { _ in encoded = true }
        port.sendInt(3, 1)
        port.sendInt(40, 1)
        #expect(log.all == before)
        #expect(!encoded)
        // The port is dropped, so a message from another thread is ignored too.
        try? onThread(stackSize: 1 << 19) { [connection] in connection.receive(3, bytes: nil, length: 0) }
        #expect(log.all == before)
    }

    @Test func closingFromThePortDuringAnUnsubscribeFinishesThatStreamOnce() {
        connection.openInts(4, log: log)
        connection.openInts(5, log: log)
        port.onUnsubscribe = { [connection] stream in if stream == 4 { connection.close() } }
        connection.unsubscribe(4)
        #expect(log.all.suffix(4) == ["unsubscribe 4", "finish 5", "unsubscribe 5", "finish 4"])
    }

    @Test func unsubscribingFinishesTheStreamAfterThePortDetachesIt() {
        connection.openInts(4, log: log)
        port.onUnsubscribe = { [connection] stream in connection.unsubscribe(stream) }
        connection.unsubscribe(4)
        connection.unsubscribe(4)
        connection.unsubscribe(6)
        #expect(log.all.suffix(2) == ["unsubscribe 4", "finish 4"])
    }

    @Test func aRefusedArgumentIsAFaultAndTheMemberDoesNotRun() {
        connection.run(4) { writer throws(OahuWriteError) in
            writer.writeInt(1)
            try? writer.writeCount(-1)
        }
        #expect(log.all.dropFirst() == [
            "fault Member 4 has an argument the wire format refuses: negativeCount.",
            "stop Member 4 has an argument the wire format refuses: negativeCount.",
        ])
        connection.run(5) { _ in }
        #expect(!log.all.contains { $0.hasPrefix("run") })
    }

    @Test func aCodecThatClosesTheScreenSendsNothing() {
        connection.run(4) { [connection] writer in
            writer.writeInt(1)
            connection.close()
        }
        #expect(!log.all.contains { $0.hasPrefix("run") })
        #expect(log.faults.isEmpty)
    }

    @Test func theConnectionDoesNotKeepThePortAlive() {
        let log = ConnectionLog()
        weak var released: ConnectionPort?
        let connection: OahuConnection = autoreleasepool {
            let port = ConnectionPort(log)
            released = port
            return connect(port)
        }
        #expect(released == nil)

        // As in Kotlin, a connection whose port is gone calls nothing and ignores messages.
        var encoded = false
        connection.run(1) { _ in encoded = true }
        connection.unsubscribe(1)
        connection.receive(1, bytes: nil, length: 4)
        #expect(!encoded)
        #expect(log.all == ["connect"])

        // Opening is a fault with no port to report to, so it only stops, and the refused handler is finished.
        connection.openInts(1, log: log)
        connection.close()
        #expect(log.all == ["connect", "stop Stream 1 was opened after its port was released.", "finish 1"])
    }

    @Test func aRefusalIsReportedInsideTheDeliveryThatCarriedItEvenWhenNested() {
        connection.openInts(2, log: log, refuse: { $0 == 13 ? "operation 2 of 3, list size 4." : nil })
        connection.openInts(1, log: log) { [port, log] _ in
            port.sendInt(2, 13)
            log.add("inner receive returned")
        }
        port.sendInt(1, 1)
        #expect(log.all.suffix(6) == [
            "decode 1: 1", "apply 1: 1", "decode 2: 13",
            "fault Stream 2 refused a message: operation 2 of 3, list size 4.",
            "stop Stream 2 refused a message: operation 2 of 3, list size 4.",
            "inner receive returned",
        ])
    }

    /// Stream 2's decoder delivers the next message from within its decode, as a member it runs might.
    private func openChain(_ next: [Int32: (stream: Int32, value: Int32)], closeAt: Int32? = nil) {
        for stream: Int32 in [2, 3] {
            connection.openInts(
                stream, log: log, refuse: { $0 == 13 ? "operation 1 of 1, list size 0." : nil },
                onDecode: { [port, connection] value in
                    if let (stream, value) = next[value] { port.sendInt(stream, value) }
                    if value == closeAt { connection.close() }
                })
        }
    }

    private var applies: [String] { log.all.filter { $0.hasPrefix("apply") } }

    @Test func aMessageDeliveredByADecoderAppliesAfterTheMessageBeingDecoded() {
        openChain([20: (2, 30)])
        port.sendInt(2, 20)
        #expect(applies == ["apply 2: 20", "apply 2: 30"])
    }

    @Test func aMessageDeliveredByADecoderDuringAnApplyKeepsItsArrivalOrder() {
        openChain([20: (2, 30)])
        connection.openInts(1, log: log) { [port] _ in port.sendInt(2, 20) }
        port.sendInt(1, 1)
        #expect(applies == ["apply 1: 1", "apply 2: 20", "apply 2: 30"])
        #expect(log.faults.isEmpty)
    }

    @Test func messagesDeliveredThreeDecodersDeepApplyInArrivalOrder() {
        openChain([20: (3, 30), 30: (2, 40)])
        port.sendInt(2, 20)
        #expect(applies == ["apply 2: 20", "apply 3: 30", "apply 2: 40"])
        #expect(log.all.filter { $0.hasPrefix("decode") } == ["decode 2: 20", "decode 3: 30", "decode 2: 40"])
    }

    @Test func aDecoderThatClosesTheScreenAfterANestedDeliveryAppliesNeither() {
        openChain([20: (3, 30)], closeAt: 20)
        port.sendInt(2, 20)
        #expect(applies.isEmpty)
        #expect(log.faults.isEmpty)
    }

    @Test func aFaultInANestedDecodeAppliesNeitherMessage() {
        openChain([20: (3, 13)])
        port.sendInt(2, 20)
        #expect(applies.isEmpty)
        #expect(log.faults == ["fault Stream 3 refused a message: operation 1 of 1, list size 0."])
    }

    @Test func aDecoderThatEndsItsOwnStreamLetsTheMessagesBehindItApply() {
        connection.openInts(3, log: log)
        connection.openInts(2, log: log, onDecode: { [port, connection] _ in
            port.sendInt(3, 30)
            connection.unsubscribe(2)
        })
        port.sendInt(2, 20)
        log.add("outer receive returned")
        #expect(log.all.suffix(2) == ["apply 3: 30", "outer receive returned"])
        #expect(!log.all.contains("apply 2: 20"))
        #expect(log.faults.isEmpty)
    }

    @Test func aDecoderThatReopensItsOwnStreamReceivesTheNextMessage() {
        connection.openInts(2, log: log, onDecode: { [connection, log] _ in
            connection.unsubscribe(2)
            connection.openInts(2, log: log)
        })
        port.sendInt(2, 20)
        port.sendInt(2, 21)
        #expect(applies == ["apply 2: 21"])
        #expect(log.faults.isEmpty)
    }

    @Test func closingFromADecoderReleasesTheQueuedMessagesAndTheConnection() {
        final class Token {}
        weak var queued: Token?
        weak var released: OahuConnection?
        var releasedAtClose = false
        autoreleasepool {
            let log = ConnectionLog()
            let port = ConnectionPort(log)
            let connection = connect(port)
            connection.open(
                stream: 3, requiresReplay: false,
                handler: StreamHandler(decode: { reader throws(StreamDecodeFailure) in
                    _ = try StreamDecodeFailure.reading { () throws(OahuFormatError) in try reader.readInt() }
                    let token = Token()
                    queued = token
                    return { _ = token }
                }))
            // The decoder holds the connection, as a handler's capture can.
            connection.openInts(2, log: log, onDecode: { _ in
                port.sendInt(3, 30)
                connection.close()
                releasedAtClose = queued == nil
            })
            port.sendInt(2, 20)
            released = connection
            port.sink = nil
        }
        // Close drops the message decoded for stream 3 at once, not when a later drain passes it.
        #expect(releasedAtClose)
        #expect(released == nil)
    }

    /// Calls back into the connection from its deinitializer, as an app's value captured by an apply can.
    private final class CallsBack {
        let call: @MainActor @Sendable () -> Void
        init(_ call: @escaping @MainActor @Sendable () -> Void) { self.call = call }
        deinit {
            let call = self.call
            MainActor.assumeIsolated { call() }
        }
    }

    /// Opens stream 2, whose each apply holds a value that calls `call` when it is released.
    private func openReleasing(_ call: @escaping @MainActor @Sendable () -> Void) {
        connection.open(
            stream: 2, requiresReplay: false,
            handler: StreamHandler(decode: { reader throws(StreamDecodeFailure) in
                _ = try StreamDecodeFailure.reading { () throws(OahuFormatError) in try reader.readInt() }
                let value = CallsBack(call)
                return { _ = value }
            }))
    }

    @Test func aValueReleasedByAFaultCannotRunAMember() {
        openReleasing { [connection] in connection.run(9) { _ in } }
        connection.openInts(1, log: log) { [port] _ in
            port.sendInt(2, 20)
            port.sendInt(8, 1)
        }
        port.sendInt(1, 1)
        #expect(log.faults == ["fault Stream 8 received a message but is not open."])
        #expect(!log.all.contains { $0.hasPrefix("run") })
    }

    @Test func aValueReleasedByCloseCannotRunAMember() {
        openReleasing { [connection] in connection.run(9) { _ in } }
        connection.openInts(1, log: log) { [port, connection] _ in
            port.sendInt(2, 20)
            connection.close()
        }
        port.sendInt(1, 1)
        #expect(!log.all.contains { $0.hasPrefix("run") })
        #expect(log.faults.isEmpty)
    }

    @Test func aValueReleasedByAFaultCanCloseTheScreenWithoutThePort() {
        openReleasing { [connection] in connection.close() }
        connection.openInts(1, log: log) { [port] _ in
            port.sendInt(2, 20)
            port.sendInt(8, 1)
        }
        port.sendInt(1, 1)
        #expect(log.all.suffix(3) == [
            "fault Stream 8 received a message but is not open.", "stop Stream 8 received a message but is not open.",
            "finish 1",
        ])
        #expect(!log.all.contains { $0.hasPrefix("unsubscribe") })
        #expect(connection.isClosed)
    }

    @Test func aValueReleasedByCloseCanUnsubscribe() {
        connection.openInts(3, log: log)
        openReleasing { [connection] in connection.unsubscribe(3) }
        connection.openInts(1, log: log) { [port, connection] _ in
            port.sendInt(2, 20)
            connection.close()
        }
        port.sendInt(1, 1)
        #expect(log.all.filter { $0.hasPrefix("unsubscribe") } == ["unsubscribe 3", "unsubscribe 2", "unsubscribe 1"])
        #expect(log.faults.isEmpty)
    }

    @Test func aBurstReceivedDuringOneApplyAppliesInOrder() {
        var values: [Int32] = []
        connection.open(
            stream: 2, requiresReplay: false,
            handler: StreamHandler(decode: { reader throws(StreamDecodeFailure) in
                let value = try StreamDecodeFailure.reading { () throws(OahuFormatError) in try reader.readInt() }
                return { values.append(value) }
            }))
        connection.openInts(1, log: log) { [port] _ in
            for value in 0..<Int32(20_000) { port.sendInt(2, value) }
        }
        port.sendInt(1, 1)
        #expect(values == Array(0..<Int32(20_000)))
    }

    @Test func aFinishingStepThatReopensItsStreamDuringCloseIsAnOpenAfterClose() {
        connection.open(
            stream: 1, requiresReplay: false,
            handler: StreamHandler(
                decode: { _ throws(StreamDecodeFailure) in {} },
                finish: { [connection, log] in connection.openInts(1, log: log) }))
        connection.close()
        #expect(log.faults == ["fault Stream 1 was opened after the screen closed."])
    }

    @Test func reopeningAStreamDuringItsOwnUnsubscribeIsAFault() {
        connection.openInts(4, log: log)
        port.onUnsubscribe = { [connection, log] stream in connection.openInts(stream, log: log) }
        connection.unsubscribe(4)
        #expect(log.faults == ["fault Stream 4 was opened while it is still ending."])
    }

    @Test func aFinishingStepRunByUnsubscribeMayReopenTheStream() {
        connection.open(
            stream: 4, requiresReplay: false,
            handler: StreamHandler(
                decode: { _ throws(StreamDecodeFailure) in {} },
                finish: { [connection, log] in connection.openInts(4, log: log) }))
        connection.unsubscribe(4)
        port.sendInt(4, 1)
        #expect(log.all.last == "apply 4: 1")
        #expect(log.faults.isEmpty)
    }

    @Test func anOpenDuringAnApplyReturnsBeforeItsReplayIsApplied() {
        port.replay = { [port] stream in if stream == 2 { port.sendInt(2, 7) } }
        connection.openInts(1, log: log) { [connection, log] _ in
            connection.openInts(2, requiresReplay: true, log: log)
            log.add("opened")
        }
        port.sendInt(1, 1)
        #expect(log.all.suffix(6) == [
            "decode 1: 1", "apply 1: 1", "subscribe 2", "decode 2: 7", "opened", "apply 2: 7",
        ])
        #expect(log.faults.isEmpty)
    }

    @Test func openingAfterCloseIsReportedForEveryStreamKind() {
        connection.close()
        connection.openInts(2, log: log)
        #expect(log.all == [
            "connect", "fault Stream 2 was opened after the screen closed.",
            "stop Stream 2 was opened after the screen closed.", "finish 2",
        ])
    }

    @Test func aPortThatClosesTheScreenBeforeTheReplayIsReported() {
        port.replay = { [connection] _ in connection.close() }
        connection.openInts(3, requiresReplay: true, log: log)
        #expect(log.all.suffix(5) == [
            "subscribe 3", "finish 3", "unsubscribe 3",
            "fault The screen closed during stream 3's replay.", "stop The screen closed during stream 3's replay.",
        ])
    }

    @Test(arguments: [false, true])
    func aReplayThatEndsItsStreamOrClosesTheScreenIsReported(_ closes: Bool) {
        port.replay = { [port] stream in port.sendInt(stream, 7) }
        connection.openInts(3, requiresReplay: true, log: log) { [connection] _ in
            if closes { connection.close() } else { connection.unsubscribe(3) }
        }
        let expected = closes ? "The screen closed during stream 3's replay." : "Stream 3 ended during its replay."
        // Close finishes before it unsubscribes; unsubscribe finishes after the port detaches.
        let ending = closes ? ["finish 3", "unsubscribe 3"] : ["unsubscribe 3", "finish 3"]
        #expect(Array(log.all.suffix(5)) == ["apply 3: 7"] + ending + ["fault \(expected)", "stop \(expected)"])
    }

    // A failed open is a fault, so a model's initializer that already opened streams needs no cleanup of its own:
    // when the stop returns, as in a test, close finishes the earlier stream and the failed one, and calls the port no
    // more.
    @Test func closeAfterAMissingReplayFinishesTheOpenStreamsWithoutThePort() {
        connection.openInts(1, log: log)
        connection.openInts(2, requiresReplay: true, log: log)
        let afterOpen = log.all.count
        connection.close()
        #expect(Array(log.all.prefix(afterOpen).suffix(2)) == [
            "fault Stream 2 received no current value during subscribe.",
            "stop Stream 2 received no current value during subscribe.",
        ])
        #expect(Array(log.all.dropFirst(afterOpen)) == ["finish 1", "finish 2"])
        #expect(connection.isClosed)
    }

    @Test func aStreamWithoutAReplayMayEndDuringItsSubscribe() {
        port.replay = { [connection] stream in connection.unsubscribe(stream) }
        connection.openInts(3, log: log)
        #expect(log.faults.isEmpty)
    }

    @Test func aFaultCausedInsideARunsCodecSendsNothing() {
        connection.run(4) { [port] writer in
            port.sendInt(99, 1)
            writer.writeInt(1)
        }
        #expect(log.faults == ["fault Stream 99 received a message but is not open."])
        #expect(!log.all.contains { $0.hasPrefix("run") })
    }

    @Test func aReportThatClosesTheScreenEndsTheHandlersWithoutThePort() {
        connection.openInts(1, log: log)
        port.onFault = { [connection] in connection.close() }
        port.sendInt(77, 1)
        #expect(log.all.suffix(3) == [
            "fault Stream 77 received a message but is not open.", "finish 1",
            "stop Stream 77 received a message but is not open.",
        ])
        #expect(!log.all.contains { $0.hasPrefix("unsubscribe") })
    }

    @Test func aDecoderThatClosesTheScreenAppliesNothing() {
        connection.openInts(1, log: log)
        connection.open(
            stream: 2, requiresReplay: false,
            handler: StreamHandler(decode: { [connection, log] _ throws(StreamDecodeFailure) in
                connection.close()
                return { log.add("apply 2") }
            }))
        port.send(2)
        #expect(log.all.suffix(3) == ["finish 1", "unsubscribe 1", "unsubscribe 2"])
        #expect(log.faults.isEmpty)
    }
}

/// Each fault is reported once, before the stop, and nothing is applied or called after it.
@MainActor
struct ConnectionFaultTests {
    enum Kind: String, CaseIterable, Sendable {
        case neverOpened, malformed, leftover, nullBytes, negativeLength, missingReplay, openTwice, refusedDecode,
            refusedArgument
    }

    /// A message, as the payload a fault must not show.
    static let secret = "secret payload"

    @Test(arguments: Kind.allCases)
    func aFaultIsReportedOnceThenStopsAndNothingFollows(_ kind: Kind) {
        let log = ConnectionLog()
        let port = ConnectionPort(log)
        let connection = connect(port)
        connection.openInts(1, log: log, refuse: { $0 == 13 ? "operation 2 of 3, list size 4." : nil })
        // A fault's report can call the sink back, and that message is ignored.
        port.onFault = { port.sendInt(1, 50) }
        let expected: String
        switch kind {
        case .neverOpened:
            port.sendInt(6, 1)
            expected = "Stream 6 received a message but is not open."
        case .malformed:
            port.send(1) { writer throws(OahuWriteError) in
                writer.writeLong(.max)
                try writer.writeString(Self.secret)
            }
            expected = "Stream 1 received a message that does not decode: intOverflow at byte 0."
        case .leftover:
            port.send(1) { writer throws(OahuWriteError) in
                writer.writeInt(2)
                try writer.writeString(Self.secret)
            }
            expected = "Stream 1 received a message that does not decode: leftoverBytes at byte 1."
        case .nullBytes:
            port.sink!.receive(1, bytes: nil, length: 3)
            expected = "Stream 1 arrived with null bytes and a length of 3."
        case .negativeLength:
            let byte: [UInt8] = [2]
            byte.withUnsafeBytes { port.sink!.receive(1, bytes: $0.baseAddress, length: -1) }
            expected = "Stream 1 arrived with a negative length, -1."
        case .missingReplay:
            connection.openInts(2, requiresReplay: true, log: log)
            expected = "Stream 2 received no current value during subscribe."
        case .openTwice:
            connection.openInts(1, log: log)
            expected = "Stream 1 was opened while it is already open."
        case .refusedDecode:
            port.sendInt(1, 13)
            expected = "Stream 1 refused a message: operation 2 of 3, list size 4."
        case .refusedArgument:
            connection.run(3) { writer throws(OahuWriteError) in
                try writer.writeString(Self.secret)
                throw .invalidRowKey
            }
            expected = "Member 3 has an argument the wire format refuses: invalidRowKey."
        }
        // A second handler for an open stream is not installed, so it is finished at once.
        let refused = kind == .openTwice ? ["finish 1"] : []
        #expect(log.faults == ["fault \(expected)"])
        #expect(Array(log.all.suffix(2 + refused.count)) == ["fault \(expected)", "stop \(expected)"] + refused)
        #expect(!log.all.contains("apply 1: 13"))
        #expect(!log.all.contains { $0.contains(Self.secret) })
        #expect(connection.isClosed)

        // Latched: later messages, calls and opens do nothing, and close ends the handlers without the port.
        let before = log.all
        port.sendInt(1, 51)
        port.sendInt(9, 1)
        connection.run(4) { _ in }
        connection.openInts(5, log: log)
        connection.unsubscribe(1)
        connection.close()
        // The refused open is finished at once; unsubscribe and close finish the rest without calling the port. A
        // stream whose replay never came stays open until close.
        let finished = kind == .missingReplay ? ["finish 5", "finish 1", "finish 2"] : ["finish 5", "finish 1"]
        #expect(Array(log.all.dropFirst(before.count)) == finished)
    }

    @Test func aFaultWhileApplyingDropsTheMessagesWaitingToApply() {
        let log = ConnectionLog()
        let port = ConnectionPort(log)
        let connection = connect(port)
        connection.openInts(2, log: log)
        connection.openInts(1, log: log) { _ in
            port.sendInt(2, 20)
            port.sendInt(8, 1)
        }
        port.sendInt(1, 1)
        #expect(log.all.filter { $0.hasPrefix("apply") } == ["apply 1: 1"])
        #expect(log.faults == ["fault Stream 8 received a message but is not open."])
    }

    @Test func aMessageOffTheMainThreadIsReportedOnThatThreadAndNotApplied() throws {
        let log = ConnectionLog()
        let port = ConnectionPort(log)
        let connection = connect(port)
        connection.openInts(1, log: log)
        try onThread(stackSize: 1 << 19) {
            let message: [UInt8] = [2]
            message.withUnsafeBytes { connection.receive(1, bytes: $0.baseAddress, length: $0.count) }
            message.withUnsafeBytes { connection.receive(1, bytes: $0.baseAddress, length: $0.count) }
        }
        port.sendInt(1, 1)
        #expect(log.all.dropFirst(2) == [
            "fault Stream 1 arrived off the main thread. [secondary thread]",
            "stop Stream 1 arrived off the main thread.",
        ])
        #expect(connection.isClosed)
    }

    #if compiler(>=6.2) && os(macOS)
    @Test func theShippedStopEndsTheProcessAfterTheReport() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let port = StderrPort()
                let connection = OahuConnection(port: port)
                let message: [UInt8] = [0]
                message.withUnsafeBytes { connection.receive(5, bytes: $0.baseAddress, length: $0.count) }
                StderrPort.write("returned\n")
            }
        }
        let output = String(decoding: result?.standardErrorContent ?? [], as: UTF8.self)
        #expect(output.contains("reported on the main thread: Stream 5 received a message but is not open."))
        #expect(!output.contains("returned"))
    }

    @Test func aReportFromAnotherThreadIsMadeThereBeforeTheStop() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            let port = StderrPort()
            let connection = await MainActor.run { OahuConnection(port: port) }
            let thread = Thread {
                let message: [UInt8] = [0]
                message.withUnsafeBytes { connection.receive(5, bytes: $0.baseAddress, length: $0.count) }
                StderrPort.write("returned\n")
            }
            thread.start()
            try await Task.sleep(for: .seconds(30))
            withExtendedLifetime(port) {}
        }
        let output = String(decoding: result?.standardErrorContent ?? [], as: UTF8.self)
        #expect(output.contains("reported on a secondary thread: Stream 5 arrived off the main thread."))
        #expect(!output.contains("returned"))
    }
    #endif
}

/// Writes each report to standard error and returns, as a test or preview port does.
final class StderrPort: NSObject, OahuPort, @unchecked Sendable {
    var sink: OahuSink?

    static func write(_ text: String) {
        FileHandle.standardError.write(Data(text.utf8))
    }

    func connect(_ sink: OahuSink) { self.sink = sink }
    func subscribe(_ stream: Int32) {}
    func unsubscribe(_ stream: Int32) {}
    func run(_ member: Int32, bytes: UnsafeRawPointer?, length: Int) {}
    func run(_ member: Int32, call: Int64, bytes: UnsafeRawPointer?, length: Int) -> Bool { true }
    func cancel(_ call: Int64) {}

    func reportFault(_ message: String) {
        Self.write("reported on \(Thread.isMainThread ? "the main thread" : "a secondary thread"): \(message)\n")
    }
}

/// The reader's and writer's codec checks, through the connection: what a decoder or a member's codec gets wrong is
/// reported as a fault, and an error inside values never leaves a reader or writer to be dropped inside one.
@MainActor
struct ConnectionCodecCheckTests {
    let log = ConnectionLog()
    let port: ConnectionPort
    let connection: OahuConnection

    init() {
        port = ConnectionPort(log)
        connection = connect(port)
    }

    /// Opens a stream whose decoder is `read`, and logs an apply.
    private func open(_ stream: Int32, _ read: @escaping @MainActor (inout OahuReader) throws(OahuFormatError) -> Void) {
        connection.open(
            stream: stream, requiresReplay: false,
            handler: StreamHandler(decode: { [log] reader throws(StreamDecodeFailure) in
                try StreamDecodeFailure.reading { () throws(OahuFormatError) in try read(&reader) }
                return { log.add("apply \(stream)") }
            }))
    }

    @Test func aMessageThatFailsThreeRecordsDeepIsAFaultAndNothingStops() {
        // Three records, each a boolean before the next; the third's is 2.
        open(4) { reader throws(OahuFormatError) in
            try reader.nested { reader throws(OahuFormatError) in
                _ = try reader.readBool()
                try reader.nested { reader throws(OahuFormatError) in
                    _ = try reader.readBool()
                    try reader.nested { reader throws(OahuFormatError) in _ = try reader.readBool() }
                }
            }
        }
        port.send(4) { writer in
            writer.writeBool(true)
            writer.writeBool(true)
            writer.writeVarUInt(2)
        }
        #expect(log.faults == ["fault Stream 4 received a message that does not decode: invalidBool at byte 2."])
        #expect(!log.all.contains("apply 4"))
    }

    @Test func anArgumentRefusedThreeRecordsDeepIsAFaultAndNothingStops() {
        connection.run(4) { writer throws(OahuWriteError) in
            try writer.nested { writer throws(OahuWriteError) in
                try writer.nested { writer throws(OahuWriteError) in
                    try writer.nested { writer throws(OahuWriteError) in try writer.writeCount(-1) }
                }
            }
        }
        #expect(log.faults == ["fault Member 4 has an argument the wire format refuses: negativeCount."])
        // Caught inside the values, on a connection of its own since the fault closed this one: the refusal is
        // still the argument's.
        let otherLog = ConnectionLog()
        // The connection does not keep its port alive.
        let otherPort = ConnectionPort(otherLog)
        let other = connect(otherPort)
        other.run(5) { writer throws(OahuWriteError) in
            try writer.nested { writer throws(OahuWriteError) in
                try? writer.nested { writer throws(OahuWriteError) in try writer.writeCount(-1) }
                writer.writeBool(true)
            }
        }
        #expect(otherLog.faults == ["fault Member 5 has an argument the wire format refuses: negativeCount."])
        #expect(!log.all.contains { $0.hasPrefix("run") })
        #expect(!otherLog.all.contains { $0.hasPrefix("run") })
        withExtendedLifetime(otherPort) {}
    }

    @Test func aDecoderThatGoesOnWithAnOuterListWhileAnInnerIsOpenIsAFault() {
        // A of one item, B of two ints inside it.
        open(4) { reader throws(OahuFormatError) in
            var outer = try reader.readListCount()
            _ = reader.nextItem(&outer)
            var inner = try reader.readListCount()
            _ = reader.nextItem(&inner)
            _ = try reader.readInt()
            _ = reader.nextItem(&outer)
            _ = try reader.readInt()
        }
        port.send(4) { writer in
            writer.writeVarUInt(1)
            writer.writeVarUInt(2)
            writer.writeInt(1)
            writer.writeInt(2)
        }
        #expect(log.faults == ["fault Stream 4 received a message that does not decode: unfinishedList at byte 4."])
    }

    @Test func aDecoderThatLeavesAValueOnAnotherReaderIsAFault() {
        open(4) { reader throws(OahuFormatError) in
            try reader.nested { reader throws(OahuFormatError) in
                try reader.nested { reader throws(OahuFormatError) in
                    var other = OahuReader([1])
                    try? other.nested { other throws(OahuFormatError) in swap(&reader, &other) }
                }
            }
        }
        port.send(4) { writer in writer.writeBool(true) }
        // The offset is the other reader's, which read nothing.
        #expect(log.faults == ["fault Stream 4 received a message that does not decode: unfinishedList at byte 0."])
    }

    @Test func aMemberCodecThatGoesOnWithAnOuterListWhileAnInnerIsOpenIsAFault() {
        connection.run(4) { writer throws(OahuWriteError) in
            var outer = try writer.writeListCount([[Int32(1), 2]])
            guard let item = writer.nextItem(&outer) else { return }
            var inner = try writer.writeListCount(item)
            if let first = writer.nextItem(&inner) { writer.writeInt(first) }
            _ = writer.nextItem(&outer)
        }
        #expect(log.faults == ["fault Member 4 has an argument the wire format refuses: unfinishedList."])
    }

    @Test func aMemberCodecThatLeavesAValueOnAnotherWriterIsAFault() {
        connection.run(4) { writer throws(OahuWriteError) in
            try writer.nested { writer throws(OahuWriteError) in
                try writer.nested { writer throws(OahuWriteError) in
                    _ = try? OahuWriter.encode { other throws(OahuWriteError) in
                        try other.nested { other throws(OahuWriteError) in swap(&writer, &other) }
                    }
                }
            }
        }
        #expect(log.faults == ["fault Member 4 has an argument the wire format refuses: unfinishedList."])
    }
}
