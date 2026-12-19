import Foundation

/// A value the wire format cannot represent. Frozen, so a codec's `switch` over it needs no `@unknown default`; a new
/// error is a change of the runtime's interface.
@frozen
public enum OahuWriteError: Error, Equatable {
    /// A count was below zero.
    case negativeCount
    /// A count exceeded the largest signed 32-bit integer.
    case countTooLarge
    /// A Swift Int was outside the signed 32-bit range of a contract int.
    case intOverflow
    /// A date was nonfinite or outside UTC years 0001 through 9999 of the proleptic Gregorian calendar. The first valid
    /// instant, 0001-01-01T00:00:00Z, is `Date(timeIntervalSince1970: -62_135_596_800)`, which Foundation's Gregorian
    /// calendar and `Date.description` show as 0001-01-03. So `Date.distantPast` and any date that Foundation shows on
    /// 0001-01-01 or 0001-01-02 UTC are refused.
    case instantOutOfRange
    /// A duration was shorter than `Int64.min` or at least `Int64.max + 1` ticks of 100 nanoseconds.
    case durationOutOfRange
    /// A batch had no operations.
    case emptyBatch
    /// An inserted or replacing row's key held U+0000.
    case invalidRowKey
    /// A record or union value would be at nesting depth 65.
    case tooDeep
    /// The thread had too little stack left to write a record or union value. Not a rule of the format.
    case insufficientStack
    /// A list from `writeListCount(_:)` was left before `nextItem(_:)` reported its end, so the message could
    /// hold fewer items than the list's count; or a list's cursor went on while an inner list was open; or a record
    /// or union value was left on a writer other than the one that entered it.
    case unfinishedList
    /// A collection iterated more or fewer items than its `count`, which had already been written.
    case listCountMismatch
}

// A cursor's `remaining` once `nextItem` has reported the end. Computed, so that a codec's module needs no call to
// read it.
@inlinable
var endedList: Int32 { -1 }

/// Builds one message by appending values in wire order.
///
/// A writer cannot be copied, so a codec cannot save one and restore it: the bytes, the first refusal, the depth and
/// the open lists always belong together. A codec that puts a different writer in place of its own is outside what
/// the checks cover.
@frozen
public struct OahuWriter: ~Copyable {
    @usableFromInline var bytes: [UInt8] = []
    // The checks on a codec's lists and values rest on the first refusal and two counts.
    //
    // `failure` is the first refusal, even one the codec caught. It is the mark of every misuse too: `encode` throws
    // it whatever the codec does after it.
    //
    // `depth` is the record and union values entered and not yet left. Only `nested` changes it: up by one on entry,
    // and back to the value it found however the value ends, so a writer in its own slot is at depth 0 outside every
    // value. A value left at another depth was left on another writer: `.unfinishedList`.
    //
    // `openLists` is the open list levels: each cursor list from `writeListCount` until `nextItem` reports its end,
    // each `writeList` while it runs, and each batch row and nullable value written through a closure while its
    // callback runs.
    //
    // A cursor records `openLists + depth` when it is opened, its scope, and goes on only while that is still the
    // innermost scope: not inside a list item, batch row, nullable value or record begun after it, and not while a
    // list opened after it is open. Otherwise `nextItem` refuses the message, `.unfinishedList`, and ends the
    // cursor's list.
    //
    // Every scope must exit with the open lists it entered with. A callback scope (list item, batch row, nullable
    // value) runs at `level + 1`, one list level deeper than it began; a record or union value (`nested`) runs one
    // depth deeper. Each way out:
    //
    //   way out                            callback scope                record or union value
    //   returns, lists as it found them    back to `level`               back to its depth
    //   returns with a list still open,    refuses `.unfinishedList`     refuses `.unfinishedList`
    //     or after an outer cursor went on
    //   throws, lists as it found them     records the error; back to    records the error; back to its depth
    //                                      `level`
    //   throws with a list still open      records the error; back to    records the error; back to its depth
    //                                      `level`                       and lists
    //   left on another writer             outside the checks            refuses `.unfinishedList`
    //
    // Only the first refusal is kept, so the first cause is the one `encode` throws. A list item or batch row that
    // returns must also have written a byte, or the process stops, but only when no refusal is recorded: then the
    // refusal is thrown. A nullable value or record may write nothing.
    //
    // So no cursor outlives the scope it was opened in, and `openLists + depth` names one open cursor. Until a refusal
    // is recorded, the open scopes and cursor lists form a stack whose height is `openLists + depth`: each opens on
    // top; a cursor goes on or ends only while its scope is `height - 1`, so only from the top; and a scope that exits
    // with the count it entered with has nothing above it, since nothing below it can end while it is above. A
    // cursor's scope is its place in that stack, which no other open cursor shares. A codec that puts another writer
    // in place of its own is outside these checks.
    //
    // The methods a codec calls for each value are `@inlinable`, so they are compiled into the codec's module, and
    // the checks on entering a value and the setting back after a throw stay in the runtime; `nested`'s check on
    // exit, a compare of two counts, is inlined. Both read and change these same counts, and an app is built against
    // the runtime it ships with, so the one model holds across the two.
    @usableFromInline var failure: OahuWriteError?
    @usableFromInline var depth = 0
    @usableFromInline var openLists = 0
    // The stack of the thread the outermost value was entered on.
    private var stack = StackFloor()

