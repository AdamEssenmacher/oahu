import Foundation

/// One native screen, as a provider returns it to the host: it holds the created screen and closes it.
///
/// The host shows the screen once, as a mount (``OahuMounts``) or, later, as a container, and closes it on the main
/// thread. The SwiftUI library's handle is ``OahuScreen``.
///
/// The Objective-C names are fixed, because the .NET host binds them: protocol `OAHUScreenHandle`, selector `close`.
@objc(OAHUScreenHandle)
public protocol OahuScreenHandle: NSObjectProtocol {
    /// Ends the screen once. A nested or later call does nothing.
    @objc(close)
    func close()
}
