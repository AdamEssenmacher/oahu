import Foundation
@testable import OahuRuntime
import Testing

/// The Kotlin runtime's keyed-list tests (OahuKeyedListTest.kt), one for one and under the same names, run against the
/// Swift runtime. Kotlin hands a model each batch's operations with its rows; Swift hands it the rows only, so where a
/// Kotlin test checks the operations, this one checks the rows each change gave the model. Kotlin's insert runs choose
/// between two merges by a shift budget; Swift has one merge, so the test that crosses the budget checks the same
/// lists either way.
@MainActor
struct KeyedListConformanceTests {
    let log = ConnectionLog()
    let port: ConnectionPort
    let connection: OahuConnection

    init() {
        port = ConnectionPort(log)
        connection = connect(port)
    }

    private func subscribe(_ rows: [TaskRow]) -> ListModel<TaskRow> {
        port.replayRows(rows)
        return ListModel(connection.openTasks(4))
    }

    private func send(_ operations: ListOp<TaskRow>...) {
        port.sendBatch(4, operations)
    }

    /// A fresh connection on stream 7 with `rows`, for a test that needs one per case.
    private func fresh(_ rows: [TaskRow]) -> (ConnectionPort, ListModel<TaskRow>) {
        let port = ConnectionPort(ConnectionLog())
        let connection = connect(port)
        port.replayRows(rows)
        return (port, ListModel(connection.openTasks(7)))
    }

    @Test func aBadSecondOperationReportsOnceInsideDeliveryAndPublishesNothing() {
        let model = subscribe([TaskRow("a")])
        let original = model.rows
        var delivering = false
        var synchronous = false
        port.onFault = { [unowned port, connection] in
            synchronous = delivering && connection.isClosed && model.rows == original
            // A returning test port must not be able to restart delivery while reporting.
            port.sendBatch(4, [.clear])
        }
        delivering = true
        send(.insert(index: 1, item: TaskRow("b")), .remove(index: 2))
        delivering = false
        send(.remove(index: 0))
        #expect(synchronous)
        #expect(model.rows == original)
        #expect(model.seen.isEmpty)
        let diagnostic = log.faults
        #expect(diagnostic.count == 1)
        #expect(diagnostic.first?.contains("Stream 4") == true)
        #expect(diagnostic.first?.contains("position 1") == true)
        #expect(diagnostic.first?.contains("list size 2") == true)
        #expect(diagnostic.first?.contains("Remove index 2") == true)
    }

    @Test func eachAcceptedBatchArrivesWithItsPublishedSnapshotEvenWhenTheRowsAreEqual() {
        let a = TaskRow("a")
        let b = TaskRow("b")
        let model = subscribe([a])
        #expect(model.current == [a])
        send(.remove(index: 0), .insert(index: 0, item: a))
        send(.insert(index: 1, item: b))
        #expect(model.seen == [[a], [a, b]])
        #expect(log.faults.isEmpty)
    }

    @Test func aCollectorCanTriggerNestedBatchesWithoutReorderingModelUpdates() {
        let (a, b, c, d) = (TaskRow("a"), TaskRow("b"), TaskRow("c"), TaskRow("d"))
        let model = subscribe([a])
        port.onRun = { [unowned port] _, _, _ in
            port.sendBatch(4, [.insert(index: 2, item: c)])
            port.sendBatch(4, [.insert(index: 3, item: d)])
        }
        model.onStore = { [connection] rows in
            if Array(rows) == [a, b] { connection.run(7) { _ in } }
        }
        send(.insert(index: 1, item: b))
        #expect(model.seen == [[a, b], [a, b, c], [a, b, c, d]])
        #expect(model.current == [a, b, c, d])
        #expect(log.faults.isEmpty)
    }

    @Test func replacingTheSubscriptionDuringSnapshotPublicationDetachesItsBatchCallback() {
        let a = TaskRow("a")
        let b = TaskRow("b")
        let model = subscribe([a])
        var replacement: ListModel<TaskRow>?
        model.onStore = { [port, connection] rows in
            guard rows.count == 2 else { return }
            connection.unsubscribe(4)
            port.replayRows([])
            replacement = ListModel(connection.openTasks(4))
        }
        send(.insert(index: 1, item: b))
        send(.insert(index: 0, item: b))
        #expect(model.seen == [[a, b]])
        #expect(replacement?.seen == [[b]])
        #expect(log.faults.isEmpty)
    }

