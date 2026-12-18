@testable import EmitterVectors
import OahuRuntime
import Testing

// EmitterVectors declares types named String, Bool, Double, Array, Error and Result, which hide the standard
// library's in this file; it names those with their module, as generated code does.

/// The generated codec of one type expression of the vector file, with the runtime's nullable and list codecs around
/// a generated one.
private protocol AnyCodec: Swift.Sendable {
    /// Reads the bytes as one whole message and writes what it read.
    func rewrite(_ bytes: [UInt8]) -> Outcome
    /// Writes a value of the codec's type.
    func encode(_ value: Any) -> Outcome
    var nullable: any AnyCodec { get }
    var list: any AnyCodec { get }
}

private enum Outcome: Swift.Equatable {
    case wrote([UInt8])
    case rejected(OahuRuntime.OahuFormatError)
    case refused(OahuRuntime.OahuWriteError)
}

private struct Codec<Value: Swift.Sendable>: AnyCodec {
    let read: @Sendable (inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Value
    let write: @Sendable (inout OahuRuntime.OahuWriter, Value) throws(OahuRuntime.OahuWriteError) -> Void

    func rewrite(_ bytes: [UInt8]) -> Outcome {
        var reader = OahuRuntime.OahuReader(bytes)
        let value: Value
        do throws(OahuRuntime.OahuFormatError) {
            value = try read(&reader)
            try reader.ensureEnd()
        } catch {
            return .rejected(error)
        }
        return encode(value)
    }

    func encode(_ value: Any) -> Outcome {
        guard let value = value as? Value else { fatalError("\(value) is not a \(Value.self)") }
        do throws(OahuRuntime.OahuWriteError) {
            return .wrote(try OahuRuntime.OahuWriter.encode { (writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in try write(&writer, value) })
        } catch {
            return .refused(error)
        }
    }

    var nullable: any AnyCodec {
        Codec<Value?>(
            read: { (reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) in try reader.readNullable(read) },
            write: { (writer: inout OahuRuntime.OahuWriter, value: Value?) throws(OahuRuntime.OahuWriteError) in try writer.writeNullable(value, write) })
    }

    var list: any AnyCodec {
        Codec<[Value]>(
            read: { (reader: inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) in try reader.readList(read) },
            write: { (writer: inout OahuRuntime.OahuWriter, value: [Value]) throws(OahuRuntime.OahuWriteError) in try writer.writeList(value, write) })
    }
}

private func codec<Value: Swift.Sendable>(
    _ read: @escaping @Sendable (inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Value,
    _ write: @escaping @Sendable (inout OahuRuntime.OahuWriter, Value) throws(OahuRuntime.OahuWriteError) -> Void
) -> any AnyCodec {
    Codec(read: read, write: write)
}

/// Each record, union and enum of the vector file, by its name, through the codec the Swift emitter generated.
private let declared: [Swift.String: any AnyCodec] = [
    "Item": codec(Item._read, Item._write),
    "Empty": codec(Empty._read, Empty._write),
    "Tagged": codec(Tagged._read, Tagged._write),
    "Pair": codec(Pair._read, Pair._write),
    "Sampler": codec(Sampler._read, Sampler._write),
    "Swatch": codec(Swatch._read, Swatch._write),
    "Schedule": codec(Schedule._read, Schedule._write),
    "Attachment": codec(Attachment._read, Attachment._write),
    "Priority": codec(Priority._read, Priority._write),
    "Solo": codec(Solo._read, Solo._write),
    "Wide": codec(Wide._read, Wide._write),
    "Point": codec(Point._read, Point._write),
    "Screen": codec(Screen._read, Screen._write),
    "Wrapper": codec(Wrapper._read, Wrapper._write),
    "Paint": codec(Paint._read, Paint._write),
    "Payload": codec(Payload._read, Payload._write),
    "Row": codec(Row._read, Row._write),
    "TaskRow": codec(TaskRow._read, TaskRow._write),
    "Tree": codec(Tree._read, Tree._write),
    "Link": codec(Link._read, Link._write),
    "Marked": codec(Marked._read, Marked._write),
    "DoublePoint": codec(DoublePoint._read, DoublePoint._write),
    "Node": codec(Node._read, Node._write),
    "Folder": codec(Folder._read, Folder._write),
    "Shape": codec(Shape._read, Shape._write),
    "Steps": codec(Steps._read, Steps._write),
    "KeyedTree": codec(KeyedTree._read, KeyedTree._write),
]

/// The codec of a type expression whose innermost type is declared, such as `list<Item?>`.
private func typeCodec(_ type: Swift.String) throws -> any AnyCodec {
    if type.hasSuffix("?") { return try typeCodec(Swift.String(type.dropLast())).nullable }
    if type.hasPrefix("list<"), type.hasSuffix(">") { return try typeCodec(Swift.String(type.dropFirst(5).dropLast())).list }
    guard let codec = declared[type] else { throw MalformedFile(description: "No generated codec for \(type)") }
    return codec
}

/// The value of a refused vector, built with the generated declarations: the vectors the writer refuses for depth.
private func refusedValue(of type: Swift.String, _ json: JSONValue) throws -> Any {
    func double(_ json: JSONValue) throws -> Swift.Double {
        guard let bits = UInt64(try json.text, radix: 16) else { throw MalformedFile(description: "Not a double: \(json)") }
        return Swift.Double(bitPattern: bits)
    }
    func point(_ json: JSONValue) throws -> DoublePoint {
        DoublePoint(x: try double(json["X"]), y: try double(json["Y"]))
    }
    func tree(_ json: JSONValue) throws -> Tree {
        Tree(name: try json["Name"].text, children: try json["Children"].items.map(tree))
    }
    func link(_ json: JSONValue) throws -> Link {
        Link(name: try json["Name"].text, next: try json["Next"].isNull ? nil : link(json["Next"]))
    }
    func marked(_ json: JSONValue) throws -> Marked {
        _ = try json["Marker"]
        return Marked(marker: Empty(), next: try json["Next"].isNull ? nil : marked(json["Next"]))
    }
    func shape(_ json: JSONValue) throws -> Shape {
        let (name, fields) = try json.onlyField
        switch name {
        case "Circle": return .circle(center: try point(fields["Center"]), radius: try double(fields["Radius"]))
        case "Group": return .group(shapes: try fields["Shapes"].items.map(shape))
        default: throw MalformedFile(description: "No case \(name) of Shape")
        }
    }
    func steps(_ json: JSONValue) throws -> Steps {
        let (name, fields) = try json.onlyField
        switch name {
        case "Stop": return .stop
        case "Step": return .step(next: try steps(fields["Next"]))
        default: throw MalformedFile(description: "No case \(name) of Steps")
        }
    }
    func node(_ json: JSONValue) throws -> Node {
        Node(name: try json["Name"].text, origin: try point(json["Origin"]), children: try json["Children"].items.map(node))
    }

    switch type {
    case "Tree": return try tree(json)
    case "Link": return try link(json)
    case "Marked": return try marked(json)
    case "Shape": return try shape(json)
    case "Steps": return try steps(json)
    case "Node": return try node(json)
    default: throw MalformedFile(description: "No builder for a refused \(type)")
    }
}

/// The vectors whose type uses a record, union or enum, but not the keyed list's batches, which the generated model
/// runs.
private let vectors = VectorFile.contents.vectors.filter { !$0.type.hasPrefix("batch<") && !VectorFile.declared(in: $0.type).isEmpty }

struct WireValueVectorTests {
    @Test func everyTypeOfTheFileHasAGeneratedCodecAndManyVectorsUseThem() {
        #expect(VectorFile.contents.types.sorted() == declared.keys.sorted())
        #expect(vectors.count >= 100)
        for kind in ["round-trip", "decode-only", "reject", "refuse"] {
            #expect(vectors.contains { $0.kind == kind }, "No \(kind) vector uses a declared type")
        }
    }

    // Decode the bytes, check the end, write the value: the bytes are the vector's, or for a vector that reads a
    // longer form, those it says a writer writes. A rejected vector fails for its reason, and a refused value for its.
    @Test(arguments: vectors)
    func matchesTheWireFormat(_ vector: Vector) throws {
        let codec = try typeCodec(vector.type)
        switch vector.kind {
        case "round-trip", "decode-only":
            let input = try #require(vector.hex)
            let expected = vector.kind == "decode-only" ? try #require(vector.writes) : input
            #expect(codec.rewrite(input) == .wrote(expected), "\(vector.name): from \(hexString(input))")
        case "reject":
            let outcome = codec.rewrite(try #require(vector.hex))
            guard case let .rejected(error) = outcome else {
                Issue.record("\(vector.name): \(outcome), expected a rejection for \(vector.reason ?? "")")
                return
            }
            #expect(error.reason.vectorCode == vector.reason, "\(vector.name): \(error)")
        case "refuse":
            let outcome = codec.encode(try refusedValue(of: vector.type, try #require(vector.value)))
            guard case let .refused(error) = outcome else {
                Issue.record("\(vector.name): \(outcome), expected a refusal for \(vector.reason ?? "")")
                return
            }
            #expect(error.vectorCode == vector.reason, "\(vector.name): \(error)")
        default:
            Issue.record("\(vector.name): a vector of kind \(vector.kind), which this suite does not run")
        }
    }
}
