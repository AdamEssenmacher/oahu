import Foundation
import SwiftUI

/// The SwiftUI library's screen handle: a screen's SwiftUI content and the model's close action.
///
/// A generated provider creates the model on the host's port and returns
/// `OahuScreen(onClose: model.close) { TasksScreen(model: model) }`. The host presents it once. For a mount, it
/// registers the handle with ``OahuMounts`` and passes the ID to the app's ``OahuMountView``.
///
/// The handle keeps the content and the close action until ``close()``. Dropping a handle that was not closed closes
/// nothing: whoever owns the handle closes it.
@MainActor
public final class OahuScreen: NSObject, OahuScreenHandle {
    private var content: AnyView?
    private var finish: (@MainActor () -> Void)?
    private var mountID: Int64?

    /// A handle for `content`, whose model `onClose` closes. The content is built once, here.
    public init<Content: View>(onClose: @escaping @MainActor () -> Void, @ViewBuilder content: () -> Content) {
        self.content = AnyView(content())
        finish = onClose
    }

    /// Ends this presentation once, on the main thread; called on another thread, it stops the process.
    ///
    /// Close is terminal as soon as it starts. It removes the screen's mount if the host has not already removed it,
    /// then lets go of the content and runs the close action. A nested or later call does nothing. A mount view that
    /// already shows the screen keeps the content it resolved until it leaves the hierarchy.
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
        withExtendedLifetime(dropped) { finish() }
    }

    /// Gives the content to the mount registry under `id`. A screen is presented once.
    func claimMount(_ id: Int64) -> AnyView {
        guard let content else { fatalError("This screen is closed.") }
        guard mountID == nil else { fatalError("This screen already has a mount.") }
        mountID = id
        return content
    }
}
