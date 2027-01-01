import Foundation
import SwiftUI
import Testing
@testable import OahuSwiftUI
#if os(iOS)
import UIKit

private typealias HostingController = UIHostingController<AnyView>
#else
import AppKit

private typealias HostingController = NSHostingController<AnyView>
#endif

/// The container, shown as a window's root, on the simulator and on the build machine. Its traps are exit tests in
/// StopTests, on macOS.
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
        #expect(first is HostingController)
        #expect(screen.viewController === first)
        screen.close()
    }

    // The .NET host binds these names on both platforms. Only the class in the property's type differs.
    @Test func theObjectiveCNamesAreTheSameOnBothPlatforms() throws {
        let handle = try #require(objc_getProtocol("OAHUScreenHandle"))
        #expect(class_conformsToProtocol(OahuScreen.self, handle))
        let property = try #require(protocol_getProperty(handle, "viewController", true, true))
        let attributes = String(cString: try #require(property_getAttributes(property)))
        #if os(iOS)
        #expect(attributes.contains("\"UIViewController\""))
        #else
        #expect(attributes.contains("\"NSViewController\""))
        #endif
        #expect(protocol_getMethodDescription(handle, NSSelectorFromString("viewController"), true, true).name != nil)
        #expect(protocol_getMethodDescription(handle, NSSelectorFromString("close"), true, true).name != nil)
        #expect(NSClassFromString("OAHUMounts") === OahuMounts.self)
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

    #if os(macOS)
    // An app disposes the container from its handler of the window's will-close notification, so the controller's root
    // view is replaced while AppKit is closing the window that shows it.
    @Test func closeInsideTheWindowsWillCloseReleasesTheModel() async {
        weak var model: Greeting?
        weak var connection: AnyObject?
        weak var closedWindow: NSWindow?
        var closes = 0
        var closesInHandler: Int?
        let log = DrawLog()
        let screen: OahuScreen
        do {
            let greeting = Greeting.preview(title: "A")
            model = greeting
            connection = greeting.connection
            screen = OahuScreen(onClose: { closes += 1; greeting.close() }) { GreetingScreen(model: greeting, log: log) }
        }
        let controller = screen.viewController
        do {
            let window = ControllerWindow(controller)
            closedWindow = window.window
            #expect(await window.settle { log.last == "A" })
            let observer = NotificationCenter.default.addObserver(
                forName: NSWindow.willCloseNotification, object: window.window, queue: nil
            ) { _ in
                MainActor.assumeIsolated {
                    screen.close()
                    closesInHandler = closes
                }
            }
            window.window.close()
            NotificationCenter.default.removeObserver(observer)
            #expect(!window.window.isVisible)
        }
        #expect(closesInHandler == 1)
        #expect(await released { closedWindow == nil })
        // The host still holds the handle and the controller.
        #expect(await released { model == nil && connection == nil })
        #expect(log.events.last == DrawLog.left)
        #expect(closes == 1)
        withExtendedLifetime((screen, controller)) {}
    }

    // AppKit lays out no view outside a window, so nothing but close itself makes the controller let go of its root.
    @Test func closeAfterTheWindowIsGoneReleasesTheModel() async {
        weak var model: Greeting?
        let log = DrawLog()
        let screen: OahuScreen
        do {
            let greeting = Greeting.preview(title: "A")
            model = greeting
            screen = OahuScreen(onClose: greeting.close) { GreetingScreen(model: greeting, log: log) }
        }
        let controller = screen.viewController
        let window = ControllerWindow(controller)
        #expect(await window.settle { log.last == "A" })
        window.tearDown()
        #expect(controller.view.window == nil)
        screen.close()
        #expect(await released { model == nil })
        withExtendedLifetime((screen, controller)) {}
    }

    // The library sets no sizing options, so a window takes its size and limits from the content as it does from an
    // NSHostingController an app makes itself.
    @Test func theContainerKeepsTheDefaultSizing() async throws {
        let screen = OahuScreen(onClose: {}) { Color.clear.frame(width: 300, height: 200) }
        let controller = try #require(screen.viewController as? HostingController)
        #expect(controller.sizingOptions == NSHostingController(rootView: EmptyView()).sizingOptions)
        let window = ControllerWindow(controller)
        let size = NSSize(width: 300, height: 200)
        #expect(await window.settle { window.window.contentLayoutRect.size == size })
        #expect(window.window.contentMinSize == size)
        #expect(window.window.contentMaxSize == size)
        window.tearDown()
        screen.close()
    }
    #endif
}
