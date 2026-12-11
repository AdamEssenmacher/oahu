import OahuRuntime
import Testing

struct StringTests {
    @Test func stringsBetweenFieldsPreserveTheirUTF8() throws {
        let values = ["", "\u{feff}a\0b", "\u{e9}", "e\u{301}", "😀"]
        let message = try OahuWriter.encode { writer throws(OahuWriteError) in
            writer.writeBool(true)
            for text in values { try writer.writeString(text) }
            writer.writeLong(-65)
        }
        try message.withUnsafeBytes { buffer in
            var reader = OahuReader(buffer)
            #expect(try reader.readBool())
            for expected in values {
                let actual = try reader.readString()
                #expect(actual.utf8.elementsEqual(expected.utf8))
            }
            #expect(try reader.readLong() == -65)
            try reader.ensureEnd()
        }
    }

    @Test(arguments: [16_383, 16_384])
    func multibyteTextCrossesTheThreeByteLengthBoundary(_ length: Int) throws {
        let text = String(repeating: "é", count: length / 2) + (length.isMultiple(of: 2) ? "" : "x")
        let prefix: [UInt8] = length == 16_383 ? [0xff, 0x7f] : [0x80, 0x80, 1]
        let message = try OahuWriter.encode { writer throws(OahuWriteError) in
            try writer.writeString(text)
        }
        try message.withUnsafeBytes { buffer in
            #expect(buffer.starts(with: prefix))
            #expect(buffer.dropFirst(prefix.count).elementsEqual(text.utf8))
            var reader = OahuReader(buffer)
            let actual = try reader.readString()
            #expect(actual.utf8.elementsEqual(text.utf8))
            try reader.ensureEnd()
        }
    }

    @Test func acceptsANonminimalLengthAndStopsAtTheFieldBoundary() throws {
        let bytes: [UInt8] = [0x81, 0, 0x61, 0xff]
        try bytes.withUnsafeBytes { buffer throws in
            var reader = OahuReader(buffer)
            #expect(try reader.readString() == "a")
            #expect(reader.remaining == 1)
        }
    }

    @Test func utf8SequenceCannotUseAContinuationByteFromTheNextField() throws {
        let bytes: [UInt8] = [1, 1, 0xc3, 0xa9]
        try bytes.withUnsafeBytes { buffer throws in
            var reader = OahuReader(buffer)
            #expect(try reader.readBool())
            do throws(OahuFormatError) {
                _ = try reader.readString()
                Issue.record("Accepted a UTF-8 sequence cut short by the string length")
            } catch {
                #expect(error.reason == .invalidUTF8)
                #expect(error.offset == 1)
                #expect(reader.remaining == 3)
            }
        }
    }
}
