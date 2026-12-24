import Foundation
@testable import OahuRuntime
import Testing

/// A keyed row with a title, as a generated record row would be.
struct TaskRow: OahuKeyedRow, Equatable, Sendable, CustomStringConvertible {
    let key: String
    let title: String

    init(_ key: String, _ title: String? = nil) {
        self.key = key
        self.title = title ?? key
    }

    var description: String { title == key ? key : "\(key):\(title)" }

    static func write(_ writer: inout OahuWriter, _ row: TaskRow) throws(OahuWriteError) {
        try writer.nested { writer throws(OahuWriteError) in
            try writer.writeString(row.key)
            try writer.writeString(row.title)
        }
    }

    static func read(_ reader: inout OahuReader) throws(OahuFormatError) -> TaskRow {
        try reader.nested { reader throws(OahuFormatError) in
            TaskRow(try reader.readString(), try reader.readString())
        }
    }
}

extension ConnectionPort {
    /// Sends the batch, written out by hand so that a key the writer refuses, with U+0000, can be sent too.
    func sendBatch(_ stream: Int32, _ operations: [ListOp<TaskRow>]) {
        send(stream) { writer throws(OahuWriteError) in
            try writer.writeCount(operations.count)
            for operation in operations {
                switch operation {
                case .insert(let index, let row), .replace(let index, let row):
                    if case .insert = operation { writer.writeVarUInt(0) } else { writer.writeVarUInt(3) }
                    try writer.writeCount(index)
                    try TaskRow.write(&writer, row)
                case .remove(let index):
                    writer.writeVarUInt(1)
                    try writer.writeCount(index)
                case .move(let from, let to):
                    writer.writeVarUInt(2)
                    try writer.writeCount(from)
                    try writer.writeCount(to)
                case .clear:
                    writer.writeVarUInt(4)
                }
            }
        }
    }

    /// Replays `rows` for every stream it subscribes, as the exporter does: a clear, then an insert of each at the end.
    func replayRows(_ rows: [TaskRow]) {
        replay = { [unowned self] stream in sendBatch(stream, replayBatch(rows)) }
    }
}

func replayBatch(_ rows: [TaskRow]) -> [ListOp<TaskRow>] {
    [.clear] + rows.enumerated().map { .insert(index: $0.offset, item: $0.element) }
}

func rows(_ keys: String...) -> [TaskRow] { keys.map { TaskRow($0) } }

extension OahuConnection {
    func openTasks(_ stream: Int32) -> OahuOpened<OahuKeyedList<TaskRow>> {
        openList(stream, readRow: TaskRow.read)
    }
}

/// Stands in for a generated model: it stores each list the connection gives it.
@MainActor
final class ListModel<Row: OahuKeyedRow> {
    private(set) var rows: OahuKeyedList<Row>
    private(set) var seen: [[Row]] = []
    var onStore: (OahuKeyedList<Row>) -> Void = { _ in }

    init(_ opened: OahuOpened<OahuKeyedList<Row>>) {
        rows = opened.initial
        opened.onChange { [weak self] list in
            guard let self else { return }
            rows = list
            seen.append(Array(list))
            onStore(list)
        }
    }

    var current: [Row] { Array(rows) }
}

/// The batch rules written the plain way, one array operation at a time, to check the runtime against.
func naiveBatch<Row: OahuKeyedRow>(_ operations: [ListOp<Row>], to previous: [Row]?) -> Result<[Row], NaiveRejection> {
    var list = previous ?? []
    func bytes(_ row: Row) -> [UInt8] { Array(row.key.utf8) }
    for (position, operation) in operations.enumerated() {
        let size = list.count
        func reject(_ reason: String) -> Result<[Row], NaiveRejection> {
            .failure(NaiveRejection(message: "Batch operation at position \(position) failed with list size \(size). \(reason)"))
        }
        if previous == nil {
            if position == 0 {
                guard case .clear = operation else { return reject("Replay must start with Clear.") }
            } else {
                guard case .insert(let index, _) = operation, index == size else {
                    return reject("Replay must insert each row at the end.")
                }
            }
        }
        switch operation {
        case .insert(let index, let item):
            guard index >= 0 && index <= size else { return reject("Insert index \(index) is out of range.") }
            guard !bytes(item).contains(0) else { return reject("Insert has an invalid row key.") }
            guard !list.contains(where: { bytes($0) == bytes(item) }) else { return reject("Insert repeats an existing key.") }
            list.insert(item, at: index)
        case .remove(let index):
            guard index >= 0 && index < size else { return reject("Remove index \(index) is out of range.") }
            list.remove(at: index)
        case .move(let from, let to):
            guard from >= 0 && from < size else { return reject("Move source \(from) is out of range.") }
            guard to >= 0 && to < size else { return reject("Move destination \(to) is out of range.") }
            list.insert(list.remove(at: from), at: to)
        case .replace(let index, let item):
            guard index >= 0 && index < size else { return reject("Replace index \(index) is out of range.") }
            guard bytes(list[index]) == bytes(item) else { return reject("Replace changes the row key.") }
            list[index] = item
        case .clear:
            list.removeAll()
        }
    }
    return .success(list)
}

