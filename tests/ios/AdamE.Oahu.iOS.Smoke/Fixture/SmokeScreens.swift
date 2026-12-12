import Foundation
import OahuRuntime
import OahuSwiftUI
import SwiftUI

// Screen providers for the smoke app's test contracts, found by the host by their Objective-C class names.
// SmokeGreetingScreenProvider is written as the Swift emitter will write a model and its provider, except that it
// records what it did for the smoke app; the others break a rule on purpose. Each hash is the first 8 bytes of the
// SHA-256 of the contract's signature, the same as the Android smoke app's providers of the same contracts.

/// What the providers did, for the smoke app. Main thread only.
@MainActor
@objc(OAHUSmokeScreens)
public final class SmokeScreens: NSObject {
    static var greetingModel: SmokeGreetingModel?
    static weak var port: OahuPort?
    static weak var handle: OahuScreen?
    static var liveProviders = 0
    static var closes = 0
    static var providers = 0
    static var mismatchCreates = 0
    static var inheritedCount = -1

    /// The greeting of the last screen created, or nil if none was.
    @objc public static func greeting() -> String? { greetingModel?.greeting }

    /// Calls the last screen's method Hold.
    @objc public static func hold() { greetingModel?.hold() }

    /// How many times a greeting screen closed its model.
    @objc public static func closeCount() -> Int { closes }

    /// How many greeting providers the host created.
    @objc public static func providerCount() -> Int { providers }

    /// How many times the mismatched provider was asked for a screen.
    @objc public static func mismatchCreateCount() -> Int { mismatchCreates }

    /// Whether the port the last provider was given is still alive. Swift holds it weakly.
    @objc public static func hasPort() -> Bool { port != nil }

    /// How many provider instances are alive: the host lets go of each once its screen is created or refused.
    @objc public static func liveProviderCount() -> Int { liveProviders }

    /// Whether the handle the last provider returned is alive. Swift holds it weakly.
    @objc public static func hasHandle() -> Bool { handle != nil }

    /// The port the last provider was given, while it is alive.
    @objc public static func lastPort() -> AnyObject? { port }

    /// The count the inherited provider's screen opened with, or -1 if none was created.
    @objc public static func inheritedOpenedCount() -> Int { inheritedCount }

    /// Forgets the last screen, its port and handle, and the counts, except the live providers'.
    @objc public static func reset() {
        greetingModel = nil
        port = nil
        handle = nil
        closes = 0
        providers = 0
        mismatchCreates = 0
        inheritedCount = -1
    }
}

// oahu 1 contract SmokeGreeting
// stream 0 state Greeting: string
// member 0 method Hold()
@MainActor
final class SmokeGreetingModel {
    private let connection: OahuConnection
    private(set) var greeting: String

    init(port: OahuPort) {
        connection = OahuConnection(port: port)
        let opened = connection.openState(0) { (reader: inout OahuReader) throws(OahuFormatError) in
            try reader.readString()
        }
        greeting = opened.initial
        opened.onChange { [weak self] in self?.greeting = $0 }
    }

    func hold() { connection.run(0) { _ in } }

    func close() { connection.close() }
}

/// Counts its instances, so the smoke app can see that the host lets go of each provider it creates.
class SmokeCountedProvider: NSObject {
    override init() {
        super.init()
        MainActor.assumeIsolated { SmokeScreens.liveProviders += 1 }
    }

    deinit {
        MainActor.assumeIsolated { SmokeScreens.liveProviders -= 1 }
    }
}

@objc(OAHUSmokeGreetingScreenProvider)
final class SmokeGreetingScreenProvider: SmokeCountedProvider, OahuScreenProvider {
    override init() {
        super.init()
        MainActor.assumeIsolated { SmokeScreens.providers += 1 }
    }

    // 0xe0f6c9de20263b99
    var contractHash: UInt64 { 0xe0f6_c9de_2026_3b99 }

    func createScreen(port: OahuPort) -> OahuScreenHandle {
        let model = SmokeGreetingModel(port: port)
        SmokeScreens.greetingModel = model
        SmokeScreens.port = port
        let screen = OahuScreen(onClose: {
            SmokeScreens.closes += 1
            model.close()
        }) {
            Text(model.greeting)
        }
        SmokeScreens.handle = screen
        return screen
    }
}

// oahu 1 contract SmokeMismatch
// stream 0 state Count: int
// The contract's hash is 0x5cf7426d4513cefa. This provider has another, so the host never asks it for a screen.
@objc(OAHUSmokeMismatchScreenProvider)
final class SmokeMismatchScreenProvider: SmokeCountedProvider, OahuScreenProvider {
    var contractHash: UInt64 { 0x0123_4567_89ab_cdef }

    func createScreen(port: OahuPort) -> OahuScreenHandle {
        SmokeScreens.mismatchCreates += 1
        fatalError("The host asked a provider whose hash differs for a screen.")
    }
}

// oahu 1 contract SmokeNotProvider
// A class with a provider's name that does not adopt the provider protocol.
@objc(OAHUSmokeNotProviderScreenProvider)
final class SmokeNotProviderScreenProvider: NSObject {}

// oahu 1 contract SmokeInherited
// stream 0 state Count: int
// A provider that inherits its conformance from a base class, which Swift's cast to the protocol's type accepts.
class SmokeInheritedBase: SmokeCountedProvider, OahuScreenProvider {
    required override init() {
        super.init()
    }

    // 0x8e2de7b3fd89225a
    var contractHash: UInt64 { 0x8e2d_e7b3_fd89_225a }

    func createScreen(port: OahuPort) -> OahuScreenHandle {
        let connection = OahuConnection(port: port)
        let count = connection.openState(0) { (reader: inout OahuReader) throws(OahuFormatError) in
            try reader.readInt()
        }
        SmokeScreens.inheritedCount = Int(count.initial)
        let screen = OahuScreen(onClose: connection.close) { Text("\(count.initial)") }
        SmokeScreens.handle = screen
        return screen
    }
}

@objc(OAHUSmokeInheritedScreenProvider)
final class SmokeInheritedScreenProvider: SmokeInheritedBase {}
