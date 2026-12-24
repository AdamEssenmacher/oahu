import Foundation
@testable import OahuRuntime
import Testing

extension OahuConnection {
    func openIntState(_ stream: Int32) -> OahuOpened<Int32> {
        openState(stream) { reader throws(OahuFormatError) in try reader.readInt() }
    }
}

@MainActor
struct StateTests {
    let log = ConnectionLog()
    let port: ConnectionPort
    let connection: OahuConnection

    init() {
        port = ConnectionPort(log)
        connection = connect(port)
        port.replay = { [port] stream in port.sendInt(stream, 7) }
    }

    @Test func theInitialValueIsTheReplayAndTheReplayCallsNoChange() {
        let opened = connection.openIntState(3)
        var changes: [Int32] = []
        opened.onChange { changes.append($0) }
        #expect(opened.initial == 7)
        #expect(changes.isEmpty)
        #expect(log.all == ["connect", "subscribe 3"])
    }

    @Test func eachLaterValueCallsTheChangeInArrivalOrder() {
        let opened = connection.openIntState(3)
        var changes: [Int32] = []
        opened.onChange { changes.append($0) }
        for value: Int32 in [1, 2, 2, 3] { port.sendInt(3, value) }
        #expect(changes == [1, 2, 2, 3])
    }

    @Test func aReplayedNilIsACurrentValue() {
        port.replay = { [port] stream in
            port.send(stream) { writer throws(OahuWriteError) in
                try writer.writeNullable(nil as Int32?) { $0.writeInt($1) }
            }
        }
        let opened = connection.openState(4) { reader throws(OahuFormatError) in
            try reader.readNullable { reader throws(OahuFormatError) in try reader.readInt() }
        }
        var changes: [Int32?] = []
        opened.onChange { changes.append($0) }
        port.send(4) { writer throws(OahuWriteError) in try writer.writeNullable(5 as Int32?) { $0.writeInt($1) } }
        #expect(opened.initial == nil)
        #expect(changes == [5])
        #expect(log.faults.isEmpty)
    }

    @Test func anOpenDuringAnotherStreamsApplyHasItsInitialValue() {
        var initial: Int32?
        var changes: [Int32] = []
        port.replay = { [port] stream in port.sendInt(stream, stream * 10) }
        let outer = connection.openIntState(1)
        outer.onChange { [connection, log] _ in
            let inner = connection.openIntState(2)
            initial = inner.initial
            // Registered before the inner replay is applied, which must not reach it.
            inner.onChange { changes.append($0) }
            log.add("opened")
        }
        port.sendInt(1, 11)
        #expect(initial == 20)
        #expect(changes.isEmpty)
        port.sendInt(2, 21)
        #expect(changes == [21])
        #expect(log.faults.isEmpty)
    }

    @Test func aValueAppliedBeforeTheChangeIsRegisteredIsPassedOnWhenItIs() {
        // The second open's subscribe delivers two changes to the first stream, as the exporter can.
        port.replay = { [port] stream in
            port.sendInt(stream, 7)
            if stream == 2 {
                port.sendInt(1, 8)
                port.sendInt(1, 9)
            }
        }
        let first = connection.openIntState(1)
        let second = connection.openIntState(2)
        var changes: [String] = []
        second.onChange { changes.append("2: \($0)") }
        first.onChange { changes.append("1: \($0)") }
        // Only the newest is held: a state is its current value.
        #expect(first.initial == 7)
        #expect(changes == ["1: 9"])
        port.sendInt(1, 10)
        #expect(changes == ["1: 9", "1: 10"])
    }

    @Test func theOpenerDoesNotKeepTheInitialValue() {
        final class Payload {}
        weak var released: Payload?
        do {
            let opened = connection.openState(3) { reader throws(OahuFormatError) -> Payload in
                _ = try reader.readInt()
                return Payload()
            }
            released = opened.initial
            #expect(released != nil)
        }
        // The stream is still open, but only the model keeps its value.
        #expect(released == nil)
        #expect(log.faults.isEmpty)
    }

    @Test func aValueSentWhileTheReplayIsReadIsAChangeAfterIt() {
        // Reading the replay runs a member, and the port answers with a newer value within that call.
        port.replay = { [port] stream in port.sendInt(stream, 20) }
        port.onRun = { [port] member, _, _ in if member == 5 { port.sendInt(1, 30) } }
        let opened = connection.openState(1) { [connection] reader throws(OahuFormatError) in
            let value = try reader.readInt()
            if value == 20 { connection.run(5) { _ in } }
            return value
        }
        var changes: [Int32] = []
        opened.onChange { changes.append($0) }
        #expect(opened.initial == 20)
        #expect(changes == [30])
        #expect(log.faults.isEmpty)
    }

    @Test func aValueSentWhileTheHeldValueIsAppliedIsAppliedAfterIt() {
        // The review's probe: storing the held 1 runs a member, and the port answers with 2 on the same stream.
        port.onRun = { [port] member, _, _ in if member == 5 { port.sendInt(1, 2) } }
        let opened = connection.openIntState(1)
        port.sendInt(1, 1)
        var writes: [Int32] = []
        var model = opened.initial
        opened.onChange { [connection] value in
            if value == 1 { connection.run(5) { _ in } }
            writes.append(value)
            model = value
        }
        #expect(writes == [1, 2])
        #expect(model == 2)
        #expect(log.faults.isEmpty)
    }

