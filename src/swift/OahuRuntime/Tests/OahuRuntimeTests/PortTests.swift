import Foundation
import ObjectiveC
import OahuRuntime
import Testing

/// Replays one string on subscribe and records the rest.
private final class TestPort: NSObject, OahuPort {
    var sink: OahuSink?
    var unsubscribed: [Int32] = []
    var runs: [(member: Int32, argument: [UInt8])] = []
    var awaitedCalls: [Int64] = []
    var cancelled: [Int64] = []
    var faults: [String] = []

    func connect(_ sink: OahuSink) { self.sink = sink }

    func subscribe(_ stream: Int32) {
        let message = try! OahuWriter.encode { writer throws(OahuWriteError) in
            try writer.writeString("Draft \(stream)")
            writer.writeLong(-65)
        }
        message.withUnsafeBytes { sink!.receive(stream, bytes: $0.baseAddress, length: $0.count) }
    }

    func unsubscribe(_ stream: Int32) { unsubscribed.append(stream) }

    func run(_ member: Int32, bytes: UnsafeRawPointer?, length: Int) {
        runs.append((member, Array(UnsafeRawBufferPointer(start: bytes, count: length))))
    }

    /// Records the call as `run` does, and answers that it completes later unless its id is even.
    func run(_ member: Int32, call: Int64, bytes: UnsafeRawPointer?, length: Int) -> Bool {
        run(member, bytes: bytes, length: length)
        awaitedCalls.append(call)
        return call % 2 == 0
    }

    func cancel(_ call: Int64) { cancelled.append(call) }

    func reportFault(_ message: String) { faults.append(message) }
}

/// Decodes each message inside the call, as the connection must.
private final class TestSink: NSObject, OahuSink {
    var received: [(stream: Int32, text: String, number: Int64)] = []
    var onReceive: (() -> Void)?

    func receive(_ stream: Int32, bytes: UnsafeRawPointer?, length: Int) {
        var reader = OahuReader(UnsafeRawBufferPointer(start: bytes, count: length))
        let text = try! reader.readString()
        let number = try! reader.readLong()
        try! reader.ensureEnd()
        received.append((stream, text, number))
        onReceive?()
    }

    var completed: [Int64] = []

    func complete(_ call: Int64) { completed.append(call) }
}

/// Records the raw arguments of each message.
private final class EmptySink: NSObject, OahuSink {
    let onReceive: (Int32, UnsafeRawPointer?, Int) -> Void
    init(_ onReceive: @escaping (Int32, UnsafeRawPointer?, Int) -> Void) { self.onReceive = onReceive }
    func receive(_ stream: Int32, bytes: UnsafeRawPointer?, length: Int) { onReceive(stream, bytes, length) }
    func complete(_ call: Int64) {}
}

struct PortTests {
    @Test func aSubscriptionReplaysThroughTheSinkWithinTheCall() {
        let port = TestPort()
        let sink = TestSink()
        let objcPort: OahuPort = port
        objcPort.connect(sink)
        #expect(port.sink === sink)

        objcPort.subscribe(3)
        #expect(sink.received.count == 1)
        #expect(sink.received.first?.stream == 3)
        #expect(sink.received.first?.text == "Draft 3")
        #expect(sink.received.first?.number == -65)
    }

    @Test func theSinkCanCallThePortBackDuringReceive() {
        let port = TestPort()
        let sink = TestSink()
        port.connect(sink)
        // The port holds the sink, and this callback holds the port.
        defer { sink.onReceive = nil }
        sink.onReceive = {
            let argument: [UInt8] = [1, 0x80, 1]
            argument.withUnsafeBytes { port.run(7, bytes: $0.baseAddress, length: $0.count) }
            port.unsubscribe(2)
        }

        port.subscribe(2)
        #expect(port.runs.count == 1)
        #expect(port.runs.first?.member == 7)
        #expect(port.runs.first?.argument == [1, 0x80, 1])
        #expect(port.unsubscribed == [2])
    }

    /// Calls through the protocols, so making `bytes` non-optional fails to compile.
    @Test func emptyMessagesCanHaveNullBytes() {
        let port = TestPort()
        let objcPort: OahuPort = port
        objcPort.run(0, bytes: nil, length: 0)
        #expect(port.runs.first?.argument == [])

        var received: (stream: Int32, length: Int, isNull: Bool)?
        let objcSink: OahuSink = EmptySink { received = ($0, $2, $1 == nil) }
        objcSink.receive(4, bytes: nil, length: 0)
        #expect(received?.stream == 4)
        #expect(received?.length == 0)
        #expect(received?.isNull == true)
    }

