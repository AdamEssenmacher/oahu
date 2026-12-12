import Foundation
import OahuRuntime

/// A contract's screen provider, which the .NET host finds by its class name and asks for one screen.
///
/// The generated provider of a contract whose native name is `<Name>` is the class `OAHU<Name>ScreenProvider` to
/// Objective-C. For each screen the host creates one instance with `init()`, reads ``contractHash`` and, only when it
/// is the hash of the exporter's contract, calls ``createScreen(port:)`` once, on the main thread.
///
/// The Objective-C names are fixed, because the .NET host calls them by name: protocol `OAHUScreenProvider`, property
/// `contractHash` and selector `createScreenWithPort:`.
@objc(OAHUScreenProvider)
public protocol OahuScreenProvider: NSObjectProtocol {
    /// Creates a provider. The host creates one for each screen.
    init()

    /// The first 8 bytes of the SHA-256 of the signature of the contract the provider was generated from, as the C#
    /// exporter's hash gives them. A constant: the host reads it on the main thread before it asks for a screen.
    @objc(contractHash)
    var contractHash: UInt64 { get }

    /// Creates the screen's model on `port` and returns the handle that holds the screen, on the main thread.
    ///
    /// The model's connection holds `port` weakly: the host keeps it until it closes the handle.
    @MainActor
    @objc(createScreenWithPort:)
    func createScreen(port: OahuPort) -> OahuScreenHandle
}
