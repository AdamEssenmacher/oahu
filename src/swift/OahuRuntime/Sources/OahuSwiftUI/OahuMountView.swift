import SwiftUI

/// Draws a mounted screen, by the ID its `OahuMount` carries in C#, as an ordinary view in the app's hierarchy, so the
/// screen inherits the app's environment, navigation and transitions.
///
/// Each placement resolves its ID once, when it is first made at its position, and keeps what it found. A placement
/// of an ID that is not registered, never or no longer, draws nothing, and goes on drawing nothing if the ID is
/// registered later. A placement that resolved its screen keeps drawing it after the ID is unregistered, and after the
/// screen closes, so an outgoing destination can finish its exit; it lets go of the screen when it leaves the
/// hierarchy. A different ID at the same position is a new placement.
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

/// One placement of an ID. It resolves in its initializer rather than on appear, so the screen is there for the
/// first frame; state keeps the first resolution, so a later initializer at the same position changes nothing. SwiftUI
/// skips the body of a placement whose ID has not changed, but that is not a documented promise; state is, so the
/// resolution does not depend on how often SwiftUI evaluates the placement.
struct MountPlacement: View {
    @State private var content: AnyView?

    init(id: Int64) {
        _content = State(initialValue: OahuMounts.resolve(id))
    }

    var body: some View {
        content
    }
}
