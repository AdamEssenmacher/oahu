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
        var writer = OahuWriter()
        #expect(throws: OahuWriteError.instantOutOfRange) {
            try writer.nested { writer throws(OahuWriteError) in
                try writer.writeNullable([Date(timeIntervalSinceReferenceDate: 1e12)]) { writer, dates throws(OahuWriteError) in
                    try writer.writeList(dates) { writer, date throws(OahuWriteError) in try writer.writeInstant(date) }
                }
            }
        }
        // The presence byte and the list's count were written, but the writer no longer lends them.
        #expect(throws: OahuWriteError.instantOutOfRange) { try writer.withUnsafeBytes { Array($0) } }
    }
}
