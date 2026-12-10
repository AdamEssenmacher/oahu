import Foundation
import OahuRuntime
import Testing

private enum Primitive: String, CaseIterable {
    case varUInt = "varuint"
    case count, bool, int, long, double, string, instant, duration, color
}

private struct VectorFile: Decodable {
    // Skip sections whose codecs have not landed yet, without ignoring errors in a supported section.
    private struct Entry: Decodable {
        let primitive: Vector?

        init(from decoder: any Decoder) throws {
            primitive = try Vector(from: decoder)
        }
    }

    private let vectors: [Entry]

    // Always test the same file as the C# codecs, regardless of the test process's working directory.
    private static func contents() throws -> Data {
        let directory = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
        return try Data(contentsOf: directory.appending(path: "../../../../../tests/conformance/wire-format/vectors.json"))
    }

    static func primitives() throws -> [Vector] {
        try JSONDecoder().decode(Self.self, from: contents()).vectors.compactMap(\.primitive)
    }

    /// Every vector's declared type name, read without the harness's own parsing.
    static func declaredTypes() throws -> [String] {
        struct Declared: Decodable { let type: String }
        struct File: Decodable { let vectors: [Declared] }
        return try JSONDecoder().decode(File.self, from: contents()).vectors.map(\.type)
    }
}

private struct Vector: CustomTestStringConvertible {
    let name: String
    let type: Primitive
    let isNullable: Bool
    let kind: String
    let hex: String?
    let writes: String?
    let reason: String?
    let value: Value?

    var testDescription: String { name }

    enum Value: Equatable {
        case absent
        case varUInt(UInt64)
        case count(Int)
        case bool(Bool)
        case int(Int32)
        case long(Int64)
        // Floating-point equality would equate the two zeros and reject matching NaNs.
        case doubleBits(UInt64)
        // Compare the exact spelling of canonically equivalent strings.
        case stringUTF8([UInt8])
        case instant(Date)
        case durationTicks(Int64)
        case color(OahuColor)
    }

    private enum Keys: CodingKey { case name, type, kind, hex, writes, reads, reason, value }

    private enum ColorKeys: CodingKey { case red, green, blue, alpha }

    init?(from decoder: any Decoder) throws {
        let fields = try decoder.container(keyedBy: Keys.self)
        let typeName = try fields.decode(String.self, forKey: .type)
        isNullable = typeName.hasSuffix("?")
        let payloadType = isNullable ? String(typeName.dropLast()) : typeName
        guard let type = Primitive(rawValue: payloadType) else { return nil }
        self.type = type
        name = try fields.decode(String.self, forKey: .name)
        kind = try fields.decode(String.self, forKey: .kind)
        hex = try fields.decodeIfPresent(String.self, forKey: .hex)
        writes = try fields.decodeIfPresent(String.self, forKey: .writes)
        reason = try fields.decodeIfPresent(String.self, forKey: .reason)

        guard kind != "reject" else {
            value = nil
            return
        }

        if isNullable, try fields.decodeNil(forKey: .value) {
            value = .absent
            return
        }

        // The file stores 64-bit integers as decimal strings and double bit patterns as hex strings.
        func number<T: FixedWidthInteger>(_ type: T.Type, radix: Int = 10) throws -> T {
            let text = try fields.decode(String.self, forKey: .value)
            guard let result = T(text, radix: radix) else {
                throw DecodingError.dataCorruptedError(
                    forKey: .value, in: fields, debugDescription: "Expected a base-\(radix) \(type)"
                )
            }
            return result
        }

        switch type {
        case .varUInt: value = .varUInt(try number(UInt64.self))
        case .count: value = .count(try fields.decode(Int.self, forKey: .value))
        case .bool: value = .bool(try fields.decode(Bool.self, forKey: .value))
        case .int: value = .int(try fields.decode(Int32.self, forKey: .value))
        case .long: value = .long(try number(Int64.self))
        case .instant:
            let milliseconds = try number(Int64.self)
            value = .instant(Date(timeIntervalSinceReferenceDate: (Double(milliseconds) - 978_307_200_000) / 1_000))
        case .duration: value = .durationTicks(try number(Int64.self))
        case .double: value = .doubleBits(try number(UInt64.self, radix: 16))
        case .color:
            let rgba = try fields.nestedContainer(keyedBy: ColorKeys.self, forKey: .value)
            value = .color(
                try OahuColor(
                    red: rgba.decode(UInt8.self, forKey: .red), green: rgba.decode(UInt8.self, forKey: .green),
                    blue: rgba.decode(UInt8.self, forKey: .blue), alpha: rgba.decode(UInt8.self, forKey: .alpha)))
        case .string:
            // Swift strings cannot contain the lone UTF-16 surrogates in encode-only inputs.
            // Those vectors specify the string Swift must read from the reference writer's bytes.
            let text = try fields.decode(String.self, forKey: kind == "encode-only" ? .reads : .value)
            value = .stringUTF8(Array(text.utf8))
        }
    }

    func read(_ reader: inout OahuReader) throws(OahuFormatError) -> Value {
        if isNullable, try !reader.readPresence() {
            try reader.ensureEnd()
            return .absent
        }
        let result: Value
        switch type {
        case .varUInt: result = .varUInt(try reader.readVarUInt())
        case .count: result = .count(try reader.readCount())
        case .bool: result = .bool(try reader.readBool())
        case .int: result = .int(try reader.readInt())
        case .long: result = .long(try reader.readLong())
        case .double: result = .doubleBits(try reader.readDouble().bitPattern)
        case .instant: result = .instant(try reader.readInstant())
        case .duration: result = .durationTicks(try reader.readDurationTicks())
        case .color: result = .color(try reader.readColor())
        case .string: result = .stringUTF8(Array(try reader.readString().utf8))
        }
        try reader.ensureEnd()
        return result
    }

