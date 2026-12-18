import Foundation
@testable import OahuRuntime
import Testing

private enum Primitive: String, CaseIterable, Sendable {
    case varUInt = "varuint"
    case count, bool, int, long, double, string, instant, duration, day, time, color, bytes, unit
}

/// A type expression of the vector file, such as `list<Item?>` or `batch<Row>`.
private indirect enum WireType: Equatable, Sendable {
    case primitive(Primitive)
    case declared(String)
    case nullable(WireType)
    case list(WireType)
    case batch(String)

    init(_ text: Substring) throws {
        if text.hasSuffix("?") {
            self = .nullable(try WireType(text.dropLast()))
        } else if text.hasPrefix("list<"), text.hasSuffix(">") {
            self = .list(try WireType(text.dropFirst(5).dropLast()))
        } else if text.hasPrefix("batch<"), text.hasSuffix(">") {
            self = .batch(String(text.dropFirst(6).dropLast()))
        } else if let primitive = Primitive(rawValue: String(text)) {
            self = .primitive(primitive)
        } else {
            // Any other name must be declared in `types`, which VectorCodec.undeclared checks for each vector.
            self = .declared(String(text))
        }
    }

    var primitive: Primitive? {
        switch self {
        case .primitive(let primitive), .nullable(.primitive(let primitive)): primitive
        default: nil
        }
    }

    var isNullable: Bool {
        if case .nullable = self { true } else { false }
    }
}

private struct Field: Sendable {
    let name: String
    let type: WireType
}

private struct Case: Sendable {
    let name: String
    let fields: [Field]
}

private enum Declaration: Sendable {
    case record([Field])
    case enumeration([String])
    case union([Case])
}

private indirect enum Value: Equatable, Sendable {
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
    case day(OahuDay)
    case time(OahuTime)
    case color(OahuColor)
    // Data compares by its bytes, whatever its indices.
    case bytes(Data)
    case unit
    case list([Value])
    case record([Value])
    case enumIndex(Int)
    case union(index: Int, fields: [Value])
    case batch([ListOp<Value>])
}

/// A file that does not match the README's layout.
private struct MalformedFile: Error, CustomStringConvertible {
    let description: String
}

private func required<T>(_ value: T?, _ what: @autoclosure () -> String = "a value", line: Int = #line) throws -> T {
    guard let value else { throw MalformedFile(description: "Expected \(what()) (WireVectorTests.swift:\(line))") }
    return value
}

private func required(_ condition: Bool, _ what: @autoclosure () -> String = "a condition", line: Int = #line) throws {
    guard condition else { throw MalformedFile(description: "Expected \(what()) (WireVectorTests.swift:\(line))") }
}

/// A JSON value. JSONSerialization drops a string's leading U+FEFF, so the harness decodes with JSONDecoder.
private indirect enum JSON: Decodable, Sendable {
    case null
    case bool(Bool)
    case int(Int)
    case string(String)
    case array([JSON])
    case object([String: JSON])

    init(from decoder: any Decoder) throws {
        let container = try decoder.singleValueContainer()
        if container.decodeNil() {
            self = .null
        } else if let flag = try? container.decode(Bool.self) {
            self = .bool(flag)
        } else if let number = try? container.decode(Int.self) {
            self = .int(number)
        } else if let text = try? container.decode(String.self) {
            self = .string(text)
        } else if let items = try? container.decode([JSON].self) {
            self = .array(items)
        } else {
            self = .object(try container.decode([String: JSON].self))
        }
    }

    var isNull: Bool { if case .null = self { true } else { false } }
    var bool: Bool? { if case .bool(let flag) = self { flag } else { nil } }
    var int: Int? { if case .int(let number) = self { number } else { nil } }
    var string: String? { if case .string(let text) = self { text } else { nil } }
    var array: [JSON]? { if case .array(let items) = self { items } else { nil } }
    var object: [String: JSON]? { if case .object(let fields) = self { fields } else { nil } }
    var ints: [Int]? { all(\.int) }
    var strings: [String]? { all(\.string) }
    var objects: [[String: JSON]]? { all(\.object) }

    private func all<T>(_ item: (JSON) -> T?) -> [T]? {
        guard let items = array else { return nil }
        let matches = items.compactMap(item)
        return matches.count == items.count ? matches : nil
    }
}

