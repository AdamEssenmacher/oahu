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
    // The outgoing destination's mount is unregistered as the pop starts, as when the view model closes the child.
    // It must go on drawing its screen, including a change, until the exit ends and it leaves.
    @Test func anOutgoingDestinationKeepsDrawingItsScreenDuringTheExit() async {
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
        // Let the push finish.
        await window.settle(for: 1)
        let before = log.events.count

        OahuMounts.unregister(id)
        state.path = []
        preview.setTitle("B")
        #expect(await window.settle(for: 3) { log.events.last == DrawLog.left })

        // During the exit the screen drew the change, and only then left.
        let exit = Array(log.events[before...])
        #expect(exit.contains("B"), "the exit drew \(exit)")
        #expect(exit.last == DrawLog.left)
        #expect(!exit.dropLast().contains(DrawLog.left))
        window.tearDown()
        screen.close()
    }
}
#endif
