import OahuRuntime
import Testing

struct PrimitiveTests {
    @Test(arguments: 0..<8)
    func doubleBetweenFieldsPreservesAllBits(at offset: Int) throws {
        let bits: UInt64 = 0xfff8_0000_0000_0123
        let message = try OahuWriter.encode { writer throws(OahuWriteError) in
            for _ in 0..<offset { writer.writeBool(true) }
            writer.writeDouble(Double(bitPattern: bits))
            writer.writeInt(.min)
            writer.writeLong(.max)
            writer.writeBool(false)
        }
        try message.withUnsafeBytes { buffer in
            var reader = OahuReader(buffer)
            for _ in 0..<offset { #expect(try reader.readBool()) }
            #expect(try reader.readDouble().bitPattern == bits)
            #expect(try reader.readInt() == .min)
            #expect(try reader.readLong() == .max)
            #expect(try !reader.readBool())
            try reader.ensureEnd()
        }
    }

    @Test func colorsBetweenFieldsKeepAllFourComponents() throws {
        let opaque = OahuColor(red: 0x12, green: 0x34, blue: 0x56)
        let transparent = OahuColor(red: 0xff, green: 0xff, blue: 0xff, alpha: 0)
        let message = try OahuWriter.encode { writer throws(OahuWriteError) in
            writer.writeBool(true)
            writer.writeColor(opaque)
            writer.writeColor(transparent)
            writer.writeInt(-65)
        }
        try message.withUnsafeBytes { buffer in
            #expect(buffer.elementsEqual([1, 0x12, 0x34, 0x56, 0xff, 0xff, 0xff, 0xff, 0, 0x81, 1]))
            var reader = OahuReader(buffer)
            #expect(try reader.readBool())
            #expect(try reader.readColor() == opaque)
            #expect(try reader.readColor() == transparent)
            #expect(try reader.readInt() == -65)
            try reader.ensureEnd()
        }
    }

    @Test func nullableColorsBetweenFields() throws {
        let transparentBlack = OahuColor(red: 0, green: 0, blue: 0, alpha: 0)
        let colors: [OahuColor?] = [nil, transparentBlack, nil]
        let message = try OahuWriter.encode { writer throws(OahuWriteError) in
            writer.writeBool(true)
            for color in colors {
                writer.writePresence(color != nil)
                if let color { writer.writeColor(color) }
            }
            writer.writeInt(-65)
        }
        try message.withUnsafeBytes { bytes in
            #expect(bytes.elementsEqual([1, 0, 1, 0, 0, 0, 0, 0, 0x81, 1]))
            var reader = OahuReader(bytes)
            #expect(try reader.readBool())
            for expected in colors {
                let actual = try reader.readPresence() ? try reader.readColor() : nil
                #expect(actual == expected)
            }
            #expect(try reader.readInt() == -65)
            try reader.ensureEnd()
        }
    }

    @Test func onlyZeroAndOneAreBooleans() {
        for byte in UInt8(2)...UInt8.max {
            [byte, 0].withUnsafeBytes { buffer in
                var reader = OahuReader(buffer)
                do throws(OahuFormatError) {
                    _ = try reader.readBool()
                    Issue.record("Accepted boolean byte \(byte)")
                } catch {
                    #expect(error.reason == .invalidBool)
                    #expect(error.offset == 0)
                    #expect(reader.remaining == 2)
                }
            }
        }
    }

    @Test(arguments: 0..<8)
    func truncatedFixedWidthValuesIdentifyTheField(_ remaining: Int) throws {
        let bytes = [UInt8(1)] + Array(repeating: UInt8(0), count: remaining)
        try bytes.withUnsafeBytes { buffer throws in
            var reader = OahuReader(buffer)
            #expect(try reader.readBool())
            if remaining == 0 {
                var boolean = reader
                do throws(OahuFormatError) {
                    _ = try boolean.readBool()
                    Issue.record("Accepted an absent boolean")
                } catch {
                    #expect(error.reason == .truncatedBool)
                    #expect(error.offset == 1)
                    #expect(boolean.remaining == 0)
                }
            }
            do throws(OahuFormatError) {
                _ = try reader.readDouble()
                Issue.record("Accepted a truncated double")
            } catch {
                #expect(error.reason == .truncatedDouble)
                #expect(error.offset == 1)
                #expect(reader.remaining == remaining)
            }
        }
    }

    @Test(arguments: [Int32.min, -65, -1, 0, 64, Int32.max])
    func swiftIntAndBothSignedWidthsAgree(_ value: Int32) throws {
        let expected = try OahuWriter.encode { writer throws(OahuWriteError) in writer.writeInt(value) }
        #expect(try OahuWriter.encode { writer throws(OahuWriteError) in try writer.writeInt(exactly: Int(value)) } == expected)
        #expect(try OahuWriter.encode { writer throws(OahuWriteError) in writer.writeLong(Int64(value)) } == expected)
    }

    @Test(arguments: [Int.min, Int(Int32.min) - 1, Int(Int32.max) + 1, Int.max])
    func outOfRangeSwiftIntIsRefusedAndStopsTheMessage(_ value: Int) {
        let encoded = Result { () throws(OahuWriteError) in
            try OahuWriter.encode { writer throws(OahuWriteError) in
                writer.writeBool(true)
                #expect(throws: OahuWriteError.intOverflow) { try writer.writeInt(exactly: value) }
            }
        }
        #expect(throws: OahuWriteError.intOverflow) { try encoded.get() }
    }
}
