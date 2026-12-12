#if os(iOS)
import Foundation
import SwiftUI
import Testing
import UIKit
@testable import OahuSwiftUI

/// The container, shown as a window's root on the simulator. Its traps are exit tests in StopTests, on macOS.
@MainActor
struct ContainerTests {
    @Test func theControllerShowsTheContentAndFollowsAStateChange() async {
        let log = DrawLog()
        var preview: Greeting.Preview!
        let model = Greeting.preview(title: "A") { preview = $0 }
        let screen = OahuScreen(onClose: model.close) { GreetingScreen(model: model, log: log) }
        let window = ControllerWindow(screen.viewController)
        #expect(await window.settle { log.last == "A" })
        preview.setTitle("B")
        #expect(await window.settle { log.last == "B" })
        #expect(model.title == "B")
        window.tearDown()
        screen.close()
    }

    @Test func everyReadReturnsTheSameController() {
        let screen = OahuScreen(onClose: {}) { EmptyView() }
        let first = screen.viewController
        #expect(first is UIHostingController<AnyView>)
        #expect(screen.viewController === first)
        screen.close()
    }

    // The host may keep the controller after it disposes the screen; the controller then shows nothing.
    @Test func closeReleasesTheModelWhileTheHostHoldsTheController() async {
        weak var model: Greeting?
        weak var connection: AnyObject?
        let log = DrawLog()
        let screen: OahuScreen
        do {
            let greeting = Greeting.preview(title: "A")
            model = greeting
            connection = greeting.connection
            screen = OahuScreen(onClose: greeting.close) { GreetingScreen(model: greeting, log: log) }
        }
        let controller = screen.viewController
        let window = ControllerWindow(controller)
        #expect(await window.settle { log.last == "A" })
        screen.close()
        #expect(await window.settle { model == nil && connection == nil })
        #expect(log.events.last == DrawLog.left)
        #expect(controller.view.window != nil)
        window.tearDown()
        withExtendedLifetime(screen) {}
    }

    @Test func closeRunsOnceAfterAContainer() {
        var closes = 0
        let screen = OahuScreen(onClose: { closes += 1 }) { EmptyView() }
        _ = screen.viewController
        screen.close()
        screen.close()
        #expect(closes == 1)
    }
}
#endif
