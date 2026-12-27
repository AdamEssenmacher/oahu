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
/// - `-switch`: one wrapped field, which `Switch` binds to the title or the subtitle with a distinct identity;
/// - `-sheet`: the wrapped title is a row of the screen, and `Open` presents a sheet whose whole form is wrapped, on
///   the subtitle, with the controls in it; the sheet covers the title row.
/// With `-secure` the title's `TextField`, in the forms other than `-search`, is a `SecureField`, and with `-editor` a
/// `TextEditor`.
/// With `-native`, the title and the subtitle in each form are a native model's (see `NativeNote`), so `-native -plain`
/// is a native model on plain bindings, as an app without Oahu has it, and `-native` alone the same model wrapped.
/// A `Toggle` on a plain binding to an editable whose every edit is refused checks a control that is not text.
///
/// The buttons are borderless, so a tap leaves the field focused. `Read` writes what UIKit's focused field holds into
/// the `state` label, `field=<text> caret=<offset or -> marked=<bool> title=<model's title>`, and every edit of the
/// title proposed into the `proposals` label, `<count> [<first>|<second>|…]`, and the subtitle and the number of its
/// proposals into the `subtitleState` label, and copies the app's trace of the title into the `trace` label (see
/// `Trace`). The app shows, below the screen, the edits UIKit made to any text field (see `KeyLog`). Each wrapped
/// title's binding, as `OahuSettled` is given it and as it gives it to the field, is traced. `Caret 1` and `Caret 2`
/// put the focused field's caret at that offset and `Select 1-3` selects from offset 1 to 3, through UIKit's
/// `selectedTextRange`, after turning off the field's smart insertion for the paste; `Paste xy` puts "xy" on the
/// general pasteboard and sends `paste(_:)` to the first responder, UIKit's own paste path, which raises no permission
/// prompt for the app's own pasteboard (iOS 17.5 and 27.2). `Leave on key`, shown in the default form alone, the one
/// whose subtitle field has a focus binding, moves the focus to that field one main-queue turn after the next edit
/// UIKit makes, sooner than a test can: a tap of the subtitle right after `typeText` came about 350 ms after the key
/// (iOS 27.2). With `-focusOnAppear` the default form focuses the subtitle field as it appears.
struct NoteScreen: View {
    @Bindable var model: Note
    let native: NativeNote?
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
    @FocusState private var subtitleFocused: Bool

    /// The title the screen edits: the native model's with `-native`, otherwise the generated-style model's.
    private var title: Binding<String> {
        native.map { Bindable($0).title } ?? $model.title
    }

    private var subtitle: Binding<String> {
        native.map { Bindable($0).subtitle } ?? $model.subtitle
    }

