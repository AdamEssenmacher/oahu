import Foundation
@_spi(OahuTesting) @testable import OahuRuntime
import Testing

#if compiler(>=6.2) && os(macOS)
/// A fault a codec stops on while a connection runs it is reported through that connection's port once, then the
/// connection's stop runs, and the codec ends the process after a stop that returns. Each case runs in a process of
/// its own, which writes what the port and the stop saw to standard error.
struct CodecFaultReportTests {
    /// What the port reported and the stop received, in order, and whether the codec then ended the process with the
    /// message.
    struct Seen {
        let lines: [String]
        let ended: Bool
        let output: String
    }

    /// Reads a child's standard error: its own lines, and whether a stop ended it with `message`.
    private static func seen(_ result: ExitTest.Result?, message: String) -> Seen {
        let output = String(decoding: result?.standardErrorContent ?? [], as: UTF8.self)
        let lines = output.split(separator: "\n").map(String.init).filter {
            $0.hasPrefix("port ") || $0.hasPrefix("stop ") || $0 == "returned"
        }
        return Seen(lines: lines, ended: output.contains("Fatal error: \(message)\n"), output: output)
    }

    private static func expectReportedThenStopped(_ result: ExitTest.Result?, port: String = "A", _ message: String) {
        let seen = Self.seen(result, message: message)
        #expect(seen.lines == ["port \(port) reported: \(message)", "stop \(port): \(message)"])
        #expect(seen.ended, "\(seen.output)")
    }

    // MARK: Decoding

