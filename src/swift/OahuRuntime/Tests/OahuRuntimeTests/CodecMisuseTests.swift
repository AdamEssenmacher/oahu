import Foundation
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

/// Enters `levels` nested values, then runs `innermost`.
private func nest(
    _ writer: inout OahuWriter, levels: Int, _ innermost: (inout OahuWriter) throws(OahuWriteError) -> Void
) throws(OahuWriteError) {
    guard levels > 0 else { return try innermost(&writer) }
    try writer.nested { writer throws(OahuWriteError) in try nest(&writer, levels: levels - 1, innermost) }
}

/// A reader or writer cannot be copied, so a codec cannot save one and restore it. What a codec can still get wrong:
/// go on with an outer list while an inner one is open, put another reader or writer in place of its own, or drop
/// one inside a value. The tests named `acceptedLimit` pin what the checks do not cover: a codec that swaps in a
/// different reader or writer.
struct CodecMisuseTests {
    // Issue 609: a list B opened inside list A's item is left early, A ends, and B's items are then read after A's.
    // Every list ends once, so the open lists' count alone would accept it.
    @Test func anOuterListThatGoesOnWhileAnInnerOneIsOpenIsRejected() throws {
        // A of one item, B of two ints inside it: 1, 2, 2, 4.
        var reader = OahuReader([1, 2, 2, 4])
        var outer = try reader.readListCount()
        let outerBegan = reader.nextItem(&outer)
        #expect(outerBegan)
        var inner = try reader.readListCount()
        let innerBegan = reader.nextItem(&inner)
        #expect(innerBegan)
        #expect(try reader.readInt() == 1)
        let outerWentOn = reader.nextItem(&outer)
        #expect(!outerWentOn)
        // The inner list goes on no further either: the reader's lists are out of order for good.
        let innerWentOn = reader.nextItem(&inner)
        #expect(!innerWentOn)
        _ = try reader.readInt()
        #expect(endFailure(reader)?.reason == .unfinishedList)
    }

