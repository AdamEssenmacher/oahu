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
        let unknown = OahuMounts.register(OahuScreen(onClose: {}) { EmptyView() }) + 1_000
        #expect(OahuMounts.resolve(unknown) == nil)
        OahuMounts.unregister(unknown)
        OahuMounts.unregister(-1)
        #expect(OahuMounts.resolve(unknown) == nil)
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
        do {
            let screen = OahuScreen(onClose: { closes += 1 }) { EmptyView() }
            _ = OahuMounts.register(screen)
        }
        #expect(closes == 0)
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
