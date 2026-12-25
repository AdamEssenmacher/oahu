/// A keyed list's rows at one moment, in order: an immutable value that a SwiftUI `ForEach` can take directly, each
/// row identified by its ``OahuKey``.
///
/// A new batch gives a new list. A list never changes once made, so a view can keep one as long as it likes, and
/// copying one copies a reference. The list keeps the set of its keys, so ``contains(key:)`` takes constant time.
public struct OahuKeyedList<Row: OahuKeyedRow>: RandomAccessCollection {
    public typealias Index = Int
    public typealias Indices = Range<Int>

    let rows: [Row]
    // Exactly the keys of rows. A batch's check reads and carries it forward instead of building it again.
    let keys: Set<OahuKey>

    init(rows: [Row], keys: Set<OahuKey>) {
        self.rows = rows
        self.keys = keys
    }

    public var startIndex: Int { 0 }
    public var endIndex: Int { rows.count }
    public var indices: Range<Int> { 0..<rows.count }
    public var count: Int { rows.count }
    public var isEmpty: Bool { rows.isEmpty }

    /// The position after `i`, unchecked, as an array's is: a read checks the position it is given, not the step to it.
    /// Swift takes this step from a closed range's upper bound, so `list[0...9]` reaches the check of the range below.
    /// The one position it stops for, with a message, is `Int.max`, which has no next.
    public func index(after i: Int) -> Int {
        guard i < .max else {
            endProcess("Row index \(i) is out of range for a keyed list of size \(rows.count).")
        }
        return i + 1
    }

    /// The position before `i`, unchecked, as `index(after:)` is. The one position it stops for, with a
    /// message, is `Int.min`, which has no previous.
    public func index(before i: Int) -> Int {
        guard i > .min else {
            endProcess("Row index \(i) is out of range for a keyed list of size \(rows.count).")
        }
        return i - 1
    }

    /// The row at `position`, counted from 0. A position outside `indices` is a programming error and ends the process
    /// with a message.
    public subscript(position: Int) -> Row {
        let size = rows.count
        guard (0..<size).contains(position) else {
            endProcess("Row index \(position) is out of range for a keyed list of size \(size).")
        }
        return rows[position]
    }

    /// The rows at `bounds`, as a slice that keeps the list's positions. The empty range at the end is a valid one. A
    /// range that reaches outside the list is a programming error and ends the process with a message.
    ///
    /// A closed range arrives as a half-open one, so the message for `list[0...9]` names `0..<10`. Swift's own trap
    /// stops a range it cannot form, as `list[4...]` of three rows, and an index outside the slice this returns.
    public subscript(bounds: Range<Int>) -> Slice<OahuKeyedList> {
        let size = rows.count
        guard (0...size).contains(bounds.lowerBound), (0...size).contains(bounds.upperBound) else {
            endProcess("Row range \(bounds) is out of range for a keyed list of size \(size).")
        }
        return Slice(base: self, bounds: bounds)
    }

    /// Whether a row has `key`. Constant time.
    public func contains(key: OahuKey) -> Bool {
        keys.contains(key)
    }

    /// The position of the row with `key`, or nil if no row has it. Linear in the rows before it.
    public func index(forKey key: OahuKey) -> Int? {
        guard keys.contains(key) else { return nil }
        return rows.firstIndex { OahuKey($0.key) == key }
    }

    /// The row with `key`, or nil if no row has it. Linear in the rows before it.
    public subscript(key key: OahuKey) -> Row? {
        index(forKey: key).map { rows[$0] }
    }
}

extension OahuKeyedList: Sendable where Row: Sendable {}

extension OahuKeyedList: Equatable where Row: Equatable {
    /// Two lists are equal when their rows are, in order, and so are their keys, byte for byte: a row type's `==`
    /// may compare its key as a `String`, which would equate two keys that are two identities.
    public static func == (lhs: OahuKeyedList, rhs: OahuKeyedList) -> Bool {
        lhs.rows == rhs.rows && lhs.rows.lazy.map(\.id).elementsEqual(rhs.rows.lazy.map(\.id))
    }
}

