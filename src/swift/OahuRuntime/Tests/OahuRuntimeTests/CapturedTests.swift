import Foundation
import Testing

@testable import OahuRuntime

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

private func readInt(_ reader: inout OahuReader) throws(OahuFormatError) -> Int32 { try reader.readInt() }

private func base64(_ write: (inout OahuWriter) throws(OahuWriteError) -> Void) throws -> String {
    Data(try OahuWriter.encode(write)).base64EncodedString()
}

private func batch(_ operations: [ListOp<Row>]) throws -> String {
    try base64 { (writer: inout OahuWriter) throws(OahuWriteError) in
        try writer.writeBatch(operations, key: { $0.key }, writeRow)
    }
}

private func message(_ body: () throws(CapturedValueError) -> Void) -> String? {
    do throws(CapturedValueError) {
        try body()
        return nil
    } catch {
        return error.message
    }
}

// The values a generated preview catalog carries, decoded as `_OahuCaptured` decodes them.
struct CapturedTests {
    @Test func aValueIsTheWholeMessage() throws {
        let text = try base64 { (writer: inout OahuWriter) throws(OahuWriteError) in writer.writeInt(-42) }

        #expect(_OahuCaptured.value(text, read: readInt) == -42)
    }

    @Test func aValueWithBytesLeftOverOrNotBase64DoesNotDecode() throws {
        let two = try base64 { (writer: inout OahuWriter) throws(OahuWriteError) in
            writer.writeInt(1)
            writer.writeInt(2)
        }

        #expect(message { () throws(CapturedValueError) in _ = try _OahuCaptured.decodeValue(two, read: readInt) }?.hasPrefix("A preview's value does not decode: ") == true)
        #expect(message { () throws(CapturedValueError) in _ = try _OahuCaptured.decodeValue("not base64!", read: readInt) } == "A preview's value is not base64.")
    }

    @Test func aReplayIsItsRowsInOrder() throws {
        let rows = [Row(key: "a", title: "A"), Row(key: "b", title: "B")]
        let replay = try batch([.clear, .insert(index: 0, item: rows[0]), .insert(index: 1, item: rows[1])])

        #expect(_OahuCaptured.rows(replay, readRow: readRow) == rows)
        #expect(_OahuCaptured.rows(try batch([.clear]), readRow: readRow) == [])
    }

    // Anything but a clear and an insert of each row at the end is no replay.
    @Test(arguments: [
        [ListOp<Row>.insert(index: 0, item: Row(key: "a", title: "A"))],
        [.clear, .insert(index: 0, item: Row(key: "a", title: "A")), .insert(index: 0, item: Row(key: "b", title: "B"))],
        [.clear, .remove(index: 0)],
    ])
    fileprivate func anyOtherBatchIsNoReplay(_ operations: [ListOp<Row>]) throws {
        let text = try batch(operations)

        #expect(message { () throws(CapturedValueError) in _ = try _OahuCaptured.decodeRows(text, readRow: readRow) } ==
            "A preview's keyed list is not a replay: a clear, then an insert of each row at the end.")
    }

    #if compiler(>=6.2) && os(macOS)
    @Test func aValueThatDoesNotDecodeEndsTheProcess() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            _ = _OahuCaptured.value("not base64!", read: readInt)
        }
        expectStop(result, "A preview's value is not base64.")
    }

    @Test func rowsThatDoNotDecodeEndTheProcess() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            _ = _OahuCaptured.rows("not base64!", readRow: readRow)
        }
        expectStop(result, "A preview's value is not base64.")
    }
    #endif
}
