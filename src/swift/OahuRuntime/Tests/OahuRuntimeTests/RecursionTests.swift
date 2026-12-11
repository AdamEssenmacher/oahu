import OahuRuntime
import Testing

private typealias FourLists<T> = [[[[T]]]]

/// A record that holds itself through eight lists, the most a contract value's type allows between records.
private struct Node: Equatable {
    let number: Int32
    let children: FourLists<FourLists<Node>>
}

private func readFourLists<T>(
    _ reader: inout OahuReader, _ read: (inout OahuReader) throws(OahuFormatError) -> T
) throws(OahuFormatError) -> FourLists<T> {
    try reader.readList { reader throws(OahuFormatError) in
        try reader.readList { reader throws(OahuFormatError) in
            try reader.readList { reader throws(OahuFormatError) in try reader.readList(read) }
        }
    }
}

private func writeFourLists<T>(
    _ writer: inout OahuWriter, _ lists: FourLists<T>, _ write: (inout OahuWriter, T) throws(OahuWriteError) -> Void
) throws(OahuWriteError) {
    try writer.writeList(lists) { writer, lists throws(OahuWriteError) in
        try writer.writeList(lists) { writer, lists throws(OahuWriteError) in
            try writer.writeList(lists) { writer, items throws(OahuWriteError) in try writer.writeList(items, write) }
        }
    }
}

private func readNode(_ reader: inout OahuReader) throws(OahuFormatError) -> Node {
    try reader.nested { reader throws(OahuFormatError) in
        Node(
            number: try reader.readInt(),
            children: try readFourLists(&reader) { reader throws(OahuFormatError) in
                try readFourLists(&reader, readNode)
            })
    }
}

private func writeNode(_ writer: inout OahuWriter, _ node: Node) throws(OahuWriteError) {
    try writer.nested { writer throws(OahuWriteError) in
        writer.writeInt(node.number)
        try writeFourLists(&writer, node.children) { writer, lists throws(OahuWriteError) in
            try writeFourLists(&writer, lists, writeNode)
        }
    }
}

// The last record has an empty outer list. Each earlier record has one child.
private func chain(_ levels: Int32) -> Node {
    var node = Node(number: levels, children: [])
    for number in (1..<levels).reversed() {
        node = Node(number: number, children: [[[[[[[[node]]]]]]]])
    }
    return node
}

/// The value of `record Tree(string Name, OahuList<Tree> Children)` that is `levels` deep.
private struct Tree: Equatable {
    let name: String
    let children: [Tree]

    init(levels: Int) {
        var tree = Tree(name: "\(levels)", children: [])
        for level in (1..<levels).reversed() {
            tree = Tree(name: "\(level)", children: [tree])
        }
        self = tree
    }

    private init(name: String, children: [Tree]) {
        self.name = name
        self.children = children
    }

    static func read(_ reader: inout OahuReader) throws(OahuFormatError) -> Tree {
        try reader.nested { reader throws(OahuFormatError) in
            Tree(name: try reader.readString(), children: try reader.readList(read))
        }
    }

    static func write(_ writer: inout OahuWriter, _ tree: Tree) throws(OahuWriteError) {
        try writer.nested { writer throws(OahuWriteError) in
            try writer.writeString(tree.name)
            try writer.writeList(tree.children, write)
        }
    }
}

// The codecs recurse on the call stack once for each record and each list around it. For chain(64), the
// deepest point of the thread's stack is about 469 KiB from its top when writing and 431 KiB when reading
// unoptimized, and 174 KiB and 120 KiB optimized. 512 KiB, the default stack of a secondary thread on Apple
// platforms, holds either direction in a debug or a release build, with 42 KiB to spare at least, so the tests
// of the deepest Node run on a thread of exactly that size and check what they found on the test's own thread.
private let guaranteedStack = 512 << 10

private func onGuaranteedStack<T: Sendable>(_ body: @escaping @Sendable () throws -> T) throws -> T {
    try onThread(stackSize: guaranteedStack, body)
}

