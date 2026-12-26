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
