import Observation
import OahuSwiftUI
import SwiftUI
import UIKit

/// The screen under test. Launch arguments pick its form:
/// - none: the title's `TextField` is wrapped in `OahuSettled`, the library's settled-value transform, with a
///   `Clear` button in the wrapped row that writes "" through the wrapper's binding, and so is a second field, the
///   subtitle's;
/// - `-plain`: the title's `TextField` has a plain binding to the model's editable, to measure what SwiftUI does
///   alone;
/// - `-search`: the wrapped title is a list's `.searchable` text, whose field is in the navigation bar; the list also
///   has a row with a `TextField` of its own, not wrapped, on a plain `@State` string;
/// - `-switch`: one wrapped field, which `Switch` binds to the title or the subtitle, to reuse its state;
/// - `-sheet`: the wrapped title is a row of the screen, and `Open` presents a sheet whose whole form is wrapped, on
///   the subtitle, with the controls in it; the sheet covers the title row.
/// A `Toggle` on a plain binding to an editable whose every edit is refused checks a control that is not text.
///
/// The buttons are borderless, so a tap leaves the field focused. `Read` writes what UIKit's focused field holds into
/// the `state` label, `field=<text> caret=<offset or -> marked=<bool> title=<model's title>`, and every edit of the
/// title proposed into the `proposals` label, `<count> [<first>|<second>|…]`, and the subtitle and the number of its
/// proposals into the `subtitleState` label.
struct NoteScreen: View {
    @Bindable var model: Note
    let exporter: Exporter
    let vertical: Bool
    private let form = ProcessInfo.processInfo.arguments
    @State private var state = ""
    @State private var proposals = ""
    @State private var insideApply = ""
    @State private var subtitleState = ""
    @State private var editsSubtitle = false
    @State private var rowText = ""
    @State private var showsSheet = false

    var body: some View {
        // The revisions are read so that a settled value that differs from the proposal draws the screen again.
        let _ = model.titleRevision
        let _ = model.notifyRevision
        let _ = model.subtitleRevision
        if form.contains("-search") {
            NavigationStack {
                OahuSettled($model.title) { text in
                    List {
                        TextField("Row", text: $rowText)
                            .autocorrectionDisabled()
                            .textInputAutocapitalization(.never)
                            .accessibilityIdentifier("row")
                        controls
                    }
                    // Always shown: before iOS 18 the drawer hides the field until the list scrolls.
                    .searchable(text: text, placement: .navigationBarDrawer(displayMode: .always))
                }
                .buttonStyle(.borderless)
                .navigationTitle("Search")
            }
        } else if form.contains("-sheet") {
            Form {
                OahuSettled($model.title) { titleField(text: $0) }
                Button("Open") { showsSheet = true }.accessibilityIdentifier("open")
            }
            .sheet(isPresented: $showsSheet) {
                OahuSettled($model.subtitle) { text in
                    Form {
                        TextField("Sheet field", text: text)
                            .autocorrectionDisabled()
                            .textInputAutocapitalization(.never)
                            .accessibilityIdentifier("sheetField")
                        controls
                    }
                    .buttonStyle(.borderless)
                }
            }
        } else {
            Form {
                if form.contains("-plain") {
                    titleField(text: $model.title)
                } else if form.contains("-switch") {
                    OahuSettled(editsSubtitle ? $model.subtitle : $model.title) { titleField(text: $0) }
                    Button("Switch") { editsSubtitle.toggle() }.accessibilityIdentifier("switch")
                } else {
                    OahuSettled($model.title) { text in
                        HStack {
                            titleField(text: text)
                            // Writes through the wrapper's binding by code, as an app's clear button would.
                            Button("Clear") { text.wrappedValue = "" }.accessibilityIdentifier("clear")
                        }
                    }
                    OahuSettled($model.subtitle) { text in
                        TextField("Subtitle", text: text)
                            .autocorrectionDisabled()
                            .textInputAutocapitalization(.never)
                            .accessibilityIdentifier("subtitle")
                    }
                }
                controls
            }
            .buttonStyle(.borderless)
        }
    }

    private func titleField(text: Binding<String>) -> some View {
        TextField("Title", text: text, axis: vertical ? .vertical : .horizontal)
            .autocorrectionDisabled()
            .textInputAutocapitalization(.never)
            .accessibilityIdentifier("title")
    }

    @ViewBuilder private var controls: some View {
        Toggle("Notify", isOn: $model.notify).accessibilityIdentifier("notify")
        Text(verbatim: "notify=\(model.notify)").accessibilityIdentifier("notifyValue")
        HStack {
            Button("Read") { read() }.accessibilityIdentifier("read")
            Button("Caret 2") { moveCaret(to: 2) }.accessibilityIdentifier("caret2")
            Button("Server") { exporter.setTitle("Server") }.accessibilityIdentifier("server")
            Button("Server 2") { exporter.setSubtitle("Server") }.accessibilityIdentifier("serverSubtitle")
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
            Button("Unmark") { input { $0.unmarkText() } }.accessibilityIdentifier("unmark")
            Button("Mark y") { input { $0.setMarkedText("y", selectedRange: NSRange(location: 1, length: 0)) } }
                .accessibilityIdentifier("markY")
        }
        HStack {
            // An input method that commits a conversion and starts the next composition in one event, as Japanese
            // kana input does when the next kana is typed after a conversion.
            Button("Commit and mark") {
                input {
                    $0.setMarkedText("abc", selectedRange: NSRange(location: 3, length: 0))
                    $0.insertText("abc")
                    $0.setMarkedText("def", selectedRange: NSRange(location: 3, length: 0))
                }
            }
            .accessibilityIdentifier("commitMark")
            // Replaces the whole text with "a" in one change, so the field sets it once.
            Button("Replace with a") {
                input { field in
                    guard let all = field.textRange(from: field.beginningOfDocument, to: field.endOfDocument) else {
                        return
                    }
                    field.replace(all, withText: "a")
                }
            }
            .accessibilityIdentifier("replaceA")
        }
        Button("Edit inside an apply") { editInsideAnApply() }.accessibilityIdentifier("applyEdit")
        Text(verbatim: state).accessibilityIdentifier("state")
        Text(verbatim: proposals).accessibilityIdentifier("proposals")
        Text(verbatim: subtitleState).accessibilityIdentifier("subtitleState")
        Text(verbatim: insideApply).accessibilityIdentifier("insideApply")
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
        subtitleState = "subtitle=\(model.subtitle) proposals=\(exporter.subtitleProposals.count)"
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