extension OahuConnection {
    /// Opens a keyed list and returns its rows, which the port replays within this call as one batch: a clear, then
    /// an insert of each row at the end.
    ///
    /// `readRow` decodes one row. The replay is ``OahuOpened/initial``, taken when it is decoded, as for
    /// ``openState(_:read:)``, and never reaches the function that ``OahuOpened/onChange(_:)`` registers. Each later
    /// batch gives that function one new list, the rows after the whole batch, in arrival order.
    ///
    /// A batch is checked when it is decoded, inside the delivery that carried it, against the rows the list will
    /// have once every batch received before it is applied. A batch with an operation that is not valid where it
    /// applies is a fault: the report names the stream, the operation's position in the batch, the list's size after
    /// the operations before it and the rule it broke, never a key or a row. None of the batch is applied, and the
    /// screen keeps the rows it had. A replay that is not a clear followed by an insert of each row at the end is a
    /// fault too, and so is everything that is a fault for a state.
    public func openList<Row: OahuKeyedRow>(
        _ stream: Int32, readRow: @escaping (inout OahuReader) throws(OahuFormatError) -> Row
    ) -> OahuOpened<OahuKeyedList<Row>> {
        let projection = ListProjection<Row>()
        return openCurrent(stream, finish: { projection.end() }) { reader throws(StreamDecodeFailure) in
            // Its place among the list's batches is taken before its rows are read, which may deliver another.
            let batch = projection.arrive()
            batch.operations = try StreamDecodeFailure.reading { () throws(OahuFormatError) in
                let operations = try reader.readBatch(readRow)
                // A malformed message is reported as one before any of its operations is checked.
                try reader.ensureEnd()
                return operations
            }
            do throws(BatchRejection) {
                try projection.check()
            } catch {
                throw .refused(error.message)
            }
            // Checked by now, or by the decode of an earlier batch still reading further down the stack, which
            // finishes before this batch can be applied. Unchecked only if the stream ended while a batch was read:
            // then nothing of the stream is applied again, and a replay's empty list goes to `open`, which reports
            // the stream that ended or the screen that closed during its replay.
            return { batch.list ?? OahuKeyedList(rows: [], keys: []) }
        }
    }
}

/// A keyed list's batches in arrival order, and the rows the list will have once every batch checked so far is
/// applied.
///
/// A batch is checked against the rows the batches that arrived before it leave. A batch that arrives while an
/// earlier one is still being read, as when a row's codec runs a member and the port delivers within that call, is
/// read at once but checked only once every earlier batch has been read and checked: by the decode of the earliest,
/// when its read finishes, still inside that delivery. A rule it breaks is reported there, and none of it or of the
/// batches after it is applied.
///
/// App-owned values (rows, through a list or a batch's operations) are let go only once the projection is
/// consistent, so a row's deinitializer that calls back in, to end the stream, close the screen, reopen the list or
/// run a member that delivers another batch, finds it in a state it can work with.
@MainActor
final class ListProjection<Row: OahuKeyedRow> {
    /// One batch: its operations once read, and its rows once checked.
    final class Batch {
        var operations: [ListOp<Row>]?
        var list: OahuKeyedList<Row>?
    }

    // The rows after every batch checked so far, which the next batch is checked against. Nil until the replay is
    // checked. Held until a newer batch is checked or the stream ends; every earlier list is the model's alone.
    private var list: OahuKeyedList<Row>?
    // Batches that have arrived, in arrival order, from `head` on not checked yet. Checked ones are nil, and dropped
    // in bulk, so draining many batches moves each slot a bounded number of times.
    private var waiting: [Batch?] = []
    private var head = 0
    private var checking = false
    private var ended = false

    /// The length of the queue's storage, checked slots included, for tests of its compaction.
    var waitingStorageCount: Int { waiting.count }

    func arrive() -> Batch {
        let batch = Batch()
        waiting.append(batch)
        return batch
    }

    /// Checks, in arrival order, each waiting batch that has been read, up to the first still being read.
    func check() throws(BatchRejection) {
        // A batch that a deinitializer or a row's key getter delivers meanwhile is left to this loop.
        guard !checking, !ended else { return }
        checking = true
        defer { checking = false }
        while !ended, head < waiting.count, let batch = waiting[head], let operations = batch.operations {
            // Refused, the batch stays where it is and the connection stops; nothing was let go.
            let next = try applyBatch(operations, to: list)
            // A row's key getter may have ended the stream, which let go of every batch.
            guard !ended else { return }
            // The displaced list and the operations are let go only after the queue is consistent again: either
            // may hold the last reference to a row whose deinitializer calls back in.
            let displaced = list
            list = next
            batch.list = next
            batch.operations = nil
            waiting[head] = nil
            head += 1
            if head == waiting.count {
                waiting.removeAll(keepingCapacity: true)
                head = 0
            } else if head >= minCompaction, head * 2 >= waiting.count {
                // Checked slots hold nothing, so dropping them runs no deinitializer.
                waiting.removeFirst(head)
                head = 0
            }
            withExtendedLifetime((displaced, operations)) {}
        }
    }

