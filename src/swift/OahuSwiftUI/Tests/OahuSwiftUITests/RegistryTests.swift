import Foundation
import SwiftUI
import OahuRuntime
import Testing
@testable import OahuSwiftUI

/// The registry and the handle, without drawing.
@MainActor
struct RegistryTests {
    @Test func idsArePositiveDistinctAndRising() {
        let ids = (0..<3).map { _ in OahuMounts.register(OahuScreen(onClose: {}) { EmptyView() }) }
        #expect(ids.allSatisfy { $0 > 0 })
        #expect(ids[1] > ids[0] && ids[2] > ids[1])
        ids.forEach(OahuMounts.unregister)
    }

    @Test func aRegisteredIdResolvesUntilItIsUnregistered() {
        let id = OahuMounts.register(OahuScreen(onClose: {}) { EmptyView() })
        #expect(OahuMounts.resolve(id) != nil)
        OahuMounts.unregister(id)
        #expect(OahuMounts.resolve(id) == nil)
    }

    @Test func anUnknownIdResolvesToNothingAndUnregistersQuietly() {
        let id = OahuMounts.register(OahuScreen(onClose: {}) { EmptyView() })
        let unknown = id + 1_000
        #expect(OahuMounts.resolve(unknown) == nil)
        OahuMounts.unregister(unknown)
        OahuMounts.unregister(-1)
        #expect(OahuMounts.resolve(unknown) == nil)
        #expect(OahuMounts.resolve(id) != nil)
        OahuMounts.unregister(id)
    }

