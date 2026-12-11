import Darwin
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

// The same codec with each list's loop written out, as a generated codec writes it: a record is one frame of its
// own and the frames of `nested`, whatever the lists around its children.
private func readNodeInline(_ reader: inout OahuReader) throws(OahuFormatError) -> Node {
    try reader.nested { reader throws(OahuFormatError) in
        let number = try reader.readInt()
        var children: FourLists<FourLists<Node>> = []
        var list1 = try reader.readListCount()
        children.reserveCapacity(list1.count)
        while reader.nextItem(&list1) {
            var items1: [[[FourLists<Node>]]] = []
            var list2 = try reader.readListCount()
            items1.reserveCapacity(list2.count)
            while reader.nextItem(&list2) {
                var items2: [[FourLists<Node>]] = []
                var list3 = try reader.readListCount()
                items2.reserveCapacity(list3.count)
                while reader.nextItem(&list3) {
                    var items3: [FourLists<Node>] = []
                    var list4 = try reader.readListCount()
                    items3.reserveCapacity(list4.count)
                    while reader.nextItem(&list4) {
                        var items4: FourLists<Node> = []
                        var list5 = try reader.readListCount()
                        items4.reserveCapacity(list5.count)
                        while reader.nextItem(&list5) {
                            var items5: [[[Node]]] = []
                            var list6 = try reader.readListCount()
                            items5.reserveCapacity(list6.count)
                            while reader.nextItem(&list6) {
                                var items6: [[Node]] = []
                                var list7 = try reader.readListCount()
                                items6.reserveCapacity(list7.count)
                                while reader.nextItem(&list7) {
                                    var items7: [Node] = []
                                    var list8 = try reader.readListCount()
                                    items7.reserveCapacity(list8.count)
                                    while reader.nextItem(&list8) { items7.append(try readNodeInline(&reader)) }
                                    items6.append(items7)
                                }
                                items5.append(items6)
                            }
                            items4.append(items5)
                        }
                        items3.append(items4)
                    }
                    items2.append(items3)
                }
                items1.append(items2)
            }
            children.append(items1)
        }
        return Node(number: number, children: children)
    }
}

