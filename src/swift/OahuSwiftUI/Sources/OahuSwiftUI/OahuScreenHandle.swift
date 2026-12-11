import Foundation
#if os(iOS)
import UIKit
#endif

/// One native screen, as a provider returns it to the host: it holds the created screen and closes it.
///
/// The host shows the screen once, as a container through `viewController` or as a mount through ``OahuMounts``,
/// and closes it on the main thread. The SwiftUI library's handle is ``OahuScreen``.
///
/// The Objective-C names are fixed, because the .NET host binds them: protocol `OAHUScreenHandle`, property
/// `viewController` and selector `close`. `viewController` exists on iOS only; the macOS build, which only the
/// package's tests use, declares `close` alone.
@objc(OAHUScreenHandle)
public protocol OahuScreenHandle: NSObjectProtocol {
    #if os(iOS)
    /// The screen's container: the same view controller on every read. Reading it chooses the container as the
    /// screen's one presentation.
    @objc(viewController)
    var viewController: UIViewController { get }
    #endif

    /// Ends the screen once. A nested or later call does nothing.
    @objc(close)
    func close()
}
