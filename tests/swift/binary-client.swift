// A codec module as an app builds it against the prebuilt runtime: compiled from the runtime's module interface
// alone, then run against the runtime's library. check-library-evolution.sh builds and runs it.
import Darwin
import Foundation
import OahuRuntime

func check(_ condition: Bool, _ what: String) {
    if !condition {
        print("FAIL: \(what)")
        exit(1)
    }
}

// Exhaustive switches with no `@unknown default`, as a codec writes them. Each enum must be frozen for these to
// compile against the interface.

func name(_ reason: OahuFormatError.Reason) -> String {
    switch reason {
    case .truncatedVarUInt: "truncatedVarUInt"
    case .varUIntTooLong: "varUIntTooLong"
    case .varUIntOverflow: "varUIntOverflow"
    case .countTooLarge: "countTooLarge"
    case .truncatedBool: "truncatedBool"
    case .invalidBool: "invalidBool"
    case .intOverflow: "intOverflow"
    case .truncatedDouble: "truncatedDouble"
    case .stringLengthExceedsBytes: "stringLengthExceedsBytes"
    case .invalidUTF8: "invalidUTF8"
    case .bytesLengthExceedsBytes: "bytesLengthExceedsBytes"
    case .instantOutOfRange: "instantOutOfRange"
    case .dayOutOfRange: "dayOutOfRange"
    case .timeOutOfRange: "timeOutOfRange"
    case .truncatedColor: "truncatedColor"
    case .invalidPresence: "invalidPresence"
    case .listCountExceedsBytes: "listCountExceedsBytes"
    case .indexOutOfRange: "indexOutOfRange"
    case .emptyBatch: "emptyBatch"
    case .batchCountExceedsBytes: "batchCountExceedsBytes"
    case .tagOutOfRange: "tagOutOfRange"
    case .tooDeep: "tooDeep"
    case .insufficientStack: "insufficientStack"
    case .unfinishedList: "unfinishedList"
    case .leftoverBytes: "leftoverBytes"
    }
}

func name(_ error: OahuWriteError) -> String {
    switch error {
    case .negativeCount: "negativeCount"
    case .countTooLarge: "countTooLarge"
    case .intOverflow: "intOverflow"
    case .instantOutOfRange: "instantOutOfRange"
    case .durationOutOfRange: "durationOutOfRange"
    case .emptyBatch: "emptyBatch"
    case .invalidRowKey: "invalidRowKey"
    case .tooDeep: "tooDeep"
    case .insufficientStack: "insufficientStack"
    case .unfinishedList: "unfinishedList"
    case .listCountMismatch: "listCountMismatch"
    }
}

struct Row: Equatable {
    var key: String
    var title: String?

    static func read(_ reader: inout OahuReader) throws(OahuFormatError) -> Row {
        try reader.nested { reader throws(OahuFormatError) in
            let key = try reader.readString()
            return Row(key: key, title: try reader.readPresence() ? try reader.readString() : nil)
        }
    }

    static func write(_ writer: inout OahuWriter, _ row: Row) throws(OahuWriteError) {
        try writer.nested { writer throws(OahuWriteError) in
            try writer.writeString(row.key)
            writer.writePresence(row.title != nil)
            if let title = row.title { try writer.writeString(title) }
        }
    }
}

// A record with its lists' loops and presence bytes written out, as generated codecs do, and a recursive field.
struct Node: Equatable {
    var value: Int32
    var color: OahuColor
    var rows: [Row]
    var next: Node? { get { nextBox.first } set { nextBox = newValue.map { [$0] } ?? [] } }
    private var nextBox: [Node] = []

    init(value: Int32, color: OahuColor, rows: [Row], next: Node?) {
        (self.value, self.color, self.rows) = (value, color, rows)
        self.next = next
    }

    static func read(_ reader: inout OahuReader) throws(OahuFormatError) -> Node {
        try reader.nested { reader throws(OahuFormatError) in
            let value = try reader.readInt()
            let color = try reader.readColor()
            var rows: [Row] = []
            var list = try reader.readListCount()
            rows.reserveCapacity(list.count)
            while reader.nextItem(&list) { rows.append(try Row.read(&reader)) }
            let next = try reader.readPresence() ? try Node.read(&reader) : nil
            return Node(value: value, color: color, rows: rows, next: next)
        }
    }