private func writeNodeInline(_ writer: inout OahuWriter, _ node: Node) throws(OahuWriteError) {
    try writer.nested { writer throws(OahuWriteError) in
        writer.writeInt(node.number)
        var list1 = try writer.writeListCount(node.children)
        while let items1 = writer.nextItem(&list1) {
            var list2 = try writer.writeListCount(items1)
            while let items2 = writer.nextItem(&list2) {
                var list3 = try writer.writeListCount(items2)
                while let items3 = writer.nextItem(&list3) {
                    var list4 = try writer.writeListCount(items3)
                    while let items4 = writer.nextItem(&list4) {
                        var list5 = try writer.writeListCount(items4)
                        while let items5 = writer.nextItem(&list5) {
                            var list6 = try writer.writeListCount(items5)
                            while let items6 = writer.nextItem(&list6) {
                                var list7 = try writer.writeListCount(items6)
                                while let items7 = writer.nextItem(&list7) {
                                    var list8 = try writer.writeListCount(items7)
                                    while let child = writer.nextItem(&list8) { try writeNodeInline(&writer, child) }
                                }
                            }
                        }
                    }
                }
            }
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

/// The two ways to write Node's codec.
private enum Codec: CaseIterable, Sendable {
    /// A closure for each list, through `readList` and `writeList`.
    case closures
    /// Each list's loop written out, through `readListCount` and `writeListCount`.
    case inlineLoops

    func read(_ reader: inout OahuReader) throws(OahuFormatError) -> Node {
        switch self {
        case .closures: try readNode(&reader)
        case .inlineLoops: try readNodeInline(&reader)
        }
    }

    func write(_ writer: inout OahuWriter, _ node: Node) throws(OahuWriteError) {
        switch self {
        case .closures: try writeNode(&writer, node)
        case .inlineLoops: try writeNodeInline(&writer, node)
        }
    }
}

// The codecs recurse on the call stack. The deepest point of the thread's stack reached, from its top, found by filling
// the unused stack with a pattern: for chain(64), the closure codec reaches 395 KiB to write and 362 KiB to read
// unoptimized, and 200 KiB and 112 KiB optimized; the inline codec 149 KiB and 135 KiB unoptimized, and 42 KiB and
// 36 KiB optimized. For wrappedChain(64), the closure codec reaches 531 KiB and 490 KiB unoptimized, and 296 KiB and
// 114 KiB optimized; the inline codec 264 KiB and 197 KiB unoptimized, and 42 KiB and 36 KiB optimized. 512 KiB,
// the default stack of a secondary thread on Apple platforms, holds each of them, with 117 KiB to spare at least,
// except the unoptimized closure codec of Wrapped: its last records start within the reader's and writer's 64 KiB
// reserve, so the floor refuses them. The tests of the deepest values run on a thread asked for that size and check
// what they found on the test's own thread. A Thread reports 12 KiB more than it asked for, 524 KiB here.
private let guaranteedStack = 512 << 10

private func onGuaranteedStack<T: Sendable>(_ body: @escaping @Sendable () throws -> T) throws -> T {
    try onThread(stackSize: guaranteedStack, body)
}

// A Thread asked for 68 KiB reports 80 KiB, 16 KiB above the reserve: too little for 64 levels of either codec in
// either build, which take at least 29 KiB. The tests check the size the thread reports against that.
private let smallStack = 68 << 10
private let smallestNeed = 29 << 10
private let reserve = 64 << 10

/// The stack the current thread reports.
private func reportedStack() -> Int {
    pthread_get_stacksize_np(pthread_self())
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

/// Where each Node of chainBytes(levels) starts.
private func chainStarts(_ levels: Int32) throws -> Set<Int> {
    var starts: Set<Int> = []
    for number in 1...levels {
        // Node `number` ends chainBytes(number) as its number and an empty outer list.
        let last = try OahuWriter.encode { writer throws(OahuWriteError) in
            writer.writeInt(number)
            try writer.writeCount(0)
        }
        starts.insert(try chainBytes(number).count - last.count)
    }
    return starts
}

/// A record that holds itself through eight lists, with a present nullable value around each list and around the
/// child: the shape of issue 584.
private struct Wrapped: Equatable {
    let number: Int32
    let children: Lists1
}

/// Nullable lists, outermost first: `Lists1` is `[Lists2]?`, down to `Lists8`, which is `[Wrapped?]?`.
private typealias Lists1 = [Lists2]?
private typealias Lists2 = [Lists3]?
private typealias Lists3 = [Lists4]?
private typealias Lists4 = [Lists5]?
private typealias Lists5 = [Lists6]?
private typealias Lists6 = [Lists7]?
private typealias Lists7 = [Lists8]?
private typealias Lists8 = [Wrapped?]?

// A closure for each list and each nullable value.
private func readWrapped(_ reader: inout OahuReader) throws(OahuFormatError) -> Wrapped {
    try reader.nested { reader throws(OahuFormatError) in
        Wrapped(number: try reader.readInt(), children: try readLists(&reader))
    }
}

// The lists one inside another, written out because each level has its own type.
private func readLists(_ reader: inout OahuReader) throws(OahuFormatError) -> Lists1 {
    try reader.readNullable { reader throws(OahuFormatError) in
        try reader.readList { reader throws(OahuFormatError) in
            try reader.readNullable { reader throws(OahuFormatError) in
                try reader.readList { reader throws(OahuFormatError) in
                    try reader.readNullable { reader throws(OahuFormatError) in
                        try reader.readList { reader throws(OahuFormatError) in
                            try reader.readNullable { reader throws(OahuFormatError) in
                                try reader.readList { reader throws(OahuFormatError) in
                                    try reader.readNullable { reader throws(OahuFormatError) in
                                        try reader.readList { reader throws(OahuFormatError) in
                                            try reader.readNullable { reader throws(OahuFormatError) in
                                                try reader.readList { reader throws(OahuFormatError) in
                                                    try reader.readNullable { reader throws(OahuFormatError) in
                                                        try reader.readList { reader throws(OahuFormatError) in
                                                            try reader.readNullable { reader throws(OahuFormatError) in
                                                                try reader.readList { reader throws(OahuFormatError) in
                                                                    try reader.readNullable(readWrapped)
                                                                }
                                                            }
                                                        }
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

private func writeWrapped(_ writer: inout OahuWriter, _ node: Wrapped) throws(OahuWriteError) {
    try writer.nested { writer throws(OahuWriteError) in
        writer.writeInt(node.number)
        try writer.writeNullable(node.children) { writer, lists throws(OahuWriteError) in
            try writer.writeList(lists) { writer, lists throws(OahuWriteError) in
                try writer.writeNullable(lists) { writer, lists throws(OahuWriteError) in
                    try writer.writeList(lists) { writer, lists throws(OahuWriteError) in
                        try writer.writeNullable(lists) { writer, lists throws(OahuWriteError) in
                            try writer.writeList(lists) { writer, lists throws(OahuWriteError) in
                                try writer.writeNullable(lists) { writer, lists throws(OahuWriteError) in
                                    try writer.writeList(lists) { writer, lists throws(OahuWriteError) in
                                        try writer.writeNullable(lists) { writer, lists throws(OahuWriteError) in
                                            try writer.writeList(lists) { writer, lists throws(OahuWriteError) in
                                                try writer.writeNullable(lists) { writer, lists throws(OahuWriteError) in
                                                    try writer.writeList(lists) { writer, lists throws(OahuWriteError) in
                                                        try writer.writeNullable(lists) { writer, lists throws(OahuWriteError) in
                                                            try writer.writeList(lists) { writer, lists throws(OahuWriteError) in
                                                                try writer.writeNullable(lists) { writer, lists throws(OahuWriteError) in
                                                                    try writer.writeList(lists) { writer, child throws(OahuWriteError) in
                                                                        try writer.writeNullable(child, writeWrapped)
                                                                    }
                                                                }
                                                            }
                                                        }
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

// The same codec as a generated one writes it: presence bytes with readPresence and writePresence, and each
// list's loop written out.
private func readWrappedInline(_ reader: inout OahuReader) throws(OahuFormatError) -> Wrapped {
    try reader.nested { reader throws(OahuFormatError) in
        let number = try reader.readInt()
        var value1: Lists1 = nil
        if try reader.readPresence() {
            var items1: [Lists2] = []
            var list1 = try reader.readListCount()
            items1.reserveCapacity(list1.count)
            while reader.nextItem(&list1) {
                var value2: Lists2 = nil
                if try reader.readPresence() {
                    var items2: [Lists3] = []
                    var list2 = try reader.readListCount()
                    items2.reserveCapacity(list2.count)
                    while reader.nextItem(&list2) {
                        var value3: Lists3 = nil
                        if try reader.readPresence() {
                            var items3: [Lists4] = []
                            var list3 = try reader.readListCount()
                            items3.reserveCapacity(list3.count)
                            while reader.nextItem(&list3) {
                                var value4: Lists4 = nil
                                if try reader.readPresence() {
                                    var items4: [Lists5] = []
                                    var list4 = try reader.readListCount()
                                    items4.reserveCapacity(list4.count)
                                    while reader.nextItem(&list4) {
                                        var value5: Lists5 = nil
                                        if try reader.readPresence() {
                                            var items5: [Lists6] = []
                                            var list5 = try reader.readListCount()
                                            items5.reserveCapacity(list5.count)
                                            while reader.nextItem(&list5) {
                                                var value6: Lists6 = nil
                                                if try reader.readPresence() {
                                                    var items6: [Lists7] = []
                                                    var list6 = try reader.readListCount()
                                                    items6.reserveCapacity(list6.count)
                                                    while reader.nextItem(&list6) {
                                                        var value7: Lists7 = nil
                                                        if try reader.readPresence() {
                                                            var items7: [Lists8] = []
                                                            var list7 = try reader.readListCount()
                                                            items7.reserveCapacity(list7.count)
                                                            while reader.nextItem(&list7) {
                                                                var value8: Lists8 = nil
                                                                if try reader.readPresence() {
                                                                    var items8: [Wrapped?] = []
                                                                    var list8 = try reader.readListCount()
                                                                    items8.reserveCapacity(list8.count)
                                                                    while reader.nextItem(&list8) {
                                                                        items8.append(try reader.readPresence() ? try readWrappedInline(&reader) : nil)
                                                                    }
                                                                    value8 = items8
                                                                }
                                                                items7.append(value8)
                                                            }
                                                            value7 = items7
                                                        }
                                                        items6.append(value7)
                                                    }
                                                    value6 = items6
                                                }
                                                items5.append(value6)
                                            }
                                            value5 = items5
                                        }
                                        items4.append(value5)
                                    }
                                    value4 = items4
                                }
                                items3.append(value4)
                            }
                            value3 = items3
                        }
                        items2.append(value3)
                    }
                    value2 = items2
                }
                items1.append(value2)
            }
            value1 = items1
        }
        return Wrapped(number: number, children: value1)
    }
}

private func writeWrappedInline(_ writer: inout OahuWriter, _ node: Wrapped) throws(OahuWriteError) {
    try writer.nested { writer throws(OahuWriteError) in
        writer.writeInt(node.number)
        writer.writePresence(node.children != nil)
        if let items1 = node.children {
            var list1 = try writer.writeListCount(items1)
            while let value2 = writer.nextItem(&list1) {
                writer.writePresence(value2 != nil)
                if let items2 = value2 {
                    var list2 = try writer.writeListCount(items2)
                    while let value3 = writer.nextItem(&list2) {
                        writer.writePresence(value3 != nil)
                        if let items3 = value3 {
                            var list3 = try writer.writeListCount(items3)
                            while let value4 = writer.nextItem(&list3) {
                                writer.writePresence(value4 != nil)
                                if let items4 = value4 {
                                    var list4 = try writer.writeListCount(items4)
                                    while let value5 = writer.nextItem(&list4) {
                                        writer.writePresence(value5 != nil)
                                        if let items5 = value5 {
                                            var list5 = try writer.writeListCount(items5)
                                            while let value6 = writer.nextItem(&list5) {
                                                writer.writePresence(value6 != nil)
                                                if let items6 = value6 {
                                                    var list6 = try writer.writeListCount(items6)
                                                    while let value7 = writer.nextItem(&list6) {
                                                        writer.writePresence(value7 != nil)
                                                        if let items7 = value7 {
                                                            var list7 = try writer.writeListCount(items7)
                                                            while let value8 = writer.nextItem(&list7) {
                                                                writer.writePresence(value8 != nil)
                                                                if let items8 = value8 {
                                                                    var list8 = try writer.writeListCount(items8)
                                                                    while let child = writer.nextItem(&list8) {
                                                                        writer.writePresence(child != nil)
                                                                        if let child { try writeWrappedInline(&writer, child) }
                                                                    }
                                                                }
                                                            }
                                                        }
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

/// `levels` Wrapped records, each the only child of the one before; the last has no lists.
private func wrappedChain(_ levels: Int32) -> Wrapped {
    var node = Wrapped(number: levels, children: nil)
    for number in (1..<levels).reversed() {
        node = Wrapped(number: number, children: [[[[[[[[node]]]]]]]])
    }
    return node
}

/// The bytes of wrappedChain(levels), built without recursion.
private func wrappedChainBytes(_ levels: Int32) throws -> [UInt8] {
    try OahuWriter.encode { writer throws(OahuWriteError) in
        for number in 1...levels {
            writer.writeInt(number)
            guard number < levels else {
                writer.writePresence(false)
                break
            }
            for _ in 0..<8 {
                writer.writePresence(true)
                try writer.writeCount(1)
            }
            writer.writePresence(true)
        }
    }
}

/// Where each Wrapped record of wrappedChainBytes(levels) starts.
private func wrappedChainStarts(_ levels: Int32) throws -> Set<Int> {
    var starts: Set<Int> = []
    for number in 1...levels {
        // Record `number` ends wrappedChainBytes(number) as its number and an absent outer list.
        let last = try OahuWriter.encode { writer throws(OahuWriteError) in
            writer.writeInt(number)
            writer.writePresence(false)
        }
        starts.insert(try wrappedChainBytes(number).count - last.count)
    }
    return starts
}

private enum WrappedCodec: CaseIterable, Sendable {
    /// A closure for each list and each nullable value.
    case closures
    /// Presence bytes and list loops written out, as a generated codec writes them.
    case inline

    func read(_ reader: inout OahuReader) throws(OahuFormatError) -> Wrapped {
        switch self {
        case .closures: try readWrapped(&reader)
        case .inline: try readWrappedInline(&reader)
        }
    }

    func write(_ writer: inout OahuWriter, _ node: Wrapped) throws(OahuWriteError) {
        switch self {
        case .closures: try writeWrapped(&writer, node)
        case .inline: try writeWrappedInline(&writer, node)
        }
    }

    /// Whether 64 levels fit above the reserve on a thread asked for 512 KiB. The closure codec does not in an
    /// unoptimized build, where it is refused instead: see the figures above `guaranteedStack`.
    var fitsTheGuaranteedStack: Bool {
        #if DEBUG
        self == .inline
        #else
        true
        #endif
    }
}

// Holds chain(64) for a thread whose closure must not be the one to free it.
private final class Deepest: Sendable {
    let node = chain(64)
}

// Lets a reader cross to another thread and back, which the reader allows between its calls.
private final class Handoff: @unchecked Sendable {
    var reader: OahuReader?
    var error: OahuFormatError?
    var stack = 0
}

struct RecursionTests {
    @Test(arguments: Codec.allCases)
    private func writesTheDeepestNodeOnA512KiBStack(_ codec: Codec) throws {
        let node = chain(64)
        let bytes = try onGuaranteedStack {
            try OahuWriter.encode { writer throws(OahuWriteError) in try codec.write(&writer, node) }
        }
        #expect(bytes == (try chainBytes(64)))
    }

    @Test(arguments: Codec.allCases)
    private func readsTheDeepestNodeOnA512KiBStack(_ codec: Codec) throws {
        let bytes = try chainBytes(64)
        let (same, remaining) = try onGuaranteedStack {
            var reader = OahuReader(bytes)
            return (try codec.read(&reader) == chain(64), reader.remaining)
        }
        #expect(same)
        #expect(remaining == 0)
    }

    @Test(arguments: Codec.allCases)
    private func readingDeeperThanTheStackAllowsIsRejectedWhereARecordStarts(_ codec: Codec) throws {
        let bytes = try chainBytes(64)
        let (failure, stack) = try onThread(stackSize: smallStack) {
            (rejection(bytes) { reader throws(OahuFormatError) in _ = try codec.read(&reader) }.map { ($0.error, $0.remaining) },
             reportedStack())
        }
        #expect(stack - reserve < smallestNeed)
        let (error, remaining) = try #require(failure)
        #expect(error.reason == .insufficientStack)
        // Some records were read before the floor, and the reader stays at the start of the one it rejected.
        #expect(error.offset > 0)
        #expect(try chainStarts(64).contains(error.offset))
        #expect(remaining == bytes.count - error.offset)
    }

    @Test(arguments: Codec.allCases)
    private func writingDeeperThanTheStackAllowsIsRefused(_ codec: Codec) throws {
        // Freeing chain(64) releases its children recursively, which takes more stack than the small thread has.
        // Its closure, which the thread may release after the test has moved on, holds the Node unowned, so the
        // test's own thread frees it.
        let deepest = Deepest()
        let (refusal, encoded, restored, stack) = try onThread(stackSize: smallStack) { [unowned deepest] in
            let node = deepest.node
            // What the codec itself throws, before encode turns the refusal into the message's.
            var refusal: OahuWriteError?
            _ = try? OahuWriter.encode { writer throws(OahuWriteError) in
                do throws(OahuWriteError) {
                    try codec.write(&writer, node)
                } catch {
                    refusal = error
                }
            }
            let encoded = Result { () throws(OahuWriteError) in
                try OahuWriter.encode { writer throws(OahuWriteError) in try? codec.write(&writer, node) }
            }
            // The refusal is the call's, so restoring a copy saved before the value keeps it.
            let restored = Result { () throws(OahuWriteError) in
                try OahuWriter.encode { writer throws(OahuWriteError) in
                    let saved = writer
                    try? codec.write(&writer, node)
                    writer = saved
                    writer.writeBool(true)
                }
            }
            return (refusal, encoded, restored, reportedStack())
        }
        withExtendedLifetime(deepest) {}
        #expect(stack - reserve < smallestNeed)
        #expect(refusal == .insufficientStack)
        #expect(throws: OahuWriteError.insufficientStack) { try encoded.get() }
        #expect(throws: OahuWriteError.insufficientStack) { try restored.get() }
    }

    @Test func aReaderMovedToAnotherThreadInsideAValueChecksThatThreadsStack() throws {
        // A record with no fields around chain(63): the outer record is read on a large stack and the chain on a
        // small one, by the same reader. A floor kept from the large stack would let the chain overflow the small
        // one, or reject the chain's first record, depending on where the two stacks lie.
        let bytes = try chainBytes(63)
        let (failure, stack) = try onGuaranteedStack {
            let handoff = Handoff()
            let failure = rejection(bytes) { reader throws(OahuFormatError) in
                try reader.nested { reader throws(OahuFormatError) in
                    handoff.reader = reader
                    try? onThread(stackSize: smallStack) {
                        handoff.stack = reportedStack()
                        do throws(OahuFormatError) {
                            _ = try readNodeInline(&handoff.reader!)
                        } catch {
                            handoff.error = error
                        }
                    }
                    reader = handoff.reader!
                    if let error = handoff.error { throw error }
                }
            }.map { ($0.error, $0.remaining) }
            return (failure, handoff.stack)
        }
        #expect(stack - reserve < smallestNeed)
        let (error, remaining) = try #require(failure)
        #expect(error.reason == .insufficientStack)
        // The small thread read records before its own floor stopped it.
        #expect(error.offset > 0)
        #expect(try chainStarts(63).contains(error.offset))
        #expect(remaining == bytes.count - error.offset)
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

    @Test(arguments: Codec.allCases)
    private func rejectsTheNextRecordBeforeReadingItsFields(_ codec: Codec) throws {
        let message = try chainBytes(65)
        // The 65th Node is its number and an empty outer list.
        let lastRecordSize = try OahuWriter.encode { writer throws(OahuWriteError) in
            writer.writeInt(65)
            try writer.writeCount(0)
        }.count
        let failure = try onGuaranteedStack {
            rejection(message) { reader throws(OahuFormatError) in _ = try codec.read(&reader) }.map { ($0.error, $0.remaining) }
        }
        let (error, remaining) = try #require(failure)
        #expect(error.reason == .tooDeep)
        #expect(error.offset == message.count - lastRecordSize)
        #expect(remaining == lastRecordSize)
    }

    @Test(arguments: Codec.allCases)
    private func refusesARecordAtDepth65(_ codec: Codec) throws {
        let (refusal, encoded) = try onGuaranteedStack {
            let deepest = chain(64)
            // What nested itself throws, before encode turns the refusal into the message's.
            var refusal: OahuWriteError?
            _ = try? OahuWriter.encode { writer throws(OahuWriteError) in
                do throws(OahuWriteError) {
                    try writer.nested { writer throws(OahuWriteError) in try codec.write(&writer, deepest) }
                } catch {
                    refusal = error
                }
            }
            let encoded = Result { () throws(OahuWriteError) in
                try OahuWriter.encode { writer throws(OahuWriteError) in
                    try? writer.nested { writer throws(OahuWriteError) in try codec.write(&writer, deepest) }
                }
            }
            return (refusal, encoded)
        }
        #expect(refusal == .tooDeep)
        #expect(throws: OahuWriteError.tooDeep) { try encoded.get() }
    }

    @Test(arguments: WrappedCodec.allCases)
    private func writesTheDeepestWrappedRecordOnA512KiBStackOrRefusesIt(_ codec: WrappedCodec) throws {
        let encoded = try onGuaranteedStack {
            let node = wrappedChain(64)
            return Result { () throws(OahuWriteError) in
                try OahuWriter.encode { writer throws(OahuWriteError) in try codec.write(&writer, node) }
            }
        }
        if codec.fitsTheGuaranteedStack {
            #expect(try encoded.get() == (try wrappedChainBytes(64)))
        } else {
            #expect(throws: OahuWriteError.insufficientStack) { try encoded.get() }
        }
    }

    @Test(arguments: WrappedCodec.allCases)
    private func readsTheDeepestWrappedRecordOnA512KiBStackOrRejectsIt(_ codec: WrappedCodec) throws {
        let bytes = try wrappedChainBytes(64)
        let (outcome, remaining) = try onGuaranteedStack {
            var reader = OahuReader(bytes)
            let outcome = Result { () throws(OahuFormatError) in try codec.read(&reader) == wrappedChain(64) }
            return (outcome, reader.remaining)
        }
        if codec.fitsTheGuaranteedStack {
            #expect(try outcome.get())
            #expect(remaining == 0)
        } else {
            guard case .failure(let error) = outcome else {
                Issue.record("The closure codec read 64 levels on 512 KiB unoptimized; update fitsTheGuaranteedStack")
                return
            }
            #expect(error.reason == .insufficientStack)
            // Some records were read before the floor, and the reader stays at the start of the one it rejected.
            #expect(error.offset > 0)
            #expect(try wrappedChainStarts(64).contains(error.offset))
            #expect(remaining == bytes.count - error.offset)
        }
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
