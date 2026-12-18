import Foundation
import OahuRuntime
import Testing

struct BytesTests {
    /// A run of `length` bytes that is not all one value, so a value read from one offset too far differs.
    private static func content(_ length: Int) -> Data {
        Data((0..<length).map { UInt8(truncatingIfNeeded: $0 &* 31 &+ 7) })
    }

    // Each length is the largest or smallest with its length's size: one, two, three and four bytes.
    @Test(arguments: [
        (0, [UInt8(0x00)]), (1, [0x01]), (127, [0x7f]), (128, [0x80, 0x01]), (16_383, [0xff, 0x7f]),
        (16_384, [0x80, 0x80, 0x01]), (1 << 20, [0x80, 0x80, 0x40]),
    ])
    func roundTripsAtEachLengthSize(_ length: Int, _ prefix: [UInt8]) throws {
        let value = Self.content(length)
        let message = try OahuWriter.encode { writer throws(OahuWriteError) in
            writer.writeBool(true)
            try writer.writeBytes(value)
            writer.writeLong(-64)
        }
        #expect(message.count == 1 + prefix.count + length + 1)
        #expect(message.dropFirst().starts(with: prefix))
        #expect(message.dropFirst(1 + prefix.count).prefix(length).elementsEqual(value))
        var reader = OahuReader(message)
        #expect(try reader.readBool())
        #expect(try reader.readBytes() == value)
        #expect(try reader.readLong() == -64)
        try reader.ensureEnd()
    }

    @Test func writesASliceFromItsOwnStart() throws {
        let whole = Data([0x10, 0x11, 0x12, 0x13, 0x14, 0x15])
        let slice = whole[2..<5]
        #expect(slice.startIndex == 2)
        let message = try OahuWriter.encode { writer throws(OahuWriteError) in
            try writer.writeBytes(slice)
            try writer.writeBytes(whole[6...])
        }
        #expect(message == [0x03, 0x12, 0x13, 0x14, 0x00])
    }

