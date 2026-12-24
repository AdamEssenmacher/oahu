import Foundation
import OahuRuntime
import Testing

/// A collection whose `count` says one number and whose iteration gives another.
private struct MiscountedCollection: Collection {
    let count: Int
    let endIndex: Int
    var startIndex: Int { 0 }
    subscript(position: Int) -> Int32 { Int32(position) }
    func index(after index: Int) -> Int { index + 1 }
}

struct CompositeTests {
    @Test func typedCodecsComposeListAndNullableFields() throws {
        let values: [String?] = ["first", nil, "", "last"]
        let bytes = try OahuWriter.encode { writer throws(OahuWriteError) in
            try writer.writeList(values) { writer, value throws(OahuWriteError) in
                try writer.writeNullable(value) { writer, text throws(OahuWriteError) in try writer.writeString(text) }
            }
        }
        #expect(bytes == [4, 1, 5] + Array("first".utf8) + [0, 1, 0, 1, 4] + Array("last".utf8))
        var reader = OahuReader(bytes)
        let read = try reader.readList { reader throws(OahuFormatError) in
            try reader.readNullable { reader throws(OahuFormatError) in try reader.readString() }
        }
        #expect(read == values)
        try reader.ensureEnd()
    }

    @Test func rejectsAnImpossibleCountBeforeCallingTheItemCodec() throws {
        let bytes = try OahuWriter.encode { writer throws(OahuWriteError) in
            writer.writeBool(true)
            try writer.writeCount(Int(Int32.max))
        }
        let failure = try #require(rejection(bytes) { reader throws(OahuFormatError) in
            _ = try reader.readBool()
            _ = try reader.readList { _ throws(OahuFormatError) -> Int in
                Issue.record("The item codec must not run.")
                return 0
            }
        })
        #expect(failure.error.reason == .listCountExceedsBytes)
        #expect(failure.error.offset == 1)
        #expect(failure.remaining == bytes.count - 1)
    }

    @Test func aCountOfTheBytesLeftIsReadUntilAnItemRunsOut() throws {
        // Three items need at least three bytes, which are there, but the third int is cut short.
        let failure = try #require(rejection([3, 2, 4, 0x80]) { reader throws(OahuFormatError) in
            _ = try reader.readList { reader throws(OahuFormatError) in try reader.readInt() }
        })
        #expect(failure.error.reason == .truncatedVarUInt)
        #expect(failure.error.offset == 3)
        #expect(failure.remaining == 1)
    }

    @Test func aMalformedPresenceByteInsideAListIdentifiesThatItem() throws {
        let failure = try #require(rejection([2, 0, 2]) { reader throws(OahuFormatError) in
            _ = try reader.readList { reader throws(OahuFormatError) in
                try reader.readNullable { reader throws(OahuFormatError) in try reader.readBool() }
            }
        })
        #expect(failure.error.reason == .invalidPresence)
        #expect(failure.error.offset == 2)
        #expect(failure.remaining == 1)
    }

    @Test func aListWrittenAndReadInTheCodecsOwnLoopMatchesTheClosureForm() throws {
        let values: [[Int32]] = [[1, -2], [], [300]]
        let bytes = try OahuWriter.encode { writer throws(OahuWriteError) in
            var outer = try writer.writeListCount(values)
            while let items = writer.nextItem(&outer) {
                var inner = try writer.writeListCount(items)
                while let item = writer.nextItem(&inner) { writer.writeInt(item) }
            }
        }
        #expect(bytes == (try OahuWriter.encode { writer throws(OahuWriteError) in
            try writer.writeList(values) { writer, items throws(OahuWriteError) in
                try writer.writeList(items) { writer, item in writer.writeInt(item) }
            }
        }))
        var reader = OahuReader(bytes)
        var outer = try reader.readListCount()
        #expect(outer.count == 3)
        var read: [[Int32]] = []
        while reader.nextItem(&outer) {
            var inner = try reader.readListCount()
            var items: [Int32] = []
            while reader.nextItem(&inner) { items.append(try reader.readInt()) }
            read.append(items)
        }
        #expect(read == values)
        // The cursor stays at its end.
        let again = reader.nextItem(&outer)
        #expect(!again)
        try reader.ensureEnd()
    }

    @Test func theCodecsOwnLoopRejectsAnImpossibleCountAsTheClosureFormDoes() throws {
        let bytes = try OahuWriter.encode { writer throws(OahuWriteError) in
            writer.writeBool(true)
            try writer.writeCount(3)
            writer.writeInt(1)
            writer.writeInt(2)
        }
        let failure = try #require(rejection(bytes) { reader throws(OahuFormatError) in
            _ = try reader.readBool()
            _ = try reader.readListCount()
        })
        #expect(failure.error.reason == .listCountExceedsBytes)
        #expect(failure.error.offset == 1)
        #expect(failure.remaining == bytes.count - 1)
    }

    @Test func aWritingLoopLeftBeforeItsEndRefusesTheMessage() throws {
        // Left after the first of three items.
        #expect(throws: OahuWriteError.unfinishedList) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                var list = try writer.writeListCount([1, 2, 3] as [Int32])
                if let item = writer.nextItem(&list) { writer.writeInt(item) }
            }
        }
        // Every item written, but left before nextItem reported the end.
        #expect(throws: OahuWriteError.unfinishedList) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                var list = try writer.writeListCount([1] as [Int32])
                if let item = writer.nextItem(&list) { writer.writeInt(item) }
            }
        }
        // An empty list never looped over.
        #expect(throws: OahuWriteError.unfinishedList) {
            try OahuWriter.encode { writer throws(OahuWriteError) in _ = try writer.writeListCount([Int32]()) }
        }
    }

    @Test func anInnerListLeftBeforeItsEndRefusesTheMessage() throws {
        let values: [[Int32]] = [[1, 2], [3, 4]]
        #expect(throws: OahuWriteError.unfinishedList) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                var outer = try writer.writeListCount(values)
                while let items = writer.nextItem(&outer) {
                    var inner = try writer.writeListCount(items)
                    if let item = writer.nextItem(&inner) { writer.writeInt(item) }
                }
            }
        }
        // A list left inside a record, after which the message goes on.
        #expect(throws: OahuWriteError.unfinishedList) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try writer.nested { writer throws(OahuWriteError) in
                    var list = try writer.writeListCount([1, 2] as [Int32])
                    if let item = writer.nextItem(&list) { writer.writeInt(item) }
                }
                writer.writeInt(9)
            }
        }
    }

    @Test func aRefusalThatLeavesALoopIsReportedRatherThanTheUnfinishedList() throws {
        // Thrown out of the loop.
        #expect(throws: OahuWriteError.negativeCount) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                var list = try writer.writeListCount([1, -1] as [Int])
                while let item = writer.nextItem(&list) { try writer.writeCount(item) }
            }
        }
        // Caught by the codec, which then leaves the loop.
        #expect(throws: OahuWriteError.intOverflow) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                var list = try writer.writeListCount([1, Int.max, 2])
                while let item = writer.nextItem(&list) {
                    do throws(OahuWriteError) {
                        try writer.writeInt(exactly: item)
                    } catch {
                        break
                    }
                }
            }
        }
    }

    @Test func aListThatEndedIsNotEndedAgain() throws {
        // The second nil from the empty list must not close the unfinished first list.
        #expect(throws: OahuWriteError.unfinishedList) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                var first = try writer.writeListCount([1, 2] as [Int32])
                if let item = writer.nextItem(&first) { writer.writeInt(item) }
                var empty = try writer.writeListCount([Int32]())
                _ = writer.nextItem(&empty)
                _ = writer.nextItem(&empty)
            }
        }
        var reader = OahuReader([2, 2, 4, 0])
        var first = try reader.readListCount()
        _ = reader.nextItem(&first)
        _ = try reader.readInt()
        _ = try reader.readInt()
        var empty = try reader.readListCount()
        _ = reader.nextItem(&empty)
        _ = reader.nextItem(&empty)
        #expect(endFailure(reader)?.reason == .unfinishedList)
    }

    @Test(arguments: [(1, 3), (3, 1), (2, 0)])
    func aCollectionWhoseIterationDisagreesWithItsCountIsRefused(_ count: Int, _ iterated: Int) throws {
        let items = MiscountedCollection(count: count, endIndex: iterated)
        #expect(throws: OahuWriteError.listCountMismatch) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                var list = try writer.writeListCount(items)
                while let item = writer.nextItem(&list) { writer.writeInt(item) }
            }
        }
        #expect(throws: OahuWriteError.listCountMismatch) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try writer.writeList(items) { writer, item in writer.writeInt(item) }
            }
        }
        // writeList throws the refusal where it is called, before the rest of the codec runs.
        var caught: OahuWriteError?
        var after = false
        _ = try? OahuWriter.encode { writer throws(OahuWriteError) in
            do throws(OahuWriteError) {
                try writer.writeList(items) { writer, item in writer.writeInt(item) }
                after = true
            } catch {
                caught = error
            }
        }
        #expect(caught == .listCountMismatch)
        #expect(!after)
        // A count that agrees is written as before.
        let agreeing = MiscountedCollection(count: iterated, endIndex: iterated)
        #expect(try OahuWriter.encode { writer throws(OahuWriteError) in
            try writer.writeList(agreeing) { writer, item in writer.writeInt(item) }
        } == [UInt8(iterated)] + (0..<iterated).map { UInt8($0 * 2) })
    }

    @Test func theClosureFormNeedsNoLoopOfItsOwn() throws {
        let bytes = try OahuWriter.encode { writer throws(OahuWriteError) in
            try writer.writeList([[1, 2], []] as [[Int32]]) { writer, items throws(OahuWriteError) in
                try writer.writeList(items) { writer, item in writer.writeInt(item) }
            }
            try writer.writeList([Int32]()) { writer, item in writer.writeInt(item) }
        }
        #expect(bytes == [2, 2, 2, 4, 0, 0])
        #expect(throws: OahuWriteError.negativeCount) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try writer.writeList([1, -1]) { writer, item throws(OahuWriteError) in try writer.writeCount(item) }
            }
        }
    }

    @Test func aReadingLoopLeftBeforeItsEndIsRejectedByEnsureEnd() throws {
        // A list of two ints and the string "x". Left after the first int, the string reads the second int's byte as
        // its length and ends exactly at the end of the message.
        var reader = OahuReader([2, 2, 2, 1, 0x78])
        var list = try reader.readListCount()
        if reader.nextItem(&list) { #expect(try reader.readInt() == 1) }
        #expect(try reader.readString() == "\u{1}x")
        #expect(reader.remaining == 0)
        let failure = #expect(throws: OahuFormatError.self) { try reader.ensureEnd() }
        #expect(failure?.reason == .unfinishedList)
        #expect(failure?.offset == 5)

        // Bytes left over too: the unfinished list is the cause, so it is reported.
        var short = OahuReader([2, 2, 4])
        var shortList = try short.readListCount()
        if short.nextItem(&shortList) { _ = try short.readInt() }
        #expect(endFailure(short)?.reason == .unfinishedList)
        #expect(endFailure(short)?.offset == 2)
    }

    @Test func aListIsUnfinishedUntilNextItemReportsItsEnd() throws {
        // Every item read, but nextItem not called again.
        var reader = OahuReader([2, 2, 4])
        var list = try reader.readListCount()
        for _ in 0..<2 where reader.nextItem(&list) { _ = try reader.readInt() }
        #expect(endFailure(reader)?.reason == .unfinishedList)
        #expect(endFailure(reader)?.offset == 3)
        let more = reader.nextItem(&list)
        #expect(!more)
        try reader.ensureEnd()

        // An inner list left early while the outer list reaches its end.
        var nested = OahuReader([1, 2, 2, 4])
        var outer = try nested.readListCount()
        while nested.nextItem(&outer) {
            var inner = try nested.readListCount()
            if nested.nextItem(&inner) { _ = try nested.readInt() }
        }
        #expect(endFailure(nested)?.reason == .unfinishedList)
        // An empty list never looped over.
        var empty = OahuReader([0])
        _ = try empty.readListCount()
        #expect(endFailure(empty)?.reason == .unfinishedList)
        #expect(endFailure(empty)?.offset == 1)
        #expect(endFailure(nested)?.offset == 3)
    }

    @Test func aMalformedItemThrownOutOfTheLoopIsReportedRatherThanTheUnfinishedList() throws {
        let failure = try #require(rejection([2, 2, 0x80]) { reader throws(OahuFormatError) in
            var list = try reader.readListCount()
            while reader.nextItem(&list) { _ = try reader.readInt() }
            try reader.ensureEnd()
        })
        #expect(failure.error.reason == .truncatedVarUInt)
        #expect(failure.error.offset == 2)
    }

    @Test func theClosureFormReadsWithoutALoopOfItsOwn() throws {
        var reader = OahuReader([2, 2, 2, 4, 0, 0])
        let read = try reader.readList { reader throws(OahuFormatError) in
            try reader.readList { reader throws(OahuFormatError) in try reader.readInt() }
        }
        #expect(read == [[1, 2], []])
        #expect(try reader.readList { reader throws(OahuFormatError) in try reader.readInt() } == [])
        try reader.ensureEnd()
    }

    @Test func indexesRoundTripInTheirShortestFormAndReadLongerForms() throws {
        let bytes = try OahuWriter.encode { writer throws(OahuWriteError) in
            writer.writeIndex(0, count: 1)
            writer.writeIndex(128, count: 129)
        }
        #expect(bytes == [0, 0x80, 1])
        var reader = OahuReader(bytes + [0x80, 0])
        #expect(try reader.readIndex(count: 1) == 0)
        #expect(try reader.readIndex(count: 129) == 128)
        #expect(try reader.readIndex(count: 3) == 0)
        try reader.ensureEnd()
    }

    @Test(arguments: [([UInt8]([3]), 3), ([0x80, 0x80, 0x80, 0x80, 0x10], 3), ([0x80, 1], 128)])
    func anIndexThatIsNotBelowTheCountIsRejectedAtItsStart(_ index: [UInt8], _ count: Int) throws {
        let failure = try #require(rejection([1] + index) { reader throws(OahuFormatError) in
            _ = try reader.readBool()
            _ = try reader.readIndex(count: count)
        })
        #expect(failure.error.reason == .indexOutOfRange)
        #expect(failure.error.offset == 1)
        #expect(failure.remaining == index.count)
    }

    @Test func aMalformedIndexIsRejectedForItsVariableLengthInteger() throws {
        let failure = try #require(rejection([0x80]) { reader throws(OahuFormatError) in
            _ = try reader.readIndex(count: 3)
        })
        #expect(failure.error.reason == .truncatedVarUInt)
        #expect(failure.error.offset == 0)
    }

    #if compiler(>=6.2) && os(macOS)
    @Test func anItemCodecThatReadsNothingStopsTheProcess() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            var reader = OahuReader([1, 0])
            _ = try? reader.readList { _ throws(OahuFormatError) in 0 }
        }
        expectStop(result, "A list item must consume at least one byte.")
    }

    @Test func anItemCodecThatWritesNothingStopsTheProcess() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            _ = try? OahuWriter.encode { writer throws(OahuWriteError) in
                try writer.writeList([0]) { _, _ throws(OahuWriteError) in }
            }
        }
        expectStop(result, "A list item must occupy at least one byte.")
    }

    // The last item is checked by the call to nextItem that ends the loop, an earlier one by the call after it.
    @Test func anItemOfTheCodecsOwnLoopThatReadsNothingStopsTheProcess() async {
        let first = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            var reader = OahuReader([1, 0])
            var list = try reader.readListCount()
            while reader.nextItem(&list) {}
        }
        expectStop(first, "A list item must consume at least one byte.")
        let second = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            var reader = OahuReader([2, 0, 0])
            var list = try reader.readListCount()
            _ = reader.nextItem(&list)
            _ = reader.nextItem(&list)
        }
        expectStop(second, "A list item must consume at least one byte.")
    }

    // A cursor is checked against the reader's innermost open list, not against the reader that made it: one used
    // where another reader has a list open at its level is CodecMisuseTests' accepted limit.
    @Test func aCursorUsedWithAnotherReaderWithNoListOpenIsRejected() throws {
        // The cursor ends there, and both readers are rejected.
        var first = OahuReader([0])
        var other = OahuReader([])
        var list = try first.readListCount()
        let otherWentOn = other.nextItem(&list)
        #expect(!otherWentOn)
        #expect(endFailure(other)?.reason == .unfinishedList)
        #expect(endFailure(first)?.reason == .unfinishedList)
    }

    @Test func aCursorUsedWithAnotherCallsWriterRefusesThatWritersMessage() throws {
        var otherResult: Result<[UInt8], OahuWriteError>?
        #expect(throws: OahuWriteError.unfinishedList) {
            try OahuWriter.encode { first throws(OahuWriteError) in
                var list = try first.writeListCount([Int32(1)])
                otherResult = Result { () throws(OahuWriteError) in
                    try OahuWriter.encode { other throws(OahuWriteError) in
                        #expect(other.nextItem(&list) == nil)
                        other.writeBool(true)
                    }
                }
                // The list ended on the other writer, so the first is left with it open.
                #expect(first.nextItem(&list) == nil)
            }
        }
        #expect(throws: OahuWriteError.unfinishedList) { try otherResult?.get() }
    }

    @Test func anItemOfTheCodecsOwnLoopThatWritesNothingStopsTheProcess() async {
        let first = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            _ = try? OahuWriter.encode { writer throws(OahuWriteError) in
                var list = try writer.writeListCount([0])
                while writer.nextItem(&list) != nil {}
            }
        }
        expectStop(first, "A list item must occupy at least one byte.")
        let second = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            _ = try? OahuWriter.encode { writer throws(OahuWriteError) in
                var list = try writer.writeListCount([0, 1])
                _ = writer.nextItem(&list)
                _ = writer.nextItem(&list)
            }
        }
        expectStop(second, "A list item must occupy at least one byte.")
    }

    @Test func theWriterStopsAtAnUndeclaredIndex() async {
        let first = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            _ = try? OahuWriter.encode { writer throws(OahuWriteError) in writer.writeIndex(-1, count: 3) }
        }
        expectStop(first, "An index must be below the number of values or cases.")
        let second = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            _ = try? OahuWriter.encode { writer throws(OahuWriteError) in writer.writeIndex(3, count: 3) }
        }
        expectStop(second, "An index must be below the number of values or cases.")
    }

    @Test func aTypeWithNoValuesStopsTheReader() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            var reader = OahuReader([0])
            _ = try? reader.readIndex(count: 0)
        }
        expectStop(result, "An enum or union has at least one value or case.")
    }
    #endif
}
