import Foundation

/// The deepest record or union value a message may hold. A value at depth 65 is malformed.
let maxNestingDepth = 64

/// A malformed value or bytes left over after a complete message.
@frozen
public struct OahuFormatError: Error, Equatable {
    /// The rule the input broke. Frozen, so a codec's `switch` over it needs no `@unknown default`; a new reason
    /// is a change of the runtime's interface.
    @frozen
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
        /// The bytes value's length exceeded the bytes available after it.
        case bytesLengthExceedsBytes
        /// The instant fell outside UTC years 0001 through 9999 of the proleptic Gregorian calendar. The first valid
        /// instant, 0001-01-01T00:00:00Z, is `Date(timeIntervalSince1970: -62_135_596_800)`, which Foundation's
        /// Gregorian calendar and `Date.description` show as 0001-01-03.
        case instantOutOfRange
        /// The day fell outside 0001-01-01 through 9999-12-31.
        case dayOutOfRange
        /// The time of day fell outside 0 through 863,999,999,999 ticks.
        case timeOutOfRange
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
        /// have been read with items still unread; or a list's cursor went on while an inner list was open; or a
        /// record or union value was left on a reader other than the one that entered it. A fault in the codec, not
        /// a rule of the format.
        case unfinishedList
        /// The message continued after its value.
        case leftoverBytes
    }

    /// The cause of the rejection.
    public let reason: Reason
    /// The start of the malformed value, or the first leftover byte, counted from zero.
    public let offset: Int

    @usableFromInline
    init(reason: Reason, offset: Int) {
        self.reason = reason
        self.offset = offset
    }
}

// openLists once a list was misused: far enough below zero that no scope opened or left after it brings the count
// back to zero or above. Computed, so that a codec's module needs no call to read it.
@inlinable
var misusedList: Int { Int.min / 2 }

/// Reads a message in order. A failed read leaves the cursor at the offset its error reports.
///
/// A reader cannot be copied, so a codec cannot save one and restore it: the depth, the open lists and the offset
/// always belong together. A codec that puts a different reader in place of its own is outside what the checks
/// cover.
@frozen
public struct OahuReader: ~Copyable {
    @usableFromInline let input: [UInt8]
    @usableFromInline var offset = 0
    // The checks on a codec's lists and values rest on two counts.
    //
    // `depth` is the record and union values entered and not yet left. Only `nested` changes it: up by one on entry,
    // and back to the value it found however the value ends, so a reader in its own slot is at depth 0 outside every
    // value. A value left at another depth was left on another reader: `.unfinishedList`.
    //
    // `openLists` is the open list levels: each cursor list from `readListCount` until `nextItem` reports its end,
    // each `readList` while it runs, and each batch row and nullable value read through a closure while its
    // callback runs. Below zero it is the misuse mark, which stays below zero for good and makes `ensureEnd` throw
    // `.unfinishedList`.
    //
    // A cursor records `openLists + depth` when it is opened, its scope, and goes on only while that is still the
    // innermost scope: not inside a list item, batch row, nullable value or record begun after it, and not while a
    // list opened after it is open. Otherwise `nextItem` sets the mark and ends the cursor's list.
    //
    // Every scope must exit with the open lists it entered with. A callback scope (list item, batch row, nullable
    // value) runs at `level + 1`, one list level deeper than it began; a record or union value (`nested`) runs one
    // depth deeper. Each way out:
    //
    //   way out                            callback scope                record or union value
    //   returns, lists as it found them    back to `level`               back to its depth
    //   returns with a list still open,    sets the mark                 sets the mark
    //     or after an outer cursor went on
    //   throws, lists as it found them     back to `level`               back to its depth
    //   throws with a list still open      sets the mark                 sets the mark, back to its depth
    //   left on another reader             outside the checks            sets the mark, throws `.unfinishedList`
    //
    // A thrown error goes on in every case, even when the mark is set, so the first cause is reported; a codec that
    // catches it and goes on finds the level as it was, or the mark, which `ensureEnd` reports. A list item or batch
    // row that returns must also have read a byte, or the process stops, but only when the mark is not set: a misuse
    // is reported, not stopped on. A nullable value or record may read nothing.
    //
    // So no cursor outlives the scope it was opened in, and `openLists + depth` names one open cursor. Until the mark
    // is set, the open scopes and cursor lists form a stack whose height is `openLists + depth`: each opens on top; a
    // cursor goes on or ends only while its scope is `height - 1`, so only from the top; and a scope that exits with
    // the count it entered with has nothing above it, since nothing below it can end while it is above. A cursor's
    // scope is its place in that stack, which no other open cursor shares. A codec that puts another reader in place
    // of its own is outside these checks.
    //
    // The methods a codec calls for each value are `@inlinable`, so they are compiled into the codec's module, and
    // the checks on entering a value and on an item's progress stay in the runtime; `nested`'s check on exit, a
    // compare of two counts, is inlined. Both read and change these same counts, and an app is built against the
    // runtime it ships with, so the one model holds across the two.
    @usableFromInline var depth = 0
    @usableFromInline var openLists = 0
    private var stack = StackFloor()