    /// Starts an empty message. Only `encode` makes a writer, since only it can return the bytes or the refusal.
    @usableFromInline
    init() {}

    // Only a codec that put another writer in place of this one inside a value can drop it there: a refusal thrown
    // inside a value sets the depth back as it passes each `nested`.
    deinit {
        if depth != 0 { stopOnDroppedInsideValue("writer") }
    }

    /// Writes one whole message with `write` and returns its bytes. Throws the first refusal,
    /// even one that `write` caught, so a partly written value is never returned. Without one, throws
    /// `.unfinishedList` if a list from `writeListCount(_:)` was left before `nextItem(_:)` reported its end.
    @inlinable
    public static func encode(
        _ write: (inout OahuWriter) throws(OahuWriteError) -> Void
    ) throws(OahuWriteError) -> [UInt8] {
        var writer = OahuWriter()
        do throws(OahuWriteError) {
            try write(&writer)
        } catch {
            throw writer.failure ?? error
        }
        if let failure = writer.failure { throw failure }
        guard writer.openLists == 0 else { throw .unfinishedList }
        return writer.bytes
    }

    @inlinable
    mutating func refuse(_ error: OahuWriteError) -> OahuWriteError {
        if failure == nil { failure = error }
        return error
    }

    /// Writes the shortest unsigned LEB128 encoding of the value.
    @inlinable
    public mutating func writeVarUInt(_ value: UInt64) {
        var rest = value
        repeat {
            let group = UInt8(rest & 0x7f)
            rest >>= 7
            bytes.append(rest == 0 ? group : group | 0x80)
        } while rest != 0
    }

    /// Writes a length or item count. An invalid count is refused before any of its bytes.
    @inlinable
    public mutating func writeCount(_ count: Int) throws(OahuWriteError) {
        try checkCount(count)
        writeVarUInt(UInt64(count))
    }

    @inlinable
    mutating func checkCount(_ count: Int) throws(OahuWriteError) {
        guard count >= 0 else { throw refuse(.negativeCount) }
        guard count <= Int32.max else { throw refuse(.countTooLarge) }
    }

    /// Writes the index of an enum's value or a union's case. An index outside `0..<count` is a codec fault and stops the process.
    @inlinable
    public mutating func writeIndex(_ index: Int, count: Int) {
        if index < 0 || index >= count { stopOnIndexOutOfRange() }
        writeVarUInt(UInt64(index))
    }

    /// Writes one byte, zero for false or one for true.
    @inlinable
    public mutating func writeBool(_ value: Bool) {
        bytes.append(value ? 1 : 0)
    }

    /// Writes a signed 32-bit integer using the same encoding as a long of equal value.
    @inlinable
    public mutating func writeInt(_ value: Int32) {
        writeLong(Int64(value))
    }

