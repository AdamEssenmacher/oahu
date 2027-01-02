// Compile the sample's ProjectNavigation.swift unchanged on macOS. Stand in for the models
// and retain the completion that UIKit normally runs when its dismissal animation finishes.
// The waits before iOS 26 don't run here. Requests arrive before the task that returns the editor.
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
    var phase = Phase.idle
    var hasChanges = false
    func discard() { hasChanges = false }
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
    @MainActor static func main() async {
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
        await checkPoppedRename()
    }

    // Selecting the Favorites tab again pops an unsaved rename. Act before its editor is back.
    @MainActor static func checkPoppedRename() async {
        let first = OahuKey("studio-proof"), second = OahuKey("studio-cover")

        func popped() -> (ProjectNavigation, TaskDetailViewModel) {
            let navigation = ProjectNavigation()
            let task = TaskDetailViewModel()
            task.hasChanges = true
            navigation.tab = .favorites
            navigation.favoritesPath = [first]
            navigation.inlineEditor = (.favorites, task)
            navigation.systemSetFavoritesPath([])
            precondition(navigation.favoritesPath.isEmpty && navigation.returning && !navigation.confirming)
            return (navigation, task)
        }
        func returned(_ navigation: ProjectNavigation) async {
            for _ in 0..<100 where navigation.returning { await Task.yield() }
            precondition(!navigation.returning, "The editor never returned")
        }

        // With nothing else requested the question is about the pop.
        var (navigation, task) = popped()
        await returned(navigation)
        precondition(navigation.favoritesPath == [first] && navigation.confirming)
        navigation.discardAndContinue()
        precondition(navigation.favoritesPath.isEmpty && navigation.inlineEditor == nil)

        // A tab chosen meanwhile is what the question is about.
        (navigation, task) = popped()
        navigation.request { [navigation] in navigation.tab = .explore }
        precondition(!navigation.confirming && navigation.tab == .favorites)
        await returned(navigation)
        precondition(navigation.favoritesPath == [first] && navigation.confirming)
        navigation.discardAndContinue()
        precondition(navigation.tab == .explore, "The pop replaced the newer tab request")

        // So is a task link, which has already been consumed.
        (navigation, task) = popped()
        let gallery = GalleryViewModel()
        navigation.open(TaskLink(key: "home-seedlings", request: 3, workspace: .home), in: gallery)
        await returned(navigation)
        precondition(gallery.consumed == [3] && gallery.selection == .studio && navigation.confirming)
        navigation.discardAndContinue()
        precondition(gallery.selection == .home && navigation.tab == .projects, "The pop replaced the link")

        // Another favorite opened meanwhile doesn't leave the draft without its editor.
        (navigation, task) = popped()
        navigation.systemSetFavoritesPath([second])
        await returned(navigation)
        precondition(navigation.favoritesPath == [first], "The draft has no editor on screen")
        precondition(navigation.confirming && task.hasChanges)
        navigation.keepEditing()
        precondition(navigation.favoritesPath == [first] && navigation.inlineEditor?.model === task)

        // A save that finishes meanwhile leaves nothing to ask about.
        (navigation, task) = popped()
        task.hasChanges = false
        navigation.finishInlineEdit()
        await returned(navigation)
        precondition(navigation.favoritesPath.isEmpty && !navigation.confirming && navigation.inlineEditor == nil)
    }
}
