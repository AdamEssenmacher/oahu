import Foundation
#if os(iOS)
import UIKit
#else
import AppKit
#endif

/// One native screen, as a provider returns it to the host: it holds the created screen and closes it.
///
/// The host shows the screen once, as a container through `viewController` or as a mount through ``OahuMounts``,
/// and closes it on the main thread. The SwiftUI library's handle is ``OahuScreen``.
///
/// The Objective-C names are fixed, because the .NET host binds them: protocol `OAHUScreenHandle`, property
/// `viewController` and selector `close`. They are the same on iOS and macOS; only the property's type differs, a
/// `UIViewController` on iOS and an `NSViewController` on macOS.
@objc(OAHUScreenHandle)
public protocol OahuScreenHandle: NSObjectProtocol {
    #if os(iOS)
    /// The screen's container: the same view controller on every read. Reading it chooses the container as the
    /// screen's one presentation.
    @objc(viewController)
    var viewController: UIViewController { get }
    #else
    /// The screen's container: the same view controller on every read. Reading it chooses the container as the
    /// screen's one presentation.
    @objc(viewController)
    var viewController: NSViewController { get }
    #endif

    /// Ends the screen once. A nested or later call does nothing.
    @objc(close)
    func close()
}