struct NaiveRejection: Error, Equatable {
    let message: String
}

/// SplitMix64, so every run makes the same batches.
struct SeededGenerator: RandomNumberGenerator {
    var state: UInt64

    mutating func next() -> UInt64 {
        state &+= 0x9E37_79B9_7F4A_7C15
        var z = state
        z = (z ^ (z >> 30)) &* 0xBF58_476D_1CE4_E5B9
        z = (z ^ (z >> 27)) &* 0x94D0_49BB_1331_11EB
        return z ^ (z >> 31)
    }
}

@MainActor
struct KeyedListTests {
    let log = ConnectionLog()
    let port: ConnectionPort
    let connection: OahuConnection

    init() {
        port = ConnectionPort(log)
        connection = connect(port)
    }

    // MARK: Replay

    @Test func theReplayIsTheInitialListAndCallsNoChange() {
        port.replayRows(rows("a", "b"))
        let model = ListModel(connection.openTasks(4))
        #expect(model.current == rows("a", "b"))
        #expect(model.seen.isEmpty)
        #expect(log.all == ["connect", "subscribe 4"])
    }

    @Test func anEmptyListIsReplayedAsAClear() {
        port.replayRows([])
        let model = ListModel(connection.openTasks(4))
        #expect(model.rows.isEmpty)
        #expect(log.faults.isEmpty)
    }

