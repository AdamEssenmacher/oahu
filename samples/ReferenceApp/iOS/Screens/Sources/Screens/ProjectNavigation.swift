import OahuRuntime
import SwiftUI

enum GalleryTab { case explore, projects, favorites }
enum ProjectRoute: Hashable {
    case tasks
    case inbox(Int64)
    case task(OahuKey, visit: Int64)
}

// A navigation request is applied only after the current editor lets it proceed.
@MainActor @Observable
final class ProjectNavigation {
    var listSheet: TaskList.Sheet?
    private(set) var inbox = InboxVisit()
    var tab = GalleryTab.explore {
        didSet {
            if oldValue == .projects && tab != .projects { inbox.model?.cancel() }
        }
    }
    var path: [ProjectRoute] = [] {
        didSet {
            guard oldValue.last != path.last else { return }
            if case .inbox = oldValue.last { inbox.end() }
            // The outgoing screen still displays its counts during the Back animation.
            if case .inbox = path.last { inbox = InboxVisit() }
        }
    }
    var newTitles: [Workspace: String] = [:]
    // Projects and Favorites can have separate placements of the same model.
    var inlineEditor: (visit: GalleryTab, model: TaskDetailViewModel)?
    var confirming = false
    @ObservationIgnored private var pending: (() -> Void)?
    @ObservationIgnored weak var sheet: EditorPresenter.Coordinator?

    func request(_ action: @escaping () -> Void) {
        if let sheet, sheet.editing.wrappedValue {
            sheet.requestClose(then: action)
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
