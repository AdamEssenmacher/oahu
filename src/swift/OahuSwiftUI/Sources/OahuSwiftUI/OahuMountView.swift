import SwiftUI

/// Draws a mounted screen, by the ID its `OahuMount` carries in C#, as an ordinary view in the app's hierarchy, so the
/// screen inherits the app's environment, navigation and transitions.
///
/// Each placement resolves its ID once, when it is first made at its position, and keeps what it found. A placement
/// of an ID that is not registered, never or no longer, draws nothing, and goes on drawing nothing if the ID is
/// registered later; the first such placement of each ID writes one line to the unified log, naming the ID. A
/// placement that resolved its screen keeps drawing it after the ID is unregistered, and after the screen closes, so
/// an outgoing destination can finish its exit; it lets go of the screen when it leaves the hierarchy.
/// A different ID at the same position is a new placement.
public struct OahuMountView: View {
    private let id: Int64

    public init(id: Int64) {
        self.id = id
    }

    public var body: some View {
        // Keyed by the ID, so a new ID makes a new placement with its own resolution.
        MountPlacement(id: id).id(id)
    }
}

/// One placement of an ID. It resolves when SwiftUI makes its state object, once for the placement and before its
/// first body, so the screen is there for the first frame. The initializer runs each time SwiftUI evaluates the mount
/// view's body, but a state object makes its value once, so a later evaluation at the same position changes nothing.
/// SwiftUI skips that body while the mount view's ID is unchanged, but that is not a documented promise; state is.
struct MountPlacement: View {
    @StateObject private var resolution: Resolution

    init(id: Int64) {
        _resolution = StateObject(wrappedValue: Resolution(id))
    }

    var body: some View {
        resolution.content
    }
}

/// What a placement found, and the one warning it writes when it found nothing.
@MainActor
private final class Resolution: ObservableObject {
    let content: AnyView?

    init(_ id: Int64) {
        content = OahuMounts.resolve(id)
        if content == nil { OahuMounts.reportUnresolved(id) }
    }
}
