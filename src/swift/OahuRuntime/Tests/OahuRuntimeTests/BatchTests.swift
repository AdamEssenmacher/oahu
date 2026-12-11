import OahuRuntime
import Testing

private struct Row: Equatable {
    let key: String
    let title: String
}

private func writeRow(_ writer: inout OahuWriter, _ row: Row) throws(OahuWriteError) {
    try writer.nested { writer throws(OahuWriteError) in
        try writer.writeString(row.key)
        try writer.writeString(row.title)
    }
}

private func readRow(_ reader: inout OahuReader) throws(OahuFormatError) -> Row {
    try reader.nested { reader throws(OahuFormatError) in
        Row(key: try reader.readString(), title: try reader.readString())
    }
}

struct BatchTests {
    @Test func replayAndChangesUseTheSameTypedRowCodec() throws {
        let operations: [ListOp<Row>] = [
            .clear,
            .insert(index: 0, item: Row(key: "🍍", title: "First")),
            .insert(index: 1, item: Row(key: "", title: "Second")),
            .move(from: 0, to: 1),
            .replace(index: 1, item: Row(key: "\u{FFFD}", title: "Edited")),
            .remove(index: 0),
        ]
        let bytes = try OahuWriter.encode { writer throws(OahuWriteError) in
            try writer.writeBatch(operations, key: \.key, writeRow)
        }
        var reader = OahuReader(bytes)
        #expect(try reader.readBatch(readRow) == operations)
        try reader.ensureEnd()
    }

    @Test func aLargeIndexTakesMoreThanOneByte() throws {
        let bytes = try OahuWriter.encode { writer throws(OahuWriteError) in
            try writer.writeBatch([ListOp<Row>.remove(index: 128)], key: \.key, writeRow)
        }
        #expect(bytes == [1, 1, 0x80, 1])
    }

    @Test func aMalformedSecondTagReportsItsOwnOffset() throws {
        let failure = try #require(rejection([2, 4, 5]) { reader throws(OahuFormatError) in
            _ = try reader.readBatch(readRow)
        })
        #expect(failure.error.reason == .tagOutOfRange)
        #expect(failure.error.offset == 2)
        #expect(failure.remaining == 1)
    }

    @Test(arguments: [
        ([UInt8]([0, 4]), OahuFormatError.Reason.emptyBatch),
        ([2, 4], .batchCountExceedsBytes),
        ([0x80, 0x80, 0x80, 0x80, 8], .countTooLarge),
    ])
    func rejectsABadCountBeforeAnyOperation(_ bytes: [UInt8], _ reason: OahuFormatError.Reason) throws {
        let failure = try #require(rejection([1] + bytes) { reader throws(OahuFormatError) in
            _ = try reader.readBool()
            _ = try reader.readBatch { _ throws(OahuFormatError) -> Row in
                Issue.record("The row codec must not run.")
                return Row(key: "", title: "")
            }
        })
        #expect(failure.error.reason == reason)
        #expect(failure.error.offset == 1)
        #expect(failure.remaining == bytes.count)
    }

    @Test func aMalformedRowIdentifiesTheRowsOwnField() throws {
        // An insert at 0 whose row has a key and then a title cut short.
        let failure = try #require(rejection([1, 0, 0, 1, 0x61, 3, 0x62]) { reader throws(OahuFormatError) in
            _ = try reader.readBatch(readRow)
        })
        #expect(failure.error.reason == .stringLengthExceedsBytes)
        #expect(failure.error.offset == 5)
        #expect(failure.remaining == 2)
    }

    @Test func decodingLeavesValidationAgainstTheCurrentListToTheConnection() throws {
        let operations: [ListOp<Row>] = [.clear, .remove(index: 0), .move(from: 5, to: 9)]
        let bytes = try OahuWriter.encode { writer throws(OahuWriteError) in
            try writer.writeBatch(operations, key: \.key, writeRow)
        }
        var reader = OahuReader(bytes)
        #expect(try reader.readBatch(readRow) == operations)
        try reader.ensureEnd()
    }

    @Test(arguments: [
        (ListOp.insert(index: 0, item: Row(key: "a\u{0}b", title: "Bad key")), OahuWriteError.invalidRowKey),
        (.replace(index: 0, item: Row(key: "\u{0}", title: "")), .invalidRowKey),
        (.insert(index: -1, item: Row(key: "a", title: "")), .negativeCount),
        (.replace(index: Int(Int32.max) + 1, item: Row(key: "a", title: "")), .countTooLarge),
        (.remove(index: -1), .negativeCount),
        (.move(from: 0, to: -1), .negativeCount),
    ])
    fileprivate func refusesAnOperationBeforeItsRowCodecRuns(_ operation: ListOp<Row>, _ refusal: OahuWriteError) {
        var writer = OahuWriter()
        #expect(throws: refusal) {
            try writer.writeBatch([.clear, operation], key: \.key) { _, _ throws(OahuWriteError) in
                Issue.record("The row codec must not run.")
            }
        }
        #expect(throws: refusal) { try writer.withUnsafeBytes { Array($0) } }
        #expect(throws: refusal) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try? writer.writeBatch([operation], key: \.key, writeRow)
            }
        }
    }

    @Test func refusesAnEmptyBatch() {
        var writer = OahuWriter()
        #expect(throws: OahuWriteError.emptyBatch) {
            try writer.writeBatch([ListOp<Row>](), key: \.key, writeRow)
        }
        #expect(throws: OahuWriteError.emptyBatch) { try writer.withUnsafeBytes { Array($0) } }
    }
}
