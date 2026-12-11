import Foundation

/// The deepest record or union value a message may hold. A value at depth 65 is malformed.
let maxNestingDepth = 64

/// A malformed value or bytes left over after a complete message.
public struct OahuFormatError: Error, Equatable {
    /// The rule the input broke.
    public enum Reason: Sendable {
        /// The input ended before the integer did.
        case truncatedVarUInt
        /// The tenth byte requested another byte.
        case varUIntTooLong
        /// A terminating tenth byte carried more than one bit.
        case varUIntOverflow
        /// The count exceeded the largest signed 32-bit integer.
        case countTooLarge
        /// The input ended before the boolean byte.
        case truncatedBool
        /// The boolean byte was neither zero nor one.
        case invalidBool
        /// The decoded integer was outside the signed 32-bit range.
        case intOverflow
        /// Fewer than eight bytes remained for the double.
        case truncatedDouble
        /// The string length exceeded the bytes available after its count.
        case stringLengthExceedsBytes
        /// The string payload contained malformed UTF-8.
        case invalidUTF8
        /// The instant fell outside UTC years 0001 through 9999.
        case instantOutOfRange
        /// Fewer than four bytes remained for the color.
        case truncatedColor
        /// A nullable field's presence byte was missing or outside 0...1.
        case invalidPresence
        /// A list's count exceeded the bytes available after it.
        case listCountExceedsBytes
        /// An enum's or a union's index was not below the number of its values or cases.
        case indexOutOfRange
        /// A batch's count was zero.
        case emptyBatch
        /// A batch's count exceeded the bytes available after it.
        case batchCountExceedsBytes
        /// A batch operation's tag was larger than 4.
        case tagOutOfRange
        /// A record or union value was at nesting depth 65.
        case tooDeep
        /// The thread had too little stack left to read a record or union value. Not a rule of the format.
        case insufficientStack
        /// A list from `readListCount()` was left before `nextItem(_:)` reported its end, so the message could
        /// have been read with items still unread. A fault in the codec, not a rule of the format.
        case unfinishedList
        /// The message continued after its value.
        case leftoverBytes
    }

    /// The cause of the rejection.
    public let reason: Reason
    /// The start of the malformed value, or the first leftover byte, counted from zero.
    public let offset: Int
}

/// What one reader and every copy of it share, apart from the offset. A codec can save a copy of the reader and
/// restore it, which brings back the copy's offset. The copies share this object from the reader's creation, so a
/// restore cannot change the depth, inside a record or after it, and a list cursor belongs to all of them.
///
/// The open lists are not here. A codec can read ahead on a copy and drop it, even by an error thrown out of a
/// list's loop, and a cursor has no way to report that it was dropped, so a shared count would keep that list open
/// for the reader the codec goes on with. Each copy counts the lists its own offset is inside instead.
private final class ReaderScope {
    /// The number of record and union values entered and not yet left. Only `nested` changes it, and it sets it
    /// back to the value it found, so it is never below the depth of the `nested` calls on the stack.
    var depth = 0
}

// listsAtOffset once a list ended on a copy whose offset was not inside any list: far enough below zero that the
// lists opened after it cannot bring the count back to zero.
private let listEndedOutsideAList = Int.min / 2

/// Reads a message in order. A failed read leaves the cursor at the offset its error reports.
public struct OahuReader {
    private let input: [UInt8]
    private var offset = 0
    private let scope = ReaderScope()
    // The lists that the offset is inside: opened by readListCount and not yet ended. A copy that a codec restores
    // brings it back with its offset, so it says whether the reader ends inside a list. A list that ends where it
    // is not above zero had its count taken back by a restore, and the count stays below zero from then on.
    private var listsAtOffset = 0
    // Saves time only: the floor checks that the kept stack holds the position, and finds it again otherwise, so a
    // copy that brings back an older cache is still checked against its own thread's stack.
    private var stack = StackFloor()

    /// Reads from a snapshot of the array, sharing its copy-on-write storage.
    public init(_ input: [UInt8]) {
        self.input = input
    }

    /// Copies the message bytes so the reader can outlive the supplied buffer.
    public init(_ input: UnsafeRawBufferPointer) {
        self.init(Array(input))
    }

    /// The number of bytes still available to read.
    public var remaining: Int { input.count - offset }