    var body: some View {
        // The revisions are read so that a settled value that differs from the proposal draws the screen again.
        let titleRevision = model.titleRevision
        let _ = Trace.shared.record("body titleRevision=\(titleRevision)")
        let _ = model.notifyRevision
        let _ = model.subtitleRevision
        if form.contains("-search") {
            NavigationStack {
                OahuSettled(Trace.traced(title, "model", reads: false)) { text in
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
                OahuSettled(Trace.traced(title, "model", reads: false)) {
                    titleField(text: Trace.traced($0, "field"))
                }
                Button("Open") { showsSheet = true }.accessibilityIdentifier("open")
            }
            .sheet(isPresented: $showsSheet) {
                OahuSettled(subtitle) { text in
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
                    titleField(text: title)
                } else if form.contains("-switch") {
                    let traced = Trace.traced(
                        editsSubtitle ? subtitle : title, editsSubtitle ? "subtitle" : "model", reads: false)
                    OahuSettled(traced, id: editsSubtitle) {
                        titleField(text: Trace.traced($0, "field"))
                    }
                    Button("Switch") { editsSubtitle.toggle() }.accessibilityIdentifier("switch")
                } else {
                    OahuSettled(Trace.traced(title, "model", reads: false)) { text in
                        HStack {
                            titleField(text: Trace.traced(text, "field"))
                            // Writes through the wrapper's binding by code, as an app's clear button would.
                            Button("Clear") { text.wrappedValue = "" }.accessibilityIdentifier("clear")
                        }
                    }
                    OahuSettled(subtitle) { subtitleField(text: $0) }
                    // Only this form binds the subtitle's focus, so only here can the button move it.
                    Button("Leave on key") { KeyLog.shared.afterNextEdit = { subtitleFocused = true } }
                        .accessibilityIdentifier("leaveOnKey")
                }
                controls
            }
            .buttonStyle(.borderless)
            .onAppear { if form.contains("-focusOnAppear") { subtitleFocused = true } }
        }
    }

    @ViewBuilder private func titleField(text: Binding<String>) -> some View {
        if form.contains("-secure") {
            SecureField("Title", text: text)
                .textInputAutocapitalization(.never)
                .accessibilityIdentifier("title")
        } else if form.contains("-editor") {
            TextEditor(text: text)
                .autocorrectionDisabled()
                .textInputAutocapitalization(.never)
                .frame(height: 80)
                .accessibilityIdentifier("title")
        } else {
            TextField("Title", text: text, axis: vertical ? .vertical : .horizontal)
                .autocorrectionDisabled()
                .textInputAutocapitalization(.never)
                .accessibilityIdentifier("title")
        }
    }

    private func subtitleField(text: Binding<String>) -> some View {
        TextField("Subtitle", text: text)
            .autocorrectionDisabled()
            .textInputAutocapitalization(.never)
            .accessibilityIdentifier("subtitle")
            .focused($subtitleFocused)
    }

    @ViewBuilder private var controls: some View {
        Toggle("Notify", isOn: $model.notify).accessibilityIdentifier("notify")
        Text(verbatim: "notify=\(model.notify)").accessibilityIdentifier("notifyValue")
        HStack {
            Button("Read") { read() }.accessibilityIdentifier("read")
            Button("Caret 2") { select(from: 2, to: 2) }.accessibilityIdentifier("caret2")
            Button("Server") { native?.setTitle("Server") ?? exporter.setTitle("Server") }
                .accessibilityIdentifier("server")
            Button("Server 2") { native?.setSubtitle("Server") ?? exporter.setSubtitle("Server") }
                .accessibilityIdentifier("serverSubtitle")
            Button("Done") { endEditing() }.accessibilityIdentifier("done")
        }
        HStack {
            Button("Caret 1") { select(from: 1, to: 1) }.accessibilityIdentifier("caret1")
            Button("Select 1-3") {
                turnOffSmartInsertion()
                select(from: 1, to: 3)
            }
            .accessibilityIdentifier("select13")
            if form.contains("normalize") {
                Button("Acute") { input { $0.insertText("e\u{301}") } }.accessibilityIdentifier("insertAcute")
            } else {
                Button("Paste xy") { paste("xy") }.accessibilityIdentifier("pasteXY")
            }
            // In this row, not in one of its own below the others: there, on an iPhone 15, its centre was 4 points
            // above the keyboard, behind the app's bottom inset, and iOS 18.6 gives a touch there to the app's
            // root hosting view, not to the button (iOS 17.5 gives it to the button; on iOS 27.3 XCUITest scrolls the
            // button clear first).
            Button("Apply edit") { editInsideAnApply() }.accessibilityIdentifier("applyEdit")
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
        let subtitleProposals = native?.subtitleProposals ?? exporter.subtitleProposals
        subtitleState = "subtitle=\(subtitle.wrappedValue) proposals=\(subtitleProposals.count)"
        // The proposals and the trace are copied first, so that they are current also when no field has focus.
        let titleProposals = native?.proposals ?? exporter.proposals
        proposals = "\(titleProposals.count) [\(titleProposals.joined(separator: "|"))]"
        TraceSnapshot.shared.update()
        guard let field = FirstResponder.find() as? UITextInput,
            let all = field.textRange(from: field.beginningOfDocument, to: field.endOfDocument)
        else {
            state = "no field title=\(title.wrappedValue)"
            return
        }
        if form.contains("normalize") {
            let drawn = field.text(in: all) ?? ""
            let proposed = titleProposals.last ?? ""
            state = "field=\(Array(drawn.utf8)) proposed=\(Array(proposed.utf8)) title=\(Array(title.wrappedValue.utf8))"
            return
        }
        state =
            "field=\(field.text(in: all) ?? "") caret=\(caret(of: field)) marked=\(field.markedTextRange != nil) "
            + "title=\(title.wrappedValue)"
    }

    /// Turns off the focused field's smart insertion and deletion, for `Select 1-3`, so that `Paste xy` after it
    /// inserts the pasted text alone: with it, UIKit puts a space on each side of a word pasted between letters, and
    /// turning it off in the paste's own action came too late for that paste (measured on iOS 27.2: "xy" over the "bc"
    /// of "abcd" gave "a xy d" both times). `Caret 1` and `Caret 2` leave it on, so the tests that tap them type into
    /// the field as UIKit makes it.
    private func turnOffSmartInsertion() {
        (FirstResponder.find() as? UITextField)?.smartInsertDeleteType = .no
        (FirstResponder.find() as? UITextView)?.smartInsertDeleteType = .no
    }

    /// Selects the focused field's text from offset `start` to `end`; equal offsets put the caret there.
    private func select(from start: Int, to end: Int) {
        input { field in
            guard let from = field.position(from: field.beginningOfDocument, offset: start),
                let to = field.position(from: field.beginningOfDocument, offset: end)
            else { return }
            field.selectedTextRange = field.textRange(from: from, to: to)
        }
    }

    private func paste(_ text: String) {
        UIPasteboard.general.string = text
        UIApplication.shared.sendAction(#selector(UIResponder.paste(_:)), to: nil, from: nil, for: nil)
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
///
/// Each edit is traced with the field's caret after it. With `-sample`, the field that made the edit is also read 100
/// ms after it, whether it still has focus or not, and traced as `sample 100 ms after edit <n>: "<text>"`, so a test
/// can tell from the app's own clock whether a settled value reached the field by then; XCUITest's reads are too
/// coarse for it. `afterNextEdit`, when set, runs once, one main-queue turn after the next edit.
///
/// It also records the text of each field whose editing ended, from the field's end-of-editing notification, which
/// UIKit posts as the field resigns first responder: the `ended` label is `<count> [<field's text at each>|…]`, and
/// each is traced. So a test can tell what the field held at the moment focus left it, not only what it shows later.
@MainActor
@Observable
final class KeyLog {
    static let shared = KeyLog()
    private(set) var label = "0 []"
    private(set) var endedLabel = "0 []"
    @ObservationIgnored private var texts: [String] = []
    @ObservationIgnored private var endedTexts: [String] = []
    @ObservationIgnored private var observers: [NSObjectProtocol] = []
    @ObservationIgnored private let stall: Int? = {
        let arguments = ProcessInfo.processInfo.arguments
        return arguments.firstIndex(of: "-stall").flatMap { index in
            arguments.indices.contains(index + 1) ? Int(arguments[index + 1]) : nil
        }
    }()
    @ObservationIgnored private let samples = ProcessInfo.processInfo.arguments.contains("-sample")
    @ObservationIgnored var afterNextEdit: (@MainActor () -> Void)?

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
                        KeyLog.shared.record(object as? UITextInput)
                    }
                })
        }
        for name in [UITextField.textDidEndEditingNotification, UITextView.textDidEndEditingNotification] {
            observers.append(
                NotificationCenter.default.addObserver(forName: name, object: nil, queue: nil) { note in
                    // As above: posted on the main thread, and the field is read inside the isolated block.
                    nonisolated(unsafe) let object = note.object
                    MainActor.assumeIsolated {
                        KeyLog.shared.recordEnd(object as? UITextInput)
                    }
                })
        }
    }