    @Test func aDecoderThatReadsAnIndexOfATypeWithNoValuesIsReportedThenStopped() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let (port, connection) = Self.connect("A")
                Self.open(connection, 4) { reader throws(OahuFormatError) in _ = try reader.readIndex(count: 0) }
                port.send(4, [0])
                StderrLine.write("returned")
                withExtendedLifetime(port) {}
            }
        }
        Self.expectReportedThenStopped(
            result,
            "Stream 4 failed during delivery: An enum or union has at least one value or case.")
    }

    @Test func aListItemThatReadsNothingIsReportedThenStopped() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let (port, connection) = Self.connect("A")
                Self.open(connection, 4) { reader throws(OahuFormatError) in
                    _ = try reader.readList { _ throws(OahuFormatError) in 0 }
                }
                port.send(4, [1, 0])
                StderrLine.write("returned")
                withExtendedLifetime(port) {}
            }
        }
        Self.expectReportedThenStopped(
            result,
            "Stream 4 failed during delivery: A list item must consume at least one byte.")
    }

    @Test func aBatchRowThatReadsNothingIsReportedThenStopped() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let (port, connection) = Self.connect("A")
                Self.open(connection, 4) { reader throws(OahuFormatError) in
                    _ = try reader.readBatch { _ throws(OahuFormatError) -> Int32 in 0 }
                }
                // One insert at index 0, and a byte the row does not read.
                port.send(4, [1, 0, 0, 0])
                StderrLine.write("returned")
                withExtendedLifetime(port) {}
            }
        }
        Self.expectReportedThenStopped(
            result,
            "Stream 4 failed during delivery: A list item must consume at least one byte.")
    }

    // MARK: Encoding

    @Test func anArgumentWithAnIndexOutOfRangeIsReportedThenStopped() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let (port, connection) = Self.connect("A")
                connection.run(7) { writer throws(OahuWriteError) in writer.writeIndex(3, count: 3) }
                StderrLine.write("returned")
                withExtendedLifetime(port) {}
            }
        }
        Self.expectReportedThenStopped(
            result,
            "Member 7 failed while writing its argument: An index must be below the number of values or cases.")
    }

    @Test func anArgumentWithAListItemThatWritesNothingIsReportedThenStopped() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let (port, connection) = Self.connect("A")
                connection.run(7) { writer throws(OahuWriteError) in
                    try writer.writeList([Int32(0)]) { _, _ throws(OahuWriteError) in }
                }
                StderrLine.write("returned")
                withExtendedLifetime(port) {}
            }
        }
        Self.expectReportedThenStopped(
            result,
            "Member 7 failed while writing its argument: A list item must occupy at least one byte.")
    }

    @Test func anArgumentWithABatchRowThatWritesNothingIsReportedThenStopped() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let (port, connection) = Self.connect("A")
                connection.run(7) { writer throws(OahuWriteError) in
                    try writer.writeBatch([ListOp.insert(index: 0, item: Int32(1))], key: { _ in "a" }) {
                        _, _ throws(OahuWriteError) in
                    }
                }
                StderrLine.write("returned")
                withExtendedLifetime(port) {}
            }
        }
        Self.expectReportedThenStopped(
            result,
            "Member 7 failed while writing its argument: A list item must occupy at least one byte.")
    }

    // MARK: Nesting

    @Test func aFaultInAnotherConnectionsArgumentInsideADecodeIsThatConnectionsAlone() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let (portA, a) = Self.connect("A")
                let (portB, b) = Self.connect("B")
                Self.open(a, 4) { reader throws(OahuFormatError) in
                    _ = try reader.readInt()
                    b.run(9) { writer throws(OahuWriteError) in writer.writeIndex(-1, count: 2) }
                }
                portA.send(4, [2])
                StderrLine.write("returned")
                withExtendedLifetime(portB) {}
            }
        }
        Self.expectReportedThenStopped(
            result, port: "B",
            "Member 9 failed while writing its argument: An index must be below the number of values or cases.")
    }

    @Test func aFaultInADecodeAfterAnotherConnectionsRunReturnsIsTheDecodersConnections() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let (portA, a) = Self.connect("A")
                let (portB, b) = Self.connect("B")
                Self.open(a, 4) { reader throws(OahuFormatError) in
                    b.run(9) { writer throws(OahuWriteError) in writer.writeBool(true) }
                    _ = try reader.readIndex(count: 0)
                }
                portA.send(4, [0])
                StderrLine.write("returned")
                withExtendedLifetime(portB) {}
            }
        }
        Self.expectReportedThenStopped(
            result,
            "Stream 4 failed during delivery: An enum or union has at least one value or case.")
    }

    @Test func aDecodeThatADecoderCausesOnTheSameConnectionNamesItsOwnStream() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let (port, connection) = Self.connect("A")
                Self.open(connection, 5) { reader throws(OahuFormatError) in _ = try reader.readIndex(count: 0) }
                Self.open(connection, 4) { reader throws(OahuFormatError) in
                    _ = try reader.readInt()
                    port.send(5, [0])
                }
                port.send(4, [2])
                StderrLine.write("returned")
                withExtendedLifetime(port) {}
            }
        }
        Self.expectReportedThenStopped(
            result,
            "Stream 5 failed during delivery: An enum or union has at least one value or case.")
    }

    @Test func aCodecRunOnItsOwnAfterAConnectionsRunIsNotReported() async {
        let message = "An index must be below the number of values or cases."
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let (port, connection) = Self.connect("A")
                connection.run(7) { writer throws(OahuWriteError) in writer.writeBool(true) }
                _ = try? OahuWriter.encode { writer throws(OahuWriteError) in writer.writeIndex(3, count: 3) }
                StderrLine.write("returned")
                withExtendedLifetime(port) {}
            }
        }
        let seen = Self.seen(result, message: message)
        #expect(seen.lines.isEmpty)
        #expect(seen.ended, "\(seen.output)")
        let output = String(decoding: result?.standardErrorContent ?? [], as: UTF8.self)
        #expect(!output.contains("Member 7"))
    }

    // The report is the port's code, which runs with no mark: the fault in it stops with the rule alone.
    @Test func aCodecFaultDuringTheReportIsNotReportedAgainAndStopsThere() async {
        let inner = "A list item must consume at least one byte."
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let (port, connection) = Self.connect("A")
                // The report runs a codec that faults. The connection latched the fault before reporting it.
                port.onReport = {
                    var reader = OahuReader([1, 0])
                    _ = try? reader.readList { _ throws(OahuFormatError) in 0 }
                }
                connection.run(7) { writer throws(OahuWriteError) in writer.writeIndex(3, count: 3) }
                StderrLine.write("returned")
                withExtendedLifetime(port) {}
            }
        }
        let seen = Self.seen(result, message: inner)
        #expect(seen.lines == [
            "port A reported: Member 7 failed while writing its argument: An index must be below the number of "
                + "values or cases.",
        ])
        #expect(seen.ended, "\(seen.output)")
    }

    // MARK: Code the connection calls out to

    @Test func aFaultInAPortsRunInsideADecodeIsNotTheDecodersStream() async {
        let rule = "A list item must consume at least one byte."
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let (portA, a) = Self.connect("A")
                let (portB, b) = Self.connect("B")
                // B's port runs a codec of its own that faults, after B's argument was written.
                portB.onRun = {
                    var reader = OahuReader([1, 0])
                    _ = try? reader.readList { _ throws(OahuFormatError) in 0 }
                }
                Self.open(a, 4) { reader throws(OahuFormatError) in
                    _ = try reader.readInt()
                    b.run(9) { writer throws(OahuWriteError) in writer.writeBool(true) }
                }
                portA.send(4, [2])
                StderrLine.write("returned")
                withExtendedLifetime(portB) {}
            }
        }
        let seen = Self.seen(result, message: rule)
        #expect(seen.lines.isEmpty)
        #expect(seen.ended, "\(seen.output)")
    }

    // A preview port's member reader is the preview's code, not the screen's codec. The connection's `run` calls the
    // port with no mark, so this holds through the connection's own scope.
    @Test func aPreviewPortsMemberReaderFaultInsideADecodeIsNotReportedAsTheStream() async {
        let rule = "A list item must consume at least one byte."
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let port = OahuPreviewPort(stop: { StderrLine.write("stop preview: \($0)") })
                let connection = OahuConnection(port: port, stop: { StderrLine.write("stop A: \($0)") })
                port.on(9, read: { reader throws(OahuFormatError) in
                    try reader.readList { _ throws(OahuFormatError) in Int32(0) }
                }, perform: { _, _ in })
                Self.open(connection, 4) { reader throws(OahuFormatError) in
                    _ = try reader.readInt()
                    // An argument of one item, a 0 of one byte, which the member's reader reads as nothing.
                    connection.run(9) { writer throws(OahuWriteError) in
                        try writer.writeList([Int32(0)]) { writer, value throws(OahuWriteError) in writer.writeInt(value) }
                    }
                }
                port.setState(4) { writer throws(OahuWriteError) in writer.writeInt(1) }
                StderrLine.write("returned")
            }
        }
        let seen = Self.seen(result, message: rule)
        #expect(seen.lines.isEmpty)
        #expect(seen.ended, "\(seen.output)")
        #expect(!seen.output.contains("Stream 4"))
    }

    // The decoder calls the preview port itself, so only the port's own scope clears the decoder's mark.
    @Test func aPreviewPortsWriterFaultInsideADecodeIsNotReportedAsTheStream() async {
        let rule = "A list item must occupy at least one byte."
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let port = OahuPreviewPort(stop: { StderrLine.write("stop preview: \($0)") })
                let connection = OahuConnection(port: port, stop: { StderrLine.write("stop A: \($0)") })
                Self.open(connection, 4) { reader throws(OahuFormatError) in
                    _ = try reader.readInt()
                    port.setState(6) { writer throws(OahuWriteError) in
                        try writer.writeList([Int32(0)]) { _, _ throws(OahuWriteError) in }
                    }
                }
                port.setState(4) { writer throws(OahuWriteError) in writer.writeInt(1) }
                StderrLine.write("returned")
            }
        }
        let seen = Self.seen(result, message: rule)
        #expect(seen.lines.isEmpty)
        #expect(seen.ended, "\(seen.output)")
        #expect(!seen.output.contains("Stream 4"))
    }

    // MARK: Awaited calls

    // The port's run would write a line, so the lines show that the member did not run, and the call never returns:
    // the trap follows the stop, as for run.
    @Test func anAwaitedArgumentWithAnIndexOutOfRangeIsReportedThenStopped() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await Self.runAwaitedAlone()
        }
        Self.expectReportedThenStopped(
            result,
            "Member 7 failed while writing its argument: An index must be below the number of values or cases.")
    }

    // A completion is an entry from the sink, as a message is: it puts back the mark it found, so a decode that a
    // completion arrives in faults through its own stream after it.
    @Test func aCompletionInsideADecodeLeavesTheDecodersMark() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await Self.completeInsideADecode()
        }
        Self.expectReportedThenStopped(
            result,
            "Stream 4 failed during delivery: An enum or union has at least one value or case.")
    }

    // Task.immediate runs the awaited call inside the decode, under the decoder's mark, so these show what the call
    // marks itself. It needs macOS 26: an older system reports them skipped.
    @available(macOS 26.0, *)
    @Test func aFaultInAnotherConnectionsAwaitedArgumentInsideADecodeIsThatConnectionsAlone() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let (portA, a) = Self.connect("A")
                let (portB, b) = Self.connect("B")
                Self.open(a, 4) { reader throws(OahuFormatError) in
                    _ = try reader.readInt()
                    Task.immediate {
                        await b.runAwaited(9) { writer throws(OahuWriteError) in writer.writeIndex(-1, count: 2) }
                        StderrLine.write("returned")
                    }
                }
                portA.send(4, [2])
                StderrLine.write("returned")
                withExtendedLifetime(portB) {}
            }
        }
        Self.expectReportedThenStopped(
            result, port: "B",
            "Member 9 failed while writing its argument: An index must be below the number of values or cases.")
    }

    @available(macOS 26.0, *)
    @Test func aFaultInAPortsAwaitedRunInsideADecodeIsNotTheDecodersStream() async {
        let rule = "A list item must consume at least one byte."
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let (portA, a) = Self.connect("A")
                let (portB, b) = Self.connect("B")
                // B's port runs a codec of its own that faults, after B's argument was written.
                portB.onRun = {
                    var reader = OahuReader([1, 0])
                    _ = try? reader.readList { _ throws(OahuFormatError) in 0 }
                }
                Self.open(a, 4) { reader throws(OahuFormatError) in
                    _ = try reader.readInt()
                    Task.immediate {
                        await b.runAwaited(9) { writer throws(OahuWriteError) in writer.writeBool(true) }
                    }
                }
                portA.send(4, [2])
                StderrLine.write("returned")
                withExtendedLifetime(portB) {}
            }
        }
        let seen = Self.seen(result, message: rule)
        #expect(seen.lines.isEmpty)
        #expect(seen.ended, "\(seen.output)")
    }

    // The port's cancel runs unmarked, in a turn of its own after the task's cancel, so a fault in the port's own
    // codec there is not the awaited member's: it stops with the rule alone.
    @Test func aFaultInAPortsCancelIsNotTheAwaitedMembers() async {
        let rule = "A list item must consume at least one byte."
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await Self.cancelAWaitingCall(insideADecode: false)
        }
        Self.expectStoppedWithTheRuleAlone(result, rule)
    }

    // A cancel lands in a turn of its own, under no mark, unless a nested turn of the main run loop, as a modal one
    // runs on iOS, lands it inside a marked codec. The cancel clears the mark there too, which this shows by making
    // that entry inside a decode: a fault in the port's own codec is not the decoder's stream's either.
    @Test func aFaultInAPortsCancelInsideADecodeIsNotTheDecodersStream() async {
        let rule = "A list item must consume at least one byte."
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await Self.cancelAWaitingCall(insideADecode: true)
        }
        Self.expectStoppedWithTheRuleAlone(result, rule)
    }

    // MARK: A reader or writer dropped inside a value

    @Test func aReaderADecoderDropsInsideAValueIsReportedThenStopped() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let (port, connection) = Self.connect("A")
                Self.open(connection, 4) { reader throws(OahuFormatError) in
                    try reader.nested { reader throws(OahuFormatError) in reader = OahuReader([1]) }
                }
                port.send(4, [1])
                StderrLine.write("returned")
            }
        }
        Self.expectReportedThenStopped(
            result, "Stream 4 failed during delivery: A reader was dropped inside a record or union value.")
    }

    @Test func aWriterAnArgumentsWriterDropsInsideAValueIsReportedThenStopped() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let (port, connection) = Self.connect("A")
                connection.run(7) { writer throws(OahuWriteError) in
                    try writer.nested { writer throws(OahuWriteError) in
                        _ = try? OahuWriter.encode { other throws(OahuWriteError) in swap(&writer, &other) }
                    }
                }
                StderrLine.write("returned")
                withExtendedLifetime(port) {}
            }
        }
        Self.expectReportedThenStopped(
            result, "Member 7 failed while writing its argument: A writer was dropped inside a record or union value.")
    }

    // MARK: Helpers

    /// Runs member 7 awaited with an argument whose writer faults, on a port whose run writes a line.
    @MainActor
    private static func runAwaitedAlone() async {
        let (port, connection) = connect("A")
        port.onRun = { StderrLine.write("port A ran member 7") }
        await connection.runAwaited(7) { writer throws(OahuWriteError) in writer.writeIndex(3, count: 3) }
        StderrLine.write("returned")
        withExtendedLifetime(port) {}
    }

    /// Leaves call 1 waiting, then completes it inside the decode of a message whose decoder faults after that.
    @MainActor
    private static func completeInsideADecode() async {
        let (port, connection) = connect("A")
        port.completesAtOnce = false
        let call = Task { await connection.runAwaited(7) { writer throws(OahuWriteError) in writer.writeBool(true) } }
        // Lets the call reach its wait.
        for _ in 0..<100 { await Task.yield() }
        open(connection, 4) { reader throws(OahuFormatError) in
            port.sink!.complete(1)
            _ = try reader.readIndex(count: 0)
        }
        port.send(4, [0])
        StderrLine.write("returned")
        withExtendedLifetime(call) {}
    }

    /// Leaves call 1 waiting, and has the port's cancel run a codec that faults. Cancels the call's task, or, inside
    /// a decode, makes the entry the cancel's hop makes, as a nested turn of the main run loop would land it there.
    @MainActor
    private static func cancelAWaitingCall(insideADecode: Bool) async {
        let (port, connection) = connect("A")
        port.completesAtOnce = false
        port.onCancel = {
            StderrLine.write("cancelling in port A")
            var reader = OahuReader([1, 0])
            _ = try? reader.readList { _ throws(OahuFormatError) in 0 }
        }
        let call = Task { await connection.runAwaited(7) { writer throws(OahuWriteError) in writer.writeBool(true) } }
        // Lets the call reach its wait.
        for _ in 0..<100 { await Task.yield() }
        if insideADecode {
            open(connection, 4) { reader throws(OahuFormatError) in
                _ = try reader.readInt()
                connection.cancelIfWaiting(1)
            }
            port.send(4, [2])
        } else {
            call.cancel()
            for _ in 0..<100 { await Task.yield() }
        }
        StderrLine.write("returned")
        withExtendedLifetime(call) {}
    }

    /// Checks that the port's cancel ran, and that its codec's fault stopped with the rule alone: no report, no stop
    /// of the connection, and neither the stream nor the member named.
    private static func expectStoppedWithTheRuleAlone(_ result: ExitTest.Result?, _ rule: String) {
        let seen = Self.seen(result, message: rule)
        #expect(seen.lines.isEmpty)
        #expect(seen.ended, "\(seen.output)")
        #expect(seen.output.contains("cancelling in port A\n"), "\(seen.output)")
        #expect(!seen.output.contains("Stream 4"))
        #expect(!seen.output.contains("Member 7"))
    }

    /// A port named `name` whose reports, and a connection whose stop, write a line to standard error and return.
    @MainActor
    private static func connect(_ name: String) -> (LinePort, OahuConnection) {
        let port = LinePort(name)
        let connection = OahuConnection(port: port, onStop: { StderrLine.write("stop \(name): \($0)") })
        return (port, connection)
    }

    @MainActor
    private static func open(
        _ connection: OahuConnection, _ stream: Int32,
        _ read: @escaping @MainActor (inout OahuReader) throws(OahuFormatError) -> Void
    ) {
        connection.open(
            stream: stream, requiresReplay: false,
            handler: StreamHandler(decode: { reader throws(StreamDecodeFailure) in
                try StreamDecodeFailure.reading { () throws(OahuFormatError) in try read(&reader) }
                return {}
            }))
    }
}