    static func write(_ writer: inout OahuWriter, _ node: Node) throws(OahuWriteError) {
        try writer.nested { writer throws(OahuWriteError) in
            writer.writeInt(node.value)
            writer.writeColor(node.color)
            var list = try writer.writeListCount(node.rows)
            while let row = writer.nextItem(&list) { try Row.write(&writer, row) }
            writer.writePresence(node.next != nil)
            if let next = node.next { try Node.write(&writer, next) }
        }
    }
}

func apply(_ operations: [ListOp<Row>], to rows: inout [Row]) {
    for operation in operations {
        switch operation {
        case .insert(let index, let item): rows.insert(item, at: index)
        case .remove(let index): rows.remove(at: index)
        case .move(let from, let to): rows.insert(rows.remove(at: from), at: to)
        case .replace(let index, let item): rows[index] = item
        case .clear: rows.removeAll()
        }
    }
}

func decode<Value>(
    _ bytes: [UInt8], _ read: (inout OahuReader) throws(OahuFormatError) -> Value
) throws(OahuFormatError) -> Value {
    var reader = OahuReader(bytes)
    let value = try read(&reader)
    try reader.ensureEnd()
    return value
}

func run() throws {
    let rows = [Row(key: "a", title: "A"), Row(key: "b", title: nil)]
    var node = Node(value: 1, color: OahuColor(red: 1, green: 2, blue: 3), rows: rows, next: nil)
    for value in 2...40 { node = Node(value: Int32(value), color: node.color, rows: rows, next: node) }
    let bytes = try OahuWriter.encode { writer throws(OahuWriteError) in try Node.write(&writer, node) }
    check(try decode(bytes, Node.read) == node, "a recursive record round trip")

    // The closure forms, with the scopes they open checked by the inlined code and the runtime together.
    let listBytes = try OahuWriter.encode { writer throws(OahuWriteError) in
        try writer.writeList(rows) { writer, row throws(OahuWriteError) in
            try writer.writeNullable(row.title) { writer, title throws(OahuWriteError) in
                try writer.writeString(title)
            }
        }
    }
    let titles = try decode(listBytes) { reader throws(OahuFormatError) in
        try reader.readList { reader throws(OahuFormatError) in
            try reader.readNullable { reader throws(OahuFormatError) in try reader.readString() }
        }
    }
    check(titles == rows.map(\.title), "closure lists and nullable values")

    let operations: [ListOp<Row>] = [
        .clear, .insert(index: 0, item: rows[0]), .insert(index: 1, item: rows[1]), .move(from: 0, to: 1),
        .replace(index: 0, item: Row(key: "b", title: "B")), .remove(index: 1),
    ]
    let batchBytes = try OahuWriter.encode { writer throws(OahuWriteError) in
        try writer.writeBatch(operations, key: \.key, Row.write)
    }
    let batch = try decode(batchBytes) { reader throws(OahuFormatError) in try reader.readBatch(Row.read) }
    var applied: [Row] = []
    apply(batch, to: &applied)
    check(applied == [Row(key: "b", title: "B")], "a batch applied")

    // A day and a time of day, through the inlined reads and writes, with their range checks.
    guard let day = OahuDay(year: 9999, month: 12, day: 31), let time = OahuTime(ticksSinceMidnight: 863_999_999_999)
    else { fatalError("The latest day and time of day are valid.") }
    let civilBytes = try OahuWriter.encode { writer throws(OahuWriteError) in
        writer.writeDay(day)
        writer.writeTime(time)
    }
    check(civilBytes == [0xc0, 0x82, 0xe6, 0x02, 0xfe, 0xff, 0xcd, 0xa6, 0xa5, 0x32], "a day and a time of day written")
    let civil = try decode(civilBytes) { reader throws(OahuFormatError) in (try reader.readDay(), try reader.readTime()) }
    check(civil == (day, time), "a day and a time of day round trip")
    do throws(OahuFormatError) {
        _ = try decode([0x00, 0xc2, 0x82, 0xe6, 0x02]) { reader throws(OahuFormatError) in
            (try reader.readTime(), try reader.readDay())
        }
        check(false, "a day after 9999-12-31 read")
    } catch {
        check(name(error.reason) == "dayOutOfRange" && error.offset == 1, "a late day rejected as \(name(error.reason))")
    }

    // Bytes, through the inlined reads and writes: a slice that does not start at zero, an empty value, and a length
    // past the end, which leaves the reader at the length.
    let content = Data([0xff, 0xde, 0xad, 0x00, 0xc3, 0x28]).dropFirst()
    let binaryBytes = try OahuWriter.encode { writer throws(OahuWriteError) in
        try writer.writeBytes(content)
        try writer.writeBytes(Data())
    }
    check(binaryBytes == [0x05, 0xde, 0xad, 0x00, 0xc3, 0x28, 0x00], "bytes written")
    let binary = try decode(binaryBytes) { reader throws(OahuFormatError) in (try reader.readBytes(), try reader.readBytes()) }
    check(binary.0 == content && binary.1.isEmpty, "bytes round trip")
    var truncated = OahuReader([0x00, 0x03, 0xab, 0xcd])
    do throws(OahuFormatError) {
        _ = try truncated.readBytes()
        _ = try truncated.readBytes()
        check(false, "a length past the end read")
    } catch {
        check(
            name(error.reason) == "bytesLengthExceedsBytes" && error.offset == 1 && truncated.remaining == 3,
            "a length past the end rejected as \(name(error.reason)) at \(error.offset)")
    }

    // A cursor gone on with inside a nullable value: the inlined nextItem sets the mark, and the runtime's ensureEnd
    // reports it.
    let pair: [UInt8] = [2, 1, 1, 7, 0]
    do throws(OahuFormatError) {
        _ = try decode(pair) { reader throws(OahuFormatError) in
            var list = try reader.readListCount()
            _ = reader.nextItem(&list)
            return try reader.readNullable { reader throws(OahuFormatError) in
                _ = reader.nextItem(&list)
                return try reader.readInt()
            }
        }
        check(false, "a cursor misused inside a nullable value was accepted")
    } catch {
        check(name(error.reason) == "unfinishedList", "misuse reported as \(name(error.reason))")
    }
    do throws(OahuWriteError) {
        _ = try OahuWriter.encode { writer throws(OahuWriteError) in
            var list = try writer.writeListCount([1, 2])
            _ = writer.nextItem(&list)
            try writer.writeNullable(1) { writer, _ throws(OahuWriteError) in _ = writer.nextItem(&list) }
        }
        check(false, "a cursor misused inside a nullable value was written")
    } catch {
        check(name(error) == "unfinishedList", "misuse refused as \(name(error))")
    }
    print("PASS")
}

