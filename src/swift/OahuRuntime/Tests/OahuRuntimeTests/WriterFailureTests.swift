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
