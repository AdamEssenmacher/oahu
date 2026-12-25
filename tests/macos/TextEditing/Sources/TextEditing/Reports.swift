import AppKit

/// Records what AppKit reports of the text being edited in `window`, into the trace.
@MainActor
final class Reports: NSObject {
    static let shared = Reports()

    /// The window whose text is reported.
    weak var window: ScreenWindow?
    /// Whether each change of the text storage is recorded with the calls it came through. Only the measurement mode
    /// asks for it, as it takes milliseconds.
    var recordsCallers = false

    func start() {
        let center = NotificationCenter.default
        center.addObserver(self, selector: #selector(textChanged), name: NSText.didChangeNotification, object: nil)
        center.addObserver(
            self, selector: #selector(controlChanged), name: NSControl.textDidChangeNotification, object: nil)
        center.addObserver(
            self, selector: #selector(storageWillChange), name: NSTextStorage.willProcessEditingNotification,
            object: nil)
        center.addObserver(
            self, selector: #selector(storageChanged), name: NSTextStorage.didProcessEditingNotification, object: nil)
    }

    private var editing: NSTextView? { window?.editing }

    @objc private func textChanged(_ notification: Notification) {
        guard let editing, notification.object as AnyObject? === editing else { return }
        Trace.shared.record(.textReport, editing.string, "caret \(editing.selectedRange().location)")
    }

    @objc private func controlChanged(_ notification: Notification) {
        guard let editing, let control = notification.object as? NSControl, control.currentEditor() === editing else {
            return
        }
        Trace.shared.record(.controlReport, editing.string, "caret \(editing.selectedRange().location)")
    }

    @objc private func storageWillChange(_ notification: Notification) {
        guard let storage = changedStorage(notification) else { return }
        Trace.shared.record(.storageWillChange, storage.string, "caret \(editing?.selectedRange().location ?? -1)")
    }

    @objc private func storageChanged(_ notification: Notification) {
        guard let storage = changedStorage(notification) else { return }
        let callers = recordsCallers ? " through \(Self.callers())" : ""
        Trace.shared.record(
            .storageChanged, storage.string, "caret \(editing?.selectedRange().location ?? -1)" + callers)
    }

    /// The storage of the text being edited, if `notification` is of a change of its characters.
    private func changedStorage(_ notification: Notification) -> NSTextStorage? {
        guard let storage = notification.object as? NSTextStorage, storage === editing?.textStorage,
            storage.editedMask.contains(.editedCharacters)
        else { return nil }
        return storage
    }

    /// The Objective-C methods on the stack, from the change of the text storage up to the first caller in SwiftUI or
    /// to `sendEvent:`, whichever comes first, with that caller. The names are printed and never compared, but for the
    /// notification's own frames, which are left out.
    private static func callers() -> String {
        var methods: [String] = []
        for symbol in Thread.callStackSymbols {
            // A line is: number, image, address, symbol, "+", offset.
            let parts = symbol.split(separator: " ", omittingEmptySubsequences: true).map(String.init)
            guard parts.count > 3 else { continue }
            let image = parts[1]
            let name = parts[3...].joined(separator: " ").replacingOccurrences(
                of: #" \+ \d+$"#, with: "", options: .regularExpression)
            if image.hasPrefix("SwiftUI") {
                methods.append("\(image) \(name)")
                break
            }
            let isMethod = name.hasPrefix("-[") || name.hasPrefix("+[")
            guard isMethod, !name.contains("NSNotificationCenter") else { continue }
            methods.append(name)
            if name.hasSuffix(" sendEvent:]") { break }
        }
        return methods.joined(separator: " < ")
    }
}