    /// Writes a Swift Int as a contract int, throwing before writing if it cannot fit in 32 bits.
    @inlinable
    public mutating func writeInt(exactly value: Int) throws(OahuWriteError) {
        guard let number = Int32(exactly: value) else { throw refuse(.intOverflow) }
        writeInt(number)
    }

    /// Writes a signed 64-bit integer using zigzag and the shortest unsigned encoding.
    @inlinable
    public mutating func writeLong(_ value: Int64) {
        let zigzag = (value << 1) ^ (value >> 63)
        writeVarUInt(UInt64(bitPattern: zigzag))
    }

    /// Writes the eight bytes of the double's bit pattern in little-endian order.
    @inlinable
    public mutating func writeDouble(_ value: Double) {
        Swift.withUnsafeBytes(of: value.bitPattern.littleEndian) { bytes.append(contentsOf: $0) }
    }

    /// Writes the UTF-8 byte count and payload. An oversized count is refused before any of its bytes.
    @inlinable
    public mutating func writeString(_ value: String) throws(OahuWriteError) {
        let utf8 = value.utf8
        try writeCount(utf8.count)
        bytes.append(contentsOf: utf8)
    }

    /// Writes the byte count and the bytes, unchanged. An oversized count is refused before any of its bytes.
    @inlinable
    public mutating func writeBytes(_ value: Data) throws(OahuWriteError) {
        try writeCount(value.count)
        value.withUnsafeBytes { bytes.append(contentsOf: $0) }
    }

    /// Writes Unix milliseconds, rounding down between representable wire instants.
    /// A nonfinite date, or one outside UTC years 0001 through 9999 of the proleptic Gregorian calendar, is refused
    /// before any of its bytes. The first valid instant, 0001-01-01T00:00:00Z, is
    /// `Date(timeIntervalSince1970: -62_135_596_800)`, which Foundation's Gregorian calendar and `Date.description`
    /// show as 0001-01-03. So `Date.distantPast` and any date that Foundation shows on 0001-01-01 or 0001-01-02 UTC
    /// are refused.
    public mutating func writeInstant(_ value: Date) throws(OahuWriteError) {
        do throws(OahuWriteError) {
            try writeLong(WireInstant.milliseconds(value))
        } catch {
            throw refuse(error)
        }
    }

    /// Writes a signed duration in 100-nanosecond ticks.
    @inlinable
    public mutating func writeDurationTicks(_ ticks: Int64) {
        writeLong(ticks)
    }

    /// Writes a duration as 100-nanosecond ticks, rounding a part of a tick down, towards negative infinity: one
    /// nanosecond is 0 ticks and minus one nanosecond is -1. A duration whose ticks do not fit an `Int64` is refused
    /// before any of its bytes.
    public mutating func writeDuration(_ value: Duration) throws(OahuWriteError) {
        do throws(OahuWriteError) {
            try writeLong(WireDuration.ticks(value))
        } catch {
            throw refuse(error)
        }
    }

    /// Writes a day as days since 1970-01-01. Every `OahuDay` is in the format's range, so none is refused.
    @inlinable
    public mutating func writeDay(_ day: OahuDay) {
        writeInt(day.daysSince1970)
    }

    /// Writes a time of day as ticks of 100 nanoseconds since midnight. Every `OahuTime` is in the format's range, so
    /// none is refused.
    @inlinable
    public mutating func writeTime(_ time: OahuTime) {
        writeLong(time.ticks)
    }

    /// Writes four straight-alpha sRGB bytes in red, green, blue, alpha order.
    @inlinable
    public mutating func writeColor(_ color: OahuColor) {
        bytes.append(color.red)
        bytes.append(color.green)
        bytes.append(color.blue)
        bytes.append(color.alpha)
    }

    /// Writes one nullable presence byte. When true, follow it with the payload.
    @inlinable
    public mutating func writePresence(_ present: Bool) {
        writeBool(present)
    }

