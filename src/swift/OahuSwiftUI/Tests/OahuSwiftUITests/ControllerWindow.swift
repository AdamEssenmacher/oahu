import Foundation
#if os(iOS)
import UIKit
#else
import AppKit
#endif

/// A window whose root is a view controller the test supplies, such as a screen's container: a `UIWindow`'s root view
/// controller on iOS, an `NSWindow`'s content view controller on macOS.
@MainActor
final class ControllerWindow {
    #if os(iOS)
    private let window = UIWindow(frame: CGRect(x: 0, y: 0, width: 320, height: 480))

    init(_ root: UIViewController) {
        window.rootViewController = root
        window.makeKeyAndVisible()
        render()
    }
    #else
    let window: NSWindow

    init(_ root: NSViewController) {
        window = NSWindow(contentViewController: root)
        window.isReleasedWhenClosed = false
        window.orderFrontRegardless()
        render()
    }
    #endif

    func render() {
        #if os(iOS)
        window.rootViewController?.view.setNeedsLayout()
        window.rootViewController?.view.layoutIfNeeded()
        #else
        window.contentViewController?.view.needsLayout = true
        window.contentViewController?.view.layoutSubtreeIfNeeded()
        #endif
    }

    /// Lets the platform and SwiftUI draw until `done` holds, for up to `seconds`. Returns whether it holds.
    func settle(for seconds: Double = 2, until done: @MainActor () -> Bool) async -> Bool {
        let end = Date(timeIntervalSinceNow: seconds)
        while Date() < end {
            render()
            if done() { return true }
            try? await Task.sleep(for: .milliseconds(10))
        }
        return done()
    }

    /// Lets the platform and SwiftUI draw for `seconds`, for a check that nothing more happens or for an animation to end.
    func settle(for seconds: Double) async {
        _ = await settle(for: seconds) { false }
    }

    #if os(iOS)
    /// The first view of type `T` in the window, depth first.
    func find<T: UIView>(_ type: T.Type) -> T? {
        var pending: [UIView] = [window]
        while let view = pending.popLast() {
            if let found = view as? T { return found }
            pending.append(contentsOf: view.subviews.reversed())
        }
        return nil
    }

    /// The first view controller of type `T` among the root and its children, breadth first.
    func findController<T: UIViewController>(_ type: T.Type) -> T? {
        var pending = window.rootViewController.map { [$0] } ?? []
        while !pending.isEmpty {
            let controller = pending.removeFirst()
            if let found = controller as? T { return found }
            pending.append(contentsOf: controller.children)
        }
        return nil
    }
    #endif

    /// Removes the root, so the window keeps no view controller.
    func tearDown() {
        #if os(iOS)
        window.isHidden = true
        window.rootViewController = nil
        #else
        window.contentViewController = nil
        window.close()
        #endif
    }
}