    // Zero-filled storage is not touched until it is read, so the value costs little memory unless it is copied.
    @Test func aValueLongerThanTheLargestCountIsRefusedBeforeItsBytes() {
        let value = Data(count: Int(Int32.max) + 1)
        #expect(throws: OahuWriteError.countTooLarge) {
            try OahuWriter.encode { writer throws(OahuWriteError) in try writer.writeBytes(value) }
        }
    }

    @Test func contentThatIsNotTextSurvives() throws {
        let values = [Data([0x00]), Data([0xc3, 0x28]), Data([0xed, 0xa0, 0x80]), Data([0x61, 0x00, 0x62]), Data()]
        let message = try OahuWriter.encode { writer throws(OahuWriteError) in
            for value in values { try writer.writeBytes(value) }
        }
        #expect(message == [1, 0x00, 2, 0xc3, 0x28, 3, 0xed, 0xa0, 0x80, 3, 0x61, 0x00, 0x62, 0])
        var reader = OahuReader(message)
        for expected in values {
            #expect(try reader.readBytes() == expected)
        }
        try reader.ensureEnd()
    }

    @Test func aValueReadIsACopyOfItsBytes() throws {
        // The reader copies a buffer, and the value copies the reader's bytes, so a change to the buffer after either
        // is not seen.
        let input: [UInt8] = [0x02, 0xab, 0xcd, 0x01, 0xef]
        let buffer = UnsafeMutableRawBufferPointer.allocate(byteCount: input.count, alignment: 1)
        defer { buffer.deallocate() }
        buffer.copyBytes(from: input)
        var buffered = OahuReader(UnsafeRawBufferPointer(buffer))
        let first = try buffered.readBytes()
        buffer[4] = 0
        let second = try buffered.readBytes()
        try buffered.ensureEnd()
        buffer[1] = 0
        #expect(first == Data([0xab, 0xcd]))
        #expect(second == Data([0xef]))
        // A value's indices start at zero, as a value of its own does, whatever its offset in the message.
        #expect(second.startIndex == 0)

        // Two readers share one array's storage. A change to a value read from one is not seen by the other, nor by
        // the array.
        let shared: [UInt8] = [0x02, 0xab, 0xcd]
        var reader = OahuReader(shared)
        var other = OahuReader(shared)
        var value = try reader.readBytes()
        value[0] = 0
        #expect(value == Data([0x00, 0xcd]))
        #expect(try other.readBytes() == Data([0xab, 0xcd]))
        #expect(shared == [0x02, 0xab, 0xcd])
    }

    // Each value follows a boolean, so the offset of its length is 1.
    private static let rejected: [([UInt8], OahuFormatError.Reason)] = [
        ([1, 0x01], .bytesLengthExceedsBytes),
        ([1, 0x03, 0xab, 0xcd], .bytesLengthExceedsBytes),
        ([1, 0x80, 0x01] + [UInt8](repeating: 0xab, count: 127), .bytesLengthExceedsBytes),
        ([1], .truncatedVarUInt),
        ([1, 0x80], .truncatedVarUInt),
        ([1] + [UInt8](repeating: 0x80, count: 10) + [0x00], .varUIntTooLong),
        ([1, 0x80, 0x80, 0x80, 0x80, 0x08], .countTooLarge),
    ]

    @Test(arguments: rejected)
    func aRejectedValueLeavesTheReaderAtItsLength(_ bytes: [UInt8], _ reason: OahuFormatError.Reason) throws {
        var reader = OahuReader(bytes)
        #expect(try reader.readBool())
        do throws(OahuFormatError) {
            _ = try reader.readBytes()
            Issue.record("Accepted \(bytes.prefix(8)) as bytes")
        } catch {
            #expect(error.reason == reason)
            #expect(error.offset == 1)
            #expect(reader.remaining == bytes.count - 1)
        }
    }

    @Test func aLengthOfAllTheBytesLeftIsAccepted() throws {
        var reader = OahuReader([0x01, 0x02, 0xab, 0xcd])
        #expect(try reader.readBool())
        #expect(try reader.readBytes() == Data([0xab, 0xcd]))
        try reader.ensureEnd()
    }

    @Test func valuesInsideNullableValuesListsAndRecords() throws {
        let preview: Data? = Data([0xff])
        let items = [Data(), Data([0xab]), Data([0x01, 0x02])]
        let message = try OahuWriter.encode { writer throws(OahuWriteError) in
            try writer.writeNullable(preview) { writer, value throws(OahuWriteError) in try writer.writeBytes(value) }
            try writer.writeNullable(Data?.none) { writer, value throws(OahuWriteError) in try writer.writeBytes(value) }
            try writer.writeList(items) { writer, item throws(OahuWriteError) in try writer.writeBytes(item) }
            try writer.nested { writer throws(OahuWriteError) in
                try writer.writeString("a")
                try writer.writeBytes(Data([0x01, 0x02]))
                try writer.writeNullable(Data()) { writer, value throws(OahuWriteError) in try writer.writeBytes(value) }
            }
        }
        #expect(message == [
            0x01, 0x01, 0xff, 0x00, 0x03, 0x00, 0x01, 0xab, 0x02, 0x01, 0x02, 0x01, 0x61, 0x02, 0x01, 0x02, 0x01, 0x00,
        ])
        var reader = OahuReader(message)
        #expect(try reader.readNullable { reader throws(OahuFormatError) in try reader.readBytes() } == preview)
        #expect(try reader.readNullable { reader throws(OahuFormatError) in try reader.readBytes() } == nil)
        #expect(try reader.readList { reader throws(OahuFormatError) in try reader.readBytes() } == items)
        let record = try reader.nested { reader throws(OahuFormatError) in
            (
                try reader.readString(), try reader.readBytes(),
                try reader.readNullable { reader throws(OahuFormatError) in try reader.readBytes() }
            )
        }
        #expect(record.0 == "a" && record.1 == Data([0x01, 0x02]) && record.2 == Data())
        try reader.ensureEnd()
    }

    @Test func aTruncatedValueInsideAListOrRecordIsRejectedAtItsLength() throws {
        var list = OahuReader([0x02, 0x01, 0xab, 0x03, 0xcd])
        do throws(OahuFormatError) {
            _ = try list.readList { reader throws(OahuFormatError) in try reader.readBytes() }
            Issue.record("Accepted a list whose second item is cut short")
        } catch {
            #expect(error.reason == .bytesLengthExceedsBytes)
            #expect(error.offset == 3)
            #expect(list.remaining == 2)
        }

        var record = OahuReader([0x01, 0x61, 0x03, 0x01])
        do throws(OahuFormatError) {
            _ = try record.nested { reader throws(OahuFormatError) in (try reader.readString(), try reader.readBytes()) }
            Issue.record("Accepted a record whose bytes are cut short")
        } catch {
            #expect(error.reason == .bytesLengthExceedsBytes)
            #expect(error.offset == 2)
            #expect(record.remaining == 2)
        }
    }
}