    /// Lets go of every list and batch, once the projection is ended and empty, so a deinitializer that calls back
    /// in finds it so.
    func end() {
        let dropped = (list, waiting)
        ended = true
        list = nil
        waiting = []
        head = 0
        withExtendedLifetime(dropped) {}
    }
}

private let minCompaction = 1_024

/// A batch operation that broke a rule. The message gives positions, counts and the rule, never a key or a row.
struct BatchRejection: Error {
    let position: Int
    let size: Int
    let reason: String

    var message: String { "Batch operation at position \(position) failed with list size \(size). \(reason)" }
}

/// One operation as the batch rules see it: its indexes, and what is known about its row's key.
enum BatchStep: Equatable {
    /// `keyIsValid`: the key holds no U+0000. `keyIsNew`: no row of the list, staged rows included, has the key.
    case insert(index: Int, keyIsValid: Bool, keyIsNew: Bool)
    case remove(index: Int)
    case move(from: Int, to: Int)
    /// `keepsKey`: the index is in range and the row there has the item's key, byte for byte.
    case replace(index: Int, keepsKey: Bool)
    case clear
}

/// The rule `step` breaks, or nil if it is valid. `size` is the list's size after the operations before it, and
/// `position` its place in the batch. A replay is the first batch of a stream.
///
/// These are the Kotlin runtime's rules and reasons, in its order (`applyBatch` in OahuKeyedList.kt), so that both
/// runtimes refuse the same batches with the same report.
func brokenBatchRule(_ step: BatchStep, position: Int, size: Int, isReplay: Bool) -> String? {
    if isReplay {
        if position == 0 {
            guard step == .clear else { return "Replay must start with Clear." }
        } else {
            guard case .insert(let index, _, _) = step, index == size else {
                return "Replay must insert each row at the end."
            }
        }
    }
    switch step {
    case .insert(let index, let keyIsValid, let keyIsNew):
        if !(0...size).contains(index) { return "Insert index \(index) is out of range." }
        if !keyIsValid { return "Insert has an invalid row key." }
        if !keyIsNew { return "Insert repeats an existing key." }
    case .remove(let index):
        if !(0..<size).contains(index) { return "Remove index \(index) is out of range." }
    case .move(let from, let to):
        if !(0..<size).contains(from) { return "Move source \(from) is out of range." }
        if !(0..<size).contains(to) { return "Move destination \(to) is out of range." }
    case .replace(let index, let keepsKey):
        if !(0..<size).contains(index) { return "Replace index \(index) is out of range." }
        if !keepsKey { return "Replace changes the row key." }
    case .clear:
        break
    }
    return nil
}

/// Checks `operations` in order against `previous`, the rows before the batch, or nil for a replay, and returns the
/// rows after the whole batch. Each operation is checked against the rows as the operations before it leave them.
/// `previous` itself never changes, so a rejected batch leaves nothing of itself anywhere.
///
/// The cost is linear in the rows the batch touches, not in the rows times the operations, for the batches a view
/// model sends most: an insert or a remove at the end, a replace and a clear are constant time each; a run of inserts
/// at increasing indexes, and a run of removes at decreasing indexes, as the C# reconciler sends, are merged into the
/// list in one pass from the first index they touch; a move shifts only the rows between its two indexes. On top of
/// that, a batch that changes the rows copies them once, and one that adds or removes a key copies the key set once.
func applyBatch<Row: OahuKeyedRow>(
    _ operations: [ListOp<Row>], to previous: OahuKeyedList<Row>?
) throws(BatchRejection) -> OahuKeyedList<Row> {
    var batch = WorkingList(previous)
    for (position, operation) in operations.enumerated() {
        try batch.apply(operation, at: position, isReplay: previous == nil)
    }
    return batch.finish()
}

