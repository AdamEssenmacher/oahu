@testable import OahuSwiftUI
import Testing

/// Drives `SettledText` with AppKit's rules: inputs that report a change before SwiftUI sets it, SwiftUI's own writes
/// reporting too, and one editor for several controls. The clock and the main-queue turns are the test's.
@MainActor
struct SettledTextAppKitTests {
    /// The control a field editor edits.
    final class Control {}

    /// The text view all controls are edited in, as SwiftUI's is for every `TextField` of an app.
    @MainActor
    final class Editor {
        var control: Control?
        var text = ""
        var selection: Range<Int>? = 0..<0
        /// The marked text, if any: its place in `text` in characters.
        var marked: Range<Int>?
        private(set) var selects = 0
        fileprivate var watchers: [ObjectIdentifier: Field] = [:]

        /// How many watch the writes now.
        var watchingWrites: Int { watchers.count }

        func select(_ range: Range<Int>) {
            selects += 1
            selection = range
        }
    }

    /// A new wrapper for each report, as `ReportedInput.shared` makes them.
    final class Field: SettledField {
        let editor: Editor
        weak var control: Control?
        fileprivate var watch: (before: @MainActor () -> Void, after: @MainActor () -> Void)?
        fileprivate var replaced: (text: String, selection: Range<Int>?)?

        init(_ editor: Editor) {
            self.editor = editor
            control = editor.control
        }

        var identity: ObjectIdentifier? { control.map(ObjectIdentifier.init) }
        var isFocused: Bool { control != nil && editor.control === control }
        var text: String { editor.text }
        var unmarkedText: String {
            var characters = Array(editor.text)
            if let marked = editor.marked { characters.removeSubrange(marked) }
            return String(characters)
        }
        var composing: Bool { editor.marked != nil }
        var selection: Range<Int>? { editor.selection }
        func select(_ range: Range<Int>) { editor.select(range) }

        func watchWrites(before: @escaping @MainActor () -> Void, after: @escaping @MainActor () -> Void)
            -> @MainActor () -> Void
        {
            watch = (before, after)
            let key = ObjectIdentifier(self)
            editor.watchers[key] = self
            return { [editor] in editor.watchers[key] = nil }
        }

        var stateBeforeWrite: (text: String, selection: Range<Int>?) { replaced ?? (text, selection) }
    }

    /// The main queue, the clock, the reports and the editor that the views of an app share.
    @MainActor
    final class App {
        let editor = Editor()
        private(set) var reports: ReportedInput!
        private var turn: [@MainActor () -> Void] = []
        private var due: [(Int, @MainActor () -> Void)] = []
        private var now = 0

        init() {
            reports = ReportedInput { [unowned self] body in turn.append(body) }
        }

        func nextTurn(_ body: @escaping @MainActor () -> Void) { turn.append(body) }

        func schedule(_ delay: Duration, _ body: @escaping @MainActor () -> Void) {
            due.append((now + Int(delay.components.attoseconds / 1_000_000_000_000_000), body))
        }

        /// Ends the main-queue turn and runs the next: what was put off until then.
        func endTurn() {
            let bodies = turn
            turn = []
            for body in bodies { body() }
        }

        /// Moves the clock on, running what falls due at its own time, each with the turn it puts off.
        func advance(milliseconds: Int) {
            endTurn()
            let end = now + milliseconds
            while let next = due.indices.filter({ due[$0].0 <= end }).min(by: { due[$0].0 < due[$1].0 }) {
                let (time, body) = due.remove(at: next)
                now = max(now, time)
                body()
                endTurn()
            }
            now = end
        }

        /// The editor reports a change of its text, whoever made it.
        func report() { reports.reported(Field(editor)) }
    }

    /// A view with its model, and a control that shows it.
    @available(macOS 14, *)
    @MainActor
    final class Screen {
        let app: App
        let control = Control()
        let settled: SettledText
        var value: String
        var answer: (String) -> String = { $0 }
        var proposals: [String] = []

        init(_ app: App, _ value: String = "") {
            self.app = app
            self.value = value
            settled = SettledText(rules: .appKit(app.reports))
            settled.nextTurn = { [unowned app] in app.nextTurn($0) }
            settled.schedule = { [unowned app] in app.schedule($0, $1) }
        }

        /// What SwiftUI would show.
        var shown: String { settled.read(value) }

