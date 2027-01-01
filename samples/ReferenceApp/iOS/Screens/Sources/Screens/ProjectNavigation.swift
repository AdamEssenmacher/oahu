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

    // SwiftUI sets the Projects path for a push, for Back and when the selected tab is tapped again.
    // Nothing can refuse that last pop. When it leaves an unsaved title, put the editor back, then ask.
    func systemSetPath(_ proposed: [ProjectRoute]) {
        let current = path
        path = proposed
        guard proposed.count < current.count, let editor = inlineEditor, editor.visit == .projects,
              editor.model.hasChanges || editor.model.phase == .saving else { return }
        // Keeping the old path here instead left the bar with a second Back button and no title.
        Task { @MainActor [weak self] in
            guard let self, inlineEditor?.model === editor.model, path == proposed else { return }
            path = current
            request { [weak self] in self?.path = proposed }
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
