import Foundation

#if canImport(AppKit) && !targetEnvironment(macCatalyst)
import AppKit
#endif

/// The text input that last reported a change of its text in the current main-queue turn. `SettledText` finds the
/// view's field with it on macOS, where AppKit reports a change before SwiftUI sets the binding with it, and in the
/// same call: when a set comes, the input it came from has just reported.
///
/// The rule: a report is kept until the next main-queue turn, and the first view that sets the text of the input that
/// made it takes it. SwiftUI's sets for a key follow the key's report at once, so a set of another view's binding that
/// code makes later in the turn finds the report taken, even if it sets the same text. A set with no report in its
/// turn, as SwiftUI makes when a field takes focus and as a clear button makes, finds nothing. A report alone means
/// nothing, as SwiftUI's own writes of a value into a field report too.
///
/// It asks neither for the key window nor for the active app's first responder, so an edit in a window that is not key
/// finds its field as any other does.
///
/// The type knows no AppKit, so `swift test` can drive the rule; `ReportedInput.shared` feeds it AppKit's reports.
@MainActor
final class ReportedInput {
    private var report: Report?

    private struct Report {
        let input: any SettledField
        /// The view that took the report. Another view is refused also once this one is gone.
        var taken: ObjectIdentifier?
    }

    /// Runs `body` on the main actor in a later main-queue turn.
    private let nextTurn: @MainActor (_ body: @escaping @MainActor () -> Void) -> Void
    /// The number of the last report, so that the end of an earlier report's turn does not end it.
    private var reports = 0

    init(
        nextTurn: @escaping @MainActor (_ body: @escaping @MainActor () -> Void) -> Void = { body in
            DispatchQueue.main.async { MainActor.assumeIsolated(body) }
        }
    ) {
        self.nextTurn = nextTurn
    }

    /// `input` reported a change of its text.
    func reported(_ input: any SettledField) {
        reports &+= 1
        let number = reports
        report = Report(input: input)
        nextTurn { [weak self] in
            guard let self, reports == number else { return }
            report = nil
        }
    }

    /// The input that reported in this turn, if it has focus, its text without marked text is `text`, and no other
    /// view than `view` took the report. `view` then has it taken.
    func claim(_ text: String, by view: AnyObject) -> (any SettledField)? {
        guard let report, report.taken == nil || report.taken == ObjectIdentifier(view), report.input.isFocused,
            report.input.unmarkedText == text
        else { return nil }
        self.report?.taken = ObjectIdentifier(view)
        return report.input
    }
}

#if canImport(AppKit) && !targetEnvironment(macCatalyst)
extension ReportedInput {
    /// The tracker of AppKit's text views. It starts observing when it is first read, which is when the first
    /// `OahuSettled` view is made, before its field exists.
    static let shared: ReportedInput = {
        let tracker = ReportedInput()
        // Posted by the text view being edited for all five of SwiftUI's text controls, a field's editor or a
        // `TextEditor`'s own, where `NSControl`'s notification is not posted for a `TextEditor` (measured on macOS
        // 15.8, 26.7, 27.0 and 27.2). The observer stays for the life of the process, as the tracker does.
        _ = NotificationCenter.default.addObserver(
            forName: NSText.didChangeNotification, object: nil, queue: nil
        ) { notification in
            guard let view = notification.object as? NSTextView else { return }
            MainActor.assumeIsolated {
                if let input = AppKitInput(view) { tracker.reported(input) }
            }
        }
        return tracker
    }()
}

/// An AppKit text input, held weakly: a control with the editor it is edited in, or a text view that is no field
/// editor, as `TextEditor`'s.
@MainActor
final class AppKitInput: SettledField {
    private weak var view: NSTextView?
    /// What the input is known by: the control whose text the view edits, or the view itself. One editor edits every
    /// `TextField` of an app, in all its windows, so the editor tells none from another.
    private weak var owner: NSView?
    /// The control's text as last seen while its writes are watched.
    private var lastText = ""
    /// What the control had before the change of its text storage that it has not reported yet.
    private var replaced: (text: String, selection: Range<Int>?)?

