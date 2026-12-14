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

/// Batch operations whose `count` says one number and whose iteration gives another, each a `.clear`, and whose
/// `isEmpty` may say a third thing.
private struct MiscountedOperations: Collection {
    let count: Int
    let endIndex: Int
    var claimsEmpty: Bool?
    var startIndex: Int { 0 }
    var isEmpty: Bool { claimsEmpty ?? (endIndex == 0) }
    subscript(position: Int) -> ListOp<Row> { .clear }
    func index(after index: Int) -> Int { index + 1 }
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
        #expect(throws: refusal) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try writer.writeBatch([.clear, operation], key: \.key) { _, _ throws(OahuWriteError) in
                    Issue.record("The row codec must not run.")
                }
            }
        }
        #expect(throws: refusal) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try? writer.writeBatch([operation], key: \.key, writeRow)
            }
        }
    }

    // raf:d12192f992, raf:12aa5a049f: the count is written first, so operations that disagree with it are refused as
    // a list's items are, `.listCountMismatch`, rather than leaving a message whose batch the reader refuses; none
    // iterated against a count above zero is such a disagreement, whatever `isEmpty` says.
    @Test(arguments: [(2, 1), (1, 2), (2, 0)])
    func operationsWhoseIterationDisagreesWithTheirCountAreRefused(_ count: Int, _ iterated: Int) throws {
        let operations = MiscountedOperations(count: count, endIndex: iterated)
        #expect(throws: OahuWriteError.listCountMismatch) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try writer.writeBatch(operations, key: \.key, writeRow)
            }
        }
        // writeBatch throws the refusal where it is called, before the rest of the codec runs.
        var after = false
        _ = try? OahuWriter.encode { writer throws(OahuWriteError) in
            try writer.writeBatch(operations, key: \.key, writeRow)
            after = true
        }
        #expect(!after)
        guard iterated > 0 else { return }
        let agreeing = MiscountedOperations(count: iterated, endIndex: iterated)
        #expect(try OahuWriter.encode { writer throws(OahuWriteError) in
            try writer.writeBatch(agreeing, key: \.key, writeRow)
        } == [UInt8(iterated)] + Array(repeating: 4, count: iterated))
    }

    // raf:12aa5a049f, issue 794: a count of zero is an empty batch, refused before any byte, whatever `isEmpty` and
    // iteration say: `[0]`, which the reader refuses, is never encoded.
    @Test(arguments: [(0, 0, false), (0, 1, nil), (0, 1, true)] as [(Int, Int, Bool?)])
    func aCountOfZeroIsAnEmptyBatch(_ count: Int, _ iterated: Int, _ claimsEmpty: Bool?) {
        let operations = MiscountedOperations(count: count, endIndex: iterated, claimsEmpty: claimsEmpty)
        #expect(throws: OahuWriteError.emptyBatch) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try writer.writeBatch(operations, key: \.key, writeRow)
            }
        }
    }

    // A count above zero with `isEmpty` true is not an empty batch: the operations are written.
    @Test func isEmptyIsNotConsulted() throws {
        let operations = MiscountedOperations(count: 1, endIndex: 1, claimsEmpty: true)
        #expect(try OahuWriter.encode { writer throws(OahuWriteError) in
            try writer.writeBatch(operations, key: \.key, writeRow)
        } == [1, 4])
    }

    @Test func refusesAnEmptyBatch() {
        #expect(throws: OahuWriteError.emptyBatch) {
            try OahuWriter.encode { writer throws(OahuWriteError) in
                try writer.writeBatch([ListOp<Row>](), key: \.key, writeRow)
            }
        }
    }
}
