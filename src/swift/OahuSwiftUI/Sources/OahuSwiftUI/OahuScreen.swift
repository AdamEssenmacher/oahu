import Foundation
import SwiftUI
#if os(iOS)
import UIKit
#else
import AppKit
#endif

#if os(iOS)
private typealias HostingController = UIHostingController<AnyView>
#else
private typealias HostingController = NSHostingController<AnyView>
#endif

/// The SwiftUI library's screen handle: a screen's SwiftUI content and the model's close action.
///
/// A generated provider creates the model on the host's port as `_model` and returns
/// `OahuScreen(onClose: { _model._close() }) { TasksScreen(model: _model) }`: the close action is the model's
/// `_close()`, which no contract member can be named, so a contract method `Close` stays the view model's. The host presents it once: as a container,
/// by reading `viewController`, or as a mount, by registering the handle with ``OahuMounts`` and passing the ID to
/// the app's ``OahuMountView``.
///
/// The handle keeps the content and the close action until ``close()``. Dropping a handle that was not closed closes
/// nothing, and nothing watches a container's dismissal: whoever owns the handle closes it.
@MainActor
public final class OahuScreen: NSObject, OahuScreenHandle {
    private var content: AnyView?
    private var finish: (@MainActor () -> Void)?
    private var mountID: Int64?
    private var hasContainer = false
    private var hosting: HostingController?

    /// A handle for `content`, whose model `onClose` closes. The content is built once, here.
    public init<Content: View>(onClose: @escaping @MainActor () -> Void, @ViewBuilder content: () -> Content) {
        self.content = AnyView(content())
        finish = onClose
    }

    #if os(iOS)
    /// The screen's container: a hosting controller over the content, built on the first read, the same one on every
    /// later read. Read it on the main thread, before the screen is mounted and before it closes; otherwise the process
    /// stops. After close the controller stays usable but shows nothing.
    nonisolated public var viewController: UIViewController { container() }
    #else
    /// The screen's container: a hosting controller over the content, built on the first read, the same one on every
    /// later read. Read it on the main thread, before the screen is mounted and before it closes; otherwise the process
    /// stops. After close the controller stays usable but shows nothing. It keeps SwiftUI's default sizing options, as
    /// an `NSHostingController` an app makes itself does.
    nonisolated public var viewController: NSViewController { container() }
    #endif

    /// Chooses the container as the screen's presentation and returns its one controller, on the main thread.
    nonisolated private func container() -> HostingController {
        onMainThread("Read a screen's view controller on the main thread.") {
            let content = claimContainer()
            if let hosting { return hosting }
            let built = HostingController(rootView: content)
            hosting = built
            return built
        }
    }

    private func claimContainer() -> AnyView {
        guard let content else { fatalError("This screen is closed.") }
        guard mountID == nil else { fatalError("This screen already has a mount.") }
        hasContainer = true
        return content
    }

    /// Ends this presentation once, on the main thread; called on another thread, it stops the process.
    ///
    /// Close is terminal as soon as it starts. It removes the screen's mount if the host has not already removed it,
    /// empties the container, lets go of the content and runs the close action. A nested or later call does nothing.
    /// A mount view that already shows the screen keeps the content it resolved until it leaves the hierarchy; a
    /// container the host still holds shows nothing and keeps no model. On macOS, close may be called from a handler of
    /// the window's `willCloseNotification`; a held controller then lets go of the model in the main queue's next turn.
    nonisolated public func close() {
        onMainThread("Close a screen on the main thread.") { closeOnMain() }
    }

    private func closeOnMain() {
        guard let finish else { return }
        // The screen's state is final before any of the app's values goes: a deinitializer they run may call back into
        // this screen or the registry. The content and the close action are let go only after the close action ran.
        self.finish = nil
        let dropped = content
        content = nil
        if let id = mountID {
            mountID = nil
            // The host normally unregisters when the close is requested, before it closes the handle; then the ID is
            // gone and this does nothing.
            OahuMounts.remove(id)
        }
        // The host may keep the controller after close. Its root view is replaced, so it holds the model no longer.
        let controller = hosting
        hosting = nil
        controller?.rootView = AnyView(EmptyView())
        withExtendedLifetime((dropped, controller)) { finish() }
        #if os(macOS)
        // A hosting view takes a new root view at its next layout, and AppKit lays out no view outside a window. When
        // the window is closing, or has closed, that layout would never come, and a controller the host keeps would keep
        // the model. The layout waits for the main queue's next turn, because close may be called while AppKit is
        // closing the window or laying it out.
        if let view = controller?.viewIfLoaded {
            DispatchQueue.main.async { [weak view] in view?.layoutSubtreeIfNeeded() }
        }
        #endif
    }

    /// Gives the content to the mount registry under `id`. A screen is presented once.
    func claimMount(_ id: Int64) -> AnyView {
        guard let content else { fatalError("This screen is closed.") }
        guard mountID == nil else { fatalError("This screen already has a mount.") }
        guard !hasContainer else { fatalError("This screen already has a container.") }
        mountID = id
        return content
    }
}