// Faults in a codec that the runtime stops the process on. The script compiles this file with -Ounchecked, which drops
// a `precondition` in the client's own code, so each must still stop here: the check is in the runtime.
let faults: [String: () throws -> Void] = [
    "read-index-of-no-values": {
        var reader = OahuReader([0])
        _ = try reader.readIndex(count: 0)
    },
    "read-cursor-item-of-no-bytes": {
        var reader = OahuReader([1, 0])
        var list = try reader.readListCount()
        while reader.nextItem(&list) {}
    },
    "write-index-out-of-range": {
        _ = try OahuWriter.encode { writer throws(OahuWriteError) in writer.writeIndex(2, count: 2) }
    },
    "write-cursor-item-of-no-bytes": {
        _ = try OahuWriter.encode { writer throws(OahuWriteError) in
            var list = try writer.writeListCount([1])
            while writer.nextItem(&list) != nil {}
        }
    },
    "write-list-item-of-no-bytes": {
        _ = try OahuWriter.encode { writer throws(OahuWriteError) in try writer.writeList([1]) { _, _ in } }
    },
]

let arguments = CommandLine.arguments.dropFirst()
if arguments.first == "faults" {
    print(faults.keys.sorted().joined(separator: "\n"))
} else if let name = arguments.first {
    guard let fault = faults[name] else {
        print("FAIL: no fault named \(name)")
        exit(1)
    }
    try? fault()
    print("FAIL: \(name) did not stop the process")
    exit(1)
} else {
    do {
        try run()
    } catch {
        print("FAIL: \(error)")
        exit(1)
    }
}