    /// Calls through the protocols, so the 64-bit id and the `BOOL` result go through Objective-C dispatch.
    @Test func anAwaitedRunCarriesItsIdAndAnswersWhetherACompletionFollows() {
        let port = TestPort()
        let sink = TestSink()
        let objcPort: OahuPort = port
        let objcSink: OahuSink = sink
        let id: Int64 = 0x1_0000_0003
        let argument: [UInt8] = [4]
        let completed = argument.withUnsafeBytes { objcPort.run(9, call: id, bytes: $0.baseAddress, length: $0.count) }
        #expect(!completed)
        #expect(objcPort.run(9, call: id + 1, bytes: nil, length: 0))
        #expect(port.awaitedCalls == [id, id + 1])
        #expect(port.runs.map(\.argument) == [[4], []])
        objcSink.complete(id)
        #expect(sink.completed == [id])
    }

    /// Calls through the protocol, so the 64-bit id of `cancelCall:` goes through Objective-C dispatch.
    @Test func aCancelCarriesItsId() {
        let port = TestPort()
        let objcPort: OahuPort = port
        objcPort.cancel(0x1_0000_0003)
        #expect(port.cancelled == [0x1_0000_0003])
    }

    /// Calls through the protocol, so the bridged `reportFault:` goes through Objective-C dispatch.
    @Test func aTestPortRecordsAFaultAndReturns() {
        let port = TestPort()
        let objcPort: OahuPort = port
        objcPort.reportFault("bad batch")
        #expect(port.faults == ["bad batch"])
    }
}

/// The .NET host binds these names, so a rename or a signature change must fail here.
struct PortObjectiveCNameTests {
    /// Looks each selector up by name and returns its type encoding, after checking the protocol declares nothing else.
    private static func encodings(of proto: Protocol, _ selectors: [String]) -> [String: String] {
        var result: [String: String] = [:]
        for selector in selectors {
            let method = protocol_getMethodDescription(proto, NSSelectorFromString(selector), true, true)
            result[selector] = method.types.map { String(cString: $0) }
        }
        for (required, instance) in [(true, true), (false, true), (true, false), (false, false)] {
            var count: UInt32 = 0
            free(protocol_copyMethodDescriptionList(proto, required, instance, &count))
            #expect(count == (required && instance ? UInt32(selectors.count) : 0))
        }
        return result
    }

    @Test func thePortHasItsStableNamesAndEncodings() throws {
        // Referencing the Swift protocol keeps its Objective-C protocol linked.
        _ = (any OahuPort).self
        let proto = try #require(objc_getProtocol("OAHUPort"))
        #expect(protocol_conformsToProtocol(proto, NSObjectProtocol.self))
        let expected = [
            "connectSink:": "v24@0:8@16",
            "subscribeStream:": "v20@0:8i16",
            "unsubscribeStream:": "v20@0:8i16",
            "runMember:bytes:length:": "v36@0:8i16^v20q28",
            "runMember:call:bytes:length:": "B44@0:8i16q20^v28q36",
            "cancelCall:": "v24@0:8q16",
            "reportFault:": "v24@0:8@16",
        ]
        #expect(Self.encodings(of: proto, Array(expected.keys)) == expected)
    }

    @Test func theSinkHasItsStableNamesAndEncodings() throws {
        _ = (any OahuSink).self
        let proto = try #require(objc_getProtocol("OAHUSink"))
        #expect(protocol_conformsToProtocol(proto, NSObjectProtocol.self))
        let expected = [
            "receiveStream:bytes:length:": "v36@0:8i16^v20q28",
            "completeCall:": "v24@0:8q16",
        ]
        #expect(Self.encodings(of: proto, Array(expected.keys)) == expected)
    }

    @Test(arguments: ["OAHUPort", "OAHUSink"])
    func eachProtocolInheritsExactlyNSObject(_ name: String) throws {
        let proto = try #require(objc_getProtocol(name))
        var count: UInt32 = 0
        let list = protocol_copyProtocolList(proto, &count)
        defer { free(list.map { UnsafeMutableRawPointer($0) }) }
        let names = (0..<Int(count)).map { String(cString: protocol_getName(list![$0])) }
        #expect(names == ["NSObject"])
    }

    @Test func theSwiftNamesAreNotRegisteredInObjectiveC() {
        #expect(objc_getProtocol("OahuPort") == nil)
        #expect(objc_getProtocol("OahuSink") == nil)
    }
}
