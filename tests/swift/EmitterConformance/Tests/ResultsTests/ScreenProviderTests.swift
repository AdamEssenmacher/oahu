import CryptoKit
import Foundation
import OahuRuntime
import OahuSwiftUI
@testable import Results
import Testing

// The generated screen provider, as the iOS host reaches it: by its Objective-C name, through the protocol, with no
// Swift type named. The host's port is a test port that replays the one stream's value at its subscribe.

/// The port the host would give the screen: it answers the subscribe of stream 0 with one value, and records the calls.
private final class ReplayPort: NSObject, OahuPort, @unchecked Swift.Sendable {
    private weak var sink: OahuSink?
    var calls: [Swift.String] = []
    var faults: [Swift.String] = []

    func connect(_ sink: OahuSink) {
        self.sink = sink
    }

    func subscribe(_ stream: Swift.Int32) {
        calls.append("subscribe \(stream)")
        let bytes = try! OahuWriter.encode { (writer: inout OahuWriter) throws(OahuWriteError) in
            try Lookup._writeStream0(&writer, .error(code: 7))
        }
        bytes.withUnsafeBytes { sink?.receive(stream, bytes: $0.baseAddress, length: $0.count) }
    }

    func unsubscribe(_ stream: Swift.Int32) {
        calls.append("unsubscribe \(stream)")
    }

    func run(_ member: Swift.Int32, bytes: UnsafeRawPointer?, length: Swift.Int) {
        calls.append("run \(member)")
    }

    func run(_ member: Swift.Int32, call: Swift.Int64, bytes: UnsafeRawPointer?, length: Swift.Int) -> Swift.Bool {
        calls.append("run \(member) call \(call)")
        return true
    }

    func cancel(_ call: Swift.Int64) {
        calls.append("cancel \(call)")
    }

    func reportFault(_ message: Swift.String) {
        faults.append(message)
    }
}

/// The contract's signature, as the header of its generated model carries it.
private func signature() throws -> Swift.String {
    let model = URL(fileURLWithPath: #filePath)
        .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        .appendingPathComponent("Sources/Results/Generated/Lookup.swift")
    let lines = try Swift.String(contentsOf: model, encoding: .utf8).split(separator: "\n", omittingEmptySubsequences: false)
    return lines.dropFirst(2).prefix { $0.hasPrefix("// ") }.map { $0.dropFirst(3) }.joined(separator: "\n")
}

@Swift.MainActor
struct ScreenProviderTests {
    @Test func theHostFindsTheProviderByItsObjectiveCNameAndItGivesTheContractHash() throws {
        let found: AnyClass = try #require(NSClassFromString("OAHULookupScreenProvider"))
        let type = try #require(found as? (NSObject & OahuScreenProvider).Type)
        #expect(class_conformsToProtocol(found, objc_getProtocol("OAHUScreenProvider")))

        let digest = Swift.Array(SHA256.hash(data: Data(try signature().utf8)))
        let hash = digest.prefix(8).reduce(Swift.UInt64(0)) { $0 << 8 | Swift.UInt64($1) }
        #expect(type.init().contractHash == hash)
        #expect(hash == 0xfcdc_fe9b_bf63_42b6)
    }

    // The screen opens the model on the port, which subscribes the stream, and closing the handle closes the model,
    // which unsubscribes it.
    @Test func aScreenOpensTheModelOnThePortAndItsCloseClosesTheModel() throws {
        let type = try #require(NSClassFromString("OAHULookupScreenProvider") as? (NSObject & OahuScreenProvider).Type)
        let port = ReplayPort()

        let screen = type.init().createScreen(port: port)
        #expect(port.calls == ["subscribe 0"])

        screen.close()
        screen.close()
        #expect(port.calls == ["subscribe 0", "unsubscribe 0"])
        #expect(port.faults.isEmpty)
    }
}