extension Optional where Wrapped == JSON {
    fileprivate var string: String? { self?.string }
    fileprivate var int: Int? { self?.int }
    fileprivate var strings: [String]? { self?.strings }
    fileprivate var object: [String: JSON]? { self?.object }
    fileprivate var objects: [[String: JSON]]? { self?.objects }
}

/// A string with a lone surrogate. A Swift string cannot hold one.
private struct Unrepresentable: Error {}

/// Stands in for generated codecs by following the field and case declarations in vectors.json.
/// The runtime owns the bytes, bounds checks and depth counter. JSON stays in the test target.
private struct VectorCodec: Sendable {
    let declarations: [String: Declaration]

    init(_ types: [[String: JSON]]) throws {
        func fields(_ json: JSON?) throws -> [Field] {
            try required(json.objects).map { field in
                Field(
                    name: try required(field["name"].string),
                    type: try WireType(required(field["type"].string)[...]))
            }
        }
        var declarations: [String: Declaration] = [:]
        for type in types {
            let name = try required(type["name"].string)
            if let names = type["enum"].strings {
                declarations[name] = .enumeration(names)
            } else if let cases = type["union"].objects {
                declarations[name] = .union(
                    try cases.map { Case(name: try required($0["name"].string), fields: try fields($0["fields"])) })
            } else {
                declarations[name] = .record(try fields(type["record"]))
            }
        }
        self.declarations = declarations
    }

    /// The first name that `type` reaches, through fields and cases, that `types` does not declare.
    func undeclared(in type: WireType) -> String? {
        var seen: Set<String> = []
        func search(_ type: WireType) -> String? {
            switch type {
            case .primitive: return nil
            case .nullable(let inner), .list(let inner): return search(inner)
            case .batch(let name): return search(.declared(name))
            case .declared(let name):
                guard seen.insert(name).inserted else { return nil }
                switch declarations[name] {
                case nil: return name
                case .enumeration: return nil
                case .record(let fields): return fields.lazy.compactMap { search($0.type) }.first
                case .union(let cases):
                    return cases.lazy.flatMap(\.fields).compactMap { search($0.type) }.first
                }
            }
        }
        return search(type)
    }

    private func declaration(_ name: String) -> Declaration {
        guard let declaration = declarations[name] else { preconditionFailure("Undeclared type \(name)") }
        return declaration
    }

    // MARK: Reading

    func read(_ type: WireType, from reader: inout OahuReader) throws(OahuFormatError) -> Value {
        switch type {
        case .nullable(let payload):
            return try reader.readNullable { reader throws(OahuFormatError) in try read(payload, from: &reader) }
                ?? .absent
        case .list(let item):
            return .list(try reader.readList { reader throws(OahuFormatError) in try read(item, from: &reader) })
        case .batch(let row):
            return .batch(
                try reader.readBatch { reader throws(OahuFormatError) in try read(.declared(row), from: &reader) })
        case .primitive(let primitive):
            switch primitive {
            case .varUInt: return .varUInt(try reader.readVarUInt())
            case .count: return .count(try reader.readCount())
            case .bool: return .bool(try reader.readBool())
            case .int: return .int(try reader.readInt())
            case .long: return .long(try reader.readLong())
            case .double: return .doubleBits(try reader.readDouble().bitPattern)
            case .string: return .stringUTF8(Array(try reader.readString().utf8))
            case .instant: return .instant(try reader.readInstant())
            case .duration: return .durationTicks(try reader.readDurationTicks())
            case .day: return .day(try reader.readDay())
            case .time: return .time(try reader.readTime())
            case .color: return .color(try reader.readColor())
            case .bytes: return .bytes(try reader.readBytes())
            case .unit: return .unit
            }
        case .declared(let name):
            switch declaration(name) {
            case .enumeration(let names):
                return .enumIndex(try reader.readIndex(count: names.count))
            case .record(let fields):
                return try reader.nested { reader throws(OahuFormatError) in
                    .record(try readFields(fields, from: &reader))
                }
            case .union(let cases):
                return try reader.nested { reader throws(OahuFormatError) in
                    let index = try reader.readIndex(count: cases.count)
                    return .union(index: index, fields: try readFields(cases[index].fields, from: &reader))
                }
            }
        }
    }

