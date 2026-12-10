import Foundation
import OahuRuntime
import Testing

private struct VectorFile: Decodable {
    let vectors: [Vector]

    static func integers() throws -> [Vector] {
        // Always test the same file as the C# codecs, regardless of the test process's working directory.
        let directory = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
        let file = directory.appending(path: "../../../../../tests/conformance/wire-format/vectors.json")
        let all = try JSONDecoder().decode(Self.self, from: Data(contentsOf: file))
        return all.vectors.filter { $0.type == "varuint" || $0.type == "count" }
    }
}

private struct Vector: Decodable, CustomTestStringConvertible {
    let name: String
    let type: String
    let kind: String
    let hex: String?
    let writes: String?
    let reason: String?
    let value: Integer?

    var testDescription: String { name }

    enum Integer: Equatable {
        case varUInt(UInt64)
        case count(Int)
    }

    private enum Keys: CodingKey { case name, type, kind, hex, writes, reason, value }

    init(from decoder: any Decoder) throws {
        let fields = try decoder.container(keyedBy: Keys.self)
        name = try fields.decode(String.self, forKey: .name)
        type = try fields.decode(String.self, forKey: .type)
        kind = try fields.decode(String.self, forKey: .kind)
        hex = try fields.decodeIfPresent(String.self, forKey: .hex)
        writes = try fields.decodeIfPresent(String.self, forKey: .writes)
        reason = try fields.decodeIfPresent(String.self, forKey: .reason)

        // The file stores unsigned 64-bit integers as decimal strings and counts as JSON numbers.
        switch type {
        case "varuint" where kind != "reject":
            let decimal = try fields.decode(String.self, forKey: .value)
            guard let number = UInt64(decimal) else {
                throw DecodingError.dataCorruptedError(forKey: .value, in: fields, debugDescription: name)
            }
            value = .varUInt(number)
        case "count" where kind != "reject":
            value = .count(try fields.decode(Int.self, forKey: .value))
        default:
            value = nil
        }
    }

    func read(_ reader: inout OahuReader) throws(OahuFormatError) -> Integer {
        let result: Integer =
            type == "varuint" ? .varUInt(try reader.readVarUInt()) : .count(try reader.readCount())
        try reader.ensureEnd()
        return result
    }

    func write() throws -> [UInt8] {
        var writer = OahuWriter()
        switch try #require(value) {
        case .varUInt(let number): writer.writeVarUInt(number)
        case .count(let count): try writer.writeCount(count)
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
        case .truncatedVarUInt: "varuint-truncated"
        case .varUIntTooLong: "varuint-too-long"
        case .varUIntOverflow: "varuint-overflow"
        case .countTooLarge: "count-too-large"
        case .leftoverBytes: "leftover-bytes"
        }
    }
}

struct WireVectorTests {
    @Test func bothSectionsArePresent() throws {
        let vectors = try VectorFile.integers()
        #expect(vectors.contains { $0.type == "varuint" })
        #expect(vectors.contains { $0.type == "count" })
    }

    @Test(arguments: try VectorFile.integers())
    private func integer(_ vector: Vector) throws {
        switch vector.kind {
        case "round-trip", "decode-only":
            let input = try bytes(#require(vector.hex))
            let actual = try input.withUnsafeBytes { buffer in
                var reader = OahuReader(buffer)
                return try vector.read(&reader)
            }
            #expect(actual == vector.value)
            if vector.kind == "round-trip" {
                #expect(try vector.write() == input)
            } else if let writes = vector.writes {
                #expect(try vector.write() == bytes(writes))
            }
        case "reject":
            let input = try bytes(#require(vector.hex))
            let expectedOffset: Int
            if vector.reason == "leftover-bytes" {
                // The first byte with a clear high bit ends even a nonminimal integer.
                let last = try #require(input.firstIndex { $0 < 0x80 })
                expectedOffset = last + 1
            } else {
                expectedOffset = 0
            }
            input.withUnsafeBytes { buffer in
                var reader = OahuReader(buffer)
                do throws(OahuFormatError) {
                    _ = try vector.read(&reader)
                    Issue.record("Accepted a malformed message")
                } catch {
                    #expect(error.reason.vectorCode == vector.reason)
                    #expect(error.offset == expectedOffset)
                    #expect(reader.remaining == input.count - expectedOffset)
                }
            }
        case "refuse":
            #expect(vector.reason == "negative-count")
            #expect(throws: OahuWriteError.negativeCount) { try vector.write() }
        default:
            Issue.record("Unexpected integer vector kind \(vector.kind)")
        }
    }
}