    private func recordEnd(_ field: UITextInput?) {
        let text = Self.text(of: field)
        endedTexts.append(text)
        Trace.shared.record("UIKit editing ended \(Trace.quoted(text))")
        endedLabel = "\(endedTexts.count) [\(endedTexts.joined(separator: "|"))]"
    }

    private func record(_ field: UITextInput?) {
        let text = Self.text(of: field)
        texts.append(text)
        Trace.shared.record("UIKit edit \(Trace.quoted(text)) caret=\(field.map(caret(of:)) ?? "-")")
        if let action = afterNextEdit {
            afterNextEdit = nil
            DispatchQueue.main.async {
                MainActor.assumeIsolated {
                    Trace.shared.record("after the edit")
                    action()
                }
            }
        }
        if samples, let field {
            let edit = texts.count
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.1) {
                MainActor.assumeIsolated {
                    Trace.shared.record("sample 100 ms after edit \(edit): \(Trace.quoted(Self.text(of: field)))")
                }
            }
        }
        if texts.count == 1, let stall {
            Trace.shared.record("stall \(stall) ms")
            Thread.sleep(forTimeInterval: Double(stall) / 1000)
        }
        label = "\(texts.count) [\(texts.joined(separator: "|"))]"
    }

    private static func text(of field: UITextInput?) -> String {
        (field as? UITextField)?.text ?? (field as? UITextView)?.text ?? "?"
    }
}

/// The offset of `field`'s caret, `range` when it has a selection, or `-` when it has neither.
@MainActor
func caret(of field: UITextInput) -> String {
    field.selectedTextRange.map { range in
        range.isEmpty ? String(field.offset(from: field.beginningOfDocument, to: range.start)) : "range"
    } ?? "-"
}

/// Shows the `KeyLog` as it changes, in a view of its own, so that an edit draws only this label again and not the
/// screen under test. The app puts it in a safe-area inset below the mounted screen, outside the screen's lazy rows,
/// so it exists on any simulator without scrolling, and the screen is laid out above it rather than under it.
struct KeyLogLabel: View {
    var body: some View {
        Text(verbatim: KeyLog.shared.label).accessibilityIdentifier("keys")
            .overlay(alignment: .topLeading) { TraceLabel() }
            .overlay(alignment: .topTrailing) {
                // One point in size, as the trace is: it takes no room, and reaches the tests through accessibility.
                Text(verbatim: KeyLog.shared.endedLabel)
                    .accessibilityIdentifier("ended")
                    .frame(width: 1, height: 1)
                    .clipped()
            }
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