    /// Writes a presence byte, then the value with `write` when one is present.
    /// The value is a list level while `write` runs, as a list item is, so a list's cursor cannot go on inside it.
    @inlinable
    public mutating func writeNullable<Value>(
        _ value: Value?, _ write: (inout OahuWriter, Value) throws(OahuWriteError) -> Void
    ) throws(OahuWriteError) {
        writePresence(value != nil)
        guard let value else { return }
        let level = beginScope()
        // Record an error the codec throws, which may not have come from this writer. Calling `write`
        // directly, not through another closure, keeps a recursive codec's frames few.
        do throws(OahuWriteError) {
            try write(&self, value)
        } catch {
            throw leaveScope(level: level, after: error)
        }
        try checkScope(level: level)
        openLists = level
    }

    @inlinable
    mutating func writeItem<Item>(
        _ item: Item, _ write: (inout OahuWriter, Item) throws(OahuWriteError) -> Void
    ) throws(OahuWriteError) {
        let before = bytes.count
        let level = beginScope()
        do throws(OahuWriteError) {
            try write(&self, item)
        } catch {
            throw leaveScope(level: level, after: error)
        }
        try checkScope(level: level)
        try checkItemWrote(after: before)
        openLists = level
    }

    /// Opens a callback scope, one list level deeper, and returns the level it began at.
    @inlinable
    mutating func beginScope() -> Int {
        let level = openLists
        openLists += 1
        return level
    }

    /// After a callback returns: refuses the message, `.unfinishedList`, if it left the lists other than it found
    /// them. It runs before the check that an item wrote a byte, so that a misuse is thrown, not stopped on.
    @inlinable
    mutating func checkScope(level: Int) throws(OahuWriteError) {
        guard openLists == level + 1 else {
            openLists = level + 1
            throw refuse(.unfinishedList)
        }
    }

    /// After a callback throws: records the error as the refusal, then sets the level back, and returns the refusal
    /// to throw. Out of line, so the callers' frames keep none of it.
    @usableFromInline @inline(never)
    mutating func leaveScope(level: Int, after error: OahuWriteError) -> OahuWriteError {
        let refusal = refuse(error)
        openLists = level
        return refusal
    }

    /// After an item that wrote no bytes, throws the first refusal if its codec caught one, and otherwise stops the
    /// process. It runs after the item's codec returns, so it adds no frame to a recursive codec's stack.
    @inlinable
    func checkItemWrote(after before: Int) throws(OahuWriteError) {
        guard bytes.count > before else {
            if let failure { throw failure }
            stopOnItemWroteNothing()
        }
    }

    /// Writes the count, then each item with `write`. An item that writes no bytes is a codec fault and stops the process.
    /// A collection that iterates more or fewer items than its count is refused with `.listCountMismatch`.
    @inlinable
    public mutating func writeList<Items: Collection>(
        _ items: Items, _ write: (inout OahuWriter, Items.Element) throws(OahuWriteError) -> Void
    ) throws(OahuWriteError) {
        // No cursor: the list cannot be left early. The list is one callback scope while it runs, checked after each
        // item and set back on every way out. The items are counted and checked by calls of their own, which keeps
        // writeList's frame small in an unoptimized build.
        var left = try ItemsLeft(of: items, writtenBy: &self)
        // The item's codec is called here, not through writeItem, to keep a frame out of each level of recursion.
        do throws(OahuWriteError) {
            while let item = try nextListItem(&left) { try write(&self, item) }
        } catch {
            throw leaveScope(level: left.level, after: error)
        }
    }

    // A call of its own, like the cursor's nextItem, so writeList's loop keeps no temporaries of the check.
    @inlinable
    mutating func nextListItem<Items>(_ left: inout ItemsLeft<Items>) throws(OahuWriteError) -> Items.Element? {
        try left.next(after: &self)
    }

    /// The items `writeList` has still to write, counted against the count it wrote.
    @usableFromInline @frozen
    struct ItemsLeft<Items: Collection> {
        @usableFromInline var iterator: Items.Iterator
        @usableFromInline var left: Int
        // Where the item handed out last began, or -1 before the first.
        @usableFromInline var itemStart = -1
        // The writer's open list levels outside the list.
        @usableFromInline let level: Int

