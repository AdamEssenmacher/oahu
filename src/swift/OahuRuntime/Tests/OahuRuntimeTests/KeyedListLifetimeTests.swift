import Foundation
@testable import OahuRuntime
import Testing

/// Runs its action when the last reference to it goes, as an app's row object may.
final class Doomed {
    private let action: @MainActor () -> Void

    init(_ action: @escaping @MainActor () -> Void) { self.action = action }

    deinit {
        let action = action
        MainActor.assumeIsolated { action() }
    }
}

/// A row that owns an object, as a generated row with a class-typed field does.
struct OwningRow: OahuKeyedRow {
    let key: String
    let title: String
    let owned: Doomed?
}

/// Rows whose deinitializers call back into the connection while the keyed list lets go of them.
@MainActor
struct KeyedListLifetimeTests {
    let log = ConnectionLog()
    let port: ConnectionPort
    let connection: OahuConnection

    init() {
        port = ConnectionPort(log)
        connection = connect(port)
    }

    /// Opens stream 4 with a replay of one row titled "doomed", whose object runs `action` once it is let go, and
    /// drops the opener's value, so only the connection keeps the replayed list. The model records each list's keys
    /// and keeps no list.
    private func openDoomed(_ action: @escaping @MainActor () -> Void) -> Recorded {
        port.replayRows([TaskRow("a", "doomed")])
        let recorded = Recorded()
        var armed = true
        connection.openList(4) { reader throws(OahuFormatError) in
            let row = try TaskRow.read(&reader)
            // Only the replay's row runs the action; a reopened list's rows do not.
            let owned = row.title == "doomed" && armed ? Doomed(action) : nil
            if owned != nil { armed = false }
            return OwningRow(key: row.key, title: row.title, owned: owned)
        }.onChange { list in recorded.keys.append(list.map(\.key)) }
        return recorded
    }

    final class Recorded {
        var keys: [[String]] = []
    }

    @Test func aRowWhoseDeinitializerUnsubscribesWhenTheListLetsItGoFindsTheProjectionConsistent() {
        let recorded = openDoomed { [unowned connection, log] in
            log.add("deinit")
            connection.unsubscribe(4)
        }
        // The replace lets go of the replayed list, the last to hold the doomed row.
        port.sendBatch(4, [.replace(index: 0, item: TaskRow("a", "kept"))])
        #expect(log.all.suffix(2) == ["deinit", "unsubscribe 4"])
        // The stream ended during the batch's decode, so the batch is not applied.
        #expect(recorded.keys.isEmpty)
        #expect(log.faults.isEmpty)
        // The list can be opened again.
        port.replayRows(rows("x"))
        #expect(Array(connection.openTasks(4).initial) == rows("x"))
    }

    @Test func aRowWhoseDeinitializerClosesTheScreenFindsTheProjectionConsistent() {
        let recorded = openDoomed { [unowned connection, log] in
            log.add("deinit")
            connection.close()
        }
        port.sendBatch(4, [.replace(index: 0, item: TaskRow("a", "kept"))])
        #expect(log.all.suffix(2) == ["deinit", "unsubscribe 4"])
        #expect(connection.isClosed)
        #expect(recorded.keys.isEmpty)
        #expect(log.faults.isEmpty)
    }

    @Test func aRowWhoseDeinitializerReopensTheListFindsTheProjectionConsistent() {
        var reopened: ListModel<TaskRow>?
        let recorded = openDoomed { [unowned connection, unowned port] in
            connection.unsubscribe(4)
            port.replayRows(rows("x"))
            reopened = ListModel(connection.openTasks(4))
        }
        port.sendBatch(4, [.replace(index: 0, item: TaskRow("a", "kept"))])
        #expect(reopened?.current == rows("x"))
        // Checked against the reopened list's rows.
        port.sendBatch(4, [.insert(index: 1, item: TaskRow("y"))])
        #expect(reopened?.current == rows("x", "y"))
        #expect(recorded.keys.isEmpty)
        #expect(log.faults.isEmpty)
    }

    @Test func aRowWhoseDeinitializerDeliversABatchHasItCheckedAndAppliedAfterTheOneThatLetItGo() {
        port.onRun = { [unowned port] member, _, _ in if member == 5 { port.sendBatch(4, [.insert(index: 1, item: TaskRow("b"))]) } }
        let recorded = openDoomed { [unowned connection] in connection.run(5) { _ in } }
        port.sendBatch(4, [.replace(index: 0, item: TaskRow("a", "kept"))])
        #expect(recorded.keys == [["a"], ["a", "b"]])
        #expect(log.faults.isEmpty)
    }

    @Test func drainingManyQueuedBatchesCompactsTheQueueInBulk() throws {
        @MainActor final class Sampler {
            weak var projection: ListProjection<SampledRow>?
            var storageCounts: Set<Int> = []

            func sample() {
                if let projection { storageCounts.insert(projection.waitingStorageCount) }
            }
        }
        struct SampledRow: OahuKeyedRow {
            let stored: String
            let title: Int
            let sampler: Sampler

            var key: String {
                MainActor.assumeIsolated { sampler.sample() }
                return stored
            }
        }
        let sampler = Sampler()
        let projection = ListProjection<SampledRow>()
        sampler.projection = projection
        // The replay is still being read while 5,000 later batches arrive and are read. Each replaces the one row,
        // so every list stays one row long.
        let replay = projection.arrive()
        let count = 5_000
        let later = (0..<count).map { index in
            let batch = projection.arrive()
            batch.operations = [.replace(index: 0, item: SampledRow(stored: "k", title: index + 1, sampler: sampler))]
            try? projection.check()
            return batch
        }
        #expect(later.allSatisfy { $0.list == nil })
        #expect(projection.waitingStorageCount == count + 1)
        replay.operations = [.clear, .insert(index: 0, item: SampledRow(stored: "k", title: 0, sampler: sampler))]
        try projection.check()
        #expect(later.last?.list?.count == 1)
        #expect(later.last?.list?.first?.title == count)
        #expect(projection.waitingStorageCount == 0)
        // Removing each checked batch from the front would leave a new length for every batch, and move
        // count²/2 references; compacting in bulk changes the length a few times only.
        #expect(sampler.storageCounts.count <= 8)
    }
}
