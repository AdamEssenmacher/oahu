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

    @Test func aReaderDroppedInsideAValueStopsTheProcess() async {
        // Nothing is thrown out of the test, so only the drop can end it with a failure.
        await #expect(processExitsWith: .failure) {
            var reader = OahuReader([1])
            try? reader.nested { reader throws(OahuFormatError) in reader = OahuReader([1]) }
        }
    }

    @Test func aWriterDroppedInsideAValueStopsTheProcess() async {
        // The other call's encode drops the writer swapped in from inside a value.
        await #expect(processExitsWith: .failure) {
            _ = try? OahuWriter.encode { writer throws(OahuWriteError) in
                try writer.nested { writer throws(OahuWriteError) in
                    _ = try? OahuWriter.encode { other throws(OahuWriteError) in swap(&writer, &other) }
                }
            }
        }
    }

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