    @Test func publishesOnlyTheFinalSnapshotAndKeepsEarlierSnapshotsImmutable() {
        let model = subscribe(rows("a", "b", "c"))
        let first = model.rows
        send(
            .move(from: 0, to: 2),
            .replace(index: 1, item: TaskRow("c", "Updated")),
            .remove(index: 0),
            .insert(index: 2, item: TaskRow("b", "Reused")))
        let second = [TaskRow("c", "Updated"), TaskRow("a"), TaskRow("b", "Reused")]
        #expect(model.current == second)
        send(.clear, .insert(index: 0, item: TaskRow("a")))
        #expect(Array(first) == rows("a", "b", "c"))
        #expect(model.seen == [second, rows("a")])
        #expect(log.faults.isEmpty)
    }

    @Test func duplicateKeysAreRejectedEvenIfRemovedLaterAndTheirTextIsPrivate() {
        let model = subscribe([])
        send(.insert(index: 0, item: TaskRow("private")), .insert(index: 1, item: TaskRow("private")), .remove(index: 0))
        #expect(model.rows.isEmpty)
        #expect(log.faults.count == 1)
        #expect(log.faults.first?.contains("repeats an existing key") == true)
        #expect(log.faults.first?.contains("private") == false)
    }

    @Test func distinctOrdinalKeysSurviveAcrossBatches() {
        let distinct = ["", "e\u{301}", "\u{E9}", "\u{C9}", "🍍", "\u{FFFD}"].map { TaskRow($0) }
        let model = subscribe(distinct)
        #expect(model.current == distinct)
        send(.move(from: 5, to: 0), .move(from: 2, to: 2))
        #expect(model.current.map(\.key) == ([distinct.last!] + distinct.dropLast()).map(\.key))
        #expect(log.faults.isEmpty)
    }

    @Test func prependsKeepTheirOrderAndAFailingRunReportsItsLogicalSize() {
        let model = subscribe(rows("x", "y"))
        let original = model.rows
        send(.insert(index: 0, item: TaskRow("a")), .insert(index: 1, item: TaskRow("b")), .move(from: 3, to: 2))
        let accepted = model.rows
        #expect(Array(accepted) == rows("a", "b", "y", "x"))
        #expect(Array(original) == rows("x", "y"))

        send(.insert(index: 0, item: TaskRow("c")), .insert(index: 1, item: TaskRow("d")), .insert(index: 2, item: TaskRow("x")))
        #expect(model.rows == accepted)
        #expect(log.faults.count == 1)
        #expect(log.faults.first?.contains("position 2") == true)
        #expect(log.faults.first?.contains("list size 6") == true)
        #expect(log.faults.first?.contains("repeats an existing key") == true)
    }

    @Test func aBatchEndingInAPrependRunPublishesTheStagedRows() {
        let model = subscribe(rows("x", "y"))
        send(.insert(index: 0, item: TaskRow("a")), .insert(index: 1, item: TaskRow("b")))
        #expect(model.current == rows("a", "b", "x", "y"))
        #expect(model.seen.last == rows("a", "b", "x", "y"))
        #expect(log.faults.isEmpty)
    }

