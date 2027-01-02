// Compile the sample's ProjectNavigation.swift unchanged on macOS. Stand in for the models
// and retain the completion that UIKit normally runs when its dismissal animation finishes.
import OahuRuntime
import SwiftUI

enum Workspace { case studio, home }
struct TaskLink {
    let key: String
    let request: Int64
    let workspace: Workspace
}

enum TaskList { enum Sheet {} }
final class InboxViewModel { func cancel() {} }
final class TaskDetailViewModel {
    enum Phase { case idle, saving }
    let phase = Phase.idle
    let hasChanges = false
    func discard() {}
}

final class GalleryViewModel {
    var selection = Workspace.studio
    var consumed: [Int64] = []
    func consumeLink(_ number: Int64) { consumed.append(number) }
}

enum EditorPresenter {
    @MainActor final class Coordinator {
        var editing = Binding.constant(true)
        var completion: (() -> Void)?

        func requestClose(then action: (() -> Void)?) {
            editing = .constant(false)
            completion = action
        }
    }
}

@main struct CheckNavigation {
    @MainActor static func main() {
        let proof = TaskLink(key: "studio-proof", request: 1, workspace: .studio)
        let garden = TaskLink(key: "home-seedlings", request: 2, workspace: .home)
        for superseded in [false, true] {
            let navigation = ProjectNavigation()
            let gallery = GalleryViewModel()
            let sheet = EditorPresenter.Coordinator()
            navigation.sheet = sheet
            navigation.open(proof, in: gallery)
            precondition(navigation.path.isEmpty)
            guard let finish = sheet.completion else { fatalError("Missing dismissal completion") }

            if superseded {
                navigation.open(garden, in: gallery)
                precondition(gallery.selection == .home)
                precondition(navigation.path == [.tasks, .task(OahuKey(garden.key), visit: garden.request)])
            }
            finish()

            let expected = superseded ? garden : proof
            precondition(gallery.selection == expected.workspace, "The previous dismissal changed the workspace")
            precondition(navigation.path == [.tasks, .task(OahuKey(expected.key), visit: expected.request)])
            precondition(gallery.consumed == (superseded ? [1, 2] : [1]))
        }
    }
}
