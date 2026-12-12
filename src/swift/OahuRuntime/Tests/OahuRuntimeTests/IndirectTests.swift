import OahuRuntime
import Testing

/// A record that holds itself, as the Swift emitter writes one for `record {Name: string, Manager: Owner?}`.
private struct Owner: Hashable, Sendable {
    var name: String
    @OahuIndirect var manager: Owner?

    init(name: String, manager: Owner?) {
        self.name = name
        self.manager = manager
    }

    static func read(_ reader: inout OahuReader) throws(OahuFormatError) -> Self {
        try reader.nested { (reader: inout OahuReader) throws(OahuFormatError) -> Self in
            let name = try reader.readString()
            let manager: Owner? = try reader.readPresence() ? try Owner.read(&reader) : nil
            return Self(name: name, manager: manager)
        }
    }

    static func write(_ writer: inout OahuWriter, _ value: Self) throws(OahuWriteError) {
        try writer.nested { (writer: inout OahuWriter) throws(OahuWriteError) in
            try writer.writeString(value.name)
            if let manager = value.manager {
                writer.writePresence(true)
                try Owner.write(&writer, manager)
            } else {
                writer.writePresence(false)
            }
        }
    }
}

/// Holds a value that is neither equatable nor sendable: the wrapper asks nothing of its value.
private final class Plain {}

private struct HoldsPlain {
    @OahuIndirect var plain: Plain
}

private func isSendable<T: Sendable>(_: T.Type) -> Bool { true }

struct IndirectTests {
    private let chain = Owner(name: "a", manager: Owner(name: "b", manager: Owner(name: "c", manager: nil)))

    @Test func aRecordThatHoldsItselfRoundTrips() throws {
        let message = try OahuWriter.encode { writer throws(OahuWriteError) in try Owner.write(&writer, chain) }
        #expect(message == [0x01, 0x61, 0x01, 0x01, 0x62, 0x01, 0x01, 0x63, 0x00])
        var reader = OahuReader(message)
        let read = try Owner.read(&reader)
        try reader.ensureEnd()
        #expect(read == chain)
        #expect(read.manager?.manager?.name == "c")
    }

    @Test func aCopyIsAValue() {
        var copy = chain
        copy.manager?.name = "changed"
        copy.manager?.manager = nil
        #expect(chain.manager?.name == "b")
        #expect(chain.manager?.manager?.name == "c")
        #expect(copy.manager?.name == "changed")
        #expect(copy.manager?.manager == nil)
        copy.manager = nil
        #expect(chain.manager != nil)
    }

    @Test func equalityAndHashingFollowTheValue() {
        let same = Owner(name: "a", manager: Owner(name: "b", manager: Owner(name: "c", manager: nil)))
        let other = Owner(name: "a", manager: Owner(name: "b", manager: Owner(name: "d", manager: nil)))
        #expect(chain == same)
        #expect(chain != other)
        #expect(chain.hashValue == same.hashValue)
        #expect(Set([chain, same, other]).count == 2)
        #expect(OahuIndirect(wrappedValue: 1) == OahuIndirect(wrappedValue: 1))
        #expect(OahuIndirect(wrappedValue: 1) != OahuIndirect(wrappedValue: 2))
    }

    @Test func theValueIsStoredOutOfLine() {
        #expect(MemoryLayout<OahuIndirect<Owner?>>.size == MemoryLayout<UnsafeRawPointer>.size)
        #expect(MemoryLayout<OahuIndirect<(Int, Int, Int, Int)>>.size == MemoryLayout<UnsafeRawPointer>.size)
    }

    @Test func conformancesFollowTheValue() {
        #expect(isSendable(OahuIndirect<Owner?>.self))
        let holder = HoldsPlain(plain: Plain())
        #expect(holder.plain === holder.plain)
    }
}
