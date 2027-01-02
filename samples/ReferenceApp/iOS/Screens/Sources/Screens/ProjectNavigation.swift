import OahuRuntime
import SwiftUI

enum GalleryTab { case explore, projects, favorites }
enum ProjectRoute: Hashable {
    case agenda
    case tasks
    case inbox(Int64)
    case task(OahuKey, visit: Int64)
}

// A navigation request is applied only after the current editor lets it proceed.
@MainActor @Observable
final class ProjectNavigation {
    var listSheet: TaskList.Sheet?
    // Back and tab switches leave the workspace model mounted.
    @ObservationIgnored weak var inbox: InboxViewModel?
    var tab = GalleryTab.explore {
        didSet {
            if oldValue == .projects && tab != .projects { inbox?.cancel() }
        }
    }
    var path: [ProjectRoute] = [] {
        didSet {
            if case .inbox = oldValue.last, oldValue.last != path.last {
                inbox?.cancel()
                inbox = nil
            }
        }
    }
    // The tasks open in the Favorites tab.
    var favoritesPath: [OahuKey] = []
    var newTitles: [Workspace: String] = [:]
    // Projects and Favorites can have separate placements of the same model.
    var inlineEditor: (visit: GalleryTab, model: TaskDetailViewModel)?
    var confirming = false
    @ObservationIgnored private var pending: (() -> Void)?
    @ObservationIgnored weak var sheet: EditorPresenter.Coordinator?
    @ObservationIgnored private var requestNumber = 0

    func request(_ action: @escaping () -> Void) {
        requestNumber &+= 1
        if let sheet, sheet.editing.wrappedValue {
            // Once dismissal starts UIKit owns this completion. A newer link or tab
            // selection can already have been accepted when the animation finishes.
            let number = requestNumber
            sheet.requestClose { [weak self] in
                guard self?.requestNumber == number else { return }
                action()
            }
        } else if inlineEditor?.model.phase == .saving {
            pending = action
        } else if inlineEditor?.model.hasChanges == true {
            pending = action
            confirming = true
        } else {
            inlineEditor?.model.discard()
            inlineEditor = nil
            action()
        }
    }

    // SwiftUI sets a tab's path for a push, for Back and when the selected tab is tapped again.
    // Nothing can refuse that last pop. When it leaves an unsaved title, put the editor back, then ask.
    func systemSetPath(_ proposed: [ProjectRoute]) { systemSet(\.path, of: .projects, to: proposed) }
    func systemSetFavoritesPath(_ proposed: [OahuKey]) { systemSet(\.favoritesPath, of: .favorites, to: proposed) }

    private func systemSet<Route: Equatable & Sendable>(
        _ stack: ReferenceWritableKeyPath<ProjectNavigation, [Route]> & Sendable, of visit: GalleryTab,
        to proposed: [Route]
    ) {
        let current = self[keyPath: stack]
        self[keyPath: stack] = proposed
        guard proposed.count < current.count, let editor = inlineEditor, editor.visit == visit,
              editor.model.hasChanges || editor.model.phase == .saving else { return }
        // Keeping the old path here instead left the bar with a second Back button and no title.
        Task { @MainActor [weak self] in
            // Before iOS 26 a path set while the stack still animates is sometimes dropped, and the stack then
            // shows one screen while the path names another. There the editor returns once the pop has finished,
            // and the question waits for the editor, so that no answer can set the path during either move.
            let settle = { if #unavailable(iOS 26) { try? await Task.sleep(for: .milliseconds(600)) } }
            await settle()
            guard let self, inlineEditor?.model === editor.model, self[keyPath: stack] == proposed else { return }
            self[keyPath: stack] = current
            await settle()
            guard inlineEditor?.model === editor.model, self[keyPath: stack] == current else { return }
            request { [weak self] in self?[keyPath: stack] = proposed }
        }
    }

    func keepEditing() {
        pending = nil
    }

    func discardAndContinue() {
        inlineEditor?.model.discard()
        finishInlineEdit()
    }

    func finishInlineEdit() {
        let action = pending
        pending = nil
        inlineEditor = nil
        action?()
    }

    func open(_ link: TaskLink, in model: GalleryViewModel) {
        request { [weak self] in
            guard let self else { return }
            listSheet = nil
            model.selection = link.workspace
            tab = .projects
            path = [.tasks, .task(OahuKey(link.key), visit: link.request)]
        }
        model.consumeLink(link.request)
    }
}