    /// Reads an unsigned LEB128 integer, accepting longer encodings up to ten bytes.
    public mutating func readVarUInt() throws(OahuFormatError) -> UInt64 {
        var cursor = offset
        var value: UInt64 = 0
        var shift = 0
        while cursor < input.count {
            let byte = input[cursor]
            cursor += 1

            // Only bit 63 remains. A continuation here is already too long, even at end of input.
            if shift == 63 {
                guard byte < 0x80 else { throw OahuFormatError(reason: .varUIntTooLong, offset: offset) }
                guard byte <= 1 else { throw OahuFormatError(reason: .varUIntOverflow, offset: offset) }
            }

            value |= UInt64(byte & 0x7f) << shift
            if byte < 0x80 {
                offset = cursor
                return value
            }
            shift += 7
        }
        throw OahuFormatError(reason: .truncatedVarUInt, offset: offset)
    }

    private mutating func readBounded(
        _ max: UInt64, _ reason: OahuFormatError.Reason
    ) throws(OahuFormatError) -> Int {
        let start = offset
        let value = try readVarUInt()
        guard value <= max else {
            offset = start
            throw OahuFormatError(reason: reason, offset: start)
        }
        return Int(value)
    }

    /// Reads a length or item count in the range 0 through 2,147,483,647.
    public mutating func readCount() throws(OahuFormatError) -> Int {
        try readBounded(UInt64(Int32.max), .countTooLarge)
    }

    /// Reads the index of an enum's value or a union's case, which must be below `count`.
    /// A count below one is a codec fault and stops the process.
    public mutating func readIndex(count: Int) throws(OahuFormatError) -> Int {
        precondition(count > 0, "An enum or union has at least one value or case.")
        return try readBounded(UInt64(count - 1), .indexOutOfRange)
    }

    /// Reads one byte, accepting only zero for false and one for true.
    public mutating func readBool() throws(OahuFormatError) -> Bool {
        guard remaining > 0 else { throw OahuFormatError(reason: .truncatedBool, offset: offset) }
        let byte = input[offset]
        guard byte <= 1 else { throw OahuFormatError(reason: .invalidBool, offset: offset) }
        offset += 1
        return byte == 1
    }

    /// Reads a signed 32-bit integer. Only the value determines whether it fits, even in a longer encoding.
    public mutating func readInt() throws(OahuFormatError) -> Int32 {
        let start = offset
        let value = try readLong()
        guard let result = Int32(exactly: value) else {
            offset = start
            throw OahuFormatError(reason: .intOverflow, offset: start)
        }
        return result
    }

    /// Reads a signed 64-bit integer by undoing zigzag encoding.
    public mutating func readLong() throws(OahuFormatError) -> Int64 {
        let encoded = try readVarUInt()
        // An odd encoding complements the high 63 bits. Both conversions fit even for UInt64.max.
        return Int64(encoded >> 1) ^ -Int64(encoded & 1)
    }

    /// Reads a little-endian IEEE 754 binary64 value at any byte offset.
    public mutating func readDouble() throws(OahuFormatError) -> Double {
        guard remaining >= 8 else { throw OahuFormatError(reason: .truncatedDouble, offset: offset) }
        let bits = input.withUnsafeBytes { bytes in
            bytes.loadUnaligned(fromByteOffset: offset, as: UInt64.self)
        }
        offset += 8
        return Double(bitPattern: UInt64(littleEndian: bits))
    }

    /// Reads a byte count followed by exactly that many bytes of well-formed UTF-8.
    public mutating func readString() throws(OahuFormatError) -> String {
        let start = offset
        let length = try readCount()
        guard length <= remaining else {
            offset = start
            throw OahuFormatError(reason: .stringLengthExceedsBytes, offset: start)
        }
        let end = offset + length
        let payload = input[offset..<end]
        // Decoding repairs ill-formed UTF-8 with U+FFFD, so the payload was valid only if
        // its bytes come back unchanged. String(validating:) needs macOS 15.
        let text = String(decoding: payload, as: UTF8.self)
        guard text.utf8.elementsEqual(payload) else {
            offset = start
            throw OahuFormatError(reason: .invalidUTF8, offset: start)
        }
        offset = end
        return text
    }