    @Test func aChangeRegisteredDuringAnotherStreamsChangeAppliesItsHeldValueAtOnce() {
        port.onRun = { [port] member, _, _ in if member == 5 { port.sendInt(1, 2) } }
        let first = connection.openIntState(1)
        let second = connection.openIntState(2)
        port.sendInt(1, 1)
        var writes: [String] = []
        second.onChange { [connection] value in
            writes.append("2: \(value)")
            first.onChange { value in
                if value == 1 { connection.run(5) { _ in } }
                writes.append("1: \(value)")
            }
            // The held value went out inside the registration; the value its member caused waits for this apply.
            writes.append("registered")
        }
        port.sendInt(2, 8)
        #expect(writes == ["2: 8", "1: 1", "registered", "1: 2"])
        #expect(log.faults.isEmpty)
    }

    @Test(arguments: [false, true])
    func aHeldValueWhoseApplyEndsItsStreamStopsTheChanges(_ closes: Bool) {
        port.onRun = { [port] member, _, _ in if member == 5 { port.sendInt(1, 2) } }
        let opened = connection.openIntState(1)
        port.sendInt(1, 1)
        var writes: [Int32] = []
        opened.onChange { [connection] value in
            writes.append(value)
            connection.run(5) { _ in }
            if closes { connection.close() } else { connection.unsubscribe(1) }
        }
        // The 2 the member sent was waiting behind the held value, and is dropped with its stream.
        #expect(writes == [1])
        #expect(log.faults.isEmpty)
    }

    /// The port registers the change while it detaches the stream, before the stream's finishing step has run, and,
    /// when `closes`, after closing the screen from inside that unsubscribe.
    @Test(arguments: [false, true])
    func aChangeRegisteredWhileTheStreamIsDetachedGetsNoHeldValue(_ closes: Bool) {
        let opened = connection.openIntState(1)
        port.sendInt(1, 1)
        var writes: [Int32] = []
        port.onUnsubscribe = { [connection] _ in
            if closes { connection.close() }
            opened.onChange { writes.append($0) }
        }
        connection.unsubscribe(1)
        #expect(writes.isEmpty)
        #expect(log.faults.isEmpty)
    }

    @Test func aChangeIsNotHeldOnceTheStreamEnds() {
        let opened = connection.openIntState(1)
        port.sendInt(1, 8)
        connection.unsubscribe(1)
        var changes: [Int32] = []
        opened.onChange { changes.append($0) }
        #expect(changes.isEmpty)
    }

    @Test(arguments: [false, true])
    func unsubscribingOrClosingStopsTheChanges(_ closes: Bool) {
        let opened = connection.openIntState(1)
        var changes: [Int32] = []
        opened.onChange { changes.append($0) }
        port.sendInt(1, 1)
        port.onUnsubscribe = { [port] stream in port.sendInt(stream, 99) }
        if closes { connection.close() } else { connection.unsubscribe(1) }
        #expect(changes == [1])
        #expect(log.faults.isEmpty)
    }

    @Test func aValueThatDoesNotDecodeIsAFaultNamingTheStream() {
        let opened = connection.openIntState(6)
        var changes: [Int32] = []
        opened.onChange { changes.append($0) }
        port.send(6) { writer in
            writer.writeInt(1)
            writer.writeBool(true)
        }
        #expect(log.faults == ["fault Stream 6 received a message that does not decode: leftoverBytes at byte 1."])
        #expect(changes.isEmpty)
    }

    #if compiler(>=6.2) && os(macOS)
    @Test func aMissingReplayIsReportedAndThenTheOpenerTraps() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let port = StderrPort()
                // A stop that returns, as in a test, so the opener must end the process itself.
                let connection = OahuConnection(port: port, stop: { StderrPort.write("stopped: \($0)\n") })
                _ = connection.openIntState(5)
                StderrPort.write("returned\n")
            }
        }
        let output = String(decoding: result?.standardErrorContent ?? [], as: UTF8.self)
        #expect(output.contains("reported on the main thread: Stream 5 received no current value during subscribe."))
        #expect(output.contains("stopped: Stream 5 received no current value during subscribe."))
        #expect(output.contains(
            "Stream 5 has no current value: the connection had stopped on a fault when it was opened."))
        #expect(!output.contains("returned"))
    }

    @Test func registeringASecondChangeTraps() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let port = ConnectionPort(ConnectionLog())
                port.replay = { stream in port.sendInt(stream, 1) }
                let opened = OahuConnection(port: port).openIntState(2)
                opened.onChange { _ in }
                opened.onChange { _ in }
                StderrPort.write("returned\n")
            }
        }
        let output = String(decoding: result?.standardErrorContent ?? [], as: UTF8.self)
        #expect(output.contains("onChange was registered twice for stream 2."))
        #expect(!output.contains("returned"))
    }
    #endif
}