    @Test func anOuterListThatGoesOnWhileAnInnerOneIsOpenIsRefused() {
        #expect(throws: OahuWriteError.unfinishedList) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                var outer = try writer.writeListCount([[Int32(1), 2]])
                guard let item = writer.nextItem(&outer) else { return }
                var inner = try writer.writeListCount(item)
                if let first = writer.nextItem(&inner) { writer.writeInt(first) }
                let outerWentOn = writer.nextItem(&outer)
                #expect(outerWentOn == nil)
                // The message is refused already, whatever the inner list does now.
                while let next = writer.nextItem(&inner) { writer.writeInt(next) }
            }
        }
    }

    // Each item of a closure list, and each row of a batch, is a list level while its callback runs, as a cursor's
    // list is. An outer cursor that goes on inside one would read the next outer item ahead of the rest of the inner.
    @Test func anOuterCursorThatGoesOnInsideAClosureListsItemIsRejected() throws {
        // An outer list of two: a closure list of one int, then an int, which the item's callback reads ahead.
        var reader = OahuReader([2, 1, 2, 4])
        var outer = try reader.readListCount()
        while reader.nextItem(&outer) {
            _ = try reader.readList { reader throws(OahuFormatError) in
                let item = try reader.readInt()
                if reader.nextItem(&outer) { _ = try reader.readInt() }
                return item
            }
        }
        #expect(endFailure(reader)?.reason == .unfinishedList)
    }

    @Test func anOuterCursorThatGoesOnInsideAClosureListsItemIsRefused() {
        // Without the check, the second outer value went ahead of the first's inner one: [2, 1, 4, 2].
        #expect(throws: OahuWriteError.unfinishedList) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                var outer = try writer.writeListCount([Int32(1), 2])
                while let value = writer.nextItem(&outer) {
                    try writer.writeList([value]) { writer, item throws(OahuWriteError) in
                        if let next = writer.nextItem(&outer) { writer.writeInt(next) }
                        writer.writeInt(item)
                    }
                }
            }
        }
    }

    @Test func anOuterCursorThatGoesOnInsideABatchRowIsRejected() throws {
        // An outer list of one: a batch inserting one int row.
        var reader = OahuReader([1, 1, 0, 0, 2])
        var outer = try reader.readListCount()
        while reader.nextItem(&outer) {
            _ = try reader.readBatch { reader throws(OahuFormatError) in
                let row = try reader.readInt()
                _ = reader.nextItem(&outer)
                return row
            }
        }
        #expect(endFailure(reader)?.reason == .unfinishedList)
    }

    @Test func anOuterCursorThatGoesOnInsideABatchRowIsRefused() {
        #expect(throws: OahuWriteError.unfinishedList) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                var outer = try writer.writeListCount([Int32(1)])
                while let value = writer.nextItem(&outer) {
                    try writer.writeBatch([ListOp.insert(index: 0, item: value)], key: { "\($0)" }) {
                        writer, row throws(OahuWriteError) in
                        writer.writeInt(row)
                        _ = writer.nextItem(&outer)
                    }
                }
            }
        }
    }

    // A record or union value, and a nullable value read or written through a closure, are scopes too: an outer
    // cursor that goes on inside one would read or write the next outer item inside the value.
    @Test func anOuterCursorThatGoesOnInsideARecordIsRejected() throws {
        // An outer list of two ints, the first a record's field, the second read ahead inside the record.
        var reader = OahuReader([2, 2, 4])
        var outer = try reader.readListCount()
        while reader.nextItem(&outer) {
            try reader.nested { reader throws(OahuFormatError) in
                _ = try reader.readInt()
                if reader.nextItem(&outer) { _ = try reader.readInt() }
            }
        }
        #expect(endFailure(reader)?.reason == .unfinishedList)
    }

    @Test func anOuterCursorThatGoesOnInsideARecordIsRefused() {
        #expect(throws: OahuWriteError.unfinishedList) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                var outer = try writer.writeListCount([Int32(1), 2])
                while let value = writer.nextItem(&outer) {
                    try writer.nested { writer throws(OahuWriteError) in
                        if let next = writer.nextItem(&outer) { writer.writeInt(next) }
                        writer.writeInt(value)
                    }
                }
            }
        }
    }

    @Test func anOuterCursorThatGoesOnInsideANullableValueIsRejected() throws {
        // An outer list of two: a present int, then an int read ahead inside it.
        var reader = OahuReader([2, 1, 2, 4])
        var outer = try reader.readListCount()
        while reader.nextItem(&outer) {
            _ = try reader.readNullable { reader throws(OahuFormatError) in
                let value = try reader.readInt()
                if reader.nextItem(&outer) { _ = try reader.readInt() }
                return value
            }
        }
        #expect(endFailure(reader)?.reason == .unfinishedList)
    }

    @Test func anOuterCursorThatGoesOnInsideANullableValueIsRefused() {
        #expect(throws: OahuWriteError.unfinishedList) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                var outer = try writer.writeListCount([Int32(1), 2])
                while let value = writer.nextItem(&outer) {
                    try writer.writeNullable(value) { writer, value throws(OahuWriteError) in
                        if let next = writer.nextItem(&outer) { writer.writeInt(next) }
                        writer.writeInt(value)
                    }
                }
            }
        }
    }

    // Inside an outer cursor's item: a record holding a list read or written with a cursor to its end, and a
    // nullable value holding a closure list.
    @Test func scopesFinishedInsideAnOuterCursorsItemAreLegal() throws {
        let values: [Int32] = [1, 2]
        let bytes = try OahuWriter.encode { writer throws(OahuWriteError) in
            var outer = try writer.writeListCount(values)
            while let value = writer.nextItem(&outer) {
                try writer.nested { writer throws(OahuWriteError) in
                    var inner = try writer.writeListCount([value])
                    while let item = writer.nextItem(&inner) { writer.writeInt(item) }
                }
                try writer.writeNullable([value]) { writer, items throws(OahuWriteError) in
                    try writer.writeList(items) { writer, item throws(OahuWriteError) in writer.writeInt(item) }
                }
            }
        }
        #expect(bytes == [2, 1, 2, 1, 1, 2, 1, 4, 1, 1, 4])
        var reader = OahuReader(bytes)
        var read: [Int32] = []
        var outer = try reader.readListCount()
        while reader.nextItem(&outer) {
            try reader.nested { reader throws(OahuFormatError) in
                var inner = try reader.readListCount()
                while reader.nextItem(&inner) { read.append(try reader.readInt()) }
            }
            let nullable = try reader.readNullable { reader throws(OahuFormatError) in
                try reader.readList { reader throws(OahuFormatError) in try reader.readInt() }
            }
            read += nullable ?? []
        }
        try reader.ensureEnd()
        #expect(read == [1, 1, 2, 2])
    }

    // An error thrown inside a list item, batch row, nullable value and record, one inside the next, is reported
    // and leaves nothing to be dropped inside a value.
    @Test func anErrorThrownThroughEveryScopeIsReportedAndDroppedQuietly() {
        // A list of one: a batch inserting one row, a present value, a record holding the boolean 2.
        let failure = rejection([1, 1, 0, 0, 1, 2]) { reader throws(OahuFormatError) in
            _ = try reader.readList { reader throws(OahuFormatError) in
                try reader.readBatch { reader throws(OahuFormatError) in
                    try reader.readNullable { reader throws(OahuFormatError) in
                        try reader.nested { reader throws(OahuFormatError) in try reader.readBool() }
                    }
                }
            }
        }
        #expect(failure?.error.reason == .invalidBool)
        #expect(throws: OahuWriteError.negativeCount) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try writer.writeList([Int32(1)]) { writer, item throws(OahuWriteError) in
                    try writer.writeBatch([ListOp.insert(index: 0, item: item)], key: { _ in "" }) {
                        writer, row throws(OahuWriteError) in
                        try writer.writeNullable(row) { writer, _ throws(OahuWriteError) in
                            try writer.nested { writer throws(OahuWriteError) in try writer.writeCount(-1) }
                        }
                    }
                }
            }
        }
    }

    // An error thrown out of a callback and caught by the codec outside it: the reader goes on at the level it had,
    // so a codec that reads the same bytes another way is read as before.
    @Test func aReadCaughtOutsideEachScopeLeavesTheLevelAsItWas() throws {
        // A list of one item, read as a boolean, caught, then as an int.
        var reader = OahuReader([1, 2])
        #expect(throws: OahuFormatError.self) {
            try reader.readList { reader throws(OahuFormatError) in try reader.readBool() }
        }
        #expect(try reader.readInt() == 1)
        try reader.ensureEnd()
        // A batch inserting one row.
        reader = OahuReader([1, 0, 0, 2])
        #expect(throws: OahuFormatError.self) {
            try reader.readBatch { reader throws(OahuFormatError) in try reader.readBool() }
        }
        #expect(try reader.readInt() == 1)
        try reader.ensureEnd()
        // A present value.
        reader = OahuReader([1, 2])
        #expect(throws: OahuFormatError.self) {
            try reader.readNullable { reader throws(OahuFormatError) in try reader.readBool() }
        }
        #expect(try reader.readInt() == 1)
        try reader.ensureEnd()
        // A record.
        reader = OahuReader([2])
        #expect(throws: OahuFormatError.self) {
            try reader.nested { reader throws(OahuFormatError) in try reader.readBool() }
        }
        #expect(try reader.readInt() == 1)
        try reader.ensureEnd()
    }

    @Test func aCursorLeftOpenByACaughtErrorIsRejected() throws {
        // A closure list of one item: a cursor list of one, whose item is read as a boolean and fails.
        var reader = OahuReader([1, 1, 2])
        #expect(throws: OahuFormatError.self) {
            try reader.readList { reader throws(OahuFormatError) in
                var inner = try reader.readListCount()
                _ = reader.nextItem(&inner)
                return try reader.readBool()
            }
        }
        _ = try reader.readInt()
        #expect(endFailure(reader)?.reason == .unfinishedList)
    }

    @Test func aRefusalCaughtOutsideEachScopeIsStillTheMessages() {
        #expect(throws: OahuWriteError.negativeCount) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try? writer.writeList([Int32(1)]) { writer, _ throws(OahuWriteError) in try writer.writeCount(-1) }
                writer.writeBool(true)
            }
        }
        #expect(throws: OahuWriteError.negativeCount) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try? writer.writeBatch([ListOp.insert(index: 0, item: Int32(1))], key: { _ in "" }) {
                    writer, _ throws(OahuWriteError) in try writer.writeCount(-1)
                }
                writer.writeBool(true)
            }
        }
        #expect(throws: OahuWriteError.negativeCount) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try? writer.writeNullable(Int32(1)) { writer, _ throws(OahuWriteError) in try writer.writeCount(-1) }
                writer.writeBool(true)
            }
        }
        #expect(throws: OahuWriteError.negativeCount) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try? writer.nested { writer throws(OahuWriteError) in try writer.writeCount(-1) }
                writer.writeBool(true)
            }
        }
    }

    // A callback that misuses an outer cursor and returns at once, having read or written nothing: the misuse is
    // reported, not stopped on.
    @Test func anItemThatGivesUpAfterMisusingAnOuterCursorIsRejectedNotStopped() throws {
        // An outer list of two: a closure list of one, whose item gives up, then 11 and 22.
        var reader = OahuReader([2, 1, 22, 44])
        var outer = try reader.readListCount()
        while reader.nextItem(&outer) {
            _ = try reader.readList { reader throws(OahuFormatError) -> Int32 in
                if !reader.nextItem(&outer) { return 0 }
                return try reader.readInt()
            }
        }
        #expect(endFailure(reader)?.reason == .unfinishedList)
        // The same in a batch row.
        reader = OahuReader([1, 1, 0, 0, 2])
        outer = try reader.readListCount()
        while reader.nextItem(&outer) {
            _ = try reader.readBatch { reader throws(OahuFormatError) -> Int32 in
                if !reader.nextItem(&outer) { return 0 }
                return try reader.readInt()
            }
        }
        #expect(endFailure(reader)?.reason == .unfinishedList)
    }

    @Test func anItemThatGivesUpAfterMisusingAnOuterCursorIsRefusedNotStopped() {
        #expect(throws: OahuWriteError.unfinishedList) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                var outer = try writer.writeListCount([Int32(1), 2])
                while let value = writer.nextItem(&outer) {
                    try writer.writeList([value]) { writer, item throws(OahuWriteError) in
                        guard writer.nextItem(&outer) != nil else { return }
                        writer.writeInt(item)
                    }
                }
            }
        }
        #expect(throws: OahuWriteError.unfinishedList) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                var outer = try writer.writeListCount([Int32(1)])
                while let value = writer.nextItem(&outer) {
                    try writer.writeBatch([ListOp.insert(index: 0, item: value)], key: { _ in "" }) {
                        writer, row throws(OahuWriteError) in
                        guard writer.nextItem(&outer) != nil else { return }
                        writer.writeInt(row)
                    }
                }
            }
        }
    }

    @Test func aCursorLeftOpenWhenAClosureListsItemReturnsIsRejected() throws {
        // A closure list of one item: a cursor list of two ints, left after the first.
        var reader = OahuReader([1, 2, 2, 4])
        _ = try reader.readList { reader throws(OahuFormatError) in
            var inner = try reader.readListCount()
            _ = reader.nextItem(&inner)
            return try reader.readInt()
        }
        _ = try reader.readInt()
        #expect(endFailure(reader)?.reason == .unfinishedList)
        // The same in a batch row.
        reader = OahuReader([1, 0, 0, 2, 2, 4])
        _ = try reader.readBatch { reader throws(OahuFormatError) in
            var inner = try reader.readListCount()
            _ = reader.nextItem(&inner)
            return try reader.readInt()
        }
        _ = try reader.readInt()
        #expect(endFailure(reader)?.reason == .unfinishedList)
    }

    @Test func aCursorLeftOpenWhenAClosureListsItemReturnsIsRefused() {
        #expect(throws: OahuWriteError.unfinishedList) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try writer.writeList([[Int32(1), 2]]) { writer, items throws(OahuWriteError) in
                    var inner = try writer.writeListCount(items)
                    if let first = writer.nextItem(&inner) { writer.writeInt(first) }
                }
            }
        }
        #expect(throws: OahuWriteError.unfinishedList) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try writer.writeBatch([ListOp.insert(index: 0, item: [Int32(1), 2])], key: { _ in "" }) {
                    writer, items throws(OahuWriteError) in
                    var inner = try writer.writeListCount(items)
                    if let first = writer.nextItem(&inner) { writer.writeInt(first) }
                }
            }
        }
    }

    // A record or union value is a scope a cursor cannot outlive. Review raf:908d6498d3: cursor A, opened inside a
    // record and kept, and cursor B, opened after it, had the same scope number, 1, so A went on and ended while B
    // was open, and B then went on inside a later record. Every list ended, so nothing was reported.
    @Test func aCursorOpenedInsideARecordAndUsedAfterItIsRejected() throws {
        // A of one int, B of one: the counts, then 1 and 3.
        var reader = OahuReader([1, 1, 2, 6])
        var held: OahuReader.ListCursor?
        try reader.nested { reader throws(OahuFormatError) in held = try reader.readListCount() }
        var a = held.take()!
        var b = try reader.readListCount()
        while reader.nextItem(&a) { _ = try reader.readInt() }
        try reader.nested { reader throws(OahuFormatError) in
            while reader.nextItem(&b) { _ = try reader.readInt() }
        }
        #expect(endFailure(reader)?.reason == .unfinishedList)
    }

    @Test func aCursorOpenedInsideARecordAndUsedAfterItIsRefused() {
        // Without the check the message was written: [1, 1, 2, 6].
        #expect(throws: OahuWriteError.unfinishedList) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                var held: OahuWriter.ListCursor<[Int32]>?
                try? writer.nested { writer throws(OahuWriteError) in held = try writer.writeListCount([1]) }
                var a = held.take()!
                var b = try writer.writeListCount([Int32(3)])
                while let value = writer.nextItem(&a) { writer.writeInt(value) }
                try? writer.nested { writer throws(OahuWriteError) in
                    while let value = writer.nextItem(&b) { writer.writeInt(value) }
                }
            }
        }
    }

    // Review raf:3efb4200e9: a list opened in one record and finished in the next record at the same depth. The
    // first record left the open lists one higher, so the second found the cursor's scope number again.
    @Test func aListOpenedInOneRecordAndFinishedInTheNextIsRejected() throws {
        var reader = OahuReader([1, 84])
        var held: OahuReader.ListCursor?
        try reader.nested { reader throws(OahuFormatError) in held = try reader.readListCount() }
        var list = held.take()!
        try reader.nested { reader throws(OahuFormatError) in
            while reader.nextItem(&list) { _ = try reader.readInt() }
        }
        #expect(endFailure(reader)?.reason == .unfinishedList)
    }

    @Test func aListOpenedInOneRecordAndFinishedInTheNextIsRefused() {
        // Without the check the message was written: [1, 84].
        #expect(throws: OahuWriteError.unfinishedList) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                var held: OahuWriter.ListCursor<[Int32]>?
                try? writer.nested { writer throws(OahuWriteError) in held = try writer.writeListCount([42]) }
                var list = held.take()!
                try? writer.nested { writer throws(OahuWriteError) in
                    while let value = writer.nextItem(&list) { writer.writeInt(value) }
                }
            }
        }
    }

    // A record that throws with a list open: the thrown error goes on, as the first cause, and a codec that catches
    // it and goes on has its message rejected or refused for the list, as for a callback scope.
    @Test func aRecordThatThrowsWithAListOpenReportsTheErrorAndThenTheList() throws {
        // A record holding a cursor list of one item, read as a boolean, and then the int 1.
        var reader = OahuReader([1, 2, 2])
        let thrown = #expect(throws: OahuFormatError.self) {
            try reader.nested { reader throws(OahuFormatError) in
                var list = try reader.readListCount()
                while reader.nextItem(&list) { _ = try reader.readBool() }
            }
        }
        #expect(thrown?.reason == .invalidBool)
        _ = try reader.readInt()
        _ = try reader.readInt()
        #expect(endFailure(reader)?.reason == .unfinishedList)
        #expect(throws: OahuWriteError.negativeCount) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try? writer.nested { writer throws(OahuWriteError) in
                    var list = try writer.writeListCount([Int32(1)])
                    while writer.nextItem(&list) != nil { try writer.writeCount(-1) }
                }
                writer.writeInt(1)
            }
        }
    }

    // Inside a closure list's item, a record holding a cursor list run to its end.
    @Test func aCursorListFinishedInARecordInsideAClosureListsItemIsLegal() throws {
        let lists: [[Int32]] = [[1, 2], [3]]
        let bytes = try OahuWriter.encode { writer throws(OahuWriteError) in
            try writer.writeList(lists) { writer, items throws(OahuWriteError) in
                try writer.nested { writer throws(OahuWriteError) in
                    var inner = try writer.writeListCount(items)
                    while let item = writer.nextItem(&inner) { writer.writeInt(item) }
                }
            }
        }
        #expect(bytes == [2, 2, 2, 4, 1, 6])
        var reader = OahuReader(bytes)
        let read = try reader.readList { reader throws(OahuFormatError) in
            try reader.nested { reader throws(OahuFormatError) in
                var items: [Int32] = []
                var inner = try reader.readListCount()
                while reader.nextItem(&inner) { items.append(try reader.readInt()) }
                return items
            }
        }
        try reader.ensureEnd()
        #expect(read == lists)
    }

    // Lists of either form inside the other's items, each run to its end, are read and written as they are.
    @Test func listsOfEitherFormNestInsideTheOthersItems() throws {
        let lists: [[Int32]] = [[1, 2], [3]]
        let closureInCursor = try OahuWriter.encode { writer throws(OahuWriteError) in
            var outer = try writer.writeListCount(lists)
            while let items = writer.nextItem(&outer) {
                try writer.writeList(items) { writer, item throws(OahuWriteError) in writer.writeInt(item) }
            }
        }
        let cursorInClosure = try OahuWriter.encode { writer throws(OahuWriteError) in
            try writer.writeList(lists) { writer, items throws(OahuWriteError) in
                var inner = try writer.writeListCount(items)
                while let item = writer.nextItem(&inner) { writer.writeInt(item) }
            }
        }
        #expect(closureInCursor == [2, 2, 2, 4, 1, 6])
        #expect(cursorInClosure == closureInCursor)

        var reader = OahuReader(closureInCursor)
        var read: [[Int32]] = []
        var outer = try reader.readListCount()
        while reader.nextItem(&outer) {
            read.append(try reader.readList { reader throws(OahuFormatError) in try reader.readInt() })
        }
        try reader.ensureEnd()
        reader = OahuReader(cursorInClosure)
        let readBack = try reader.readList { reader throws(OahuFormatError) -> [Int32] in
            var items: [Int32] = []
            var inner = try reader.readListCount()
            while reader.nextItem(&inner) { items.append(try reader.readInt()) }
            return items
        }
        try reader.ensureEnd()
        #expect(read == lists)
        #expect(readBack == lists)
    }

    // A reader put in place inside a list item has no list open, so the item leaves the lists other than it found
    // them and the message is rejected. The item's progress is counted in bytes left, so it is read, not stopped on.
    @Test func aListItemClosureThatPutsAReaderOverTheUnreadRestInPlaceIsRejected() throws {
        // A list of one int, then a boolean. The closure reads the int and puts in place a reader over [1] alone.
        var reader = OahuReader([1, 2, 1])
        let items = try reader.readList { reader throws(OahuFormatError) in
            let item = try reader.readInt()
            reader = OahuReader([1])
            return item
        }
        #expect(items == [1])
        #expect(try reader.readBool())
        #expect(endFailure(reader)?.reason == .unfinishedList)
    }

    @Test func aListItemClosureThatPutsAnotherReaderAtTheSameOffsetInPlaceIsRejected() throws {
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
        #expect(endFailure(reader)?.reason == .unfinishedList)
    }

    // A reader swapped in from inside a value at another depth: each value's exit finds a reader at a depth other
    // than its own, rejects it, and sets its depth back, so neither is dropped inside a value.
    @Test func aValueLeftOnAReaderOtherThanTheOneThatEnteredItIsRejected() throws {
        var reader = OahuReader(chain(3))
        var exits: [OahuFormatError.Reason] = []
        try reader.nested { reader throws(OahuFormatError) in
            #expect(try reader.readBool())
            do throws(OahuFormatError) {
                try reader.nested { reader throws(OahuFormatError) in
                    #expect(try reader.readBool())
                    var other = OahuReader([1])
                    do throws(OahuFormatError) {
                        try other.nested { other throws(OahuFormatError) in swap(&reader, &other) }
                    } catch {
                        exits.append(error.reason)
                        #expect(endFailure(other)?.reason == .unfinishedList)
                    }
                }
            } catch {
                exits.append(error.reason)
            }
        }
        #expect(exits == [.unfinishedList, .unfinishedList])
        #expect(endFailure(reader)?.reason == .unfinishedList)
    }

    @Test func aValueLeftOnAWriterOtherThanTheOneThatEnteredItIsRefused() {
        var innerResult: Result<[UInt8], OahuWriteError>?
        #expect(throws: OahuWriteError.unfinishedList) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try nest(&writer, levels: 2) { writer throws(OahuWriteError) in
                    innerResult = Result { () throws(OahuWriteError) in
                        try OahuWriter.encode { other throws(OahuWriteError) in
                            try other.nested { other throws(OahuWriteError) in swap(&writer, &other) }
                        }
                    }
                }
            }
        }
        #expect(throws: OahuWriteError.unfinishedList) { try innerResult?.get() }
    }

    #if compiler(>=6.2) && os(macOS)
    @Test func aReaderDroppedInsideAValueStopsTheProcess() async {
        // Nothing is thrown out of the test, so only the drop can end it with a failure.
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            var reader = OahuReader([1])
            try? reader.nested { reader throws(OahuFormatError) in reader = OahuReader([1]) }
        }
        expectStop(result, "A reader was dropped inside a record or union value.")
    }

    @Test func aWriterDroppedInsideAValueStopsTheProcess() async {
        // The other call's encode drops the writer swapped in from inside a value.
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            _ = try? OahuWriter.encode { writer throws(OahuWriteError) in
                try writer.nested { writer throws(OahuWriteError) in
                    _ = try? OahuWriter.encode { other throws(OahuWriteError) in swap(&writer, &other) }
                }
            }
        }
        expectStop(result, "A writer was dropped inside a record or union value.")
    }
    #endif

    // An error thrown inside values sets each depth back as it passes, so the reader or writer it leaves is dropped
    // outside every value.
    @Test func aReaderLeftByAnErrorInsideValuesIsDroppedQuietly() {
        let failure = rejection([1, 1, 2]) { reader throws(OahuFormatError) in try readChain(&reader, levels: 3) }
        #expect(failure?.error.reason == .invalidBool)
        // Caught inside the value, and the codec goes on.
        var reader = OahuReader([1, 2])
        try? reader.nested { reader throws(OahuFormatError) in
            #expect(try reader.readBool())
            let second = Result { () throws(OahuFormatError) in try reader.readBool() }
            #expect(throws: OahuFormatError.self) { try second.get() }
        }
    }

    @Test func aWriterLeftByARefusalInsideValuesIsDroppedQuietly() {
        #expect(throws: OahuWriteError.negativeCount) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try nest(&writer, levels: 3) { writer throws(OahuWriteError) in try writer.writeCount(-1) }
            }
        }
        // Caught inside the value, and the codec goes on: encode throws the refusal it recorded.
        #expect(throws: OahuWriteError.tooDeep) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try nest(&writer, levels: 64) { writer throws(OahuWriteError) in
                    try? writer.nested { _ throws(OahuWriteError) in }
                    writer.writeBool(true)
                }
            }
        }
    }

    @Test func acceptedLimitAListCursorRunsOnAnotherReaderWithAListOpenAtItsLevel() throws {
        var first = OahuReader([1, 0])
        var other = OahuReader([1, 0])
        var list = try first.readListCount()
        let otherList = try other.readListCount()
        let began = other.nextItem(&list)
        #expect(began)
        _ = try other.readInt()
        let wentOn = other.nextItem(&list)
        #expect(!wentOn)
        // The cursor ended the other reader's own list in its place, so only the first reader is rejected.
        #expect(endFailure(other) == nil)
        #expect(endFailure(first)?.reason == .unfinishedList)
        _ = consume otherList
    }

    @Test func acceptedLimitAReaderPutInPlaceForOneValueInsideTheDeepestRecordReadsDeeper() throws {
        var reader = OahuReader(chain(65))
        var depth65Read = false
        try readChain(&reader, levels: 64) { reader throws(OahuFormatError) in
            var fresh = OahuReader([1])
            swap(&reader, &fresh)
            try reader.nested { reader throws(OahuFormatError) in depth65Read = try reader.readBool() }
            swap(&reader, &fresh)
            _ = try reader.readBool()
        }
        #expect(depth65Read)
        try reader.ensureEnd()
    }

    @Test func acceptedLimitWritersOfTwoEncodeCallsSwappedOutsideAValueReturnEachOthersBytes() throws {
        var inner: [UInt8] = []
        let outer = try OahuWriter.encode { writer throws(OahuWriteError) in
            writer.writeInt(1)
            inner = try OahuWriter.encode { other throws(OahuWriteError) in
                other.writeInt(2)
                swap(&writer, &other)
            }
        }
        #expect(outer == [4])
        #expect(inner == [2])
    }
}
