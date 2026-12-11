import OahuRuntime
import Testing

/// Reads `levels` records, each a `true` and then the next record, and runs `innermost` inside the last one.
private func readChain(
    _ reader: inout OahuReader, levels: Int,
    innermost: (inout OahuReader) throws(OahuFormatError) -> Void = { _ throws(OahuFormatError) in }
) throws(OahuFormatError) {
    guard levels > 0 else { return try innermost(&reader) }
    try reader.nested { reader throws(OahuFormatError) in
        #expect(try reader.readBool())
        try readChain(&reader, levels: levels - 1, innermost: innermost)
    }
}

/// The bytes of `levels` such records.
private func chain(_ levels: Int) -> [UInt8] {
    Array(repeating: 1, count: levels)
}

/// A codec can save a copy of the reader and restore it. The copy brings back its offset but not its depth.
struct ReaderRestoreTests {
    @Test func restoringACopyInsideNestedLeavesTheDepthBalanced() throws {
        func restoreThenRead(_ levels: Int) throws(OahuFormatError) {
            var reader = OahuReader(chain(levels))
            let saved = reader
            try reader.nested { reader throws(OahuFormatError) in reader = saved }
            try readChain(&reader, levels: levels)
            try reader.ensureEnd()
        }
        try restoreThenRead(64)
        // Without the restore, the same read is refused. A restore must not leave the depth at -1 to allow it.
        let control = rejection(chain(65)) { reader throws(OahuFormatError) in try readChain(&reader, levels: 65) }
        #expect(control?.error.reason == .tooDeep)
        let failure = rejection(chain(65)) { reader throws(OahuFormatError) in
            let saved = reader
            try reader.nested { reader throws(OahuFormatError) in reader = saved }
            try readChain(&reader, levels: 65)
        }
        #expect(failure?.error.reason == .tooDeep)
        #expect(failure?.error.offset == 64)
        #expect(failure?.remaining == 1)
    }

    @Test func restoringAShallowerCopyAtTheDepthLimitCannotGoDeeper() throws {
        let failure = rejection(chain(64) + [1]) { reader throws(OahuFormatError) in
            let saved = reader
            try readChain(&reader, levels: 64) { reader throws(OahuFormatError) in
                reader = saved
                try reader.nested { _ throws(OahuFormatError) -> Void in Issue.record("Read a record at depth 65.") }
            }
        }
        #expect(failure?.error.reason == .tooDeep)
        #expect(failure?.error.offset == 0)
    }

    @Test func restoringACopyFromBeforeAWholeListLeavesTheOpenListsBalanced() throws {
        // A list of two ints, read, then read again from a copy saved before it.
        var reader = OahuReader([2, 2, 4])
        let saved = reader
        for pass in 0..<2 {
            var list = try reader.readListCount()
            while reader.nextItem(&list) { _ = try reader.readInt() }
            if pass == 0 { reader = saved }
        }
        try reader.ensureEnd()
    }

    @Test func restoringACopyFromBeforeAnOpenListReadsItAgain() throws {
        // The first loop is left for the copy, which reads the list again whole: the copy's offset is in no list.
        var reader = OahuReader([1, 2])
        let saved = reader
        var first = try reader.readListCount()
        _ = reader.nextItem(&first)
        _ = try reader.readInt()
        reader = saved
        var second = try reader.readListCount()
        while reader.nextItem(&second) { _ = try reader.readInt() }
        try reader.ensureEnd()
    }

    // A codec can try a read on a copy and go on with the original when it fails, as before the list checks.
    @Test func aListReadThatThrowsOnACopyLeavesTheOriginalUsable() throws {
        var reader = OahuReader([1, 2])
        var copy = reader
        #expect(throws: OahuFormatError.self) { try copy.readList { reader throws(OahuFormatError) in try reader.readBool() } }
        #expect(try reader.readList { reader throws(OahuFormatError) in try reader.readInt() } == [1])
        try reader.ensureEnd()

        // The same with the copy's own loop, left by the error.
        reader = OahuReader([1, 2])
        copy = reader
        do throws(OahuFormatError) {
            var list = try copy.readListCount()
            while copy.nextItem(&list) { _ = try copy.readBool() }
            Issue.record("Read 2 as a boolean.")
        } catch {
            #expect(error.reason == .invalidBool)
        }
        var list = try reader.readListCount()
        while reader.nextItem(&list) { #expect(try reader.readInt() == 1) }
        try reader.ensureEnd()
    }

    @Test func aListItemClosureCanPutAReaderOverTheUnreadRestInPlace() throws {
        // A list of one int, then a boolean. The closure reads the int and puts in place a reader over [1] alone.
        var reader = OahuReader([1, 2, 1])
        let items = try reader.readList { reader throws(OahuFormatError) in
            let item = try reader.readInt()
            reader = OahuReader([1])
            return item
        }
        #expect(items == [1])
        #expect(try reader.readBool())
        try reader.ensureEnd()
    }

    @Test func aListItemClosureCanPutAnotherReaderAtTheSameOffsetInPlace() throws {
        let bytes: [UInt8] = [1, 2]
        var reader = OahuReader(bytes)
        let items = try reader.readList { reader throws(OahuFormatError) in
            let item = try reader.readInt()
            var other = OahuReader(bytes)
            _ = try other.readCount()
            _ = try other.readInt()
            reader = other
            return item
        }
        #expect(items == [1])
        try reader.ensureEnd()
    }

    @Test func restoringACopyFromInsideAListThatHasEndedIsRejected() throws {
        // The copy's offset is after the first of two items, so the rest of the list would read as other fields.
        var reader = OahuReader([2, 2, 4])
        var saved = reader
        var list = try reader.readListCount()
        var read = 0
        while reader.nextItem(&list) {
            _ = try reader.readInt()
            read += 1
            if read == 1 { saved = reader }
        }
        reader = saved
        _ = try reader.readInt()
        #expect(endFailure(reader)?.reason == .unfinishedList)
    }

    // Issue 609: a restored copy brought back its own count of open lists, so ending a list there could cancel
    // another left early. A list that ends where the count is not above zero keeps the count below zero for good.
    @Test func aListEndedAfterARestoreCannotCancelAnotherLeftEarly() throws {
        // A's count is read, the copy restored, and A's loop reads the count byte as its item; B is left early.
        var reader = OahuReader([1, 2, 2, 14])
        let saved = reader
        var first = try reader.readListCount()
        reader = saved
        while reader.nextItem(&first) { _ = try reader.readInt() }
        var second = try reader.readListCount()
        if reader.nextItem(&second) { _ = try reader.readInt() }
        _ = try reader.readInt()
        #expect(reader.remaining == 0)
        #expect(endFailure(reader)?.reason == .unfinishedList)
    }

    @Test func swappingInAnotherReaderInsideNestedLeavesBothDepthsBalanced() throws {
        var reader = OahuReader(chain(64))
        var other = OahuReader(chain(64))
        try reader.nested { reader throws(OahuFormatError) in swap(&reader, &other) }
        swap(&reader, &other)
        for var each in [reader, other] {
            try readChain(&each, levels: 64)
            try each.ensureEnd()
        }
    }
}