    private func readFields(_ fields: [Field], from reader: inout OahuReader) throws(OahuFormatError) -> [Value] {
        var values: [Value] = []
        for field in fields {
            values.append(try read(field.type, from: &reader))
        }
        return values
    }

    // MARK: Writing

    func write(_ value: Value, as type: WireType, to writer: inout OahuWriter) throws(OahuWriteError) {
        switch (type, value) {
        case (.nullable(let payload), _):
            try writer.writeNullable(value == .absent ? nil : value) { writer, present throws(OahuWriteError) in
                try write(present, as: payload, to: &writer)
            }
        case (.list(let itemType), .list(let items)):
            try writer.writeList(items) { writer, item throws(OahuWriteError) in
                try write(item, as: itemType, to: &writer)
            }
        case (.batch(let row), .batch(let operations)):
            try writer.writeBatch(operations, key: { key(of: $0, in: row) }) { writer, item throws(OahuWriteError) in
                try write(item, as: .declared(row), to: &writer)
            }
        case (.primitive, _):
            switch value {
            case .varUInt(let number): writer.writeVarUInt(number)
            case .count(let count): try writer.writeCount(count)
            case .bool(let flag): writer.writeBool(flag)
            case .int(let number): writer.writeInt(number)
            case .long(let number): writer.writeLong(number)
            case .doubleBits(let bits): writer.writeDouble(Double(bitPattern: bits))
            case .stringUTF8(let bytes): try writer.writeString(String(decoding: bytes, as: UTF8.self))
            case .instant(let date): try writer.writeInstant(date)
            case .durationTicks(let ticks): writer.writeDurationTicks(ticks)
            case .day(let day): writer.writeDay(day)
            case .time(let time): writer.writeTime(time)
            case .color(let color): writer.writeColor(color)
            case .bytes(let data): try writer.writeBytes(data)
            case .unit: break
            default: preconditionFailure("\(value) is not a \(type)")
            }
        case (.declared(let name), _):
            switch (declaration(name), value) {
            case (.enumeration(let names), .enumIndex(let index)):
                writer.writeIndex(index, count: names.count)
            case (.record(let fields), .record(let values)):
                try writer.nested { writer throws(OahuWriteError) in try writeFields(fields, values, to: &writer) }
            case (.union(let cases), .union(let index, let values)):
                try writer.nested { writer throws(OahuWriteError) in
                    writer.writeIndex(index, count: cases.count)
                    try writeFields(cases[index].fields, values, to: &writer)
                }
            default: preconditionFailure("\(value) is not a \(name)")
            }
        default:
            preconditionFailure("\(value) is not a \(type)")
        }
    }

    private func writeFields(_ fields: [Field], _ values: [Value], to writer: inout OahuWriter) throws(OahuWriteError) {
        for (field, value) in zip(fields, values) {
            try write(value, as: field.type, to: &writer)
        }
    }

    func key(of row: Value, in rowType: String) -> String {
        let fields: [Field]
        let values: [Value]
        switch (declaration(rowType), row) {
        case (.record(let declared), .record(let written)): (fields, values) = (declared, written)
        case (.union(let cases), .union(let index, let written)): (fields, values) = (cases[index].fields, written)
        default: preconditionFailure("\(row) is not a \(rowType)")
        }
        guard let index = fields.firstIndex(where: { $0.name == "Key" }), case .stringUTF8(let key) = values[index] else {
            preconditionFailure("\(rowType) has no string Key")
        }
        return String(decoding: key, as: UTF8.self)
    }

