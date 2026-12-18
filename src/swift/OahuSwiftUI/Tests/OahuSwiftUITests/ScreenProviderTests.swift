import Foundation
import ObjectiveC
import OahuRuntime
import SwiftUI
import Testing
@testable import OahuSwiftUI

// A provider written as the emitter writes one, found and called as the .NET host does: by its Objective-C class
// name and the protocol's selectors, never by its Swift type.
@objc(OAHUProviderProbeScreenProvider)
final class ProviderProbeScreenProvider: NSObject, OahuScreenProvider {
    nonisolated(unsafe) static var created = 0
    nonisolated(unsafe) static var lastConnection: OahuConnection?

    override init() {
        Self.created += 1
        super.init()
    }

    var contractHash: UInt64 { 0x32c2_9e54_8631_f521 }

    func createScreen(port: OahuPort) -> OahuScreenHandle {
        let connection = OahuConnection(port: port)
        Self.lastConnection = connection
        return OahuScreen(onClose: connection.close) { EmptyView() }
    }
}

// Not a provider, though it has a provider's name.
@objc(OAHUNotAProviderScreenProvider)
final class NotAProviderScreenProvider: NSObject {}

@MainActor
struct ScreenProviderTests {
    @Test func theHostFindsTheProviderByNameAndProtocol() throws {
        let type: AnyClass = try #require(NSClassFromString("OAHUProviderProbeScreenProvider"))
        let protocolByName = try #require(objc_getProtocol("OAHUScreenProvider"))
        #expect(class_conformsToProtocol(type, protocolByName))
        let notProvider: AnyClass = try #require(NSClassFromString("OAHUNotAProviderScreenProvider"))
        #expect(!class_conformsToProtocol(notProvider, protocolByName))
    }

    @Test func eachScreenGetsANewProviderAndTheHashIsTheContracts() throws {
        let type = try #require(NSClassFromString("OAHUProviderProbeScreenProvider") as? OahuScreenProvider.Type)
        let before = ProviderProbeScreenProvider.created
        let first = type.init()
        let second = type.init()
        #expect(ProviderProbeScreenProvider.created == before + 2)
        #expect(first !== second)
        #expect(first.contractHash == 0x32c2_9e54_8631_f521)
    }

    @Test func theProviderConnectsAScreenOnThePortItIsGiven() throws {
        let type = try #require(NSClassFromString("OAHUProviderProbeScreenProvider") as? OahuScreenProvider.Type)
        let port = RecordingPort()
        let handle = type.init().createScreen(port: port)
        #expect(port.sinks == 1)
        #expect(handle is OahuScreen)
        let connection = try #require(ProviderProbeScreenProvider.lastConnection)
        #expect(!connection.isClosed)
        handle.close()
        #expect(connection.isClosed)
        ProviderProbeScreenProvider.lastConnection = nil
    }

    @Test func theSelectorsAreTheFixedObjectiveCNames() {
        let type: AnyClass = ProviderProbeScreenProvider.self
        #expect(class_getInstanceMethod(type, NSSelectorFromString("contractHash")) != nil)
        #expect(class_getInstanceMethod(type, NSSelectorFromString("createScreenWithPort:")) != nil)
    }
}

/// A port that counts the sinks connected to it.
private final class RecordingPort: NSObject, OahuPort {
    nonisolated(unsafe) var sinks = 0
    nonisolated(unsafe) private var sink: OahuSink?

    func connect(_ sink: OahuSink) {
        sinks += 1
        self.sink = sink
    }

    func subscribe(_ stream: Int32) {}
    func unsubscribe(_ stream: Int32) {}
    func run(_ member: Int32, bytes: UnsafeRawPointer?, length: Int) {}
    func run(_ member: Int32, call: Int64, bytes: UnsafeRawPointer?, length: Int) -> Bool { true }
    func cancel(_ call: Int64) {}
    func reportFault(_ message: String) {}
}
