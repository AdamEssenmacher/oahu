import OahuRuntime
import Testing

struct IntegerTests {
    @Test func codecsShareOneCursorAcrossFields() throws {
        var writer = OahuWriter()
        writer.writeVarUInt(300)
        try writer.writeCount(0)
        writer.writeVarUInt(.max)
        try writer.writeCount(Int(Int32.max))

        try writer.withUnsafeBytes { buffer in
            var reader = OahuReader(buffer)
            #expect(try reader.readVarUInt() == 300)
            #expect(try reader.readCount() == 0)
            #expect(try reader.readVarUInt() == .max)
            #expect(try reader.readCount() == Int(Int32.max))
            try reader.ensureEnd()
        }
    }

    @Test(arguments: [
        ([UInt8](), OahuFormatError.Reason.truncatedVarUInt),
        ([0x80], .truncatedVarUInt),
        ([UInt8](repeating: 0x80, count: 10) + [0], .varUIntTooLong),
        ([UInt8](repeating: 0xff, count: 9) + [2], .varUIntOverflow),
        ([0x80, 0x80, 0x80, 0x80, 8], .countTooLarge),
    ])
    func rejectedCountLeavesItsBytesUnread(tail: [UInt8], reason: OahuFormatError.Reason) throws {
        try ([0xac, 0x02] + tail).withUnsafeBytes { buffer throws in
            var reader = OahuReader(buffer)
            #expect(try reader.readVarUInt() == 300)
            do throws(OahuFormatError) {
                _ = try reader.readCount()
                Issue.record("Accepted a malformed count")
            } catch {
                #expect(error.reason == reason)
                #expect(error.offset == 2)
                #expect(reader.remaining == tail.count)
            }
        }
    }

    @Test func leftoverBytesStartAfterTheValue() throws {
        let bytes: [UInt8] = [0x80, 1, 2, 3]
        try bytes.withUnsafeBytes { buffer throws in
            var reader = OahuReader(buffer)
            #expect(try reader.readCount() == 128)
            do throws(OahuFormatError) {
                try reader.ensureEnd()
                Issue.record("Accepted trailing bytes")
            } catch {
                #expect(error.reason == .leftoverBytes)
                #expect(error.offset == 2)
                #expect(reader.remaining == 2)
            }
        }
    }

    @Test func invalidCountsAppendNothing() {
        var writer = OahuWriter()
        writer.writeVarUInt(1)
        #expect(throws: OahuWriteError.negativeCount) { try writer.writeCount(.min) }
        #expect(throws: OahuWriteError.countTooLarge) { try writer.writeCount(Int(Int32.max) + 1) }
        #expect(throws: OahuWriteError.countTooLarge) { try writer.writeCount(.max) }
        #expect(writer.withUnsafeBytes { Array($0) } == [1])
    }
}