    // MARK: JSON

    func value(_ json: JSON, as type: WireType) throws -> Value {
        // The file stores 64-bit integers as decimal strings and double bit patterns as hex strings.
        func number<T: FixedWidthInteger>(_: T.Type, radix: Int = 10) throws -> T {
            try required(T(required(json.string), radix: radix))
        }

        switch type {
        case .nullable(let payload):
            return json.isNull ? .absent : try value(json, as: payload)
        case .list(let item):
            return .list(try required(json.array).map { try value($0, as: item) })
        case .batch(let row):
            return .batch(try required(json.objects).map { try operation($0, row: row) })
        case .primitive(let primitive):
            switch primitive {
            case .varUInt: return .varUInt(try number(UInt64.self))
            case .count: return .count(try required(json.int))
            case .bool: return .bool(try required(json.bool))
            case .int: return .int(try required(Int32(exactly: required(json.int))))
            case .long: return .long(try number(Int64.self))
            case .double: return .doubleBits(try number(UInt64.self, radix: 16))
            case .string: return .stringUTF8(Array(try string(json).utf8))
            case .instant:
                let milliseconds = try number(Int64.self)
                return .instant(Date(timeIntervalSinceReferenceDate: (Double(milliseconds) - 978_307_200_000) / 1_000))
            case .duration: return .durationTicks(try number(Int64.self))
            case .day: return .day(try required(OahuDay(daysSince1970: required(json.int)), "a valid day"))
            case .time: return .time(try required(OahuTime(ticksSinceMidnight: number(Int64.self)), "a valid time of day"))
            case .color:
                let rgba = try required(json.object)
                func component(_ name: String) throws -> UInt8 { try required(UInt8(exactly: required(rgba[name].int))) }
                return .color(
                    OahuColor(
                        red: try component("red"), green: try component("green"), blue: try component("blue"),
                        alpha: try component("alpha")))
            case .bytes: return .bytes(Data(try bytes(required(json.string))))
            case .unit:
                try required(json.isNull)
                return .unit
            }
        case .declared(let name):
            switch declaration(name) {
            case .enumeration(let names):
                return .enumIndex(try required(names.firstIndex(of: required(json.string))))
            case .record(let fields):
                return .record(try values(of: fields, in: required(json.object)))
            case .union(let cases):
                let only = try onlyEntry(of: required(json.object), "one case")
                let index = try required(cases.firstIndex { $0.name == only.key })
                return .union(index: index, fields: try values(of: cases[index].fields, in: required(only.value.object)))
            }
        }
    }

    private func values(of fields: [Field], in object: [String: JSON]) throws -> [Value] {
        try required(object.count == fields.count)
        return try fields.map { try value(required(object[$0.name]), as: $0.type) }
    }

    /// A union value or a batch operation is an object with exactly one key.
    private func onlyEntry(of object: [String: JSON], _ what: String) throws -> (key: String, value: JSON) {
        try required(object.count == 1, what)
        return try required(object.first, what)
    }

    private func operation(_ json: [String: JSON], row: String) throws -> ListOp<Value> {
        let only = try onlyEntry(of: json, "one operation")
        let fields = try required(only.value.object)
        func index(_ name: String) throws -> Int { try required(fields[name].int) }
        func item() throws -> Value { try value(required(fields["item"]), as: .declared(row)) }
        switch only.key {
        case "insert": return .insert(index: try index("index"), item: try item())
        case "remove": return .remove(index: try index("index"))
        case "move": return .move(from: try index("from"), to: try index("to"))
        case "replace": return .replace(index: try index("index"), item: try item())
        case "clear": return .clear
        default: throw MalformedFile(description: "Unknown batch operation \(only.key)")
        }
    }

