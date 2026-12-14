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
/// proposals into the `subtitleState` label, and copies the app's trace of the title into the `trace` label (see
/// `Trace`). The app shows, below the screen, the edits UIKit made to any text field (see `KeyLog`). Each wrapped
/// title's binding, as `OahuSettled` is given it and as it gives it to the field, is traced.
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
        let titleRevision = model.titleRevision
        let _ = Trace.shared.record("body titleRevision=\(titleRevision)")
        let _ = model.notifyRevision
        let _ = model.subtitleRevision
        if form.contains("-search") {
            NavigationStack {
                OahuSettled(Trace.traced($model.title, "model", reads: false)) { text in
                    List {
                        TextField("Row", text: $rowText)
                            .autocorrectionDisabled()
                            .textInputAutocapitalization(.never)
                            .accessibilityIdentifier("row")
                        controls
                    }
                    // Always shown: before iOS 18 the drawer hides the field until the list scrolls.
                    .searchable(
                        text: Trace.traced(text, "field"), placement: .navigationBarDrawer(displayMode: .always))
                }
                .buttonStyle(.borderless)
                .navigationTitle("Search")
            }
        } else if form.contains("-sheet") {
            Form {
                OahuSettled(Trace.traced($model.title, "model", reads: false)) {
                    titleField(text: Trace.traced($0, "field"))
                }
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
                    let traced = Trace.traced(
                        editsSubtitle ? $model.subtitle : $model.title, editsSubtitle ? "subtitle" : "model",
                        reads: false)
                    OahuSettled(traced) {
                        titleField(text: Trace.traced($0, "field"))
                    }
                    Button("Switch") { editsSubtitle.toggle() }.accessibilityIdentifier("switch")
                } else {
                    OahuSettled(Trace.traced($model.title, "model", reads: false)) { text in
                        HStack {
                            titleField(text: Trace.traced(text, "field"))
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
        // The proposals and the trace are copied first, so that they are current also when no field has focus.
        proposals = "\(exporter.proposals.count) [\(exporter.proposals.joined(separator: "|"))]"
        TraceSnapshot.shared.update()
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

/// Every edit UIKit made to a text field, from the field's own change notification, which UIKit posts for a key, a
/// paste or a commit of marked text, and not for text put in the field by code, as SwiftUI does when it shows a
/// settled value (measured on iOS 17.5, 18.6 and 27.2). So it tells a key that reached the field from one that
/// never did, whatever the binding then made of it. The label is `<count> [<field's text after each>|…]`.
///
/// With `-stall <ms>`, recording the first edit also blocks the main thread for that long, as a slow machine may: the
/// keys that follow then queue behind the wrapper's first release, which comes 50 ms after the first key. This is
/// how the harness makes, on any machine, the order in which keys after a release reached the field without
/// reaching the binding.
@MainActor
@Observable
final class KeyLog {
    static let shared = KeyLog()
    private(set) var label = "0 []"
    @ObservationIgnored private var texts: [String] = []
    @ObservationIgnored private var observers: [NSObjectProtocol] = []
    @ObservationIgnored private let stall: Int? = {
        let arguments = ProcessInfo.processInfo.arguments
        return arguments.firstIndex(of: "-stall").flatMap { index in
            arguments.indices.contains(index + 1) ? Int(arguments[index + 1]) : nil
        }
    }()

    private init() {
        for name in [UITextField.textDidChangeNotification, UITextView.textDidChangeNotification] {
            observers.append(
                NotificationCenter.default.addObserver(forName: name, object: nil, queue: nil) { note in
                    // UIKit posts these on the main thread, and with no queue the block runs there, as it is posted.
                    // The field is read inside the isolated block: its text belongs to the main actor, and the
                    // compiler of Xcode 26 refuses a read of it from this block, which is not isolated. The object
                    // is not sendable, and it never leaves this thread.
                    nonisolated(unsafe) let object = note.object
                    MainActor.assumeIsolated {
                        let text = (object as? UITextField)?.text ?? (object as? UITextView)?.text ?? "?"
                        KeyLog.shared.record(text)
                    }
                })
        }
    }

    private func record(_ text: String) {
        texts.append(text)
        Trace.shared.record("UIKit edit \(Trace.quoted(text))")
        if texts.count == 1, let stall {
            Trace.shared.record("stall \(stall) ms")
            Thread.sleep(forTimeInterval: Double(stall) / 1000)
        }
        label = "\(texts.count) [\(texts.joined(separator: "|"))]"
    }
}

/// Shows the `KeyLog` as it changes, in a view of its own, so that an edit draws only this label again and not the
/// screen under test. The app puts it in a safe-area inset below the mounted screen, outside the screen's lazy rows,
/// so it exists on any simulator without scrolling, and the screen is laid out above it rather than under it.
struct KeyLogLabel: View {
    var body: some View {
        Text(verbatim: KeyLog.shared.label).accessibilityIdentifier("keys")
            .overlay(alignment: .topLeading) { TraceLabel() }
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
