import Foundation
import OahuRuntime

// This file does not import EmitterVectors, whose types named String, Bool and Error would hide the standard
// library's here. The vector file is read here; WireValueVectorTests.swift maps each type to its generated codec, which
// is under Sources/EmitterVectors/Generated.

/// One vector of `tests/conformance/wire-format/vectors.json`, as its README describes it.
struct Vector: Sendable, CustomStringConvertible {
    let name: String
    let type: String
    let kind: String
    let hex: [UInt8]?
    let writes: [UInt8]?
    let reason: String?
    /// The value of a vector the writer refuses, which has no bytes.
    let value: JSONValue?

    var description: String { name }
}

/// A JSON value, as far as the builders of refused values read one: a number or a boolean is only its text.
indirect enum JSONValue: Sendable {
    case null
    case string(String)
    case scalar(String)
    case array([JSONValue])
    case object([String: JSONValue])

    init(_ any: Any) throws {
        switch any {
        case is NSNull: self = .null
        case let text as String: self = .string(text)
        case let items as [Any]: self = .array(try items.map(JSONValue.init))
        case let fields as [String: Any]: self = .object(try fields.mapValues(JSONValue.init))
        case let number as NSNumber: self = .scalar(number.description)
        default: throw MalformedFile(description: "Not a JSON value: \(any)")
        }
    }

    subscript(field: String) -> JSONValue {
        get throws {
            guard case let .object(fields) = self, let value = fields[field] else {
                throw MalformedFile(description: "No field \(field) in \(self)")
            }
            return value
        }
    }

    var text: String {
        get throws {
            guard case let .string(text) = self else { throw MalformedFile(description: "Not a string: \(self)") }
            return text
        }
    }

    var items: [JSONValue] {
        get throws {
            guard case let .array(items) = self else { throw MalformedFile(description: "Not an array: \(self)") }
            return items
        }
    }

    /// A union's value: its one case's name and fields.
    var onlyField: (name: String, value: JSONValue) {
        get throws {
            guard case let .object(fields) = self, fields.count == 1, let (name, value) = fields.first else {
                throw MalformedFile(description: "Not a union's value: \(self)")
            }
            return (name, value)
        }
    }

    var isNull: Bool {
        if case .null = self { true } else { false }
    }
}

/// A file that does not match the README's layout.
struct MalformedFile: Error, CustomStringConvertible {
    let description: String
}

enum VectorFile {
    /// The names of the file's records, unions and enums, and its vectors.
    static let contents: (types: [String], vectors: [Vector]) = {
        do {
            return try load()
        } catch {
            fatalError("Could not read the vector file: \(error)")
        }
    }()

    private static func load() throws -> (types: [String], vectors: [Vector]) {
        // Tests/EmitterVectorsTests/ in tests/swift/EmitterConformance.
        let directory = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
        let data = try Data(contentsOf: directory.appending(path: "../../../../conformance/wire-format/vectors.json"))
        guard let file = try JSONSerialization.jsonObject(with: data) as? [String: Any],
            let types = file["types"] as? [[String: Any]],
            let vectors = file["vectors"] as? [[String: Any]]
        else { throw MalformedFile(description: "No types or vectors") }

        let unheld = try NotYetInAContract(types)
        return (
            try types.compactMap { type in
                guard let name = type["name"] as? String else { throw MalformedFile(description: "A type with no name") }
                return unheld.reaches(name) ? nil : name
            },
            try vectors.compactMap { vector in
                guard let name = vector["name"] as? String, let type = vector["type"] as? String,
                    let kind = vector["kind"] as? String
                else { throw MalformedFile(description: "A vector with no name, type or kind") }
                if unheld.reaches(type) { return nil }
                return Vector(
                    name: name, type: type, kind: kind, hex: try (vector["hex"] as? String).map(bytes),
                    writes: try (vector["writes"] as? String).map(bytes), reason: vector["reason"] as? String,
                    value: kind == "refuse" ? try vector["value"].map(JSONValue.init) : nil)
            }
        )
    }