    // A string is an array of UTF-16 code units when it holds a lone surrogate.
    private func string(_ json: JSON) throws -> String {
        if let text = json.string { return text }
        let units = try required(json.ints).map { try required(UInt16(exactly: $0)) }
        let text = String(decoding: units, as: UTF16.self)
        guard text.utf16.elementsEqual(units) else { throw Unrepresentable() }
        return text
    }
}

private struct Vector: Sendable, CustomTestStringConvertible {
    let codec: VectorCodec
    let name: String
    let type: WireType
    let kind: String
    let hex: [UInt8]?
    let writes: [UInt8]?
    let reason: String?
    /// The value to write, or nil when a Swift string cannot hold it.
    let value: Value?
    /// The value read from `hex` by an encode-only vector.
    let reads: Value?
    /// Why the vector could not be parsed. Its test reports this, so one bad vector does not stop the run.
    let problem: String?

    var testDescription: String { name }

    init(_ json: [String: JSON], codec: VectorCodec) {
        self.codec = codec
        name = json["name"].string ?? "a vector with no name"
        let parsed: (WireType, String, [UInt8]?, [UInt8]?, String?, Value?, Value?)
        do {
            parsed = try Self.parse(json, codec: codec)
            problem = nil
        } catch {
            parsed = (.primitive(.unit), "", nil, nil, nil, nil, nil)
            problem = "Could not parse the vector: \(error)"
        }
        (type, kind, hex, writes, reason, value, reads) = parsed
    }

    private static func parse(
        _ json: [String: JSON], codec: VectorCodec
    ) throws -> (WireType, String, [UInt8]?, [UInt8]?, String?, Value?, Value?) {
        let type = try WireType(required(json["type"].string, "a type")[...])
        if let missing = codec.undeclared(in: type) {
            throw MalformedFile(description: "Type \(missing) is not declared in types")
        }
        let kind = try required(json["kind"].string, "a kind")
        var value: Value?
        if kind != "reject" {
            do {
                value = try codec.value(required(json["value"], "a value"), as: type)
            } catch is Unrepresentable {
                value = nil
            }
        }
        return (
            type, kind, try json["hex"].string.map(bytes), try json["writes"].string.map(bytes), json["reason"].string,
            value, try json["reads"].map { try codec.value($0, as: type) }
        )
    }

    func read(_ reader: inout OahuReader) throws(OahuFormatError) -> Value {
        let result = try codec.read(type, from: &reader)
        try reader.ensureEnd()
        return result
    }

    func write(_ value: Value) throws(OahuWriteError) -> [UInt8] {
        try OahuWriter.encode { writer throws(OahuWriteError) in try codec.write(value, as: type, to: &writer) }
    }

    /// Where a primitive or nullable primitive fails, worked out from the bytes. Nil for other types.
    func expectedFailureOffset(in input: [UInt8]) throws -> Int? {
        guard let primitive = type.primitive else { return nil }
        // A valid presence byte is consumed even when its payload fails.
        let start = type.isNullable && reason != "presence-invalid" ? 1 : 0
        guard reason == "leftover-bytes" else { return start }
        if type.isNullable && input.first == 0 { return start }
        switch primitive {
        case .unit: return start
        case .bool: return start + 1
        case .color: return start + 4
        case .double: return start + 8
        case .string, .bytes:
            let last = try required(input[start...].firstIndex { $0 < 0x80 })
            let length = input[start...last].reversed().reduce(0) { ($0 << 7) | Int($1 & 0x7f) }
            return last + 1 + length
        case .varUInt, .count, .int, .long, .instant, .duration, .day, .time:
            let last = try required(input[start...].firstIndex { $0 < 0x80 })
            return last + 1
        }
    }
}

private func bytes(_ hex: String) throws -> [UInt8] {
    try required(hex.count.isMultiple(of: 2))
    var bytes: [UInt8] = []
    var rest = hex[...]
    while !rest.isEmpty {
        bytes.append(try required(UInt8(rest.prefix(2), radix: 16)))
        rest = rest.dropFirst(2)
    }
    return bytes
}

