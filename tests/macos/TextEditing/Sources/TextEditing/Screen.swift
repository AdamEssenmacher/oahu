import AppKit
import OahuSwiftUI
import SwiftUI

/// The SwiftUI controls the harness types into.
enum Control: String, CaseIterable {
    case field
    case vertical
    case secure
    case editor
    case search

    /// Whether the control can hold marked text: a `SecureField` had none for any `setMarkedText` (measured on macOS
    /// 27.2).
    var composes: Bool { self != .secure }
    /// Whether Return selects the whole text: a `TextEditor` breaks the line instead.
    var selectsOnReturn: Bool { self != .editor }
}

/// How the control is bound to the model's title.
enum Form: String {
    /// Through `OahuSettled`.
    case settled
    /// To the model itself, as without the library.
    case plain
}

/// The control under test, bound to the title of `note`. With `other`, a second `TextField` below it, bound to the
/// subtitle.
struct Screen: View {
    @Bindable var note: Note
    let control: Control
    let form: Form
    var styled = false
    var other = false

    var body: some View {
        VStack {
            switch form {
            case .settled: OahuSettled($note.title) { input(Trace.traced($0)) }
            case .plain: input(Trace.traced($note.title))
            }
            if other { TextField(Self.otherPrompt, text: $note.subtitle) }
        }
        .padding(control == .search ? 0 : 20)
        .frame(width: 600, height: 300)
    }

    static let otherPrompt = "Other"

    @ViewBuilder private func input(_ text: Binding<String>) -> some View {
        if styled {
            // The style reads the settled value, as a screen that marks a text that fails a check.
            kind(text).foregroundStyle(note.title.contains(where: \.isNumber) ? Color.red : Color.primary)
        } else {
            kind(text)
        }
    }

    @ViewBuilder private func kind(_ text: Binding<String>) -> some View {
        switch control {
        case .field: TextField("Title", text: text).autocorrectionDisabled()
        case .vertical: TextField("Title", text: text, axis: .vertical).autocorrectionDisabled()
        case .secure: SecureField("Title", text: text)
        case .editor: TextEditor(text: text).autocorrectionDisabled()
        case .search:
            NavigationStack {
                List { Text("Row") }.searchable(text: text)
            }
        }
    }
}

/// A window with one `Screen`, which records the keys it receives.
///
/// It is transparent and lets clicks through, and it is ordered in without activating the app, so a run disturbs
/// nobody at the Mac. With `active`, the app is activated and the window is key, as when a person types.
final class ScreenWindow: NSWindow {
    private(set) var keysReceived = 0

    convenience init(_ screen: Screen) {
        let controller = NSHostingController(rootView: screen)
        // The search field is in the window's toolbar.
        controller.sceneBridgingOptions = .all
        self.init(contentViewController: controller)
        isReleasedWhenClosed = false
        alphaValue = 0
        ignoresMouseEvents = true
        // A window restored or animated would outlive its case.
        isRestorable = false
        animationBehavior = .none
    }

    override func sendEvent(_ event: NSEvent) {
        if event.type == .keyDown {
            keysReceived += 1
            Trace.shared.record(.key, event.characters ?? "")
        }
        super.sendEvent(event)
    }

    /// The AppKit control or text view SwiftUI made for the screen's input, or nil before it is in the window. With
    /// `other`, the second field's.
    func input(_ control: Control, other: Bool = false) -> NSView? {
        // The toolbar is beside the content view, in the window's frame view.
        var root = contentView
        while let parent = root?.superview { root = parent }
        guard let root else { return nil }
        return Self.descendants(of: root).first { view in
            if let field = view as? NSTextField, field.isEditable {
                let isOther =
                    (field.placeholderAttributedString?.string ?? field.placeholderString) == Screen.otherPrompt
                return isOther == other && (other || (control == .search) == (field is NSSearchField))
            }
            guard !other, control == .editor, let text = view as? NSTextView else { return false }
            return text.isEditable && !text.isFieldEditor
        }
    }

    private static func descendants(of view: NSView) -> [NSView] {
        [view] + view.subviews.flatMap(descendants)
    }

    /// The text view being edited: a field's editor, or the text view of a `TextEditor`.
    var editing: NSTextView? { firstResponder as? NSTextView }
}

extension NSView {
    /// The text of a text view or of a control, whether it is edited or not.
    var text: String? { (self as? NSTextView)?.string ?? (self as? NSTextField)?.stringValue }
}