/// Checks that a codec run on its own stopped with `message` alone, as no connection was there to report it to.
func expectStop(_ result: ExitTest.Result?, _ message: String, sourceLocation: SourceLocation = #_sourceLocation) {
    let output = String(decoding: result?.standardErrorContent ?? [], as: UTF8.self)
    #expect(output.contains("Fatal error: \(message)\n"), sourceLocation: sourceLocation)
}

enum StderrLine {
    static func write(_ line: String) {
        FileHandle.standardError.write(Data((line + "\n").utf8))
    }
}

/// A port that writes each report to standard error, and can run a step inside the report.
final class LinePort: NSObject, OahuPort, @unchecked Sendable {
    let name: String
    var sink: OahuSink?
    var onReport: () -> Void = {}

    init(_ name: String) { self.name = name }

    func connect(_ sink: OahuSink) { self.sink = sink }
    func subscribe(_ stream: Int32) {}
    func unsubscribe(_ stream: Int32) {}
    var onRun: () -> Void = {}
    func run(_ member: Int32, bytes: UnsafeRawPointer?, length: Int) { onRun() }

    /// What the awaited run answers: true when the member's work is over at once.
    var completesAtOnce = true

    func run(_ member: Int32, call: Int64, bytes: UnsafeRawPointer?, length: Int) -> Bool {
        onRun()
        return completesAtOnce
    }

    var onCancel: () -> Void = {}
    func cancel(_ call: Int64) { onCancel() }

    func reportFault(_ message: String) {
        StderrLine.write("port \(name) reported: \(message)")
        onReport()
    }

    func send(_ stream: Int32, _ message: [UInt8]) {
        message.withUnsafeBytes { sink!.receive(stream, bytes: $0.baseAddress, length: $0.count) }
    }
}
#endif