        /// The control takes the focus, and with it the editor.
        func focus(caret: Int? = nil) {
            app.editor.control = control
            app.editor.text = value
            let place = caret ?? value.utf16.count
            app.editor.selection = place..<place
        }

        func set(_ text: String) {
            settled.set(text, read: { value }) { text in
                proposals.append(text)
                value = answer(text)
            }
        }

        /// A key, after which the control's text is `text` and its caret at `caret`: the editor reports it, then
        /// SwiftUI sets it twice, all in one turn.
        func key(_ text: String, caret: Int? = nil) {
            let place = caret ?? text.utf16.count
            app.editor.text = text
            app.editor.selection = place..<place
            app.report()
            set(text)
            set(text)
        }

        /// The user replaces the control's whole text with the very text the binding gives, as by a paste: those who
        /// watch see it as they see a write, but SwiftUI reads the binding in between, and sets nothing.
        func replaceAll(with text: String) {
            let editor = app.editor, watchers = Array(editor.watchers.values)
            let before = (editor.text, editor.selection)
            for field in watchers {
                field.replaced = before
                field.watch?.before()
                field.replaced = nil
            }
            editor.text = text
            editor.selection = text.utf16.count..<text.utf16.count
            app.report()
            #expect(shown == text)
            for field in watchers { field.watch?.after() }
        }

        /// SwiftUI writes the value it reads into the control if it shows another: those who watch hear of it once the
        /// text has changed, the caret is at the end, and the editor reports the change as it does a key's.
        func write() {
            let editor = app.editor, text = shown
            guard editor.control === control, editor.text != text else { return }
            let before = (editor.text, editor.selection)
            editor.text = text
            editor.selection = text.utf16.count..<text.utf16.count
            for field in Array(editor.watchers.values) {
                field.replaced = before
                field.watch?.before()
                field.replaced = nil
                field.watch?.after()
            }
            app.report()
        }
    }

    private static func refuseDigits(_ screen: Screen) {
        screen.answer = { [unowned screen] in $0.contains(where: \.isNumber) ? screen.value : $0 }
    }

    // MARK: The hold

    @Test func aHoldEndsFiveMillisecondsAfterTheKey() {
        let screen = Screen(App())
        screen.answer = { $0.uppercased() }
        screen.focus()
        screen.key("a")
        #expect(screen.shown == "a")
        #expect(screen.proposals == ["a"])
        screen.app.advance(milliseconds: 4)
        #expect(screen.shown == "a")
        screen.app.advance(milliseconds: 1)
        #expect(screen.shown == "A")
    }

    @Test func keysOfOneTurnAreEachMadeToTheModelsValue() {
        let screen = Screen(App())
        Self.refuseDigits(screen)
        screen.focus()
        for text in ["a", "a1", "a1b", "a1b2", "a1b2c"] { screen.key(text) }
        #expect(screen.proposals == ["a", "a1", "ab", "ab2", "abc"])
        screen.app.advance(milliseconds: 5)
        #expect(screen.shown == "abc")
    }

    // An edit settled as typed asks SwiftUI for nothing: neither at once nor later.
    @Test func anAcceptedEditHasSwiftUIReadNothingAgain() {
        let screen = Screen(App())
        screen.focus()
        screen.key("a")
        screen.app.advance(milliseconds: 500)
        #expect(screen.settled.revision == 0)
        #expect(!screen.settled.checking)
    }

    @Test func aReleaseTheFieldDidNotTakeIsMadeAgainAtMostThreeTimes() {
        let screen = Screen(App())
        screen.answer = { $0.uppercased() }
        screen.focus()
        screen.key("a")
        screen.app.advance(milliseconds: 5)
        #expect(screen.shown == "A")
        screen.app.advance(milliseconds: 49)
        #expect(screen.shown == "A")
        screen.app.advance(milliseconds: 1)
        // The field is given its own text for longer than a hold.
        #expect(screen.shown == "a")
        screen.app.advance(milliseconds: 49)
        #expect(screen.shown == "a")
        screen.app.advance(milliseconds: 1)
        #expect(screen.shown == "A")
        screen.app.advance(milliseconds: 1000)
        #expect(!screen.settled.checking)
        #expect(screen.settled.revision == 6)
    }

    // MARK: Which field is the view's