    private static func bytes(_ hex: String) throws -> [UInt8] {
        let digits = Array(hex.utf8)
        guard digits.count.isMultiple(of: 2) else { throw MalformedFile(description: "Odd hex \(hex)") }
        return try stride(from: 0, to: digits.count, by: 2).map { index in
            guard let byte = UInt8(String(decoding: digits[index..<index + 2], as: UTF8.self), radix: 16) else {
                throw MalformedFile(description: "Not hex: \(hex)")
            }
            return byte
        }
    }

    /// The names a type expression of the file uses, such as `list` and `Item` in `list<Item?>`.
    fileprivate static func names(in type: String) -> [String] {
        type.split(whereSeparator: { "<>?".contains($0) }).map(String.init)
    }

    /// The declared names a type expression of the file uses, such as `Item` in `list<Item?>`.
    static func declared(in type: String) -> [String] {
        names(in: type).filter(contents.types.contains)
    }
}

/// The values a contract cannot hold yet, so the emitter has no codec for them, and the declared types that reach one
/// through their fields and cases. The suite leaves out these types and every vector whose type reaches one. The next
/// pull request, which lets a contract hold bytes, removes this.
private struct NotYetInAContract {
    private static let values: Set<String> = ["bytes"]

    private var names = values

    init(_ types: [[String: Any]]) throws {
        // The type expressions of each declared type's fields, of every case of a union.
        var fieldTypes: [String: [String]] = [:]
        for type in types {
            guard let name = type["name"] as? String else { throw MalformedFile(description: "A type with no name") }
            let fields = (type["record"] as? [[String: Any]] ?? [])
                + (type["union"] as? [[String: Any]] ?? []).flatMap { $0["fields"] as? [[String: Any]] ?? [] }
            fieldTypes[name] = fields.compactMap { $0["type"] as? String }
        }
        // Grow the set until no other declared type reaches a name in it.
        var grew = true
        while grew {
            grew = false
            for (name, types) in fieldTypes where !names.contains(name) && types.contains(where: reaches) {
                names.insert(name)
                grew = true
            }
        }
    }

    /// Whether a type expression of the file uses a value a contract cannot hold yet, directly or through a type.
    func reaches(_ type: String) -> Bool {
        VectorFile.names(in: type).contains(where: names.contains)
    }
}

func hexString(_ bytes: [UInt8]) -> String {
    bytes.map { $0 < 0x10 ? "0" + String($0, radix: 16) : String($0, radix: 16) }.joined()
}

extension OahuFormatError.Reason {
    /// The vector file's code for the reason, as the runtime's own vector tests map it.
    var vectorCode: String {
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
        case .dayOutOfRange: "day-range"
        case .timeOutOfRange: "time-range"
        case .invalidUTF8: "string-utf8"
        case .bytesLengthExceedsBytes: "bytes-length-exceeds-bytes"
        case .listCountExceedsBytes: "list-count-exceeds-bytes"
        case .indexOutOfRange: "index-range"
        case .emptyBatch: "batch-empty"
        case .batchCountExceedsBytes: "batch-count-exceeds-bytes"
        case .tagOutOfRange: "tag-range"
        case .tooDeep: "too-deep"
        case .leftoverBytes: "leftover-bytes"
        // Swift reasons, not rules of the format, so no vector names them: a vector that gets one fails.
        case .insufficientStack: "insufficient-stack"
        case .unfinishedList: "unfinished-list"
        }
    }
}

extension OahuWriteError {
    /// The vector file's code for the refusal, as the runtime's own vector tests map it.
    var vectorCode: String {
        switch self {
        case .negativeCount: "negative-count"
        case .emptyBatch: "empty-batch"
        case .invalidRowKey: "row-key"
        case .tooDeep: "too-deep"
        // Swift refusals, not rules of the format, so no vector names them: a vector that gets one fails.
        case .insufficientStack: "insufficient-stack"
        case .unfinishedList: "unfinished-list"
        case .listCountMismatch: "list-count-mismatch"
        case .countTooLarge: "count-too-large"
        case .intOverflow: "int-overflow"
        case .instantOutOfRange: "instant-range"
        case .durationOutOfRange: "duration-range"
        }
    }
}
