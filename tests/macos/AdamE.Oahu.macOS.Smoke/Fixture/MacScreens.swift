import AppKit
import SwiftUI

// What the fixture has only on macOS, compiled with the iOS smoke app's SmokeFixture.swift and SmokeScreens.swift.

/// The window a placement of a mount is drawn in. The iOS smoke app has its own in this one's place.
@MainActor
final class PlacementWindow {
    private let window: NSWindow

    /// Never nil: a Mac app needs no scene. It can fail because the iOS app's can.
    init?() {
        window = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 320, height: 240), styleMask: [.titled], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
    }

    func show(_ content: some View) {
        window.contentView = NSHostingView(rootView: content)
        window.orderFrontRegardless()
    }

    func remove() {
        window.contentView = nil
        window.close()
    }
}

extension SmokeScreens {
    private static weak var weakModel: SmokeGreetingModel?

    /// Lets go of the last screen's model, which only its screen then keeps, and remembers it weakly.
    @objc public static func holdModelWeakly() {
        weakModel = greetingModel
        greetingModel = nil
    }

    /// Whether the model held weakly is still alive.
    @objc public static func hasModel() -> Bool { weakModel != nil }
}