    /// Reads a Unix millisecond instant in UTC years 0001 through 9999.
    public mutating func readInstant() throws(OahuFormatError) -> Date {
        let start = offset
        let milliseconds = try readLong()
        guard WireInstant.range.contains(milliseconds) else {
            offset = start
            throw OahuFormatError(reason: .instantOutOfRange, offset: start)
        }
        return WireInstant.date(milliseconds)
    }

    /// Reads a signed duration in 100-nanosecond ticks.
    public mutating func readDurationTicks() throws(OahuFormatError) -> Int64 {
        try readLong()
    }

    /// Reads four straight-alpha sRGB bytes in red, green, blue, alpha order.
    public mutating func readColor() throws(OahuFormatError) -> OahuColor {
        guard remaining >= 4 else { throw OahuFormatError(reason: .truncatedColor, offset: offset) }
        let color = OahuColor(
            red: input[offset], green: input[offset + 1], blue: input[offset + 2], alpha: input[offset + 3])
        offset += 4
        return color
    }

    /// Reads one nullable presence byte. When true, read the payload with its usual codec.
    public mutating func readPresence() throws(OahuFormatError) -> Bool {
        guard remaining > 0, input[offset] <= 1 else {
            throw OahuFormatError(reason: .invalidPresence, offset: offset)
        }
        let present = input[offset] == 1
        offset += 1
        return present
    }

    /// Reads a presence byte, then the value with `read` when one is present.
    public mutating func readNullable<Value>(
        _ read: (inout OahuReader) throws(OahuFormatError) -> Value
    ) throws(OahuFormatError) -> Value? {
        try readPresence() ? try read(&self) : nil
    }

    // Every item and operation takes at least one byte, so check the count before allocating.
    private mutating func readSequenceCount(isBatch: Bool) throws(OahuFormatError) -> Int {
        let start = offset
        let count = try readCount()
        let reason: OahuFormatError.Reason
        if isBatch && count == 0 {
            reason = .emptyBatch
        } else if count <= remaining {
            return count
        } else {
            reason = isBatch ? .batchCountExceedsBytes : .listCountExceedsBytes
        }
        offset = start
        throw OahuFormatError(reason: reason, offset: start)
    }

    private mutating func readItem<Item>(
        _ read: (inout OahuReader) throws(OahuFormatError) -> Item
    ) throws(OahuFormatError) -> Item {
        let before = remaining
        let item = try read(&self)
        precondition(remaining < before, "A list item must consume at least one byte.")
        return item
    }

    /// Reads a count, then that many items with `read`. An item that reads no bytes is a codec fault and stops the process.
    /// After a malformed item, the items before it have been read.
    public mutating func readList<Item>(
        _ read: (inout OahuReader) throws(OahuFormatError) -> Item
    ) throws(OahuFormatError) -> [Item] {
        // A counted loop and no cursor: the list cannot be left early, a closure that throws leaves no list open,
        // and a closure may put another reader in place of its own, as with any closure that takes the reader.
        let count = try readSequenceCount(isBatch: false)
        var items: [Item] = []
        items.reserveCapacity(count)
        var left = count
        while left > 0 {
            // Progress is counted in bytes left, which a closure that puts in place a reader over the unread rest
            // of the message also keeps.
            let before = bytesLeft()
            items.append(try read(&self))
            checkItemRead(before: before)
            left -= 1
        }
        return items
    }

    // Calls of their own, and mutating, which keeps a copy of the reader and other temporaries out of readList's
    // frame in an unoptimized build.
    private mutating func bytesLeft() -> Int {
        input.count - offset
    }

    private mutating func checkItemRead(before: Int) {
        precondition(bytesLeft() < before, "A list item must consume at least one byte.")
    }

    /// The items of a list that a codec reads in its own loop, from `readListCount()`. It cannot be copied, so one
    /// list has one cursor, and it belongs to the reader that made it.
    public struct ListCursor: ~Copyable {
        /// The number of items, at most the number of bytes after the count.
        public let count: Int
        // The items begun, or one more than `count` once `nextItem` has reported the end. A count fits in 31 bits.
        fileprivate var started: UInt32 = 0
        // The scope of the reader that made the cursor, shared by its copies. The cursor holds it, so no other
        // reader can have it while the cursor exists.
        fileprivate let owner: ReaderScope
        // The bytes left when the item handed out last began.
        fileprivate var leftAtItem = 0
    }