    @Test func aMissingReplayIsAFault() async {
        #if compiler(>=6.2) && os(macOS)
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let port = StderrPort()
                let connection = OahuConnection(port: port, stop: { StderrPort.write("stopped: \($0)\n") })
                _ = connection.openTasks(5)
                StderrPort.write("returned\n")
                withExtendedLifetime(port) {}
            }
        }
        let output = String(decoding: result?.standardErrorContent ?? [], as: UTF8.self)
        #expect(output.contains("reported on the main thread: Stream 5 received no current value during subscribe."))
        #expect(output.contains("Stream 5 has no current value: the connection had stopped on a fault when it was opened."))
        #expect(!output.contains("returned"))
        #endif
    }

    // MARK: Operations

    @Test(arguments: [
        ([ListOp<TaskRow>.insert(index: 0, item: TaskRow("x"))], rows("x", "a", "b", "c", "d")),
        ([.insert(index: 2, item: TaskRow("x"))], rows("a", "b", "x", "c", "d")),
        ([.insert(index: 4, item: TaskRow("x"))], rows("a", "b", "c", "d", "x")),
        ([.remove(index: 0)], rows("b", "c", "d")),
        ([.remove(index: 3)], rows("a", "b", "c")),
        ([.move(from: 0, to: 2)], rows("b", "c", "a", "d")),
        ([.move(from: 2, to: 0)], rows("c", "a", "b", "d")),
        ([.move(from: 1, to: 1)], rows("a", "b", "c", "d")),
        ([.replace(index: 1, item: TaskRow("b", "Bread"))], [TaskRow("a"), TaskRow("b", "Bread"), TaskRow("c"), TaskRow("d")]),
        ([.clear], []),
        ([.clear, .insert(index: 0, item: TaskRow("a", "Again"))], [TaskRow("a", "Again")]),
        ([.remove(index: 0), .insert(index: 0, item: TaskRow("a"))], rows("a", "b", "c", "d")),
    ])
    func eachOperationChangesTheListAsTheContractSays(_ batch: [ListOp<TaskRow>], _ expected: [TaskRow]) {
        port.replayRows(rows("a", "b", "c", "d"))
        let model = ListModel(connection.openTasks(4))
        port.sendBatch(4, batch)
        #expect(model.current == expected)
        #expect(model.seen == [expected])
        #expect(log.faults.isEmpty)
    }

    @Test func aBatchIsOneChangeWithTheRowsAfterAllOfIt() {
        port.replayRows(rows("t0", "t1", "t2"))
        let model = ListModel(connection.openTasks(4))
        // The contracts page's example: three batches delivered as one.
        port.sendBatch(4, [
            .replace(index: 0, item: TaskRow("t0", "Milk done")),
            .move(from: 2, to: 0),
            .insert(index: 3, item: TaskRow("t3")),
        ])
        #expect(model.seen == [[TaskRow("t2"), TaskRow("t0", "Milk done"), TaskRow("t1"), TaskRow("t3")]])
    }

    // MARK: Rules

    @Test(arguments: [
        ([ListOp<TaskRow>.insert(index: 3, item: TaskRow("x")), .insert(index: 5, item: TaskRow("y"))],
         "Batch operation at position 1 failed with list size 4. Insert index 5 is out of range."),
        ([.remove(index: 0), .insert(index: 0, item: TaskRow("a\u{0}b"))],
         "Batch operation at position 1 failed with list size 2. Insert has an invalid row key."),
        ([.insert(index: 0, item: TaskRow("x")), .insert(index: 0, item: TaskRow("b"))],
         "Batch operation at position 1 failed with list size 4. Insert repeats an existing key."),
        ([.remove(index: 0), .remove(index: 2)],
         "Batch operation at position 1 failed with list size 2. Remove index 2 is out of range."),
        ([.insert(index: 3, item: TaskRow("x")), .move(from: 4, to: 0)],
         "Batch operation at position 1 failed with list size 4. Move source 4 is out of range."),
        ([.remove(index: 0), .move(from: 0, to: 2)],
         "Batch operation at position 1 failed with list size 2. Move destination 2 is out of range."),
        ([.remove(index: 0), .replace(index: 2, item: TaskRow("c"))],
         "Batch operation at position 1 failed with list size 2. Replace index 2 is out of range."),
        ([.move(from: 0, to: 1), .replace(index: 0, item: TaskRow("a"))],
         "Batch operation at position 1 failed with list size 3. Replace changes the row key."),
    ])
    func aBatchThatBreaksARuleIsReportedNamingTheStreamAndNoneOfItIsApplied(
        _ batch: [ListOp<TaskRow>], _ detail: String
    ) {
        port.replayRows(rows("a", "b", "c"))
        let model = ListModel(connection.openTasks(4))
        let before = model.rows
        port.sendBatch(4, batch)
        #expect(log.faults == ["fault Stream 4 refused a message: \(detail)"])
        #expect(log.all.last == "stop Stream 4 refused a message: \(detail)")
        #expect(model.rows == before)
        #expect(model.seen.isEmpty)
        // The connection has stopped: a later batch is not applied either.
        port.sendBatch(4, [.clear])
        #expect(model.rows == before)
        #expect(connection.isClosed)
    }

    @Test func aRowKeyIsNeverInTheReport() {
        port.replayRows(rows("private"))
        let model = ListModel(connection.openTasks(4))
        port.sendBatch(4, [.insert(index: 1, item: TaskRow("secret")), .insert(index: 0, item: TaskRow("private", "x"))])
        #expect(log.faults.count == 1)
        #expect(!log.faults[0].contains("private"))
        #expect(!log.faults[0].contains("secret"))
        #expect(model.current == rows("private"))
    }

    #if compiler(>=6.2) && os(macOS)
    @Test func unsubscribingDuringTheReplaysReadIsReportedAsAStreamThatEnded() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run { endDuringReplay { connection in connection.unsubscribe(4) } }
        }
        let output = String(decoding: result?.standardErrorContent ?? [], as: UTF8.self)
        #expect(output.contains("reported: Stream 4 ended during its replay."))
        #expect(output.contains("Stream 4 has no current value: the connection had stopped on a fault when it was opened."))
        #expect(!output.contains("returned"))
    }

    @Test func closingDuringTheReplaysReadIsReportedAsAScreenThatClosed() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run { endDuringReplay { connection in connection.close() } }
        }
        let output = String(decoding: result?.standardErrorContent ?? [], as: UTF8.self)
        #expect(output.contains("reported: The screen closed during stream 4's replay."))
        #expect(output.contains("Stream 4 has no current value: the connection had stopped on a fault when it was opened."))
        #expect(!output.contains("returned"))
    }

    @Test func unsubscribingAndReopeningDuringTheReplaysReadIsReportedAsAStreamThatEnded() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                endDuringReplay { connection in
                    connection.unsubscribe(4)
                    let reopened = connection.openTasks(4)
                    StderrPort.write("reopened with \(reopened.initial.count) rows\n")
                }
            }
        }
        let output = String(decoding: result?.standardErrorContent ?? [], as: UTF8.self)
        #expect(output.contains("reopened with 1 rows"))
        #expect(output.contains("reported: Stream 4 ended during its replay."))
        #expect(output.contains("Stream 4 has no current value: the connection had stopped on a fault when it was opened."))
        #expect(!output.contains("returned"))
    }

    /// The roadmap's atomic-rejection check: a valid first operation and an invalid second one. The screen sees no
    /// change, and the port receives one report, naming the second operation and the size after the first, before
    /// the shipped stop ends the process.
    @Test func aRejectedBatchIsReportedOnceAndThenTheProcessStopsWithTheScreenUnchanged() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let port = ConnectionPort(ConnectionLog())
                port.replayRows([TaskRow("a")])
                port.onFault = { [unowned port] in
                    StderrPort.write("\(port.log.faults.count) report: \(port.log.faults.last ?? "")\n")
                }
                let connection = OahuConnection(port: port)
                let model = ListModel(connection.openTasks(4))
                model.onStore = { StderrPort.write("changed to \($0.count) rows\n") }
                port.sendBatch(4, [.insert(index: 1, item: TaskRow("b")), .remove(index: 2)])
                StderrPort.write("returned\n")
            }
        }
        let output = String(decoding: result?.standardErrorContent ?? [], as: UTF8.self)
        #expect(output.contains(
            "1 report: fault Stream 4 refused a message: Batch operation at position 1 failed with list size 2. Remove index 2 is out of range."))
        #expect(!output.contains("2 report"))
        #expect(!output.contains("changed"))
        #expect(!output.contains("returned"))
    }
    #endif

    // MARK: Projection

    @Test func aBatchDecodedBeforeTheOneBeforeItIsAppliedIsCheckedAgainstTheRowsThatOneLeaves() {
        port.replay = { [unowned port] stream in
            if stream == 4 { port.sendBatch(4, replayBatch(rows("a"))) } else { port.sendInt(stream, 0) }
        }
        let model = ListModel(connection.openTasks(4))
        let state = connection.openIntState(1)
        state.onChange { [port] _ in
            // Both are decoded now and applied after this change: the second removes the row the first inserts.
            port.sendBatch(4, [.insert(index: 1, item: TaskRow("b"))])
            port.sendBatch(4, [.remove(index: 1), .insert(index: 0, item: TaskRow("c"))])
            #expect(model.seen.isEmpty)
        }
        port.sendInt(1, 1)
        #expect(model.seen == [rows("a", "b"), rows("c", "a")])
        #expect(log.faults.isEmpty)
    }

    @Test func aBatchValidOnlyForTheAppliedRowsIsRefusedWhenAnEarlierOneIsStillToApply() {
        port.replay = { [unowned port] stream in
            if stream == 4 { port.sendBatch(4, replayBatch(rows("a"))) } else { port.sendInt(stream, 0) }
        }
        let model = ListModel(connection.openTasks(4))
        let state = connection.openIntState(1)
        state.onChange { [port] _ in
            port.sendBatch(4, [.insert(index: 1, item: TaskRow("b"))])
            // Valid for [a], which the screen still shows, but not for [a, b], which it will.
            port.sendBatch(4, [.insert(index: 1, item: TaskRow("b"))])
        }
        port.sendInt(1, 1)
        #expect(log.faults == [
            "fault Stream 4 refused a message: Batch operation at position 0 failed with list size 2. Insert repeats an existing key.",
        ])
        #expect(model.current == rows("a"))
        #expect(model.seen.isEmpty)
    }

    /// Opens stream 4 with a row codec that runs member 7 when it reads a row titled "call", as a codec that calls
    /// back into the screen could.
    private func openCalling() -> OahuOpened<OahuKeyedList<TaskRow>> {
        connection.openList(4) { [unowned connection] reader throws(OahuFormatError) in
            let row = try TaskRow.read(&reader)
            if row.title == "call" { connection.run(7) { _ in } }
            return row
        }
    }

    @Test func aBatchArrivingWhileTheReplayIsReadIsAChangeCheckedAgainstTheReplaysRows() {
        // The nested batch's read finishes first, before the replay's rows exist.
        port.replay = { [unowned port] stream in port.sendBatch(stream, replayBatch([TaskRow("a", "call")])) }
        port.onRun = { [unowned port] _, _, _ in port.sendBatch(4, [.insert(index: 1, item: TaskRow("x"))]) }
        let opened = openCalling()
        #expect(Array(opened.initial) == [TaskRow("a", "call")])
        // Held until the model registers, then passed on.
        let model = ListModel(opened)
        #expect(model.seen == [[TaskRow("a", "call"), TaskRow("x")]])
        #expect(log.faults.isEmpty)
    }

    @Test func aBatchArrivingWhileAnEarlierOneIsReadIsCheckedAfterIt() {
        port.replayRows(rows("a"))
        let model = ListModel(openCalling())
        // Valid only after the outer batch, whose read is still running when this one is read.
        port.onRun = { [unowned port] _, _, _ in port.sendBatch(4, [.remove(index: 1), .insert(index: 0, item: TaskRow("c"))]) }
        port.sendBatch(4, [.insert(index: 1, item: TaskRow("b", "call"))])
        #expect(model.seen == [[TaskRow("a"), TaskRow("b", "call")], rows("c", "a")])
        #expect(log.faults.isEmpty)
    }

    @Test func aRuleThatABatchArrivingWhileAnEarlierOneIsReadBreaksIsReportedAndNeitherIsApplied() {
        port.replayRows(rows("a"))
        let model = ListModel(openCalling())
        // Valid for [a], which the screen shows while the outer batch is read, but not after it.
        port.onRun = { [unowned port] _, _, _ in port.sendBatch(4, [.insert(index: 1, item: TaskRow("b"))]) }
        port.sendBatch(4, [.insert(index: 1, item: TaskRow("b", "call"))])
        #expect(log.faults == [
            "fault Stream 4 refused a message: Batch operation at position 0 failed with list size 2. Insert repeats an existing key.",
        ])
        #expect(model.current == rows("a"))
        #expect(model.seen.isEmpty)
    }

    // MARK: Holding and ending

    @Test func aListAppliedBeforeTheChangeIsRegisteredIsPassedOnWhenItIs() {
        // The second open's subscribe delivers two batches to the list, as the exporter can.
        port.replay = { [unowned port] stream in
            if stream == 4 {
                port.sendBatch(4, replayBatch(rows("a")))
            } else {
                port.sendInt(stream, 0)
                port.sendBatch(4, [.insert(index: 1, item: TaskRow("b"))])
                port.sendBatch(4, [.insert(index: 2, item: TaskRow("c"))])
            }
        }
        let opened = connection.openTasks(4)
        _ = connection.openIntState(2)
        let model = ListModel(opened)
        // The newest only: a list is its rows now.
        #expect(model.seen == [rows("a", "b", "c")])
        port.sendBatch(4, [.remove(index: 0)])
        #expect(model.seen == [rows("a", "b", "c"), rows("b", "c")])
        #expect(log.faults.isEmpty)
    }

    @Test func aBatchSentWhileTheHeldListIsAppliedIsAppliedAfterIt() {
        // Storing the held [a, b] runs a member, and the port answers with a batch for the same list.
        port.onRun = { [unowned port] member, _, _ in if member == 5 { port.sendBatch(4, [.remove(index: 1)]) } }
        port.replayRows(rows("a"))
        let opened = connection.openTasks(4)
        port.sendBatch(4, [.insert(index: 1, item: TaskRow("b"))])
        var writes: [[String]] = []
        var model = opened.initial
        opened.onChange { [connection] list in
            if list.count == 2 { connection.run(5) { _ in } }
            writes.append(list.map(\.key))
            model = list
        }
        // The model never goes back to an older list.
        #expect(writes == [["a", "b"], ["a"]])
        #expect(Array(model) == rows("a"))
        #expect(log.faults.isEmpty)
    }

    @Test func aChangeRegisteredDuringAnotherStreamsChangeAppliesItsHeldListAtOnce() {
        port.onRun = { [unowned port] member, _, _ in if member == 5 { port.sendBatch(4, [.remove(index: 1)]) } }
        port.replay = { [unowned port] stream in
            if stream == 4 { port.sendBatch(4, replayBatch(rows("a"))) } else { port.sendInt(stream, 0) }
        }
        let list = connection.openTasks(4)
        let state = connection.openIntState(2)
        port.sendBatch(4, [.insert(index: 1, item: TaskRow("b"))])
        var writes: [String] = []
        state.onChange { [connection] value in
            writes.append("2: \(value)")
            list.onChange { rows in
                if rows.count == 2 { connection.run(5) { _ in } }
                writes.append("4: \(rows.map(\.key).joined(separator: ","))")
            }
            // The held list went out inside the registration; the batch its member caused waits for this apply.
            writes.append("registered")
        }
        port.sendInt(2, 8)
        #expect(writes == ["2: 8", "4: a,b", "registered", "4: a"])
        #expect(log.faults.isEmpty)
    }

    @Test(arguments: [false, true])
    func aHeldListWhoseApplyEndsItsStreamStopsTheChanges(_ closes: Bool) {
        port.onRun = { [unowned port] member, _, _ in if member == 5 { port.sendBatch(4, [.remove(index: 1)]) } }
        port.replayRows(rows("a"))
        let opened = connection.openTasks(4)
        port.sendBatch(4, [.insert(index: 1, item: TaskRow("b"))])
        var writes: [[String]] = []
        opened.onChange { [connection] list in
            writes.append(list.map(\.key))
            connection.run(5) { _ in }
            if closes { connection.close() } else { connection.unsubscribe(4) }
        }
        // The batch the member sent was waiting behind the held list, and is dropped with its stream.
        #expect(writes == [["a", "b"]])
        #expect(log.faults.isEmpty)
    }

    @Test(arguments: [false, true])
    func unsubscribingOrClosingStopsTheChanges(_ closes: Bool) {
        port.replayRows(rows("a"))
        let model = ListModel(connection.openTasks(4))
        port.sendBatch(4, [.insert(index: 1, item: TaskRow("b"))])
        port.onUnsubscribe = { [unowned port] stream in port.sendBatch(stream, [.clear]) }
        if closes { connection.close() } else { connection.unsubscribe(4) }
        #expect(model.seen == [rows("a", "b")])
        #expect(log.faults.isEmpty)
    }

    @Test func aListCanBeOpenedAgainAfterItIsUnsubscribedAndStartsFromItsReplay() {
        port.replayRows(rows("a"))
        let first = ListModel(connection.openTasks(4))
        port.sendBatch(4, [.insert(index: 1, item: TaskRow("b"))])
        connection.unsubscribe(4)
        port.replayRows(rows("x"))
        let second = ListModel(connection.openTasks(4))
        // Checked against the new replay, not against the rows the first open had.
        port.sendBatch(4, [.insert(index: 1, item: TaskRow("a"))])
        #expect(first.current == rows("a", "b"))
        #expect(second.current == rows("x", "a"))
        #expect(log.faults.isEmpty)
    }

    // MARK: Snapshots

    /// The connection keeps the newest list, to check the next batch against; an earlier one is the model's alone.
    @Test func thePreviousListIsReleasedOnceTheModelStoresTheNewOne() {
        final class Payload {}
        struct Row: OahuKeyedRow {
            let key: String
            let payload: Payload
        }
        port.replayRows(rows("a", "b"))
        weak var replaced: Payload?
        weak var kept: Payload?
        weak var current: Payload?
        let model: ListModel<Row>
        do {
            model = ListModel(connection.openList(4) { reader throws(OahuFormatError) in
                Row(key: try TaskRow.read(&reader).key, payload: Payload())
            })
            replaced = model.rows[0].payload
            kept = model.rows[1].payload
        }
        port.sendBatch(4, [.replace(index: 0, item: TaskRow("a", "new"))])
        current = model.rows[0].payload
        #expect(replaced == nil)
        #expect(kept != nil)
        #expect(current != nil)
        #expect(log.faults.isEmpty)
    }

    @Test func anEarlierListNeverChanges() {
        port.replayRows(rows("a", "b", "c"))
        let model = ListModel(connection.openTasks(4))
        let first = model.rows
        port.sendBatch(4, [.move(from: 0, to: 2), .replace(index: 0, item: TaskRow("b", "B")), .remove(index: 1)])
        let second = model.rows
        port.sendBatch(4, [.clear, .insert(index: 0, item: TaskRow("z"))])
        #expect(Array(first) == rows("a", "b", "c"))
        #expect(Array(second) == [TaskRow("b", "B"), TaskRow("a")])
        #expect(model.current == rows("z"))
    }

    @Test func theListLooksRowsUpByKey() {
        port.replayRows([TaskRow("a"), TaskRow("é", "precomposed"), TaskRow("c")])
        let list = connection.openTasks(4).initial
        #expect(list.count == 3)
        #expect(list.indices == 0..<3)
        #expect(list[1].title == "precomposed")
        #expect(list.contains(key: OahuKey("é")))
        #expect(!list.contains(key: OahuKey("e\u{301}")))
        #expect(list.index(forKey: OahuKey("c")) == 2)
        #expect(list.index(forKey: OahuKey("e\u{301}")) == nil)
        #expect(list[key: OahuKey("é")]?.title == "precomposed")
        #expect(list[key: OahuKey("missing")] == nil)
        #expect(list.map(\.id) == [OahuKey("a"), OahuKey("é"), OahuKey("c")])
    }

    @Test func listsWithEqualRowsButKeysThatDifferInTheirBytesAreNotEqual() {
        let precomposed = [TaskRow("\u{E9}", "x")]
        let decomposed = [TaskRow("e\u{301}", "x")]
        // The row type's synthesized == compares the key as a String.
        #expect(precomposed == decomposed)
        let left = OahuKeyedList(rows: precomposed, keys: Set(precomposed.map(\.id)))
        let right = OahuKeyedList(rows: decomposed, keys: Set(decomposed.map(\.id)))
        #expect(left != right)
        #expect(left == OahuKeyedList(rows: precomposed, keys: Set(precomposed.map(\.id))))
    }

    // MARK: Keys

    @Test func keysCompareByTheirBytesNotByCanonicalEquivalence() {
        let precomposed = "\u{E9}"
        let decomposed = "e\u{301}"
        // Swift's String equality would merge the two keys.
        #expect(precomposed == decomposed)
        #expect(OahuKey(precomposed) != OahuKey(decomposed))
        #expect(Set([OahuKey(precomposed), OahuKey(decomposed)]).count == 2)
        #expect(OahuKey(precomposed).string.utf8.elementsEqual(precomposed.utf8))
        #expect(OahuKey("Å") != OahuKey("\u{212B}"))
        #expect(OahuKey("") == OahuKey(""))
        #expect(OahuKey("a") != OahuKey(""))
    }

    @Test func aKeyFromABridgedStringIsTheSameKey() {
        let bridged = NSString(string: "Über straße 🍍") as String
        let native = "Über straße 🍍"
        #expect(OahuKey(bridged) == OahuKey(native))
        #expect(OahuKey(bridged).hashValue == OahuKey(native).hashValue)
        #expect(OahuKey(bridged).string == native)
    }

    @Test func aRowIsIdentifiedByItsKey() {
        #expect(TaskRow("k", "title").id == OahuKey("k"))
    }

    @Test func twoKeysThatAreOneStringAreTwoRows() {
        port.replayRows([TaskRow("\u{E9}", "one"), TaskRow("e\u{301}", "two")])
        let model = ListModel(connection.openTasks(4))
        #expect(model.rows.count == 2)
        port.sendBatch(4, [.replace(index: 1, item: TaskRow("e\u{301}", "three"))])
        #expect(model.current.map(\.title) == ["one", "three"])
        // The precomposed key names the other row, so replacing with it changes the row's key.
        port.sendBatch(4, [.replace(index: 1, item: TaskRow("\u{E9}", "four"))])
        #expect(log.faults == [
            "fault Stream 4 refused a message: Batch operation at position 0 failed with list size 2. Replace changes the row key.",
        ])
        #expect(model.current.map(\.title) == ["one", "three"])
    }

    // MARK: Against the plain rules

    @Test func randomBatchesGiveWhatThePlainRulesGive() {
        var random = SeededGenerator(state: 7)
        var accepted = 0
        var refused = 0
        for round in 0..<3000 {
            let start = (0..<Int.random(in: 0...40, using: &random)).map { TaskRow("k\($0)", "r\(round)") }
            let batch = randomBatch(start, using: &random)
            let expected = naiveBatch(batch, to: start)
            let previous = OahuKeyedList(rows: start, keys: Set(start.map(\.id)))
            do throws(BatchRejection) {
                let actual = try applyBatch(batch, to: previous)
                #expect(expected == .success(Array(actual)), "round \(round): \(batch)")
                #expect(actual.keys == Set(actual.map(\.id)), "round \(round)")
                accepted += 1
            } catch {
                #expect(expected == .failure(NaiveRejection(message: error.message)), "round \(round): \(batch)")
                refused += 1
            }
            #expect(Array(previous) == start)
        }
        // Both outcomes are common enough to mean something.
        #expect(accepted > 1000)
        #expect(refused > 500)
    }

    @Test func randomBatchesThroughTheConnectionGiveWhatThePlainRulesGive() {
        var random = SeededGenerator(state: 11)
        var current: [TaskRow] = (0..<20).map { TaskRow("k\($0)") }
        port.replayRows(current)
        let model = ListModel(connection.openTasks(4))
        var sent = 0
        while sent < 300 {
            let batch = randomBatch(current, tag: "\(sent)-", using: &random)
            guard case .success(let next) = naiveBatch(batch, to: current) else { continue }
            port.sendBatch(4, batch)
            current = next
            sent += 1
            #expect(model.current == current)
        }
        #expect(log.faults.isEmpty)
    }
}

