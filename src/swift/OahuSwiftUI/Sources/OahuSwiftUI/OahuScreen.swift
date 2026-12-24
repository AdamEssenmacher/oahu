import Foundation
import SwiftUI
#if os(iOS)
import UIKit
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
    #if os(iOS)
    private var hosting: UIHostingController<AnyView>?
    #endif

    /// A handle for `content`, whose model `onClose` closes. The content is built once, here.
    public init<Content: View>(onClose: @escaping @MainActor () -> Void, @ViewBuilder content: () -> Content) {
        self.content = AnyView(content())
        finish = onClose
    }

    #if os(iOS)
    /// The screen's container: a hosting controller over the content, built on the first read, the same one on every
    /// later read. Read it on the main thread, before the screen is mounted and before it closes; otherwise the process
    /// stops. After close the controller stays usable but shows nothing.
    nonisolated public var viewController: UIViewController {
        presentContainer { content in
            if let hosting { return hosting }
            let built = UIHostingController(rootView: content)
            hosting = built
            return built
        }
    }
    #endif

    /// Chooses the container as the screen's presentation and gives `build` the content, on the main thread.
    nonisolated func presentContainer<T>(_ build: @MainActor (AnyView) -> T) -> T {
        onMainThread("Read a screen's view controller on the main thread.") { build(claimContainer()) }
    }

    private func claimContainer() -> AnyView {
        guard let content else { endProcess("This screen is closed.") }
        guard mountID == nil else { endProcess("This screen already has a mount.") }
        hasContainer = true
        return content
    }

    /// Ends this presentation once, on the main thread; called on another thread, it stops the process.
    ///
    /// Close is terminal as soon as it starts. It removes the screen's mount if the host has not already removed it,
    /// empties the container, lets go of the content and runs the close action. A nested or later call does nothing.
    /// A mount view that already shows the screen keeps the content it resolved until it leaves the hierarchy; a
    /// container the host still holds shows nothing and keeps no model.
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
        #if os(iOS)
        // The host may keep the controller after close. Its root view is replaced, so it holds the model no longer.
        let controller = hosting
        hosting = nil
        controller?.rootView = AnyView(EmptyView())
        withExtendedLifetime((dropped, controller)) { finish() }
        #else
        withExtendedLifetime(dropped) { finish() }
        #endif
    }

    /// Gives the content to the mount registry under `id`. A screen is presented once.
    func claimMount(_ id: Int64) -> AnyView {
        guard let content else { endProcess("This screen is closed.") }
        guard mountID == nil else { endProcess("This screen already has a mount.") }
        guard !hasContainer else { endProcess("This screen already has a container.") }
        mountID = id
        return content
    }
}