/// The rows during one batch's check. Copy-on-write shares `rows` and `keys` with the previous list until the first
/// operation that changes them.
private struct WorkingList<Row: OahuKeyedRow> {
    private var rows: [Row]
    private var keys: Set<OahuKey>
    // Inserts not yet in rows, at strictly increasing indexes. Each index is the row's place in the finished list:
    // an insert at a greater index leaves the rows before it where they are.
    private var inserts: [(index: Int, row: Row)] = []
    // Removes not yet made, at strictly decreasing indexes of rows. A remove at a smaller index leaves the rows
    // after it where they are, so each index is also the row's place in rows.
    private var removes: [Int] = []

    init(_ previous: OahuKeyedList<Row>?) {
        rows = previous?.rows ?? []
        keys = previous?.keys ?? []
    }

    // The list's size after the operations so far.
    private var size: Int { rows.count + inserts.count - removes.count }

    mutating func apply(_ operation: ListOp<Row>, at position: Int, isReplay: Bool) throws(BatchRejection) {
        let size = size
        // An operation that does not continue a staged run sees the rows with the run merged in. A clear drops it.
        switch operation {
        case .insert(let index, _) where inserts.last.map({ index > $0.index }) ?? false:
            break
        case .remove(let index) where removes.last.map({ index < $0 }) ?? false:
            break
        case .clear:
            inserts.removeAll()
            removes.removeAll()
        default:
            mergeStaged()
        }
        func check(_ step: BatchStep) throws(BatchRejection) {
            if let reason = brokenBatchRule(step, position: position, size: size, isReplay: isReplay) {
                throw BatchRejection(position: position, size: size, reason: reason)
            }
        }

        switch operation {
        case .insert(let index, let row):
            let key = OahuKey(row.key)
            // Inserting before the check costs one lookup, not two; a refusal discards the set with the batch.
            try check(.insert(index: index, keyIsValid: key.string.isValidRowKey, keyIsNew: keys.insert(key).inserted))
            if inserts.isEmpty && index == size {
                rows.append(row)
            } else {
                inserts.append((index, row))
            }
        case .remove(let index):
            try check(.remove(index: index))
            keys.remove(OahuKey(rows[index].key))
            removes.append(index)
        case .move(let from, let to):
            try check(.move(from: from, to: to))
            let row = rows[from]
            if from < to {
                for place in from..<to { rows[place] = rows[place + 1] }
            } else {
                for place in stride(from: from, to: to, by: -1) { rows[place] = rows[place - 1] }
            }
            rows[to] = row
        case .replace(let index, let row):
            let keepsKey = rows.indices.contains(index) && OahuKey(rows[index].key) == OahuKey(row.key)
            try check(.replace(index: index, keepsKey: keepsKey))
            rows[index] = row
        case .clear:
            try check(.clear)
            rows = []
            keys = []
        }
    }

    mutating func finish() -> OahuKeyedList<Row> {
        mergeStaged()
        return OahuKeyedList(rows: rows, keys: keys)
    }

    private mutating func mergeStaged() {
        if !inserts.isEmpty { mergeInserts() }
        if !removes.isEmpty { mergeRemoves() }
    }

    // One pass over the rows from the first insert's index.
    private mutating func mergeInserts() {
        defer { inserts.removeAll(keepingCapacity: true) }
        guard inserts.count > 1 else { return rows.insert(inserts[0].row, at: inserts[0].index) }
        let start = inserts[0].index
        let moved = Array(rows[start...])
        rows.removeSubrange(start...)
        rows.reserveCapacity(rows.count + moved.count + inserts.count)
        var next = 0
        for (index, row) in inserts {
            let take = index - rows.count
            rows.append(contentsOf: moved[next..<next + take])
            next += take
            rows.append(row)
        }
        rows.append(contentsOf: moved[next...])
    }

    // One pass over the rows from the last remove's index, the smallest.
    private mutating func mergeRemoves() {
        defer { removes.removeAll(keepingCapacity: true) }
        guard removes.count > 1 else { return _ = rows.remove(at: removes[0]) }
        let start = removes[removes.count - 1]
        let moved = Array(rows[start...])
        rows.removeSubrange(start...)
        // Ascending, each removed row is skipped and the rows up to the next removed one kept.
        var ends = removes.dropLast().reversed().makeIterator()
        for index in removes.reversed() {
            let end = ends.next() ?? start + moved.count
            rows.append(contentsOf: moved[(index + 1 - start)..<(end - start)])
        }
    }
}