    /// Reads a list's count, checked as `readList` checks it, for a codec that reads the items in its own loop
    /// instead of through a closure. Read each item after `nextItem(_:)` returns true:
    /// `while reader.nextItem(&list) { items.append(try readItem(&reader)) }`. Run the loop until `nextItem(_:)`
    /// returns false: `ensureEnd()` rejects a message with a list left before then, `.unfinishedList`.
    public mutating func readListCount() throws(OahuFormatError) -> ListCursor {
        let count = try readSequenceCount(isBatch: false)
        listsAtOffset += 1
        return ListCursor(count: count, owner: scope)
    }

    /// Checks that the item before read at least one byte, then returns whether another item follows.
    /// An item that read no bytes is a codec fault and stops the process, as in `readList`.
    /// A cursor from another reader is a codec fault and stops the process.
    public mutating func nextItem(_ list: inout ListCursor) -> Bool {
        let scope = scope
        precondition(list.owner === scope, "A list cursor was used with a reader other than the one that made it.")
        guard Int(list.started) <= list.count else { return false }
        precondition(list.started == 0 || remaining < list.leftAtItem, "A list item must consume at least one byte.")
        guard Int(list.started) < list.count else {
            list.started += 1
            listsAtOffset = listsAtOffset > 0 ? listsAtOffset - 1 : listEndedOutsideAList
            return false
        }
        list.started += 1
        list.leftAtItem = remaining
        return true
    }

    /// Reads a keyed list's batch, reading each inserted or replacing row with `readRow`.
    /// Indexes and keys are not checked against any list. After a malformed operation, the operations before it have been read.
    public mutating func readBatch<Row>(
        _ readRow: (inout OahuReader) throws(OahuFormatError) -> Row
    ) throws(OahuFormatError) -> [ListOp<Row>] {
        let count = try readSequenceCount(isBatch: true)
        var operations: [ListOp<Row>] = []
        operations.reserveCapacity(count)
        for _ in 0..<count {
            let operation: ListOp<Row>
            switch try readBounded(4, .tagOutOfRange) {
            case 0: operation = .insert(index: try readCount(), item: try readItem(readRow))
            case 1: operation = .remove(index: try readCount())
            case 2: operation = .move(from: try readCount(), to: try readCount())
            case 3: operation = .replace(index: try readCount(), item: try readItem(readRow))
            default: operation = .clear
            }
            operations.append(operation)
        }
        return operations
    }

    /// Reads one record or union value with `read`, one nesting level deeper. A record with no fields counts too.
    /// A value at depth 65, or one that starts with less than 64 KiB of the thread's stack left, throws at its first
    /// byte before `read` runs.
    public mutating func nested<Value>(
        _ read: (inout OahuReader) throws(OahuFormatError) -> Value
    ) throws(OahuFormatError) -> Value {
        // Keep this reader's own object and the depth found, so the exit restores them even if the codec restores
        // a copy or swaps in another reader.
        let scope = scope
        let entry = scope.depth
        try enterNested(at: entry)
        scope.depth = entry + 1
        defer { scope.depth = entry }
        return try read(&self)
    }

    // The checks are a call of their own, which returns before the value is read, to keep `nested` small.
    @inline(never)
    private mutating func enterNested(at entry: Int) throws(OahuFormatError) {
        guard entry < maxNestingDepth else { throw OahuFormatError(reason: .tooDeep, offset: offset) }
        guard stack.hasRoom(outermost: entry == 0) else {
            throw OahuFormatError(reason: .insufficientStack, offset: offset)
        }
    }

    /// Checks that the codec consumed the entire message before its value is applied, and that every list from
    /// `readListCount()` was read until `nextItem(_:)` reported its end.
    public func ensureEnd() throws(OahuFormatError) {
        // This reader's count of the lists its offset is inside, which a restored copy brings back with its offset.
        // It is zero when every list opened on the way to this offset has ended, and below zero for good once a
        // list ended where its count had been taken back.
        guard listsAtOffset == 0 else {
            throw OahuFormatError(reason: .unfinishedList, offset: offset)
        }
        guard remaining == 0 else { throw OahuFormatError(reason: .leftoverBytes, offset: offset) }
    }
}