    @Test func aReportBeforeTheSetsMakesTheInputTheViewsField() {
        let screen = Screen(App(), "AC")
        screen.answer = { $0.uppercased() }
        screen.focus(caret: 1)
        screen.key("AbC", caret: 2)
        screen.app.advance(milliseconds: 5)
        #expect(screen.app.editor.watchingWrites == 1)
    }

    // SwiftUI sets the old text as a field takes focus, and before the first key; a clear button sets another.
    @Test func aSetWithNoReportInItsTurnTakesNoField() {
        let screen = Screen(App(), "ab")
        screen.answer = { $0.uppercased() }
        screen.focus()
        screen.set("ab")
        screen.app.advance(milliseconds: 5)
        #expect(screen.shown == "AB")
        #expect(screen.app.editor.watchingWrites == 0)
        screen.app.report()
        screen.app.advance(milliseconds: 5)
        screen.set("ab")
        screen.app.advance(milliseconds: 5)
        #expect(screen.app.editor.watchingWrites == 0)
    }

    @Test func aSetOfAnotherTextThanTheOneReportedTakesNoField() {
        let screen = Screen(App(), "ab")
        screen.answer = { _ in "x" }
        screen.focus()
        screen.app.report()
        screen.set("")
        screen.app.advance(milliseconds: 5)
        #expect(screen.app.editor.watchingWrites == 0)
    }

    // Code sets one view's text to what the key just made another's: the key's own view took the report.
    @Test func aSetByCodeOfTheTextJustTypedElsewhereTakesNoField() {
        let app = App()
        let typed = Screen(app, "AC"), other = Screen(app)
        typed.answer = { $0.uppercased() }
        other.answer = { _ in "x" }
        typed.focus(caret: 1)
        typed.key("AbC", caret: 2)
        other.set("AbC")
        app.advance(milliseconds: 5)
        #expect(app.editor.watchingWrites == 1)
        typed.write()
        #expect(app.editor.selection == 2..<2)
    }

    // A list gives a control that keeps its focus to another view. That view's first set takes it, and the view that
    // had it forgets it at once.
    @Test func aSetOfAnotherViewTakesTheFieldFromTheOneThatHadIt() {
        let app = App()
        let earlier = Screen(app, "A"), later = Screen(app)
        earlier.answer = { $0.uppercased() }
        later.answer = { $0.uppercased() }
        earlier.focus()
        earlier.key("Ab")
        app.advance(milliseconds: 5)
        #expect(app.editor.watchingWrites == 1)
        app.editor.text = "xy"
        app.report()
        later.set("xy")
        #expect(app.editor.watchingWrites == 0)
        app.advance(milliseconds: 50)
        // The earlier view does not take the text of the later one for its own field's.
        #expect(earlier.shown == "AB")
        #expect(!earlier.settled.checking)
    }

    // One editor edits both controls. The second is another input, and the first view's release leaves it alone.
    @Test func theSharedEditorIsAnotherInputForAnotherControl() {
        let app = App()
        let first = Screen(app, "AC"), second = Screen(app, "ABC")
        first.answer = { $0.uppercased() }
        second.answer = { $0.uppercased() }
        first.focus(caret: 1)
        first.key("AbC", caret: 2)
        second.focus(caret: 1)
        app.advance(milliseconds: 5)
        #expect(first.shown == "ABC")
        app.advance(milliseconds: 50)
        #expect(first.shown == "ABC")
        #expect(!first.settled.checking)
        #expect(app.editor.selects == 0)
        second.key("AxBC", caret: 2)
        app.advance(milliseconds: 5)
        second.write()
        #expect(app.editor.selection == 2..<2)
        #expect(first.proposals == ["AbC"])
    }

    // Return ends the editing and begins it again in one call, with sets and a read in between.
    @Test func aFieldThatLosesFocusAndHasItAgainInOneTurnStaysTheViews() {
        let screen = Screen(App(), "AB")
        screen.answer = { $0.uppercased() }
        screen.focus()
        screen.key("ABc")
        screen.app.editor.control = nil
        #expect(screen.shown == "ABc")
        screen.set("ABc")
        screen.app.editor.control = screen.control
        screen.app.editor.selection = 0..<3
        screen.app.advance(milliseconds: 5)
        screen.write()
        #expect(screen.app.editor.text == "ABC")
        #expect(screen.app.editor.selection == 0..<3)
    }

