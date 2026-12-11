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