    @Test func theLogLineNamesTheIdAndWhyItIsNotRegistered() {
        #expect(OahuMounts.unresolvedMessage(42) ==
            "No screen is registered under mount ID 42, so the mount view draws nothing. Either the screen's close was "
            + "requested, which unregisters its ID, or this process never issued the ID, as with one kept from an "
            + "earlier process.")
    }

    @Test func eachIdIsLoggedOnceAndTheRecordStaysBounded() {
        let capacity = Int64(LoggedIDs.capacity)
        var logged = LoggedIDs()
        let answers = [logged.insert(1), logged.insert(1)] + (2...capacity).map { logged.insert($0) }
        #expect(answers == [true, false] + Array(repeating: true, count: LoggedIDs.capacity - 1))
        #expect(logged.ids.count == LoggedIDs.capacity)
        let again = logged.insert(1)
        #expect(!again)
        // Full: a new ID empties the record first, so the record never passes the capacity.
        let next = logged.insert(capacity + 1)
        #expect(next)
        #expect(logged.ids == [capacity + 1])
        let first = logged.insert(1)
        #expect(first)
    }

    @Test func closeRemovesAStillRegisteredMountAndRunsTheCloseActionOnce() {
        var closes = 0
        let screen = OahuScreen(onClose: { closes += 1 }) { EmptyView() }
        let id = OahuMounts.register(screen)
        screen.close()
        #expect(OahuMounts.resolve(id) == nil)
        #expect(closes == 1)
        screen.close()
        #expect(closes == 1)
    }

    // The order C# uses: it unregisters when the close is requested and closes the handle later.
    @Test func closeAfterTheHostUnregisteredDoesNothingMoreToTheRegistry() {
        var closes = 0
        let screen = OahuScreen(onClose: { closes += 1 }) { EmptyView() }
        let id = OahuMounts.register(screen)
        let other = OahuMounts.register(OahuScreen(onClose: {}) { EmptyView() })
        OahuMounts.unregister(id)
        screen.close()
        #expect(closes == 1)
        #expect(OahuMounts.resolve(other) != nil)
        OahuMounts.unregister(other)
    }

    @Test func aCloseInsideTheCloseActionDoesNothing() {
        var closes = 0
        var screen: OahuScreen?
        screen = OahuScreen(onClose: {
            closes += 1
            screen?.close()
        }) { EmptyView() }
        screen?.close()
        #expect(closes == 1)
    }

    @Test func droppingAHandleClosesNothing() async {
        var closes = 0
        let id: Int64
        do {
            let screen = OahuScreen(onClose: { closes += 1 }) { EmptyView() }
            id = OahuMounts.register(screen)
        }
        #expect(closes == 0)
        OahuMounts.unregister(id)
        #expect(closes == 0)
    }

    // The registry is the last owner of a screen's content, whose deinitializer unregisters another mount.
    @Test func unregisteringCanReleaseContentThatUnregistersAnotherMount() {
        let other = OahuMounts.register(OahuScreen(onClose: {}) { EmptyView() })
        let id = OahuMounts.register(OahuScreen(onClose: {}) {
            TripwireView(tripwire: Tripwire { OahuMounts.unregister(other) })
        })
        var tripped = false
        Tripwire.onRelease = { tripped = true }
        OahuMounts.unregister(id)
        #expect(tripped)
        #expect(OahuMounts.resolve(other) == nil)
    }

    // Close lets the content and close action go only once the screen is final, so their deinitializers can close
    // it again, register a mount or unregister another.
    @Test func closeCanReleaseContentThatCallsBackIntoTheRegistryAndTheScreen() {
        let other = OahuMounts.register(OahuScreen(onClose: {}) { EmptyView() })
        var screen: OahuScreen?
        var registered: Int64?
        var closes = 0
        screen = OahuScreen(onClose: { closes += 1 }) {
            TripwireView(tripwire: Tripwire {
                screen?.close()
                OahuMounts.unregister(other)
                registered = OahuMounts.register(OahuScreen(onClose: {}) { EmptyView() })
            })
        }
        let id = OahuMounts.register(screen!)
        var tripped = false
        Tripwire.onRelease = { tripped = true }
        screen?.close()
        #expect(tripped)
        #expect(closes == 1)
        #expect(OahuMounts.resolve(id) == nil)
        #expect(OahuMounts.resolve(other) == nil)
        #expect(registered.map { OahuMounts.resolve($0) != nil } == true)
        registered.map(OahuMounts.unregister)
        screen = nil
    }

    @available(macOS 14, iOS 17, *)
    @Test func theRegistryEntryHoldsTheModelUntilItIsUnregistered() async {
        weak var model: Greeting?
        let log = DrawLog()
        let id: Int64
        do {
            let greeting = Greeting.preview(title: "A")
            model = greeting
            id = OahuMounts.register(OahuScreen(onClose: greeting.close) { GreetingScreen(model: greeting, log: log) })
        }
        // The host dropped the handle without closing it; only the registry keeps the content now.
        #expect(model != nil)
        OahuMounts.unregister(id)
        #expect(await released { model == nil })
    }

    // Close lets go of the content and the close action, so a closed handle the host still holds keeps no model.
    @available(macOS 14, iOS 17, *)
    @Test func closeReleasesTheModelTheHandleHeld() async {
        weak var model: Greeting?
        weak var connection: OahuConnection?
        var closedConnection = false
        let log = DrawLog()
        let screen: OahuScreen
        do {
            let greeting = Greeting.preview(title: "A")
            model = greeting
            connection = greeting.connection
            screen = OahuScreen(onClose: {
                greeting.close()
                closedConnection = greeting.connection.isClosed
            }) { GreetingScreen(model: greeting, log: log) }
        }
        let id = OahuMounts.register(screen)
        OahuMounts.unregister(id)
        #expect(model != nil)
        screen.close()
        #expect(closedConnection)
        #expect(await released { model == nil && connection == nil })
        withExtendedLifetime(screen) {}
    }

    @Test func theContainerCanBeChosenAgainUntilClose() {
        var closes = 0
        let screen = OahuScreen(onClose: { closes += 1 }) { EmptyView() }
        _ = screen.presentContainer { _ in 0 }
        _ = screen.presentContainer { _ in 0 }
        screen.close()
        screen.close()
        #expect(closes == 1)
    }
}

/// Runs `action` when it is released, on the main thread, where the tests release it.
private final class Tripwire {
    @MainActor static var onRelease: () -> Void = {}
    private let action: @MainActor () -> Void

    init(_ action: @escaping @MainActor () -> Void) {
        self.action = action
    }

    deinit {
        let action = action
        MainActor.assumeIsolated {
            action()
            Tripwire.onRelease()
        }
    }
}

private struct TripwireView: View {
    let tripwire: Tripwire

    var body: some View { EmptyView() }
}