    @Test func aFieldThatLostFocusIsForgottenInTheNextTurn() {
        let app = App()
        let screen = Screen(app, "AB")
        screen.answer = { $0.uppercased() }
        screen.focus()
        screen.key("ABc")
        app.editor.control = nil
        _ = screen.shown
        app.advance(milliseconds: 5)
        app.editor.control = screen.control
        screen.set("AB")
        screen.set("ABc")
        app.advance(milliseconds: 5)
        #expect(screen.shown == "ABC")
        #expect(app.editor.watchingWrites == 0)
    }

    @Test func resetForgetsTheField() {
        let screen = Screen(App())
        screen.answer = { $0.uppercased() }
        screen.focus()
        screen.key("a")
        screen.app.advance(milliseconds: 5)
        screen.settled.reset()
        #expect(screen.app.editor.watchingWrites == 0)
        screen.app.advance(milliseconds: 500)
        #expect(!screen.settled.checking)
    }

    // MARK: Reports that are no edits

    // SwiftUI's write of a settled value, or of one the view model changed to, reports as a key does.
    @Test func aWriteThatReportsProposesNothing() {
        let screen = Screen(App())
        screen.answer = { $0.uppercased() }
        screen.focus()
        screen.key("a")
        screen.app.advance(milliseconds: 5)
        screen.write()
        #expect(screen.app.editor.text == "A")
        screen.app.advance(milliseconds: 100)
        screen.value = "Server"
        screen.write()
        screen.app.advance(milliseconds: 100)
        #expect(screen.app.editor.text == "Server")
        #expect(screen.proposals == ["a"])
        #expect(screen.value == "Server")
    }

    // The view model changed again after SwiftUI read the value it writes: the text reported is no value of the model.
    @Test func aWriteOfAValueTheModelNoLongerHoldsProposesNothing() {
        let screen = Screen(App())
        screen.focus()
        screen.key("a")
        screen.app.advance(milliseconds: 5)
        screen.app.editor.text = "old"
        screen.value = "newer"
        screen.app.report()
        screen.app.advance(milliseconds: 100)
        #expect(screen.proposals == ["a"])
        #expect(screen.shown == "newer")
    }

    @Test func markedTextIsReportedAndNotProposed() {
        let screen = Screen(App())
        screen.focus()
        screen.key("a")
        screen.app.advance(milliseconds: 5)
        screen.app.editor.text = "aに"
        screen.app.editor.marked = 1..<2
        screen.app.report()
        screen.app.advance(milliseconds: 100)
        #expect(screen.proposals == ["a"])
        screen.app.editor.marked = nil
        screen.key("a日")
        #expect(screen.proposals == ["a", "a日"])
        #expect(screen.shown == "a日")
    }

    // MARK: Compositions

    // SwiftUI sets the old text, and not the marked one, when a composition starts the editing.
    @Test func aSetOfTheTextWithoutTheMarkedOneTakesTheField() {
        let app = App()
        let screen = Screen(app, "ab")
        screen.answer = { _ in "x" }
        screen.focus()
        app.editor.text = "aにb"
        app.editor.marked = 1..<2
        app.report()
        screen.set("ab")
        app.advance(milliseconds: 5)
        #expect(app.editor.watchingWrites == 1)
    }

    // The field is not given its own text while it composes, as SwiftUI would write it, which ends the composition.
    @Test func aFieldThatComposesIsGivenTheModelsValueAndNotItsOwnText() {
        let screen = Screen(App())
        screen.answer = { $0.uppercased() }
        screen.focus()
        screen.key("a")
        screen.app.advance(milliseconds: 5)
        screen.write()
        screen.app.editor.text = "Aに"
        screen.app.editor.marked = 1..<2
        let revision = screen.settled.revision
        screen.app.advance(milliseconds: 200)
        #expect(screen.shown == "A")
        #expect(screen.settled.revision == revision)
        #expect(!screen.settled.checking)
    }

    @Test func aWriteWhileTheFieldComposesSetsNoSelection() {
        let screen = Screen(App(), "AC")
        screen.answer = { $0.uppercased() }
        screen.focus(caret: 1)
        screen.key("AbC", caret: 2)
        screen.app.advance(milliseconds: 5)
        screen.app.editor.marked = 1..<2
        screen.write()
        #expect(screen.app.editor.selects == 0)
    }

    // MARK: The selection across a write