    /// Nil for a field editor that edits no control, or a control that does not count it as its editor.
    init?(_ view: NSTextView) {
        if view.isFieldEditor {
            guard let control = view.delegate as? NSControl, control.currentEditor() === view else { return nil }
            owner = control
        } else {
            owner = view
        }
        self.view = view
    }

    var identity: ObjectIdentifier? { owner.map(ObjectIdentifier.init) }

    var isFocused: Bool {
        guard let view, let owner, view.window?.firstResponder === view else { return false }
        return owner === view || (owner as? NSControl)?.currentEditor() === view
    }

    var text: String { view?.string ?? "" }

    var unmarkedText: String {
        guard let view else { return "" }
        guard view.hasMarkedText() else { return view.string }
        return (view.string as NSString).replacingCharacters(in: view.markedRange(), with: "")
    }

    var composing: Bool { view?.hasMarkedText() ?? false }

    var selection: Range<Int>? {
        guard let range = view?.selectedRange(), range.location != NSNotFound else { return nil }
        return range.location..<(range.location + range.length)
    }

    func select(_ range: Range<Int>) {
        view?.setSelectedRange(NSRange(range))
    }

    var stateBeforeWrite: (text: String, selection: Range<Int>?) { replaced ?? (text, selection) }

    /// SwiftUI writes a `TextEditor` through its text view's `setString:`, which key-value observing `string` with the
    /// prior option brackets. It writes a focused control's editor through a method that calls no setter and tells
    /// key-value observing nothing (both measured on macOS 15.8, 26.7, 27.0 and 27.2). That write replaces the whole
    /// text in the text storage, which posts that it is about to process the edit while the view still has the
    /// selection from before it, and then the view reports the change, with the caret at the end by then. So `before`
    /// is called at the first, with the text and the selection from before kept for it, and `after` at the second. A
    /// change of part of the text is the user's, and neither is called for it. A change by the user of the whole text
    /// looks the same here and is bracketed too. `SettledText` tells it by SwiftUI's handling of the report, which has
    /// run by the time `after` does: the control hears its editor's report first, as it observes the editor from when
    /// the editing begins and this from a release on, and the center calls observers in that order (an order Apple
    /// does not document; measured on macOS 27.2).
    func watchWrites(before: @escaping @MainActor () -> Void, after: @escaping @MainActor () -> Void)
        -> @MainActor () -> Void
    {
        guard let view, let storage = view.textStorage else { return {} }
        guard view.isFieldEditor else {
            let observation = view.observe(\.string, options: [.prior]) { _, change in
                let prior = change.isPrior
                MainActor.assumeIsolated { prior ? before() : after() }
            }
            return { observation.invalidate() }
        }
        lastText = view.string
        let center = NotificationCenter.default
        let changing = center.addObserver(
            forName: NSTextStorage.willProcessEditingNotification, object: storage, queue: nil
        ) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self, self.storageChanges() else { return }
                before()
            }
        }
        let changed = center.addObserver(forName: NSText.didChangeNotification, object: view, queue: nil) {
            [weak self] _ in
            MainActor.assumeIsolated {
                guard let self, self.replaced != nil else { return }
                self.replaced = nil
                after()
            }
        }
        return { [weak self] in
            center.removeObserver(changing)
            center.removeObserver(changed)
            self?.replaced = nil
        }
    }

    /// Notes the change the text storage is about to process, and returns whether a bracket begins with it: whether it
    /// is one of the whole text, and no such change waits for its report already.
    private func storageChanges() -> Bool {
        guard let storage = view?.textStorage, storage.editedMask.contains(.editedCharacters) else { return false }
        defer { lastText = storage.string }
        guard replaced == nil, storage.editedRange == NSRange(location: 0, length: storage.length) else { return false }
        replaced = (lastText, selection)
        return true
    }
}
#endif
