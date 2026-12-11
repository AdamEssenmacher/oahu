import Foundation

/// A value the wire format cannot represent.
public enum OahuWriteError: Error, Equatable {
    /// A count was below zero.
    case negativeCount
    /// A count exceeded the largest signed 32-bit integer.
    case countTooLarge
    /// A Swift Int was outside the signed 32-bit range of a contract int.
    case intOverflow
    /// A date was nonfinite or outside UTC years 0001 through 9999.
    case instantOutOfRange
    /// A batch had no operations.
    case emptyBatch
    /// An inserted or replacing row's key held U+0000.
    case invalidRowKey
    /// A record or union value would be at nesting depth 65.
    case tooDeep
    /// The thread had too little stack left to write a record or union value. Not a rule of the format.
    case insufficientStack
    /// A list from `writeListCount(_:)` was left before `nextItem(_:)` reported its end, so the message could
    /// hold fewer items than the list's count.
    case unfinishedList
    /// A collection iterated more or fewer items than its `count`, which had already been written.
    case listCountMismatch
    /// The codec put a writer from another `encode` call in place of its own, so its bytes are not this message's.
    case foreignWriter
}

/// What the checks of one `encode` call rely on, apart from the bytes. A codec can save a copy of its writer and
/// restore it, which brings back the copy's bytes. Every copy shares this object, so a restore keeps a caught
/// refusal and cannot change the depth or the open lists, and `encode` can tell its own writer from another call's
/// by identity.
private final class EncodeCall {
    /// The first refusal, even one the codec caught.
    var firstRefusal: OahuWriteError?
    /// The number of record and union values entered and not yet left. Only `nested` changes it, by one each way
    /// on the same object, so it is never below zero.
    var depth = 0
    /// The lists from `writeListCount` whose end `nextItem` has not yet reported. Only those two change it, through
    /// a cursor of this call, so it is never below zero.
    var openLists = 0
    /// The stack of the thread the outermost value was entered on.
    var stack = StackFloor()
}

// A cursor's `remaining` once `nextItem` has reported the end.
private let endedList: Int32 = -1

/// Builds one message by appending values in wire order.
public struct OahuWriter {
    private var bytes: [UInt8] = []
    private let call = EncodeCall()
    // The lists that these bytes are inside: opened by writeListCount and not yet ended. A copy that a codec restores
    // brings it back with its bytes, so it says whether the bytes returned end inside a list. It goes below zero
    // when a list's count was taken back by a restore and its loop then ended.
    private var listsInBytes = 0

    private var failure: OahuWriteError? { call.firstRefusal }

    /// Starts an empty message. Only `encode` makes a writer, since only it can return the bytes or the refusal.
    init() {}

    /// Writes one whole message with `write` and returns its bytes. Throws the first refusal,
    /// even one that `write` caught, so a partly written value is never returned. Without one, throws
    /// `.foreignWriter` if `write` left a writer of another call in place of its own, and then `.unfinishedList`
    /// if a list from `writeListCount(_:)` was left before `nextItem(_:)` reported its end, or if the bytes returned
    /// end inside a list, or hold the items of a list without its count, because the codec restored a copy.
    public static func encode(
        _ write: (inout OahuWriter) throws(OahuWriteError) -> Void
    ) throws(OahuWriteError) -> [UInt8] {
        var writer = OahuWriter()
        // Keep this call's own object, which a codec cannot replace, to read the refusal from and to recognise
        // the writer it gets back.
        let call = writer.call
        do throws(OahuWriteError) {
            try write(&writer)
        } catch {
            throw call.firstRefusal ?? error
        }
        if let failure = call.firstRefusal { throw failure }
        // A writer swapped in from another call holds that call's bytes and refusal, not this message's.
        guard writer.call === call else { throw .foreignWriter }
        // The call's count holds every list opened, whatever was restored since; the writer's own holds the lists
        // its bytes are in. Both must be closed.
        guard call.openLists == 0, writer.listsInBytes == 0 else { throw .unfinishedList }
        return writer.bytes
    }