/// The bytes of `levels` Nodes, each the only item of the one before, built without recursion.
private func chainBytes(_ levels: Int32) throws -> [UInt8] {
    try OahuWriter.encode { writer throws(OahuWriteError) in
        for number in 1...levels {
            writer.writeInt(number)
            for _ in 0..<(number == levels ? 1 : 8) { try writer.writeCount(number == levels ? 0 : 1) }
        }
    }
}

struct RecursionTests {
    @Test func writesTheDeepestNodeOnA512KiBStack() throws {
        let node = chain(64)
        let bytes = try onGuaranteedStack {
            try OahuWriter.encode { writer throws(OahuWriteError) in try writeNode(&writer, node) }
        }
        #expect(bytes == (try chainBytes(64)))
    }

    @Test func readsTheDeepestNodeOnA512KiBStack() throws {
        let bytes = try chainBytes(64)
        let (same, remaining) = try onGuaranteedStack {
            var reader = OahuReader(bytes)
            return (try readNode(&reader) == chain(64), reader.remaining)
        }
        #expect(same)
        #expect(remaining == 0)
    }

    @Test func eachItemOfAListStartsAgainFromTheListsDepth() throws {
        let (same, remaining) = try onGuaranteedStack {
            let nodes = [chain(64), chain(64)]
            let bytes = try OahuWriter.encode { writer throws(OahuWriteError) in try writer.writeList(nodes, writeNode) }
            var reader = OahuReader(bytes)
            return (try reader.readList(readNode) == nodes, reader.remaining)
        }
        #expect(same)
        #expect(remaining == 0)
    }

    @Test func rejectsTheNextRecordBeforeReadingItsFields() throws {
        let message = try chainBytes(65)
        // The 65th Node is its number and an empty outer list.
        let lastRecordSize = try OahuWriter.encode { writer throws(OahuWriteError) in
            writer.writeInt(65)
            try writer.writeCount(0)
        }.count
        let failure = try onGuaranteedStack {
            rejection(message) { reader throws(OahuFormatError) in _ = try readNode(&reader) }.map { ($0.error, $0.remaining) }
        }
        let (error, remaining) = try #require(failure)
        #expect(error.reason == .tooDeep)
        #expect(error.offset == message.count - lastRecordSize)
        #expect(remaining == lastRecordSize)
    }

    @Test func refusesARecordAtDepth65() throws {
        let (refusal, encoded) = try onGuaranteedStack {
            let deepest = chain(64)
            // What nested itself throws, before encode turns the refusal into the message's.
            var refusal: OahuWriteError?
            _ = try? OahuWriter.encode { writer throws(OahuWriteError) in
                do throws(OahuWriteError) {
                    try writer.nested { writer throws(OahuWriteError) in try writeNode(&writer, deepest) }
                } catch {
                    refusal = error
                }
            }
            let encoded = Result { () throws(OahuWriteError) in
                try OahuWriter.encode { writer throws(OahuWriteError) in
                    try? writer.nested { writer throws(OahuWriteError) in try writeNode(&writer, deepest) }
                }
            }
            return (refusal, encoded)
        }
        #expect(refusal == .tooDeep)
        #expect(throws: OahuWriteError.tooDeep) { try encoded.get() }
    }

    @Test func aRecordWithOneListReachesTheLimitOnTheTestsOwnStack() throws {
        let tree = Tree(levels: 64)
        let bytes = try OahuWriter.encode { writer throws(OahuWriteError) in try Tree.write(&writer, tree) }
        var reader = OahuReader(bytes)
        #expect(try Tree.read(&reader) == tree)
        try reader.ensureEnd()

        #expect(throws: OahuWriteError.tooDeep) {
            try OahuWriter.encode { writer throws(OahuWriteError) in try Tree.write(&writer, Tree(levels: 65)) }
        }
        // The 65th Tree is its empty name and an empty list.
        let failure = try #require(rejection(Array(repeating: [0, 1], count: 64).flatMap { $0 } + [0, 0]) {
            reader throws(OahuFormatError) in _ = try Tree.read(&reader)
        })
        #expect(failure.error.reason == .tooDeep)
        #expect(failure.error.offset == 128)
        #expect(failure.remaining == 2)
    }
}