    /// Reads from a snapshot of the array, sharing its copy-on-write storage.
    public init(_ input: [UInt8]) {
        self.input = input
    }

    // Only a codec that put another reader in place of this one inside a value can drop it there: an error thrown
    // inside a value sets the depth back as it passes each `nested`.
    deinit {
        if depth != 0 { stopOnDroppedInsideValue("reader") }
    }

    /// Copies the message bytes so the reader can outlive the supplied buffer.
    public init(_ input: UnsafeRawBufferPointer) {
        self.init(Array(input))
    }

    /// The number of bytes still available to read.
    @inlinable
    public var remaining: Int { input.count - offset }

    /// Reads an unsigned LEB128 integer, accepting longer encodings up to ten bytes.
    @inlinable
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

    @inlinable
    mutating func readBounded(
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
    @inlinable
    public mutating func readCount() throws(OahuFormatError) -> Int {
        try readBounded(UInt64(Int32.max), .countTooLarge)
    }

    /// Reads the index of an enum's value or a union's case, which must be below `count`.
    /// A count below one is a codec fault and stops the process.
    @inlinable
    public mutating func readIndex(count: Int) throws(OahuFormatError) -> Int {
        if count <= 0 { stopOnNoValues() }
        return try readBounded(UInt64(count - 1), .indexOutOfRange)
    }

    /// Reads one byte, accepting only zero for false and one for true.
    @inlinable
    public mutating func readBool() throws(OahuFormatError) -> Bool {
        guard remaining > 0 else { throw OahuFormatError(reason: .truncatedBool, offset: offset) }
        let byte = input[offset]
        guard byte <= 1 else { throw OahuFormatError(reason: .invalidBool, offset: offset) }
        offset += 1
        return byte == 1
    }

    /// Reads a signed 32-bit integer. Only the value determines whether it fits, even in a longer encoding.
    @inlinable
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
    @inlinable
    public mutating func readLong() throws(OahuFormatError) -> Int64 {
        let encoded = try readVarUInt()
        // An odd encoding complements the high 63 bits. Both conversions fit even for UInt64.max.
        return Int64(encoded >> 1) ^ -Int64(encoded & 1)
    }

    /// Reads a little-endian IEEE 754 binary64 value at any byte offset.
    @inlinable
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

    /// Reads a byte count followed by exactly that many bytes, of any content, into a `Data` of their own.
    @inlinable
    public mutating func readBytes() throws(OahuFormatError) -> Data {
        let start = offset
        let length = try readCount()
        guard length <= remaining else {
            offset = start
            throw OahuFormatError(reason: .bytesLengthExceedsBytes, offset: start)
        }
        let end = offset + length
        let bytes = Data(input[offset..<end])
        offset = end
        return bytes
    }

    /// Reads a Unix millisecond instant in UTC years 0001 through 9999 of the proleptic Gregorian calendar. Foundation
    /// shows the first valid instant, 0001-01-01T00:00:00Z, as 0001-01-03.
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
    @inlinable
    public mutating func readDurationTicks() throws(OahuFormatError) -> Int64 {
        try readLong()
    }

    /// Reads a signed duration in 100-nanosecond ticks as a `Duration`. Every count of ticks is a `Duration` exactly,
    /// so only a malformed `long` is refused.
    public mutating func readDuration() throws(OahuFormatError) -> Duration {
        WireDuration.duration(try readLong())
    }

    /// Reads a day, as days since 1970-01-01, from 0001-01-01 through 9999-12-31.
    @inlinable
    public mutating func readDay() throws(OahuFormatError) -> OahuDay {
        let start = offset
        let days = try readInt()
        guard OahuDay.range.contains(days) else {
            offset = start
            throw OahuFormatError(reason: .dayOutOfRange, offset: start)
        }
        return OahuDay(unchecked: days)
    }

    /// Reads a time of day, as ticks of 100 nanoseconds since midnight, from 0 through 863,999,999,999.
    @inlinable
    public mutating func readTime() throws(OahuFormatError) -> OahuTime {
        let start = offset
        let ticks = try readLong()
        guard OahuTime.range.contains(ticks) else {
            offset = start
            throw OahuFormatError(reason: .timeOutOfRange, offset: start)
        }
        return OahuTime(unchecked: ticks)
    }

    /// Reads four straight-alpha sRGB bytes in red, green, blue, alpha order.
    @inlinable
    public mutating func readColor() throws(OahuFormatError) -> OahuColor {
        guard remaining >= 4 else { throw OahuFormatError(reason: .truncatedColor, offset: offset) }
        let color = OahuColor(
            red: input[offset], green: input[offset + 1], blue: input[offset + 2], alpha: input[offset + 3])
        offset += 4
        return color
    }

    /// Reads one nullable presence byte. When true, read the payload with its usual codec.
    @inlinable
    public mutating func readPresence() throws(OahuFormatError) -> Bool {
        guard remaining > 0, input[offset] <= 1 else {
            throw OahuFormatError(reason: .invalidPresence, offset: offset)
        }
        let present = input[offset] == 1
        offset += 1
        return present
    }

    /// Reads a presence byte, then the value with `read` when one is present.
    /// The value is a list level while `read` runs, as a list item is, so a list's cursor cannot go on inside it.
    // Inlinable, as the one-line form before the level was, so that a codec's own module specializes it and a
    // recursive codec takes no frame of it for each nullable value.
    @inlinable
    public mutating func readNullable<Value>(
        _ read: (inout OahuReader) throws(OahuFormatError) -> Value
    ) throws(OahuFormatError) -> Value? {
        guard try readPresence() else { return nil }
        let level = beginScope()
        // On every way out, after the value is read into the result, so no temporary of the value takes stack.
        defer { endScope(level: level) }
        return try read(&self)
    }

    /// Opens a callback scope, one list level deeper, and returns the level it began at.
    @inlinable
    mutating func beginScope() -> Int {
        let level = openLists
        openLists += 1
        return level
    }

    /// Closes a callback scope on any way out: back to `level` if the callback left the lists as it found them, and
    /// otherwise the misuse mark.
    @inlinable
    mutating func endScope(level: Int) {
        openLists = openLists == level + 1 ? level : misusedList
    }

    // Every item and operation takes at least one byte, so check the count before allocating.
    @inlinable
    mutating func readSequenceCount(isBatch: Bool) throws(OahuFormatError) -> Int {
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

    @inlinable
    mutating func readItem<Item>(
        _ read: (inout OahuReader) throws(OahuFormatError) -> Item
    ) throws(OahuFormatError) -> Item {
        let level = beginScope()
        defer { endScope(level: level) }
        let before = bytesLeft()
        let item = try read(&self)
        checkItem(before: before, level: level)
        return item
    }

    /// Reads a count, then that many items with `read`. An item that reads no bytes is a codec fault and stops the process.
    /// After a malformed item, the items before it have been read.
    @inlinable
    public mutating func readList<Item>(
        _ read: (inout OahuReader) throws(OahuFormatError) -> Item
    ) throws(OahuFormatError) -> [Item] {
        // A counted loop and no cursor: the list cannot be left early. The list is one callback scope while it runs,
        // checked after each item and closed on every way out.
        let count = try readSequenceCount(isBatch: false)
        let level = beginScope()
        defer { endScope(level: level) }
        var items: [Item] = []
        items.reserveCapacity(count)
        var left = count
        while left > 0 {
            let before = bytesLeft()
            items.append(try read(&self))
            checkItem(before: before, level: level)
            left -= 1
        }
        return items
    }

    // Calls of their own, mutating and out of line, which keeps their temporaries out of readList's frame in either
    // build. They stay in the runtime.
    @usableFromInline @inline(never)
    mutating func bytesLeft() -> Int {
        input.count - offset
    }

    /// After a list item or batch row returns: sets the misuse mark if the callback left the lists other than it
    /// found them, and otherwise stops the process if the item read nothing. The mark comes first, so a callback that
    /// gave up after misusing an outer cursor is reported by `ensureEnd`, not stopped on.
    @usableFromInline @inline(never)
    mutating func checkItem(before: Int, level: Int) {
        guard openLists >= 0, openLists == level + 1 else {
            openLists = misusedList
            return
        }
        if input.count - offset >= before { stopOnItemReadNothing() }
    }

    /// The items of a list that a codec reads in its own loop, from `readListCount()`. It cannot be copied, so one
    /// list has one cursor.
    @frozen
    public struct ListCursor: ~Copyable {
        /// The number of items, at most the number of bytes after the count.
        public let count: Int
        // The items begun, or one more than `count` once `nextItem` has reported the end. A count fits in 31 bits.
        @usableFromInline var started: UInt32 = 0
        // The scopes open outside this list when it was opened: the reader's open list levels and its depth. It may
        // go on only while it is the innermost scope, so not inside a list item, batch row, nullable value or record
        // or union value begun after it.
        @usableFromInline let level: UInt32
        // The bytes left when the item handed out last began.
        @usableFromInline var leftAtItem = 0

        @inlinable
        init(count: Int, level: UInt32) {
            self.count = count
            self.level = level
        }
    }

    /// Reads a list's count, checked as `readList` checks it, for a codec that reads the items in its own loop
    /// instead of through a closure. Read each item after `nextItem(_:)` returns true:
    /// `while reader.nextItem(&list) { items.append(try readItem(&reader)) }`. Run the loop until `nextItem(_:)`
    /// returns false: `ensureEnd()` rejects a message with a list left before then, `.unfinishedList`.
    @inlinable
    public mutating func readListCount() throws(OahuFormatError) -> ListCursor {
        let count = try readSequenceCount(isBatch: false)
        let level = UInt32(truncatingIfNeeded: openLists + depth)
        openLists += 1
        return ListCursor(count: count, level: level)
    }

    /// Checks that the item before read at least one byte, then returns whether another item follows.
    /// An item that read no bytes is a codec fault and stops the process, as in `readList`.
    /// A list goes on only while it is the innermost open scope. An outer list's cursor used while an inner list was
    /// left early, or inside a list item, batch row, nullable value or record or union value begun after it, ends
    /// its list there, and `ensureEnd()` then rejects the message with `.unfinishedList`.
    @inlinable
    public mutating func nextItem(_ list: inout ListCursor) -> Bool {
        guard Int(list.started) <= list.count else { return false }
        guard openLists >= 0, Int(list.level) == openLists - 1 + depth else {
            list.started = UInt32(list.count) + 1
            openLists = misusedList
            return false
        }
        if list.started != 0 && remaining >= list.leftAtItem { stopOnItemReadNothing() }
        guard Int(list.started) < list.count else {
            list.started += 1
            openLists -= 1
            return false
        }
        list.started += 1
        list.leftAtItem = remaining
        return true
    }

    /// Reads a keyed list's batch, reading each inserted or replacing row with `readRow`.
    /// Indexes and keys are not checked against any list. After a malformed operation, the operations before it have been read.
    @inlinable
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
    /// byte before `read` runs. A value that `read` leaves on a reader other than this one throws `.unfinishedList`.
    /// A value left with a list open that was not open when it began, by a return or a throw, is a misuse that
    /// `ensureEnd()` rejects with `.unfinishedList`.
    @inlinable
    public mutating func nested<Value>(
        _ read: (inout OahuReader) throws(OahuFormatError) -> Value
    ) throws(OahuFormatError) -> Value {
        let entry = depth
        let lists = openLists
        try enterNested(at: entry)
        let value: Value
        do throws(OahuFormatError) {
            value = try read(&self)
        } catch {
            depth = entry
            if openLists != lists { openLists = misusedList }
            throw error
        }
        try leaveNested(at: entry)
        if openLists != lists { openLists = misusedList }
        return value
    }

    // Sets the depth back to where the value began, after checking that the reader in place is the one that entered
    // it: a value left on another reader is rejected with `.unfinishedList`, as is that reader's message at
    // `ensureEnd()`.
    @inlinable
    mutating func leaveNested(at entry: Int) throws(OahuFormatError) {
        guard depth == entry + 1 else {
            depth = entry
            openLists = misusedList
            throw OahuFormatError(reason: .unfinishedList, offset: offset)
        }
        depth = entry
    }

    // The checks are a call of their own, which returns before the value is read, to keep `nested` small. It stays in
    // the runtime, with the stack's bounds.
    @usableFromInline @inline(never)
    mutating func enterNested(at entry: Int) throws(OahuFormatError) {
        guard entry < maxNestingDepth else { throw OahuFormatError(reason: .tooDeep, offset: offset) }
        guard stack.hasRoom(outermost: entry == 0) else {
            throw OahuFormatError(reason: .insufficientStack, offset: offset)
        }
        depth = entry + 1
    }

    /// Checks that the codec consumed the entire message before its value is applied, and that every list from
    /// `readListCount()` was read until `nextItem(_:)` reported its end.
    public func ensureEnd() throws(OahuFormatError) {
        guard openLists == 0 else {
            throw OahuFormatError(reason: .unfinishedList, offset: offset)
        }
        guard remaining == 0 else { throw OahuFormatError(reason: .leftoverBytes, offset: offset) }
    }
}