    private func refuse(_ error: OahuWriteError) -> OahuWriteError {
        if call.firstRefusal == nil { call.firstRefusal = error }
        return error
    }

    /// Writes the shortest unsigned LEB128 encoding of the value.
    public mutating func writeVarUInt(_ value: UInt64) {
        var rest = value
        repeat {
            let group = UInt8(rest & 0x7f)
            rest >>= 7
            bytes.append(rest == 0 ? group : group | 0x80)
        } while rest != 0
    }

    /// Writes a length or item count. An invalid count is refused before any of its bytes.
    public mutating func writeCount(_ count: Int) throws(OahuWriteError) {
        try checkCount(count)
        writeVarUInt(UInt64(count))
    }

    private mutating func checkCount(_ count: Int) throws(OahuWriteError) {
        guard count >= 0 else { throw refuse(.negativeCount) }
        guard count <= Int32.max else { throw refuse(.countTooLarge) }
    }

    /// Writes the index of an enum's value or a union's case. An index outside `0..<count` is a codec fault and stops the process.
    public mutating func writeIndex(_ index: Int, count: Int) {
        precondition((0..<count).contains(index), "An index must be below the number of values or cases.")
        writeVarUInt(UInt64(index))
    }

    /// Writes one byte, zero for false or one for true.
    public mutating func writeBool(_ value: Bool) {
        bytes.append(value ? 1 : 0)
    }

    /// Writes a signed 32-bit integer using the same encoding as a long of equal value.
    public mutating func writeInt(_ value: Int32) {
        writeLong(Int64(value))
    }

    /// Writes a Swift Int as a contract int, throwing before writing if it cannot fit in 32 bits.
    public mutating func writeInt(exactly value: Int) throws(OahuWriteError) {
        guard let number = Int32(exactly: value) else { throw refuse(.intOverflow) }
        writeInt(number)
    }

    /// Writes a signed 64-bit integer using zigzag and the shortest unsigned encoding.
    public mutating func writeLong(_ value: Int64) {
        let zigzag = (value << 1) ^ (value >> 63)
        writeVarUInt(UInt64(bitPattern: zigzag))
    }

    /// Writes the eight bytes of the double's bit pattern in little-endian order.
    public mutating func writeDouble(_ value: Double) {
        Swift.withUnsafeBytes(of: value.bitPattern.littleEndian) { bytes.append(contentsOf: $0) }
    }

    /// Writes the UTF-8 byte count and payload. An oversized count is refused before any of its bytes.
    public mutating func writeString(_ value: String) throws(OahuWriteError) {
        let utf8 = value.utf8
        try writeCount(utf8.count)
        bytes.append(contentsOf: utf8)
    }

    /// Writes Unix milliseconds, rounding down between representable wire instants.
    /// A nonfinite or out-of-range date is refused before any of its bytes.
    public mutating func writeInstant(_ value: Date) throws(OahuWriteError) {
        do throws(OahuWriteError) {
            try writeLong(WireInstant.milliseconds(value))
        } catch {
            throw refuse(error)
        }
    }

    /// Writes a signed duration in 100-nanosecond ticks.
    public mutating func writeDurationTicks(_ ticks: Int64) {
        writeLong(ticks)
    }

    /// Writes four straight-alpha sRGB bytes in red, green, blue, alpha order.
    public mutating func writeColor(_ color: OahuColor) {
        bytes.append(color.red)
        bytes.append(color.green)
        bytes.append(color.blue)
        bytes.append(color.alpha)
    }

    /// Writes one nullable presence byte. When true, follow it with the payload.
    public mutating func writePresence(_ present: Bool) {
        writeBool(present)
    }

    /// Writes a presence byte, then the value with `write` when one is present.
    public mutating func writeNullable<Value>(
        _ value: Value?, _ write: (inout OahuWriter, Value) throws(OahuWriteError) -> Void
    ) throws(OahuWriteError) {
        writePresence(value != nil)
        guard let value else { return }
        // Record an error the codec throws, which may not have come from this writer. Calling `write`
        // directly, not through another closure, keeps a recursive codec's frames few.
        do throws(OahuWriteError) {
            try write(&self, value)
        } catch {
            throw refuse(error)
        }
    }

