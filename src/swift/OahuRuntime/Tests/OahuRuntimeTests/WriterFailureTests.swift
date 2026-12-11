import Foundation
import OahuRuntime
import Testing

struct WriterFailureTests {
    @Test func encodeReturnsTheWholeMessage() throws {
        let bytes = try OahuWriter.encode { writer throws(OahuWriteError) in
            writer.writeBool(true)
            try writer.writeList([1, 2] as [Int32]) { writer, number throws(OahuWriteError) in writer.writeInt(number) }
        }
        #expect(bytes == [1, 2, 2, 4])
    }

    @Test func catchingAnInvalidIndexCannotCompleteAPartiallyWrittenBatch() {
        #expect(throws: OahuWriteError.negativeCount) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try? writer.writeBatch([ListOp.clear, .insert(index: -1, item: "row")], key: { $0 }) {
                    writer, row throws(OahuWriteError) in try writer.writeString(row)
                }
            }
        }
    }

    @Test func catchingAPrimitiveRefusalAlsoInvalidatesTheMessage() {
        #expect(throws: OahuWriteError.negativeCount) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                writer.writeBool(true)
                try? writer.writeCount(-1)
            }
        }
    }

    @Test func catchingAnItemCodecErrorCannotCompleteTheList() {
        // A codec's own refusal, such as an undeclared enum value, after part of the item was written.
        #expect(throws: OahuWriteError.intOverflow) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try? writer.writeList(["item"]) { writer, value throws(OahuWriteError) in
                    try writer.writeString(value)
                    throw .intOverflow
                }
            }
        }
    }

    @Test func anItemThatCaughtARefusalBeforeWritingAnythingThrowsIt() {
        // Without the refusal, an item that writes no bytes stops the process.
        #expect(throws: OahuWriteError.negativeCount) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try writer.writeList([1]) { writer, _ throws(OahuWriteError) in try? writer.writeCount(-1) }
            }
        }
    }

    @Test func aRowThatCaughtARefusalBeforeWritingAnythingThrowsIt() {
        #expect(throws: OahuWriteError.negativeCount) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try writer.writeBatch([ListOp.insert(index: 0, item: "row")], key: { $0 }) {
                    writer, _ throws(OahuWriteError) in try? writer.writeCount(-1)
                }
            }
        }
    }

    @Test func restoringACopyOfTheWriterKeepsTheRefusal() {
        #expect(throws: OahuWriteError.negativeCount) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                let saved = writer
                try? writer.writeCount(-1)
                writer = saved
                writer.writeBool(true)
            }
        }
    }

    @Test func swappingInAnotherCallsWriterKeepsTheRefusal() {
        #expect(throws: OahuWriteError.negativeCount) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try? writer.writeCount(-1)
                _ = try? OahuWriter.encode { inner throws(OahuWriteError) in swap(&writer, &inner) }
                writer.writeBool(true)
            }
        }
    }

    @Test func anotherCallsWriterInPlaceOfItsOwnRefusesTheMessage() {
        // The refusal goes to the other call's writer, so only the writer's identity shows the message is not this one.
        #expect(throws: OahuWriteError.foreignWriter) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                _ = try? OahuWriter.encode { inner throws(OahuWriteError) in swap(&writer, &inner) }
                try? writer.writeCount(-1)
                writer.writeBool(true)
            }
        }
    }

    @Test func restoringACopyFromBeforeAListCannotHideTheUnfinishedList() {
        #expect(throws: OahuWriteError.unfinishedList) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                let saved = writer
                var list = try writer.writeListCount([Int32(1), 2])
                if let item = writer.nextItem(&list) { writer.writeInt(item) }
                writer = saved
                writer.writeBool(true)
            }
        }
    }

    // Issue 609: a restored copy brought back its own count of open lists, so a list could be ended twice, or one
    // ended in place of another. The count is the call's, and each cursor ends once.
    @Test func aListEndedAfterARestoreCannotCancelAnotherLeftEarly() {
        #expect(throws: OahuWriteError.unfinishedList) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                let saved = writer
                var first = try writer.writeListCount([Int32(1)])
                writer = saved
                while let item = writer.nextItem(&first) { writer.writeInt(item) }
                var second = try writer.writeListCount([Int32(1), 2])
                if let item = writer.nextItem(&second) { writer.writeInt(item) }
            }
        }
    }

    @Test func anEmptyListEndedAfterARestoreCannotEndAnotherList() {
        #expect(throws: OahuWriteError.unfinishedList) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                let saved = writer
                var empty = try writer.writeListCount([Int32]())
                writer = saved
                let other = try writer.writeListCount([Int32(1)])
                _ = consume other
                _ = writer.nextItem(&empty)
            }
        }
    }

    @Test func restoringACopyFromInsideAListThatHasEndedIsRefused() {
        // The copy's bytes hold the count and the first item of two.
        #expect(throws: OahuWriteError.unfinishedList) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                var saved = writer
                var list = try writer.writeListCount([Int32(1), 2])
                var written = 0
                while let item = writer.nextItem(&list) {
                    writer.writeInt(item)
                    written += 1
                    if written == 1 { saved = writer }
                }
                writer = saved
            }
        }
    }

    @Test func restoringACopyFromBeforeAListsCountAndEndingItsLoopIsRefused() {
        // The bytes hold the list's item without its count.
        #expect(throws: OahuWriteError.unfinishedList) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                let saved = writer
                var list = try writer.writeListCount([Int32(7)])
                writer = saved
                while let item = writer.nextItem(&list) { writer.writeInt(item) }
            }
        }
    }

    @Test func restoringACopyFromBeforeAWholeListIsAccepted() throws {
        let bytes = try OahuWriter.encode { writer throws(OahuWriteError) in
            let saved = writer
            var list = try writer.writeListCount([Int32(1), 2])
            while let item = writer.nextItem(&list) { writer.writeInt(item) }
            writer = saved
            writer.writeBool(true)
        }
        #expect(bytes == [1])
    }

    @Test func anItemThatRestoredACopyAfterACaughtRefusalEndsItsListWithTheRefusal() {
        var items = 0
        let encoded = Result { () throws(OahuWriteError) in
            try OahuWriter.encode { writer throws(OahuWriteError) in
                var list = try writer.writeListCount([Int.max, 1])
                while let item = writer.nextItem(&list) {
                    items += 1
                    let saved = writer
                    try? writer.writeInt(exactly: item)
                    writer = saved
                }
            }
        }
        #expect(items == 1)
        #expect(throws: OahuWriteError.intOverflow) { try encoded.get() }
    }

    @Test func anItemThatRestoredACopyFromInsideItselfIsWritten() throws {
        let bytes = try OahuWriter.encode { writer throws(OahuWriteError) in
            var list = try writer.writeListCount([Int32(1), 2])
            while let item = writer.nextItem(&list) {
                writer.writeInt(item)
                let saved = writer
                writer.writeBool(true)
                writer = saved
            }
        }
        #expect(bytes == [2, 2, 4])
    }

    @Test func anotherCallsWriterInPlaceOfItsOwnWithAListOpenIsForeignNotUnfinished() {
        #expect(throws: OahuWriteError.foreignWriter) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                let list = try writer.writeListCount([Int32(1)])
                _ = consume list
                _ = try? OahuWriter.encode { inner throws(OahuWriteError) in swap(&writer, &inner) }
            }
        }
        // A refusal of the message's own comes first.
        #expect(throws: OahuWriteError.negativeCount) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                let list = try writer.writeListCount([Int32(1)])
                _ = consume list
                try? writer.writeCount(-1)
                _ = try? OahuWriter.encode { inner throws(OahuWriteError) in swap(&writer, &inner) }
            }
        }
    }

    @Test func anItemThatLeavesAnotherCallsWriterInPlaceRefusesTheMessage() {
        // The other writer holds two bytes, so the item seems to have written some.
        var caught: OahuWriteError?
        let encoded = Result { () throws(OahuWriteError) in
            try OahuWriter.encode { writer throws(OahuWriteError) in
                do throws(OahuWriteError) {
                    try writer.writeList([Int32(1)]) { writer, item throws(OahuWriteError) in
                        _ = try? OahuWriter.encode { inner throws(OahuWriteError) in
                            inner.writeInt(item)
                            inner.writeInt(item)
                            swap(&writer, &inner)
                        }
                    }
                } catch {
                    caught = error
                }
            }
        }
        #expect(caught == .foreignWriter)
        #expect(throws: OahuWriteError.foreignWriter) { try encoded.get() }
        // A refusal of the message's own comes first.
        #expect(throws: OahuWriteError.negativeCount) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try? writer.writeCount(-1)
                try writer.writeList([Int32(1)]) { writer, item throws(OahuWriteError) in
                    _ = try? OahuWriter.encode { inner throws(OahuWriteError) in
                        inner.writeInt(item)
                        inner.writeInt(item)
                        swap(&writer, &inner)
                    }
                }
            }
        }
    }

    // A closure that throws out of writeList, or an error thrown out of a codec's own loop, is the message's refusal:
    // encode throws it, and no list is left open for the writer the codec goes on with.
    @Test func aListLeftByAnErrorIsRefusedWithThatError() {
        #expect(throws: OahuWriteError.intOverflow) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try? writer.writeList([Int.max]) { writer, item throws(OahuWriteError) in try writer.writeInt(exactly: item) }
                writer.writeBool(true)
            }
        }
        #expect(throws: OahuWriteError.intOverflow) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                do throws(OahuWriteError) {
                    var list = try writer.writeListCount([Int.max])
                    while let item = writer.nextItem(&list) { try writer.writeInt(exactly: item) }
                } catch {}
                writer.writeBool(true)
            }
        }
    }

    @Test func restoringAShallowerCopyAtTheDepthLimitCannotGoDeeper() {
        let encoded = Result { () throws(OahuWriteError) in
            try OahuWriter.encode { writer throws(OahuWriteError) in
                writer.writeBool(true)
                let saved = writer
                try nest(&writer, levels: 64) { writer throws(OahuWriteError) in
                    writer = saved
                    #expect(throws: OahuWriteError.tooDeep) { try writer.nested { _ throws(OahuWriteError) in } }
                }
            }
        }
        #expect(throws: OahuWriteError.tooDeep) { try encoded.get() }
    }

    @Test func restoringACopyInsideNestedLeavesTheDepthBalanced() throws {
        func restoreThenNest(_ levels: Int) throws(OahuWriteError) -> [UInt8] {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                let saved = writer
                try writer.nested { writer throws(OahuWriteError) in writer = saved }
                try nest(&writer, levels: levels) { writer throws(OahuWriteError) in writer.writeBool(true) }
            }
        }
        #expect(try restoreThenNest(64) == [1])
        #expect(throws: OahuWriteError.tooDeep) { try restoreThenNest(65) }
    }

    @Test func aRefusalInAnotherEncodeCallDoesNotRefuseThisMessage() throws {
        let bytes = try OahuWriter.encode { writer throws(OahuWriteError) in
            _ = try? OahuWriter.encode { inner throws(OahuWriteError) in try inner.writeCount(-1) }
            writer.writeBool(true)
        }
        #expect(bytes == [1])
    }

    @Test func theFirstRefusalIsTheOneReported() {
        #expect(throws: OahuWriteError.tooDeep) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try? writer.writeNullable(Int32(1)) { _, _ throws(OahuWriteError) in throw .tooDeep }
                try? writer.writeCount(-1)
                try writer.writeCount(Int(Int32.max) + 1)
            }
        }
    }

    @Test func aRefusalPropagatesThroughEveryEnclosingValue() {
        #expect(throws: OahuWriteError.instantOutOfRange) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                // The presence byte and the list's count are written before the refusal, and encode returns neither.
                try? writer.nested { writer throws(OahuWriteError) in
                    try writer.writeNullable([Date(timeIntervalSinceReferenceDate: 1e12)]) { writer, dates throws(OahuWriteError) in
                        try writer.writeList(dates) { writer, date throws(OahuWriteError) in try writer.writeInstant(date) }
                    }
                }
            }
        }
    }
}

/// Enters `levels` nested values, then runs `innermost`.
private func nest(
    _ writer: inout OahuWriter, levels: Int, _ innermost: (inout OahuWriter) throws(OahuWriteError) -> Void
) throws(OahuWriteError) {
    guard levels > 0 else { return try innermost(&writer) }
    try writer.nested { writer throws(OahuWriteError) in try nest(&writer, levels: levels - 1, innermost) }
}
