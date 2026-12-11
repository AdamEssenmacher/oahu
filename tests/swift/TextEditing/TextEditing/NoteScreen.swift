import Observation
import SwiftUI
import UIKit

/// The screen under test. The field is SwiftUI's own `TextField` on a plain binding to the model's editable: the
/// harness measures what that does, so that any wrapper the SwiftUI library adds answers something it shows. A
/// `Toggle` on a plain binding to an editable whose every edit is refused checks the same for a control that is not
/// text.
///
/// The buttons are borderless, so a tap leaves the field focused. `Read` writes what UIKit's field holds into the
/// `state` label, `field=<text> caret=<offset or -> marked=<bool> title=<model's title>`, and every edit the screen
/// proposed into the `proposals` label, `<count> [<first>|<second>|…]`.
struct NoteScreen: View {
    @Bindable var model: Note
    let exporter: Exporter
    let vertical: Bool
    @State private var state = ""
    @State private var proposals = ""
    @State private var insideApply = ""

    var body: some View {
        // The revision is read so that a settled value that differs from the proposal draws the screen again.
        let _ = model.titleRevision
        let _ = model.notifyRevision
        Form {
            TextField("Title", text: $model.title, axis: vertical ? .vertical : .horizontal)
                .autocorrectionDisabled()
                .textInputAutocapitalization(.never)
                .accessibilityIdentifier("title")
            Toggle("Notify", isOn: $model.notify).accessibilityIdentifier("notify")
            Text(verbatim: "notify=\(model.notify)").accessibilityIdentifier("notifyValue")
            HStack {
                Button("Read") { read() }.accessibilityIdentifier("read")
                Button("Caret 2") { moveCaret(to: 2) }.accessibilityIdentifier("caret2")
                Button("Server") { exporter.setTitle("Server") }.accessibilityIdentifier("server")
                Button("Done") { endEditing() }.accessibilityIdentifier("done")
            }
            HStack {
                // Stand in for an IME: XCUITest cannot compose with a real one. They give the focused field marked
                // text through UITextInput, as an IME does.
                Button("Mark") { input { $0.setMarkedText("にほん", selectedRange: NSRange(location: 3, length: 0)) } }
                    .accessibilityIdentifier("mark")
                Button("Convert") { input { $0.setMarkedText("日本", selectedRange: NSRange(location: 2, length: 0)) } }
                    .accessibilityIdentifier("convert")
                Button("Commit") { input { $0.insertText("日本") } }.accessibilityIdentifier("commit")
            }
            Button("Edit inside an apply") { editInsideAnApply() }.accessibilityIdentifier("applyEdit")
            Text(verbatim: state).accessibilityIdentifier("state")
            Text(verbatim: proposals).accessibilityIdentifier("proposals")
            Text(verbatim: insideApply).accessibilityIdentifier("insideApply")
        }
        .buttonStyle(.borderless)
    }

    /// Sets the title while the counter's change is being applied, as app code observing the model might: the
    /// observation's change handler runs inside the apply. It records the title read straight after the edit, and
    /// the title once the apply has finished.
    private func editInsideAnApply() {
        let model = model
        withObservationTracking {
            _ = model.counter
        } onChange: {
            MainActor.assumeIsolated {
                model.title = "Auto"
                let inside = model.title
                Task { @MainActor in
                    insideApply = "inside=\(inside) after=\(model.title)"
                }
            }
        }
        exporter.bumpCounter()
    }

    private func read() {
        guard let field = FirstResponder.find() as? UITextInput,
            let all = field.textRange(from: field.beginningOfDocument, to: field.endOfDocument)
        else {
            state = "no field title=\(model.title)"
            return
        }
        let caret = field.selectedTextRange.map { range in
            range.isEmpty ? String(field.offset(from: field.beginningOfDocument, to: range.start)) : "range"
        } ?? "-"
        state =
            "field=\(field.text(in: all) ?? "") caret=\(caret) marked=\(field.markedTextRange != nil) "
            + "title=\(model.title)"
        proposals = "\(exporter.proposals.count) [\(exporter.proposals.joined(separator: "|"))]"
    }

    private func moveCaret(to offset: Int) {
        input { field in
            guard let position = field.position(from: field.beginningOfDocument, offset: offset) else { return }
            field.selectedTextRange = field.textRange(from: position, to: position)
        }
    }

    private func endEditing() {
        UIApplication.shared.sendAction(#selector(UIResponder.resignFirstResponder), to: nil, from: nil, for: nil)
    }

    private func input(_ change: (UITextInput) -> Void) {
        guard let field = FirstResponder.find() as? UITextInput else { return }
        change(field)
    }
}

/// Finds the first responder without taking the focus from it.
@MainActor
enum FirstResponder {
    static weak var found: UIResponder?

    static func find() -> UIResponder? {
        found = nil
        UIApplication.shared.sendAction(#selector(UIResponder.harnessFindFirstResponder), to: nil, from: nil, for: nil)
        return found
    }
}

extension UIResponder {
    @objc fileprivate func harnessFindFirstResponder() {
        MainActor.assumeIsolated { FirstResponder.found = self }
    }
}
