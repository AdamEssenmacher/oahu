import OahuRuntime
import Testing

struct CompositeTests {
    @Test func typedCodecsComposeListAndNullableFields() throws {
        let values: [String?] = ["first", nil, "", "last"]
        let bytes = try OahuWriter.encode { writer throws(OahuWriteError) in
            try writer.writeList(values) { writer, value throws(OahuWriteError) in
                try writer.writeNullable(value) { writer, text throws(OahuWriteError) in try writer.writeString(text) }
            }
        }
        #expect(bytes == [4, 1, 5] + Array("first".utf8) + [0, 1, 0, 1, 4] + Array("last".utf8))
        var reader = OahuReader(bytes)
        let read = try reader.readList { reader throws(OahuFormatError) in
            try reader.readNullable { reader throws(OahuFormatError) in try reader.readString() }
        }
        #expect(read == values)
        try reader.ensureEnd()
    }

    @Test func rejectsAnImpossibleCountBeforeCallingTheItemCodec() throws {
        let bytes = try OahuWriter.encode { writer throws(OahuWriteError) in
            writer.writeBool(true)
            try writer.writeCount(Int(Int32.max))
        }
        let failure = try #require(rejection(bytes) { reader throws(OahuFormatError) in
            _ = try reader.readBool()
            _ = try reader.readList { _ throws(OahuFormatError) -> Int in
                Issue.record("The item codec must not run.")
                return 0
            }
        })
        #expect(failure.error.reason == .listCountExceedsBytes)
        #expect(failure.error.offset == 1)
        #expect(failure.remaining == bytes.count - 1)
    }

    @Test func aCountOfTheBytesLeftIsReadUntilAnItemRunsOut() throws {
        // Three items need at least three bytes, which are there, but the third int is cut short.
        let failure = try #require(rejection([3, 2, 4, 0x80]) { reader throws(OahuFormatError) in
            _ = try reader.readList { reader throws(OahuFormatError) in try reader.readInt() }
        })
        #expect(failure.error.reason == .truncatedVarUInt)
        #expect(failure.error.offset == 3)
        #expect(failure.remaining == 1)
    }

    @Test func aMalformedPresenceByteInsideAListIdentifiesThatItem() throws {
        let failure = try #require(rejection([2, 0, 2]) { reader throws(OahuFormatError) in
            _ = try reader.readList { reader throws(OahuFormatError) in
                try reader.readNullable { reader throws(OahuFormatError) in try reader.readBool() }
            }
        })
        #expect(failure.error.reason == .invalidPresence)
        #expect(failure.error.offset == 2)
        #expect(failure.remaining == 1)
    }

    @Test func indexesRoundTripInTheirShortestFormAndReadLongerForms() throws {
        let bytes = try OahuWriter.encode { writer throws(OahuWriteError) in
            writer.writeIndex(0, count: 1)
            writer.writeIndex(128, count: 129)
        }
        #expect(bytes == [0, 0x80, 1])
        var reader = OahuReader(bytes + [0x80, 0])
        #expect(try reader.readIndex(count: 1) == 0)
        #expect(try reader.readIndex(count: 129) == 128)
        #expect(try reader.readIndex(count: 3) == 0)
        try reader.ensureEnd()
    }

    @Test(arguments: [([UInt8]([3]), 3), ([0x80, 0x80, 0x80, 0x80, 0x10], 3), ([0x80, 1], 128)])
    func anIndexThatIsNotBelowTheCountIsRejectedAtItsStart(_ index: [UInt8], _ count: Int) throws {
        let failure = try #require(rejection([1] + index) { reader throws(OahuFormatError) in
            _ = try reader.readBool()
            _ = try reader.readIndex(count: count)
        })
        #expect(failure.error.reason == .indexOutOfRange)
        #expect(failure.error.offset == 1)
        #expect(failure.remaining == index.count)
    }

    @Test func aMalformedIndexIsRejectedForItsVariableLengthInteger() throws {
        let failure = try #require(rejection([0x80]) { reader throws(OahuFormatError) in
            _ = try reader.readIndex(count: 3)
        })
        #expect(failure.error.reason == .truncatedVarUInt)
        #expect(failure.error.offset == 0)
    }

    #if compiler(>=6.2) && os(macOS)
    @Test func anItemCodecThatReadsNothingStopsTheProcess() async {
        await #expect(processExitsWith: .failure) {
            var reader = OahuReader([1, 0])
            _ = try? reader.readList { _ throws(OahuFormatError) in 0 }
        }
    }

    @Test func anItemCodecThatWritesNothingStopsTheProcess() async {
        await #expect(processExitsWith: .failure) {
            _ = try? OahuWriter.encode { writer throws(OahuWriteError) in
                try writer.writeList([0]) { _, _ throws(OahuWriteError) in }
            }
        }
    }

    @Test func theWriterStopsAtAnUndeclaredIndex() async {
        await #expect(processExitsWith: .failure) {
            _ = try? OahuWriter.encode { writer throws(OahuWriteError) in writer.writeIndex(-1, count: 3) }
        }
        await #expect(processExitsWith: .failure) {
            _ = try? OahuWriter.encode { writer throws(OahuWriteError) in writer.writeIndex(3, count: 3) }
        }
    }

    @Test func aTypeWithNoValuesStopsTheReader() async {
        await #expect(processExitsWith: .failure) {
            var reader = OahuReader([0])
            _ = try? reader.readIndex(count: 0)
        }
    }
    #endif
}