private enum VectorFile {
    // Always test the same file as the C# codecs, regardless of the test process's working directory.
    private static func contents() throws -> [String: JSON] {
        let directory = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
        let data = try Data(contentsOf: directory.appending(path: "../../../../../tests/conformance/wire-format/vectors.json"))
        return try required(JSONDecoder().decode(JSON.self, from: data).object)
    }

    static func vectors() throws -> [Vector] {
        let file = try contents()
        let codec = try VectorCodec(required(file["types"].objects))
        return try required(file["vectors"].objects).map { Vector($0, codec: codec) }
    }

    /// The file's top-level fields. A new one is a new kind of content this harness does not run yet.
    static func sections() throws -> Set<String> {
        Set(try contents().keys)
    }

    /// Every vector's declared type name, read without the harness's own parsing.
    static func declaredTypes() throws -> [String] {
        try required(contents()["vectors"].objects).map { try required($0["type"].string) }
    }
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
        // Swift reasons, not rules of the format, so no vector names them: a vector that gets one fails.
        case .insufficientStack: "insufficient-stack"
        case .unfinishedList: "unfinished-list"
        case .leftoverBytes: "leftover-bytes"
        }
    }
}

extension OahuWriteError {
    fileprivate var vectorCode: String {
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

// The harness interprets each type recursively, and its debug frames are far larger than a generated codec's.
// A value 64 records deep overflows the 512 KiB stack of a Swift Testing thread, so the harness runs on a
// thread of its own and reports problems back.
private func onLargeStack<T: Sendable>(_ body: @escaping @Sendable () throws -> T) throws -> T {
    try onThread(stackSize: 64 << 20, body)
}

extension Vector {
    /// Runs the vector as the README says and describes each way the runtime disagrees with it.
    func problems() throws -> [String] {
        if let problem { return [problem] }
        var problems: [String] = []
        func written(_ value: Value) -> String {
            do throws(OahuWriteError) {
                return hexString(try write(value))
            } catch {
                return "\(error)"
            }
        }

        switch kind {
        case "round-trip", "decode-only", "encode-only":
            let input = try required(hex)
            var reader = OahuReader(input)
            let actual: Value
            do throws(OahuFormatError) {
                actual = try read(&reader)
            } catch {
                return ["Rejected \(hexString(input)): \(error)"]
            }
            // Swift strings cannot contain the lone UTF-16 surrogates in encode-only inputs.
            // Those vectors specify the string Swift must read from the reference writer's bytes.
            let expected = kind == "encode-only" ? try required(reads) : try required(value)
            if actual != expected { problems.append("Read \(actual), expected \(expected)") }
            let bytes = kind == "decode-only" ? writes : input
            if let bytes, written(value ?? expected) != hexString(bytes) {
                problems.append("Wrote \(written(value ?? expected)), expected \(hexString(bytes))")
            }
        case "reject":
            let input = try required(hex)
            var offsets: [Int] = []
            // Check each failure both as a whole message and after a two-byte field.
            for prefix: [UInt8] in [[], [0xac, 0x02]] {
                var reader = OahuReader(prefix + input)
                if !prefix.isEmpty, (try? reader.readVarUInt()) != 300 { problems.append("Misread the prefix") }
                do throws(OahuFormatError) {
                    _ = try read(&reader)
                    problems.append("Accepted a malformed message after \(prefix.count) bytes")
                } catch {
                    if error.reason.vectorCode != reason { problems.append("Rejected for \(error.reason)") }
                    // Whatever the value's shape, the reader stays where the error points.
                    if reader.remaining != prefix.count + input.count - error.offset {
                        problems.append("Left \(reader.remaining) bytes after an error at \(error.offset)")
                    }
                    offsets.append(error.offset - prefix.count)
                }
            }
            if offsets.count == 2 && offsets[0] != offsets[1] { problems.append("Offsets \(offsets) moved with the prefix") }
            if let expected = try expectedFailureOffset(in: input), offsets.first.map({ $0 != expected }) == true {
                problems.append("Rejected at \(offsets[0]), expected \(expected)")
            }
        case "refuse":
            guard let value else {
                // A Swift string cannot hold a lone surrogate, so these row keys cannot be built.
                if reason != "row-key" { problems.append("Could not build the value") }
                break
            }
            do throws(OahuWriteError) {
                problems.append("Wrote \(hexString(try write(value))), which the format refuses")
            } catch {
                if error.vectorCode != reason { problems.append("Refused for \(error)") }
            }
        default:
            problems.append("Unexpected vector kind \(kind)")
        }
        return problems
    }
}

private func hexString(_ bytes: [UInt8]) -> String {
    bytes.map { String($0, radix: 16).count == 1 ? "0" + String($0, radix: 16) : String($0, radix: 16) }.joined()
}

/// Checks that the harness reports a vector that breaks the README's layout instead of skipping it.
struct WireVectorHarnessTests {
    private static let types = """
        [{"name": "Row", "record": [{"name": "Key", "type": "string"}]},
         {"name": "Shape", "union": [{"name": "Dot", "fields": []}, {"name": "Box", "fields": []}]}]
        """

    private static func parse(type: String, value: String) throws -> Vector {
        func json(_ text: String) throws -> JSON { try JSONDecoder().decode(JSON.self, from: Data(text.utf8)) }
        let codec = try VectorCodec(required(json(types).objects))
        let vector = try json(#"{"name": "v", "type": "\#(type)", "kind": "refuse", "value": \#(value)}"#)
        return Vector(try required(vector.object), codec: codec)
    }

    @Test func aWellFormedUnionAndBatchParse() throws {
        #expect(try Self.parse(type: "Shape", value: #"{"Box": {}}"#).problem == nil)
        let batch = #"[{"insert": {"index": 0, "item": {"Key": "a"}}}]"#
        #expect(try Self.parse(type: "batch<Row>", value: batch).problem == nil)
    }

    @Test(arguments: [
        ("Shape", #"{"Dot": {}, "Box": {}}"#),
        ("batch<Row>", #"[{"insert": {"index": 0, "item": {"Key": "a"}}, "remove": {"index": 0}}]"#),
        ("batch<Row>", #"[{"swap": {"index": 0}}]"#),
    ])
    func aMalformedUnionOrOperationIsAProblem(type: String, value: String) throws {
        let problem = try #require(try Self.parse(type: type, value: value).problem)
        #expect(problem.contains("Expected one") || problem.contains("Unknown batch operation swap"))
    }
}

struct WireVectorTests {
    @Test func everyVectorRuns() throws {
        #expect(try VectorFile.sections() == ["about", "reasons", "refusals", "types", "vectors"])
        let vectors = try onLargeStack { try VectorFile.vectors() }
        #expect(vectors.count == (try VectorFile.declaredTypes().count))
        #expect(Set(vectors.compactMap(\.type.primitive)) == Set(Primitive.allCases))
        for kind in ["round-trip", "decode-only", "encode-only", "reject", "refuse"] {
            #expect(vectors.contains { $0.kind == kind })
        }
        #expect(vectors.contains { if case .batch = $0.type { true } else { false } })
        #expect(vectors.contains { if case .nullable = $0.type { $0.value == .absent } else { false } })
        // Only refusals of a row key with a lone surrogate cannot be built in Swift.
        let unbuilt = vectors.filter { $0.kind != "reject" && $0.kind != "encode-only" && $0.value == nil }
        #expect(unbuilt.map(\.name).sorted() == [
            "batch.insert-key-lone-low-surrogate-after-clear",
            "batch.replace-key-lone-high-surrogate",
            "batch.replace-key-low-then-high-surrogate",
        ])
    }

    @Test(arguments: try onLargeStack { try VectorFile.vectors() })
    private func vector(_ vector: Vector) throws {
        for problem in try onLargeStack({ try vector.problems() }) {
            Issue.record(Comment(rawValue: problem))
        }
    }
}

/// A row of a vector's batch, keyed by its declared `Key` field.
private struct VectorRow: OahuKeyedRow, Equatable {
    let value: Value
    let key: String
}

/// What a keyed list does with one message: the rows it then has, or the fault it reports.
private enum ListOutcome: Equatable {
    case rows([VectorRow])
    case fault(String)
}

/// Each batch vector the reader accepts or rejects, sent to a keyed list through the connection. A malformed one is
/// reported as the reader rejects it. A well-formed one is checked as the plain rules check it: as a replay when it is
/// a valid one, and as a change to an empty list.
@MainActor
struct KeyedListVectorTests {
    @Test func everyBatchVectorDrivesAKeyedListAsThePlainRulesSay() throws {
        let vectors = try onLargeStack { try VectorFile.vectors() }.filter { vector in
            guard case .batch = vector.type else { return false }
            return ["round-trip", "decode-only", "reject"].contains(vector.kind)
        }
        var outcomes: [String: Int] = [:]
        for vector in vectors {
            guard case .batch(let rowType) = vector.type, vector.problem == nil, let input = vector.hex else {
                Issue.record("\(vector.name) cannot be run")
                continue
            }
            let codec = vector.codec
            let readRow = { (reader: inout OahuReader) throws(OahuFormatError) -> VectorRow in
                let value = try codec.read(.declared(rowType), from: &reader)
                return VectorRow(value: value, key: codec.key(of: value, in: rowType))
            }
            var reader = OahuReader(input)
            let operations: [ListOp<VectorRow>]
            do throws(OahuFormatError) {
                operations = try reader.readBatch(readRow)
                try reader.ensureEnd()
            } catch {
                let expected = ListOutcome.fault(
                    "fault Stream 9 received a message that does not decode: \(error.reason) at byte \(error.offset).")
                #expect(vector.kind == "reject", "\(vector.name)")
                #expect(change(input, readRow) == expected, "\(vector.name)")
                outcomes["malformed", default: 0] += 1
                continue
            }
            if case .success(let rows) = naiveBatch(operations, to: nil) {
                #expect(replay(input, readRow) == rows, "\(vector.name)")
                outcomes["replay", default: 0] += 1
            }
            let expected: ListOutcome
            switch naiveBatch(operations, to: []) {
            case .success(let rows):
                expected = .rows(rows)
                outcomes["accepted", default: 0] += 1
            case .failure(let rejection):
                expected = .fault("fault Stream 9 refused a message: \(rejection.message)")
                outcomes["refused", default: 0] += 1
            }
            #expect(change(input, readRow) == expected, "\(vector.name)")
        }
        // Every way through is taken.
        #expect(outcomes.keys.sorted() == ["accepted", "malformed", "refused", "replay"])
    }

    /// The rows a list opens with when `input` is its replay.
    private func replay(
        _ input: [UInt8], _ readRow: @escaping (inout OahuReader) throws(OahuFormatError) -> VectorRow
    ) -> [VectorRow] {
        let port = ConnectionPort(ConnectionLog())
        port.replay = { [unowned port] stream in input.withUnsafeBytes { port.sink!.receive(stream, bytes: $0.baseAddress, length: $0.count) } }
        return Array(connect(port).openList(9, readRow: readRow).initial)
    }

    /// What a list opened empty does when `input` arrives.
    private func change(
        _ input: [UInt8], _ readRow: @escaping (inout OahuReader) throws(OahuFormatError) -> VectorRow
    ) -> ListOutcome {
        let port = ConnectionPort(ConnectionLog())
        port.replay = { [unowned port] stream in port.send(stream) { writer throws(OahuWriteError) in try writer.writeBatch([ListOp<VectorRow>.clear], key: \.key) { _, _ in } } }
        let connection = connect(port)
        var rows: [VectorRow] = []
        connection.openList(9, readRow: readRow).onChange { rows = Array($0) }
        input.withUnsafeBytes { port.sink!.receive(9, bytes: $0.baseAddress, length: $0.count) }
        if let fault = port.log.faults.first { return .fault(fault) }
        return .rows(rows)
    }
}