    private mutating func writeItem<Item>(
        _ item: Item, _ write: (inout OahuWriter, Item) throws(OahuWriteError) -> Void
    ) throws(OahuWriteError) {
        let before = bytes.count
        do throws(OahuWriteError) {
            try write(&self, item)
        } catch {
            throw refuse(error)
        }
        try checkItemWrote(after: before)
    }

    /// After an item that wrote no bytes, throws the first refusal if its codec caught one, and otherwise stops the
    /// process. It runs after the item's codec returns, so it adds no frame to a recursive codec's stack.
    private func checkItemWrote(after before: Int) throws(OahuWriteError) {
        guard bytes.count > before else {
            if let failure { throw failure }
            preconditionFailure("A list item must occupy at least one byte.")
        }
    }

    /// Writes the count, then each item with `write`. An item that writes no bytes is a codec fault and stops the process.
    /// A collection that iterates more or fewer items than its count is refused with `.listCountMismatch`.
    public mutating func writeList<Items: Collection>(
        _ items: Items, _ write: (inout OahuWriter, Items.Element) throws(OahuWriteError) -> Void
    ) throws(OahuWriteError) {
        // No cursor: the list cannot be left early, and a closure that throws leaves no list open. The items are
        // counted and checked by calls of their own, which keeps writeList's frame small in an unoptimized build.
        var left = try ItemsLeft(of: items, writtenBy: &self)
        // The item's codec is called here, not through writeItem, to keep a frame out of each level of recursion.
        while let item = try nextListItem(&left) {
            do throws(OahuWriteError) {
                try write(&self, item)
            } catch {
                throw refuse(error)
            }
        }
    }

    // A call of its own, like the cursor's nextItem, so writeList's loop keeps no temporaries of the check.
    private mutating func nextListItem<Items>(_ left: inout ItemsLeft<Items>) throws(OahuWriteError) -> Items.Element? {
        try left.next(after: self)
    }

    /// The items `writeList` has still to write, counted against the count it wrote.
    private struct ItemsLeft<Items: Collection> {
        private var iterator: Items.Iterator
        private var left: Int
        private let call: EncodeCall
        // Where the item handed out last began, or -1 before the first.
        private var itemStart = -1

        init(of items: Items, writtenBy writer: inout OahuWriter) throws(OahuWriteError) {
            left = items.count
            try writer.writeCount(left)
            iterator = items.makeIterator()
            call = writer.call
        }

        /// Checks the item before, then returns the next item, or nil after the last. A closure that left another
        /// call's writer in place of this one refuses the list's own message with `.foreignWriter`, an item that
        /// wrote nothing is checked as a batch row is, and a collection that disagrees with its count is refused.
        mutating func next(after writer: borrowing OahuWriter) throws(OahuWriteError) -> Items.Element? {
            guard writer.call === call else {
                if call.firstRefusal == nil { call.firstRefusal = .foreignWriter }
                throw call.firstRefusal!
            }
            if itemStart >= 0 { try writer.checkItemWrote(after: itemStart) }
            let item = iterator.next()
            guard (item != nil) == (left > 0) else { throw writer.refuse(.listCountMismatch) }
            left -= 1
            itemStart = writer.bytes.count
            return item
        }
    }

    /// The items of a list that a codec writes in its own loop, from `writeListCount(_:)`. It cannot be copied, so one
    /// list has one cursor, and it belongs to the `encode` call whose writer made it.
    public struct ListCursor<Items: Collection>: ~Copyable {
        fileprivate var iterator: Items.Iterator
        // Where the item handed out last began, or -1 before the first.
        fileprivate var itemStart = -1
        // The items the count promised and not yet handed out, or below zero once `nextItem` has reported the end.
        fileprivate var remaining: Int32
        // The call whose writer made the cursor. The cursor holds it, so no other call can have it while the cursor
        // exists.
        fileprivate let owner: EncodeCall
    }