        @inlinable
        init(of items: Items, writtenBy writer: inout OahuWriter) throws(OahuWriteError) {
            left = items.count
            try writer.writeCount(left)
            iterator = items.makeIterator()
            level = writer.beginScope()
        }

        /// Checks the item before, then returns the next item, or nil after the last. An item that wrote nothing
        /// is checked as a batch row is, and a collection that disagrees with its count is refused.
        @inlinable
        mutating func next(after writer: inout OahuWriter) throws(OahuWriteError) -> Items.Element? {
            if itemStart >= 0 {
                try writer.checkScope(level: level)
                try writer.checkItemWrote(after: itemStart)
            }
            let item = iterator.next()
            guard (item != nil) == (left > 0) else { throw writer.refuse(.listCountMismatch) }
            guard item != nil else {
                writer.openLists = level
                return nil
            }
            left -= 1
            itemStart = writer.bytes.count
            return item
        }
    }

    /// The items of a list that a codec writes in its own loop, from `writeListCount(_:)`. It cannot be copied, so one
    /// list has one cursor.
    @frozen
    public struct ListCursor<Items: Collection>: ~Copyable {
        @usableFromInline var iterator: Items.Iterator
        // Where the item handed out last began, or -1 before the first.
        @usableFromInline var itemStart = -1
        // The items the count promised and not yet handed out, or below zero once `nextItem` has reported the end.
        @usableFromInline var remaining: Int32
        // The scopes open outside this list when it was opened: the writer's open list levels and its depth. It may
        // go on only while it is the innermost scope, so not inside a list item, batch row, nullable value or record
        // or union value begun after it.
        @usableFromInline let level: Int32

        @inlinable
        init(iterator: Items.Iterator, remaining: Int32, level: Int32) {
            self.iterator = iterator
            self.remaining = remaining
            self.level = level
        }
    }

    /// Writes the count of `items`, refused as `writeList` refuses it, for a codec that writes the items in its own
    /// loop instead of through a closure. Write each item that `nextItem(_:)` returns:
    /// `while let item = writer.nextItem(&list) { try writeItem(&writer, item) }`. The writer's own methods record
    /// what they refuse, so the loop needs no `do`/`catch` for `encode` to refuse the message. Run the loop until
    /// `nextItem(_:)` returns nil: `encode` refuses a message with a list left before then, `.unfinishedList`.
    @inlinable
    public mutating func writeListCount<Items: Collection>(_ items: Items) throws(OahuWriteError) -> ListCursor<Items> {
        let count = items.count
        try writeCount(count)
        let level = Int32(truncatingIfNeeded: openLists + depth)
        openLists += 1
        return ListCursor(iterator: items.makeIterator(), remaining: Int32(count), level: level)
    }

    /// Checks that the item before wrote at least one byte, then returns the next item, or nil after the last.
    /// An item that wrote no bytes is a codec fault and stops the process, unless its codec caught a refusal: then
    /// the list ends there and `encode` throws that refusal. A list goes on only while it is the innermost open
    /// scope: an outer list's cursor used while an inner list was left early, or inside a list item, batch row,
    /// nullable value or record or union value begun after it, ends its list there and refuses the message,
    /// `.unfinishedList`.
    /// A collection that iterates more or fewer items than its count is refused, `.listCountMismatch`, and its
    /// list ends there.
    @inlinable
    public mutating func nextItem<Items>(_ list: inout ListCursor<Items>) -> Items.Element? {
        guard list.remaining >= 0 else { return nil }
        guard Int(list.level) == openLists - 1 + depth else {
            _ = refuse(.unfinishedList)
            list.remaining = endedList
            return nil
        }
        guard list.itemStart < 0 || bytes.count > list.itemStart else {
            if failure == nil { stopOnItemWroteNothing() }
            list.remaining = endedList
            openLists -= 1
            return nil
        }
        let item = list.iterator.next()
        guard let item, list.remaining > 0 else {
            if item != nil || list.remaining != 0 { _ = refuse(.listCountMismatch) }
            list.remaining = endedList
            openLists -= 1
            return nil
        }
        list.remaining -= 1
        list.itemStart = bytes.count
        return item
    }