    @Test func interleavedInsertsKeepRetainedRowsAndValidateTheNextOperationAgainstTheMergedList() {
        let model = subscribe(rows("a", "b", "c", "d"))
        let original = model.rows
        send(
            .insert(index: 0, item: TaskRow("x")), .insert(index: 2, item: TaskRow("y")),
            .insert(index: 5, item: TaskRow("z")), .insert(index: 7, item: TaskRow("tail")),
            .replace(index: 4, item: TaskRow("c", "updated")))
        let accepted = model.rows
        #expect(Array(accepted) == [
            TaskRow("x"), TaskRow("a"), TaskRow("y"), TaskRow("b"), TaskRow("c", "updated"), TaskRow("z"), TaskRow("d"),
            TaskRow("tail"),
        ])
        #expect(Array(original) == rows("a", "b", "c", "d"))
        send(.insert(index: 1, item: TaskRow("new")), .insert(index: 3, item: TaskRow("other")), .insert(index: 6, item: TaskRow("new")))
        #expect(model.rows == accepted)
        #expect(log.faults.count == 1)
        #expect(log.faults.first?.contains("position 2") == true)
        #expect(log.faults.first?.contains("list size 10") == true)
    }

    @Test func successiveInsertRunsKeepThePrefixAndSuffixAroundTheirGaps() {
        let model = subscribe(rows("a", "b", "c", "d", "e"))
        send(
            .insert(index: 1, item: TaskRow("x")), .insert(index: 2, item: TaskRow("y")),
            .insert(index: 1, item: TaskRow("p")), .insert(index: 4, item: TaskRow("q")))
        #expect(model.current.map(\.key) == ["a", "p", "x", "y", "q", "b", "c", "d", "e"])
        #expect(log.faults.isEmpty)
    }

    @Test func sparsePairsAfterAnInterleavedRunUseTheUpdatedIndices() {
        let original = (0..<128).map { TaskRow("retained\($0)") }
        let model = subscribe(original)
        let interleaved = original.enumerated().flatMap { [TaskRow("new\($0.offset)"), $0.element] }
        var operations = original.indices.map { ListOp.insert(index: 2 * $0, item: TaskRow("new\($0)")) }
        operations += [
            .insert(index: 0, item: TaskRow("first")), .insert(index: interleaved.count, item: TaskRow("nearEnd")),
            .insert(index: 0, item: TaskRow("second")), .insert(index: interleaved.count + 2, item: TaskRow("alsoNearEnd")),
        ]
        port.sendBatch(4, operations)
        let expected = [TaskRow("second"), TaskRow("first")] + interleaved.dropLast()
            + [TaskRow("nearEnd"), TaskRow("alsoNearEnd"), original.last!]
        #expect(model.current == expected)
        #expect(log.faults.isEmpty)
    }

    @Test func adjacentInsertGroupsKeepTheirOrderWhenTheNextRunRestartsAtZero() {
        let model = subscribe(rows("a", "b", "c", "d"))
        send(
            .insert(index: 0, item: TaskRow("x")), .insert(index: 1, item: TaskRow("y")),
            .insert(index: 5, item: TaskRow("m")), .insert(index: 6, item: TaskRow("n")),
            .insert(index: 0, item: TaskRow("p")), .insert(index: 1, item: TaskRow("q")), .insert(index: 9, item: TaskRow("t")),
            .replace(index: 9, item: TaskRow("t", "updated")))
        #expect(model.current == [
            TaskRow("p"), TaskRow("q"), TaskRow("x"), TaskRow("y"), TaskRow("a"), TaskRow("b"), TaskRow("c"),
            TaskRow("m"), TaskRow("n"), TaskRow("t", "updated"), TaskRow("d"),
        ])
        #expect(log.faults.isEmpty)
    }

    @Test func sparseRunsOfMultiRowGroupsMergeTheSameOnEitherSideOfTheShiftBudget() {
        let retained = (0..<96).map { TaskRow("retained\($0)") }
        // Densities from a lone group to a group before most rows.
        for seed in 0..<240 {
            var random = SeededGenerator(state: UInt64(seed))
            let density = 0.01 + Double(seed % 24) / 24.0
            var expected: [TaskRow] = []
            for slot in 0...retained.count {
                if Double.random(in: 0..<1, using: &random) < density {
                    for item in 0..<(1 + Int.random(in: 0..<4, using: &random)) { expected.append(TaskRow("new\(slot)-\(item)")) }
                }
                if slot < retained.count { expected.append(retained[slot]) }
            }
            let operations = expected.enumerated()
                .filter { $0.element.key.hasPrefix("new") }
                .map { ListOp.insert(index: $0.offset, item: $0.element) }
            if operations.isEmpty { continue }

            let (host, model) = fresh(retained)
            host.sendBatch(7, operations)
            #expect(model.current == expected, "seed \(seed)")
            #expect(host.log.faults.isEmpty)
        }
    }

    @Test func anInsertOutsideTheRunStartsANewRun() {
        let model = subscribe(rows("x", "y"))
        send(.insert(index: 0, item: TaskRow("a")), .insert(index: 0, item: TaskRow("b")))
        #expect(model.current == rows("b", "a", "x", "y"))
        #expect(log.faults.isEmpty)
    }

    @Test func aRunRejectsAKeyItStagedEarlier() {
        let model = subscribe(rows("x", "y"))
        let original = model.rows
        send(.insert(index: 0, item: TaskRow("a")), .insert(index: 1, item: TaskRow("a")))
        #expect(model.rows == original)
        #expect(log.faults.count == 1)
        #expect(log.faults.first?.contains("position 1") == true)
        #expect(log.faults.first?.contains("list size 3") == true)
        #expect(log.faults.first?.contains("repeats an existing key") == true)
    }

    @Test func replacingOneRowReadsOnlyTheOldAndNewKeysAtAnyListSize() {
        final class KeyReads {
            var rows: [String] = []
        }
        struct CountingRow: OahuKeyedRow, Equatable {
            let stored: String
            let title: String
            let reads: KeyReads

            var key: String {
                reads.rows.append("\(stored):\(title)")
                return stored
            }

            static func == (lhs: CountingRow, rhs: CountingRow) -> Bool {
                lhs.stored == rhs.stored && lhs.title == rhs.title
            }
        }
        let reads = KeyReads()
        for size in [64, 8192] {
            let initial = (0..<size).map { TaskRow("row\($0)") }
            port.replayRows(initial)
            let model = ListModel(connection.openList(4) { reader throws(OahuFormatError) in
                let row = try TaskRow.read(&reader)
                return CountingRow(stored: row.key, title: row.title, reads: reads)
            })
            let original = model.rows
            reads.rows.removeAll()
            send(.replace(index: 1, item: TaskRow("row1", "updated")))
            #expect(reads.rows.count == 2)
            #expect(Set(reads.rows) == ["row1:updated", "row1:row1"])
            #expect(original.map(\.title) == initial.map(\.title))
            #expect(model.rows[1].title == "updated")
            #expect(model.rows.count == size)
            connection.unsubscribe(4)
        }
        #expect(log.faults.isEmpty)
    }

    @Test func aReplacementCannotChangeIdentity() {
        let model = subscribe([TaskRow("a")])
        let original = model.rows
        send(.replace(index: 0, item: TaskRow("b")))
        #expect(model.rows == original)
        #expect(log.faults.count == 1)
        #expect(log.faults.first?.contains("Replace changes") == true)
    }

    @Test func everyOperationChecksItsIndicesAgainstTheCurrentSize() {
        let invalid: [ListOp<TaskRow>] = [
            .insert(index: 2, item: TaskRow("b")), .remove(index: 1), .move(from: 1, to: 0),
            .move(from: 0, to: 1), .replace(index: 1, item: TaskRow("a")),
        ]
        for operation in invalid {
            let (host, model) = fresh([TaskRow("a")])
            host.sendBatch(7, [operation])
            #expect(model.current == [TaskRow("a")])
            #expect(host.log.faults.count == 1)
            #expect(host.log.faults.first?.contains("list size 1") == true, "\(operation)")
        }
    }

    @Test func wireErrorsTakePrecedenceOverAnImpossibleOperation() {
        let model = subscribe([])
        port.send(4) { writer throws(OahuWriteError) in
            try writer.writeBatch([ListOp<TaskRow>.remove(index: 0)], key: \.key, TaskRow.write)
            writer.writeBool(false)
        }
        #expect(model.rows.isEmpty)
        #expect(log.faults == ["fault Stream 4 received a message that does not decode: leftoverBytes at byte 3."])
    }

    @Test func aWellFormedStringContainingNulIsStillAnInvalidKey() {
        let model = subscribe([])
        port.send(4) { writer throws(OahuWriteError) in
            try writer.writeCount(1)
            writer.writeVarUInt(0)
            try writer.writeCount(0)
            try TaskRow.write(&writer, TaskRow("a\u{0}b"))
        }
        #expect(model.rows.isEmpty)
        #expect(log.faults.count == 1)
        #expect(log.faults.first?.contains("invalid row key") == true)
    }

    #if compiler(>=6.2) && os(macOS)
    /// A replay that breaks a rule stops the opener, so each case runs in a process of its own.
    @Test func replayMustStartWithClearAndAppendEachRowInOrder() async {
        let noClear = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run { openWithReplay([.insert(index: 0, item: TaskRow("a"))]) }
        }
        let clearAgain = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                openWithReplay([.clear, .insert(index: 0, item: TaskRow("a")), .clear])
            }
        }
        let notAtTheEnd = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                openWithReplay([.clear, .insert(index: 0, item: TaskRow("a")), .insert(index: 0, item: TaskRow("b"))])
            }
        }
        func output(_ result: ExitTest.Result?) -> String {
            String(decoding: result?.standardErrorContent ?? [], as: UTF8.self)
        }
        #expect(output(noClear).contains(
            "reported: Stream 4 refused a message: Batch operation at position 0 failed with list size 0. Replay must start with Clear."))
        #expect(output(clearAgain).contains(
            "reported: Stream 4 refused a message: Batch operation at position 2 failed with list size 1. Replay must insert each row at the end."))
        #expect(output(notAtTheEnd).contains(
            "reported: Stream 4 refused a message: Batch operation at position 2 failed with list size 1. Replay must insert each row at the end."))
        for result in [noClear, clearAgain, notAtTheEnd] {
            #expect(output(result).contains("Stream 4 has no current value: the connection had stopped on a fault when it was opened."))
            #expect(!output(result).contains("returned"))
        }
    }
    #endif
}

/// Opens stream 4 with `replay` as its replay, on a connection whose stop returns, and writes each report to
/// standard error. A replay that breaks a rule makes the opener trap.
@MainActor
private func openWithReplay(_ replay: [ListOp<TaskRow>]) {
    let port = ConnectionPort(ConnectionLog())
    port.replay = { [unowned port] stream in port.sendBatch(stream, replay) }
    port.onFault = { [unowned port] in StderrPort.write("reported: \(port.log.faults.last?.dropFirst("fault ".count) ?? "")\n") }
    let connection = OahuConnection(port: port, stop: { _ in })
    _ = connection.openTasks(4)
    StderrPort.write("returned\n")
}