/// A batch for `rows`: runs of inserts at increasing indexes and of removes at decreasing ones, moves, replaces, a
/// clear now and then, and about one operation in fifteen that may break a rule, after which the batch ends.
func randomBatch(_ rows: [TaskRow], tag: String = "", using random: inout SeededGenerator) -> [ListOp<TaskRow>] {
    var operations: [ListOp<TaskRow>] = []
    var list = rows
    var fresh = 0
    // Adds the operation and follows it on `list`. False once one breaks a rule, which ends the batch.
    func add(_ operation: ListOp<TaskRow>) -> Bool {
        operations.append(operation)
        guard case .success(let next) = naiveBatch([operation], to: list) else { return false }
        list = next
        return true
    }
    for _ in 0..<Int.random(in: 1...8, using: &random) {
        let wild = Int.random(in: 0..<15, using: &random) == 0
        // An index up to `bound`, or one past it now and then.
        func index(_ bound: Int) -> Int {
            Int.random(in: 0...max(bound + (wild ? 1 : 0), 0), using: &random)
        }
        func newRow() -> TaskRow {
            fresh += 1
            return TaskRow(wild ? "k\(Int.random(in: 0..<4, using: &random))" : "n\(tag)\(fresh)")
        }
        var valid = true
        switch Int.random(in: 0..<7, using: &random) {
        case 0:
            var at = index(list.count)
            for _ in 0..<Int.random(in: 1...5, using: &random) where valid && at <= list.count + (wild ? 1 : 0) {
                valid = add(.insert(index: at, item: newRow()))
                at += Int.random(in: 1...3, using: &random)
            }
        case 1 where !list.isEmpty || wild:
            var at = index(list.count - 1)
            for _ in 0..<Int.random(in: 1...5, using: &random) where valid && at >= 0 {
                valid = add(.remove(index: at))
                at -= Int.random(in: 1...3, using: &random)
            }
        case 2 where !list.isEmpty || wild:
            valid = add(.move(from: index(list.count - 1), to: index(list.count - 1)))
        case 3 where !list.isEmpty || wild:
            let at = index(list.count - 1)
            let key = at < list.count && !wild ? list[at].key : "k\(Int.random(in: 0..<4, using: &random))"
            valid = add(.replace(index: at, item: TaskRow(key, "replaced \(fresh)")))
        case 4 where Int.random(in: 0..<4, using: &random) == 0:
            valid = add(.clear)
        case 5:
            valid = add(.insert(index: index(list.count), item: newRow()))
        default:
            valid = add(.insert(index: list.count, item: newRow()))
        }
        if !valid { break }
    }
    return operations
}

/// Opens stream 4 on a connection whose stop returns, with a replay of one row whose codec runs `end` the first time
/// it reads, while the replay is still being read. Each report goes to standard error.
@MainActor
private func endDuringReplay(_ end: @escaping @MainActor (OahuConnection) -> Void) {
    let port = ConnectionPort(ConnectionLog())
    port.replayRows([TaskRow("a")])
    port.onFault = { [unowned port] in StderrPort.write("reported: \(port.log.faults.last?.dropFirst("fault ".count) ?? "")\n") }
    let connection = OahuConnection(port: port, stop: { _ in })
    var ended = false
    _ = connection.openList(4) { [unowned connection] reader throws(OahuFormatError) in
        let row = try TaskRow.read(&reader)
        if !ended {
            ended = true
            end(connection)
        }
        return row
    }
    StderrPort.write("returned\n")
}
