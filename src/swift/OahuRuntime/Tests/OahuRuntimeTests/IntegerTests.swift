import OahuRuntime
import Testing

struct IntegerTests {
    @Test func readerKeepsBytesAfterTheBufferChangesAndItsBorrowEnds() throws {
        var bytes: [UInt8] = [1, 2]
        // withUnsafeMutableBytes cannot return a noncopyable result, so the reader is assigned from inside.
        var reader = OahuReader([])
        bytes.withUnsafeMutableBytes { (buffer: UnsafeMutableRawBufferPointer) in
            reader = OahuReader(UnsafeRawBufferPointer(buffer))
            buffer[0] = 3
        }
        #expect(try reader.readCount() == 1)
        #expect(try reader.readCount() == 2)
        try reader.ensureEnd()
    }

    @Test func readerKeepsArrayContentsAfterMutation() throws {
        var bytes: [UInt8] = [1]
        var reader = OahuReader(bytes)
        bytes[0] = 2
        #expect(try reader.readCount() == 1)
        try reader.ensureEnd()
    }

    @Test func codecsShareOneCursorAcrossFields() throws {
        let message = try OahuWriter.encode { writer throws(OahuWriteError) in
            writer.writeVarUInt(300)
            try writer.writeCount(0)
            writer.writeVarUInt(.max)
            try writer.writeCount(Int(Int32.max))
        }
        try message.withUnsafeBytes { buffer in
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

    @Test func invalidCountsAreRefusedAndTheFirstRefusalStopsTheMessage() {
        let encoded = Result { () throws(OahuWriteError) in
            try OahuWriter.encode { writer throws(OahuWriteError) in
                writer.writeVarUInt(1)
                #expect(throws: OahuWriteError.negativeCount) { try writer.writeCount(.min) }
                #expect(throws: OahuWriteError.countTooLarge) { try writer.writeCount(Int(Int32.max) + 1) }
                #expect(throws: OahuWriteError.countTooLarge) { try writer.writeCount(.max) }
            }
        }
        #expect(throws: OahuWriteError.negativeCount) { try encoded.get() }
    }
}
