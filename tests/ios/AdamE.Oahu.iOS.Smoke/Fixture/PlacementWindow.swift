import SwiftUI
import UIKit

/// The window a placement of a mount is drawn in, on the app's scene. The macOS smoke app has its own in this one's place.
@MainActor
final class PlacementWindow {
    private let window: UIWindow

    /// Nil if the app has no window scene yet.
    init?() {
        guard let scene = UIApplication.shared.connectedScenes.compactMap({ $0 as? UIWindowScene }).first else {
            return nil
        }
        window = UIWindow(windowScene: scene)
    }

    func show(_ content: some View) {
        window.rootViewController = UIHostingController(rootView: content)
        window.makeKeyAndVisible()
    }

    func remove() {
        window.isHidden = true
        window.rootViewController = nil
    }
}