    /// Writes a keyed list's batch, writing each inserted or replacing row with `writeRow`.
    /// Each operation is checked before any of its bytes: an empty batch, a negative index and a key that
    /// `key` returns with U+0000 are refused. The collection's `count` is the one answer the writer takes, and writes;
    /// its iteration is checked against it, and `isEmpty` is not asked. A `count` of zero is an empty batch, refused
    /// with `.emptyBatch` before any byte, whatever the iteration gives. A collection that iterates more or fewer
    /// operations than a `count` above zero, none included, is refused with `.listCountMismatch`, as `writeList`
    /// refuses one.
    @inlinable
    public mutating func writeBatch<Operations: Collection, Row>(
        _ operations: Operations,
        key: (Row) -> String,
        _ writeRow: (inout OahuWriter, Row) throws(OahuWriteError) -> Void
    ) throws(OahuWriteError) where Operations.Element == ListOp<Row> {
        var left = operations.count
        guard left != 0 else { throw refuse(.emptyBatch) }
        try writeCount(left)
        for operation in operations {
            guard left > 0 else { throw refuse(.listCountMismatch) }
            left -= 1
            switch operation {
            case .insert(let index, let item):
                try writeBatchRow(tag: 0, index: index, item: item, key: key, writeRow)
            case .remove(let index):
                try checkCount(index)
                writeVarUInt(1)
                writeVarUInt(UInt64(index))
            case .move(let from, let to):
                try checkCount(from)
                try checkCount(to)
                writeVarUInt(2)
                writeVarUInt(UInt64(from))
                writeVarUInt(UInt64(to))
            case .replace(let index, let item):
                try writeBatchRow(tag: 3, index: index, item: item, key: key, writeRow)
            case .clear:
                writeVarUInt(4)
            }
        }
        guard left == 0 else { throw refuse(.listCountMismatch) }
    }

    @inlinable
    mutating func writeBatchRow<Row>(
        tag: UInt64, index: Int, item: Row, key: (Row) -> String,
        _ writeRow: (inout OahuWriter, Row) throws(OahuWriteError) -> Void
    ) throws(OahuWriteError) {
        guard key(item).isValidRowKey else { throw refuse(.invalidRowKey) }
        try checkCount(index)
        writeVarUInt(tag)
        writeVarUInt(UInt64(index))
        try writeItem(item, writeRow)
    }

    /// Writes one record or union value with `write`, one nesting level deeper. A record with no fields counts too.
    /// A value at depth 65, or one that starts with less than 64 KiB of the thread's stack left, is refused before
    /// any of its bytes. A value that `write` leaves on a writer other than this one refuses that writer's message,
    /// `.unfinishedList`, and so does a value that returns with a list open that was not open when it began.
    @inlinable
    public mutating func nested(_ write: (inout OahuWriter) throws(OahuWriteError) -> Void) throws(OahuWriteError) {
        let entry = depth
        let lists = openLists
        try enterNested(at: entry)
        do throws(OahuWriteError) {
            try write(&self)
        } catch {
            depth = entry
            openLists = lists
            throw refuse(error)
        }
        try leaveNested(at: entry, lists: lists)
    }

    // Sets the depth and the lists back to where the value began, after checking that the writer in place is the one
    // that entered it and that the value left the lists as it found them: a codec that put another writer in place
    // inside the value, or left a list open in it, refuses the message, `.unfinishedList`.
    @inlinable
    mutating func leaveNested(at entry: Int, lists: Int) throws(OahuWriteError) {
        guard depth == entry + 1, openLists == lists else {
            depth = entry
            openLists = lists
            throw refuse(.unfinishedList)
        }
        depth = entry
    }

    // The checks are a call of their own, which returns before the value is written, to keep `nested` small. It stays
    // in the runtime, with the stack's bounds.
    @usableFromInline @inline(never)
    mutating func enterNested(at entry: Int) throws(OahuWriteError) {
        guard entry < maxNestingDepth else { throw refuse(.tooDeep) }
        guard stack.hasRoom(outermost: entry == 0) else { throw refuse(.insufficientStack) }
        depth = entry + 1
    }
}
