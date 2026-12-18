import Foundation
import OahuRuntime
import OahuSwiftUI
import Observation
import SwiftUI
import UIKit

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
    static var holdReturns = 0
    static var providers = 0
    static var mismatchCreates = 0
    static var inheritedCount = -1
    static var shown: String?
    static var placementsComposed = 0
    static var placementWindow: UIWindow?

    /// The greeting of the last screen created, or nil if none was.
    @objc public static func greeting() -> String? { greetingModel?.greeting }

    /// Calls the last screen's method Hold.
    @objc public static func hold() { greetingModel?.hold() }

    /// Calls the last screen's method Hold awaited, in a task that counts the call's return.
    @objc public static func holdAwaited() {
        guard let model = greetingModel else { return }
        Task {
            await model.hold()
            holdReturns += 1
        }
    }

    /// How many awaited calls of Hold have returned.
    @objc public static func holdReturnCount() -> Int { holdReturns }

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

    /// What a greeting screen drew last, or nil if none drew since the last placement or reset.
    @objc public static func shownGreeting() -> String? { shown }

    /// How many times a placement appeared since the last placement or reset.
    @objc public static func placementCount() -> Int { placementsComposed }

    /// Whether a new placement of the ID would resolve a screen.
    @objc public static func resolves(_ id: Int64) -> Bool { OahuMounts.isRegistered(id) }

    /// Shows `OahuMountView(id:)` in a window of its own on the app's scene, replacing an earlier placement, and
    /// returns true; or returns false if the app has no window scene yet.
    @objc public static func place(_ id: Int64) -> Bool {
        guard let scene = UIApplication.shared.connectedScenes.compactMap({ $0 as? UIWindowScene }).first else {
            return false
        }
        unplace()
        shown = nil
        placementsComposed = 0
        let window = UIWindow(windowScene: scene)
        window.rootViewController = UIHostingController(rootView: SmokePlacement(id: id))
        window.makeKeyAndVisible()
        placementWindow = window
        return true
    }

    /// Takes the placement out of the hierarchy, so it lets go of what it resolved.
    @objc public static func unplace() {
        placementWindow?.isHidden = true
        placementWindow?.rootViewController = nil
        placementWindow = nil
    }

    /// Forgets the last screen, its port and handle, and the counts, except the live providers'.
    @objc public static func reset() {
        shown = nil
        placementsComposed = 0
        greetingModel = nil
        port = nil
        handle = nil
        closes = 0
        holdReturns = 0
        providers = 0
        mismatchCreates = 0
        inheritedCount = -1
    }
}

// oahu 4 contract SmokeGreeting
// stream 0 state Greeting: string
// member 0 method Hold() task
@MainActor
@Observable
final class SmokeGreetingModel {
    @ObservationIgnored private let connection: OahuConnection
    private(set) var greeting: String

    init(port: OahuPort) {
        connection = OahuConnection(port: port)
        let opened = connection.openState(0) { (reader: inout OahuReader) throws(OahuFormatError) in
            try reader.readString()
        }
        greeting = opened.initial
        opened.onChange { [weak self] in self?.greeting = $0 }
    }

    // The two functions of a method that returns a Task, as the emitter writes them: a call with `await` picks the
    // async one, and a call without it the other.
    func hold() { connection.run(0) { _ in } }

    func hold() async { await connection.runAwaited(0) { _ in } }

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

    // 0x32c29e548631f521
    var contractHash: UInt64 { 0x32c2_9e54_8631_f521 }

    func createScreen(port: OahuPort) -> OahuScreenHandle {
        let model = SmokeGreetingModel(port: port)
        SmokeScreens.greetingModel = model
        SmokeScreens.port = port
        let screen = OahuScreen(onClose: {
            SmokeScreens.closes += 1
            model.close()
        }) {
            SmokeGreetingView(model: model)
        }
        SmokeScreens.handle = screen
        return screen
    }
}

/// The greeting screen, which records what it draws.
struct SmokeGreetingView: View {
    let model: SmokeGreetingModel

    var body: some View {
        let greeting = model.greeting
        SmokeScreens.shown = greeting
        return Text(greeting)
    }
}

/// A placement of a mount, as an app's view draws one.
struct SmokePlacement: View {
    let id: Int64

    var body: some View {
        ZStack {
            Color.clear
            OahuMountView(id: id)
        }
        .onAppear { SmokeScreens.placementsComposed += 1 }
    }
}

// oahu 4 contract SmokeMismatch
// stream 0 state Count: int
// The contract's hash is 0xba50b33fea9151de. This provider has another, so the host never asks it for a screen.
@objc(OAHUSmokeMismatchScreenProvider)
final class SmokeMismatchScreenProvider: SmokeCountedProvider, OahuScreenProvider {
    var contractHash: UInt64 { 0x0123_4567_89ab_cdef }

    func createScreen(port: OahuPort) -> OahuScreenHandle {
        SmokeScreens.mismatchCreates += 1
        fatalError("The host asked a provider whose hash differs for a screen.")
    }
}

// oahu 4 contract SmokeNotProvider
// A class with a provider's name that does not adopt the provider protocol.
@objc(OAHUSmokeNotProviderScreenProvider)
final class SmokeNotProviderScreenProvider: NSObject {}

// oahu 4 contract SmokeInherited
// stream 0 state Count: int
// A provider that inherits its conformance from a base class, which Swift's cast to the protocol's type accepts.
class SmokeInheritedBase: SmokeCountedProvider, OahuScreenProvider {
    required override init() {
        super.init()
    }

    // 0x8fbce9af2e044c10
    var contractHash: UInt64 { 0x8fbc_e9af_2e04_4c10 }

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