    /// Writes the count of `items`, refused as `writeList` refuses it, for a codec that writes the items in its own
    /// loop instead of through a closure. Write each item that `nextItem(_:)` returns:
    /// `while let item = writer.nextItem(&list) { try writeItem(&writer, item) }`. The writer's own methods record
    /// what they refuse, so the loop needs no `do`/`catch` for `encode` to refuse the message. Run the loop until
    /// `nextItem(_:)` returns nil: `encode` refuses a message with a list left before then, `.unfinishedList`.
    public mutating func writeListCount<Items: Collection>(_ items: Items) throws(OahuWriteError) -> ListCursor<Items> {
        let count = items.count
        try writeCount(count)
        let call = call
        call.openLists += 1
        listsInBytes += 1
        return ListCursor(iterator: items.makeIterator(), remaining: Int32(count), owner: call)
    }

    /// Checks that the item before wrote at least one byte, then returns the next item, or nil after the last.
    /// An item that wrote no bytes is a codec fault and stops the process, unless its codec caught a refusal: then
    /// the list ends there and `encode` throws that refusal. A copy of the writer restored inside the loop is the
    /// same writer: if it holds no more bytes than when the item began, the item wrote none. A cursor used with
    /// a writer of another `encode` call, as when a codec put that writer in place of its own, refuses the
    /// cursor's own message with `.foreignWriter` and ends its list there.
    /// A collection that iterates more or fewer items than its count is refused, `.listCountMismatch`, and its
    /// list ends there.
    public mutating func nextItem<Items>(_ list: inout ListCursor<Items>) -> Items.Element? {
        let call = call
        guard list.remaining >= 0 else { return nil }
        guard list.owner === call else {
            // Refuse the cursor's own message, which already holds the list's count.
            if list.owner.firstRefusal == nil { list.owner.firstRefusal = .foreignWriter }
            list.remaining = endedList
            return nil
        }
        guard list.itemStart < 0 || bytes.count > list.itemStart else {
            guard failure != nil else { preconditionFailure("A list item must occupy at least one byte.") }
            list.remaining = endedList
            call.openLists -= 1
            listsInBytes -= 1
            return nil
        }
        let item = list.iterator.next()
        guard let item, list.remaining > 0 else {
            if item != nil || list.remaining != 0 { _ = refuse(.listCountMismatch) }
            list.remaining = endedList
            call.openLists -= 1
            listsInBytes -= 1
            return nil
        }
        list.remaining -= 1
        list.itemStart = bytes.count
        return item
    }

    /// Writes a keyed list's batch, writing each inserted or replacing row with `writeRow`.
    /// Each operation is checked before any of its bytes: an empty batch, a negative index and a key that
    /// `key` returns with U+0000 are refused.
    public mutating func writeBatch<Operations: Collection, Row>(
        _ operations: Operations,
        key: (Row) -> String,
        _ writeRow: (inout OahuWriter, Row) throws(OahuWriteError) -> Void
    ) throws(OahuWriteError) where Operations.Element == ListOp<Row> {
        guard !operations.isEmpty else { throw refuse(.emptyBatch) }
        try writeCount(operations.count)
        for operation in operations {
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
    }

    private mutating func writeBatchRow<Row>(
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
    /// any of its bytes.
    public mutating func nested(_ write: (inout OahuWriter) throws(OahuWriteError) -> Void) throws(OahuWriteError) {
        // Leave the object entered, even if the codec swaps in another call's writer.
        let call = try enterNested()
        defer { call.depth -= 1 }
        do throws(OahuWriteError) {
            try write(&self)
        } catch {
            throw refuse(error)
        }
    }

    // The checks are a call of their own, which returns before the value is written, to keep `nested` small.
    @inline(never)
    private mutating func enterNested() throws(OahuWriteError) -> EncodeCall {
        let call = call
        guard call.depth < maxNestingDepth else { throw refuse(.tooDeep) }
        guard call.stack.hasRoom(outermost: call.depth == 0) else { throw refuse(.insufficientStack) }
        call.depth += 1
        return call
    }
}