    func expectedFailureOffset(in input: [UInt8]) throws -> Int {
        // A valid presence byte is consumed even when its payload fails.
        let start = isNullable && reason != "presence-invalid" ? 1 : 0
        guard reason == "leftover-bytes" else { return start }
        if isNullable && input.first == 0 { return start }
        switch type {
        case .bool: return start + 1
        case .color: return start + 4
        case .double: return start + 8
        case .string:
            let last = try #require(input[start...].firstIndex { $0 < 0x80 })
            let length = input[start...last].reversed().reduce(0) { ($0 << 7) | Int($1 & 0x7f) }
            return last + 1 + length
        case .varUInt, .count, .int, .long, .instant, .duration:
            let last = try #require(input[start...].firstIndex { $0 < 0x80 })
            return last + 1
        }
    }

    func write() throws -> [UInt8] {
        var writer = OahuWriter()
        let value = try #require(value)
        if isNullable { writer.writePresence(value != .absent) }
        switch value {
        case .absent: break
        case .varUInt(let number): writer.writeVarUInt(number)
        case .count(let count): try writer.writeCount(count)
        case .bool(let flag): writer.writeBool(flag)
        case .int(let number): writer.writeInt(number)
        case .long(let number): writer.writeLong(number)
        case .doubleBits(let bits): writer.writeDouble(Double(bitPattern: bits))
        case .instant(let date): try writer.writeInstant(date)
        case .durationTicks(let ticks): writer.writeDurationTicks(ticks)
        case .color(let color): writer.writeColor(color)
        case .stringUTF8(let bytes): try writer.writeString(String(decoding: bytes, as: UTF8.self))
        }
        return writer.withUnsafeBytes { Array($0) }
    }
}

private func bytes(_ hex: String) throws -> [UInt8] {
    try #require(hex.count.isMultiple(of: 2))
    var bytes: [UInt8] = []
    var rest = hex[...]
    while !rest.isEmpty {
        bytes.append(try #require(UInt8(rest.prefix(2), radix: 16)))
        rest = rest.dropFirst(2)
    }
    return bytes
}

extension OahuFormatError.Reason {
    fileprivate var vectorCode: String {
        switch self {
        case .invalidPresence: "presence-invalid"
        case .truncatedColor: "color-truncated"
        case .truncatedVarUInt: "varuint-truncated"
        case .varUIntTooLong: "varuint-too-long"
        case .varUIntOverflow: "varuint-overflow"
        case .countTooLarge: "count-too-large"
        case .truncatedBool, .truncatedDouble: "bool-or-double-truncated"
        case .invalidBool: "bool-invalid"
        case .intOverflow: "int-overflow"
        case .stringLengthExceedsBytes: "string-length-exceeds-bytes"
        case .instantOutOfRange: "instant-range"
        case .invalidUTF8: "string-utf8"
        case .leftoverBytes: "leftover-bytes"
        }
    }
}

struct WireVectorTests {
    @Test func everyPrimitiveHasVectors() throws {
        let vectors = try VectorFile.primitives()
        #expect(Set(vectors.map(\.type)) == Set(Primitive.allCases))
    }

    @Test func everyNullablePrimitiveVectorRuns() throws {
        let vectors = try VectorFile.primitives().filter(\.isNullable)
        let nullableNames = Set(Primitive.allCases.map { $0.rawValue + "?" })
        let declared = try VectorFile.declaredTypes().filter(nullableNames.contains)
        #expect(!declared.isEmpty)
        #expect(vectors.count == declared.count)
        #expect(vectors.contains { $0.value == .absent })
        #expect(vectors.contains { $0.value != nil && $0.value != .absent })
    }

    @Test(arguments: try VectorFile.primitives())
    private func primitive(_ vector: Vector) throws {
        switch vector.kind {
        case "round-trip", "decode-only", "encode-only":
            let input = try bytes(#require(vector.hex))
            var reader = OahuReader(input)
            let actual = try vector.read(&reader)
            #expect(actual == vector.value)
            if vector.kind == "round-trip" {
                #expect(try vector.write() == input)
            } else if let writes = vector.writes {
                #expect(try vector.write() == bytes(writes))
            }
        case "reject":
            let input = try bytes(#require(vector.hex))
            let expectedOffset = try vector.expectedFailureOffset(in: input)
            // Check each failure both as a whole message and after a two-byte field.
            for prefix: [UInt8] in [[], [0xac, 0x02]] {
                var reader = OahuReader(prefix + input)
                if !prefix.isEmpty {
                    #expect(try reader.readVarUInt() == 300)
                }
                do throws(OahuFormatError) {
                    _ = try vector.read(&reader)
                    Issue.record("Accepted a malformed message")
                } catch {
                    #expect(error.reason.vectorCode == vector.reason)
                    #expect(error.offset == prefix.count + expectedOffset)
                    #expect(reader.remaining == input.count - expectedOffset)
                }
            }
        case "refuse":
            #expect(vector.reason == "negative-count")
            #expect(throws: OahuWriteError.negativeCount) { try vector.write() }
        default:
            Issue.record("Unexpected primitive vector kind \(vector.kind)")
        }
    }
}
