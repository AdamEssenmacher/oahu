import SwiftUI

/// What happened to the text of the control under test, in order, for a failure to explain itself and for the
/// measurement mode to read: each key the window received, each change of the text storage, each report AppKit posted,
/// each set of the control's binding and each edit the model made (see `Note`), with the time since the last `clear`.
@MainActor
final class Trace {
    static let shared = Trace()

    enum Kind: String {
        case key
        /// The characters of the focused text view's storage are about to be processed, and were.
        case storageWillChange = "storage will"
        case storageChanged = "storage"
        case textReport = "NSText.didChange"
        case controlReport = "NSControl.textDidChange"
        case bindingSet = "set"
        case valueObserved = "KVO"
        case controlSetter = "setter"
        case note
    }

    struct Entry {
        let milliseconds: Double
        let kind: Kind
        /// The text of the event: for a key its character, for the others the text the control holds or is set to.
        let text: String
        /// The rest of the line.
        let detail: String
    }

    private(set) var entries: [Entry] = []
    private var start = ContinuousClock.now

    private init() {}

    func clear() {
        entries = []
        start = .now
    }

    func record(_ kind: Kind, _ text: String, _ detail: String = "") {
        let elapsed = (ContinuousClock.now - start) / .milliseconds(1)
        entries.append(Entry(milliseconds: elapsed, kind: kind, text: text, detail: detail))
    }

    /// The model's own entries, as `Note` words them.
    func record(_ event: String) {
        record(.note, "", event)
    }

    /// The entries, oldest first, one line each.
    var lines: [String] {
        entries.map { entry in
            var line = String(format: "+%.1f ms ", entry.milliseconds)
            if entry.kind != .note { line += "\(entry.kind.rawValue) \(Self.quoted(entry.text)) " }
            return line + entry.detail
        }
    }

    /// `binding`, recording each set with the text set.
    static func traced(_ binding: Binding<String>) -> Binding<String> {
        Binding(
            get: { binding.wrappedValue },
            set: { text in
                shared.record(.bindingSet, text)
                binding.wrappedValue = text
            })
    }

    static func quoted(_ text: String) -> String {
        "\"" + text.replacingOccurrences(of: "\n", with: "\\n") + "\""
    }
}