    @Test(arguments: [
        // text, caret before, typed, caret after, settled, caret expected
        ("AC", "AbC", 2..<2, "ABC", 2..<2),
        ("ab", "a1b", 2..<2, "ab", 1..<1),
        ("abc", "ab", 2..<2, "abc", 3..<3),
        ("book", "bok", 1..<1, "book", 2..<2),
        ("", "5", 1..<1, "$5", 2..<2),
        ("AB", "ABc", 0..<3, "ABC", 0..<3),
        // Return selected all; the "$" the view model adds before the selection is not in it.
        ("", "5", 0..<1, "$5", 1..<2),
    ])
    func theWriteKeepsTheSelectionFromBeforeIt(
        _ value: String, _ typed: String, _ selection: Range<Int>, _ settled: String, _ expected: Range<Int>
    ) {
        let screen = Screen(App(), value)
        screen.answer = { _ in settled }
        screen.focus()
        screen.key(typed)
        screen.app.editor.selection = selection
        screen.app.advance(milliseconds: 5)
        screen.write()
        #expect(screen.app.editor.text == settled)
        #expect(screen.app.editor.selection == expected)
    }

    // The search field is written in the display cycle, turns after the release.
    @Test func theWritesAreWatchedUntilTheCheckAfterTheRelease() {
        let screen = Screen(App(), "AC")
        screen.answer = { $0.uppercased() }
        screen.focus(caret: 1)
        screen.key("AbC", caret: 2)
        screen.app.advance(milliseconds: 5)
        screen.app.advance(milliseconds: 49)
        #expect(screen.app.editor.watchingWrites == 1)
        screen.write()
        #expect(screen.app.editor.selection == 2..<2)
        screen.app.advance(milliseconds: 1)
        #expect(screen.app.editor.watchingWrites == 0)
    }

    // MARK: A key between a release and its write

    @Test func aKeyBeforeTheValueReleasedIsWrittenIsMadeToTheModelsValue() {
        let screen = Screen(App(), "ab")
        Self.refuseDigits(screen)
        screen.focus()
        screen.key("ab1")
        screen.app.advance(milliseconds: 5)
        #expect(screen.settled.held == nil)
        screen.key("ab1c")
        #expect(screen.proposals == ["ab1", "abc"])
        screen.app.advance(milliseconds: 5)
        screen.write()
        #expect(screen.app.editor.text == "abc")
    }

    // The user's own change to the value released leaves the caret after it, and the text a release took from the field
    // is no longer shown: made to the value the view model changed to since, a change of "ab1" would give "Qabx".
    @Test func theValueReleasedPutOverTheWholeTextIsTheUsersAndNoWrite() {
        let screen = Screen(App(), "ab")
        Self.refuseDigits(screen)
        screen.focus()
        screen.key("ab1")
        screen.app.editor.selection = 0..<3
        screen.app.advance(milliseconds: 5)
        screen.replaceAll(with: "ab")
        #expect(screen.app.editor.selection == 2..<2)
        #expect(screen.app.editor.selects == 0)
        #expect(screen.proposals == ["ab1"])
        screen.value = "Qab1"
        screen.key("abx")
        #expect(screen.proposals == ["ab1", "abx"])
    }

    // Once the value is written, a key is typed into it and is no change of the "ab1" released: made to the value the
    // view model changed to since, that change would give "Qabx".
    @Test func aKeyAfterTheValueReleasedIsWrittenIsProposedAsTyped() {
        let screen = Screen(App(), "ab")
        Self.refuseDigits(screen)
        screen.focus()
        screen.key("ab1")
        screen.app.advance(milliseconds: 5)
        screen.write()
        screen.value = "Qab1"
        screen.key("abx")
        #expect(screen.proposals == ["ab1", "abx"])
    }

    // SwiftUI updates a `TextEditor` inside the model's change: it reads the key's text, not the value it has not
    // written yet.
    @Test func aReadDuringTheProposalGivesTheTextTyped() {
        let screen = Screen(App(), "ab")
        screen.focus()
        var read = ""
        screen.answer = { [unowned screen] text in
            read = screen.shown
            return text.contains("1") ? "ab" : text
        }
        screen.key("ab1")
        screen.app.advance(milliseconds: 5)
        screen.key("ab1c")
        #expect(read == "ab1c")
        #expect(screen.proposals == ["ab1", "abc"])
    }
}
