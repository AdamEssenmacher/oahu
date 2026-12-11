#if os(iOS)
import Foundation
import Observation
import SwiftUI
import Testing
import UIKit
@testable import OahuSwiftUI

/// A navigation path of mount IDs, as an app keeps it.
@Observable
@MainActor
final class NavigationState {
    var path: [Int64] = []
}

/// The app's navigation: a root and a mount view for each ID pushed.
struct NavigationRoot: View {
    @Bindable var state: NavigationState

    var body: some View {
        NavigationStack(path: $state.path) {
            Text("Root")
                .navigationDestination(for: Int64.self) { id in
                    OahuMountView(id: id)
                }
        }
    }
}

@MainActor
struct NavigationTests {
    // The outgoing destination's mount is unregistered as the pop is requested, as when the view model closes the
    // child. Once the pop's transition has started, the title changes: the outgoing screen must draw it before the
    // transition completes, and leave only after that.
    @Test func anOutgoingDestinationKeepsDrawingItsScreenDuringTheExit() async throws {
        let log = DrawLog()
        var preview: Greeting.Preview!
        let model = Greeting.preview(title: "A") { preview = $0 }
        let screen = OahuScreen(onClose: model.close) { GreetingScreen(model: model, log: log) }
        let id = OahuMounts.register(screen)
        let state = NavigationState()
        let window = ControllerWindow(UIHostingController(rootView: NavigationRoot(state: state)))
        await window.settle(for: 0.3)
        state.path = [id]
        #expect(await window.settle { log.last == "A" })
        let navigation = try #require(window.findController(UINavigationController.self))
        // Let the push finish.
        #expect(await window.settle { navigation.transitionCoordinator == nil && navigation.viewControllers.count == 2 })

        OahuMounts.unregister(id)
        state.path = []
        #expect(await window.settle { navigation.transitionCoordinator != nil }, "the pop's transition did not start")
        let before = log.events.count
        preview.setTitle("B")
        var drewDuringTransition: Bool?
        #expect(await window.settle(for: 3) {
            if drewDuringTransition == nil, log.events[before...].contains("B") {
                drewDuringTransition = navigation.transitionCoordinator != nil
            }
            return log.events.last == DrawLog.left
        })

        let exit = Array(log.events[before...])
        #expect(drewDuringTransition == true, "the exit drew \(exit)")
        #expect(exit.last == DrawLog.left)
        #expect(!exit.dropLast().contains(DrawLog.left))
        window.tearDown()
        screen.close()
    }
}
#endif
