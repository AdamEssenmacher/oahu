import OahuRuntime
@testable import OahuSwiftUI
import SwiftUI
import Testing

/// Drives `SettledText`, the state behind `OahuSettled`, with a clock and a composing field the test controls.
@MainActor
struct SettledTextTests {
    /// A text input the test moves focus, text and marked text of: the responder UIKit would hold.
    @MainActor
    final class FakeInput {
        var isFocused = false
        var text = ""
        var composing = false
        /// How many times something started watching this input's text changes.
        private(set) var watches = 0
        /// How many watch this input's text changes now.
        var watching: Int { watchers.count }

        private var watchers: [Int: @MainActor () -> Void] = [:]
        private var next = 0

        init(isFocused: Bool = false, text: String = "", composing: Bool = false) {
            self.isFocused = isFocused
            self.text = text
            self.composing = composing
        }

        func watchTextChange(_ body: @escaping @MainActor () -> Void) -> @MainActor () -> Void {
            let id = next
            next += 1
            watches += 1
            watchers[id] = body
            return { [weak self] in self?.watchers[id] = nil }
        }

        /// Reports a change of the text made by the user, as UIKit's text-did-change notification does.
        func reportChange() {
            for body in watchers.values { body() }
        }

        /// The selection in UTF-16 offsets.
        var selection: Range<Int>? = 0..<0
        /// How many times the wrapper set the selection.
        private(set) var selects = 0
        /// How many watch this input's writes by code now.
        var watchingWrites: Int { writeWatchers.count }

        private var writeWatchers: [Int: (before: @MainActor () -> Void, after: @MainActor () -> Void)] = [:]

        func select(_ range: Range<Int>) {
            selects += 1
            selection = range
        }

        func watchWrites(before: @escaping @MainActor () -> Void, after: @escaping @MainActor () -> Void)
            -> @MainActor () -> Void
        {
            let id = next
            next += 1
            writeWatchers[id] = (before, after)
            return { [weak self] in self?.writeWatchers[id] = nil }
        }

        /// Code sets the text, as SwiftUI does when it shows a value: the watchers are called before, the text is
        /// replaced and the caret put at its end, as UIKit does, and the watchers are called after. `nested` makes it a
        /// setter that calls another, as `UITextView`'s `text` setter does, and that puts the caret at the end again
        /// after the inner one returns, as a setter may: a selection set at the inner return would be undone.
        func write(_ text: String, nested: Bool = false) {
            let watchers = Array(writeWatchers.values)
            for watcher in watchers { watcher.before() }
            if nested { for watcher in watchers { watcher.before() } }
            self.text = text
            selection = text.utf16.count..<text.utf16.count
            if nested {
                for watcher in watchers { watcher.after() }
                selection = text.utf16.count..<text.utf16.count
            }
            for watcher in watchers { watcher.after() }
        }
    }

    /// A new wrapper of `FakeInput` for each look, as each look at UIKit's first responder makes one, so code that
    /// compares wrappers rather than what they wrap fails here as it would on a device.
    final class FakeWrapper: SettledInput {
        let input: FakeInput

        init(_ input: FakeInput) {
            self.input = input
        }

        var identity: ObjectIdentifier? { ObjectIdentifier(input) }
        var isFocused: Bool { input.isFocused }
        var text: String { input.text }
        var composing: Bool { input.composing }

        func watchTextChange(_ body: @escaping @MainActor () -> Void) -> @MainActor () -> Void {
            input.watchTextChange(body)
        }

        var selection: Range<Int>? { input.selection }

        func select(_ range: Range<Int>) {
            input.select(range)
        }

        func watchWrites(before: @escaping @MainActor () -> Void, after: @escaping @MainActor () -> Void)
            -> @MainActor () -> Void
        {
            input.watchWrites(before: before, after: after)
        }
    }

    /// A model whose edit settles as `answer` says, a clock that runs only when told, and a field that composes when
    /// `composing` is set.
    @available(macOS 14, *)
    @MainActor
    final class Harness {
        let settled = SettledText()
        var value = ""
        var answer: (String) -> String = { $0 }
        var proposals: [String] = []
        /// The field typed into: focused while `composing` or `fieldText` is set.
        let input = FakeInput()
        /// Another input, which has focus instead of `input` while set.
        var other: FakeInput?
        /// The field's text while it composes.
        var composing: String? { didSet { sync() } }
        /// The field's text when it does not compose; nil, with `composing` nil, when it does not have focus.
        var fieldText: String? { didSet { sync() } }
        private var due: [(Int, @MainActor () -> Void)] = []
        private var now = 0
        private var turnEnd: [@MainActor () -> Void] = []

        init() {
            drive(settled)
            settled.binding = (read: { [unowned self] in value }, propose: { [unowned self] in propose($0) })
        }

        var binding: Binding<String> {
            Binding(get: { self.value }, set: { self.propose($0) })
        }

        func drive(_ settled: SettledText) {
            settled.schedule = { [unowned self] delay, body in
                due.append((now + Int(delay.components.attoseconds / 1_000_000_000_000_000), body))
            }
            settled.focusedInput = { [unowned self] in focused.map(FakeWrapper.init) }
            settled.nextTurn = { [unowned self] body in turnEnd.append(body) }
        }

        /// The input with focus.
        var focused: FakeInput? { other ?? (input.isFocused ? input : nil) }

        private func sync() {
            input.isFocused = composing != nil || fieldText != nil
            input.text = composing ?? fieldText ?? ""
            input.composing = composing != nil
        }

        /// SwiftUI sets the field's text after the user changed it: then the focused input, if it holds that text,
        /// reports the change, and the main-queue turn ends.
        func type(_ text: String) {
            set(text)
            if let focused, focused.text == text { focused.reportChange() }
            endTurn()
        }

        /// As `type`, without the end of the main-queue turn.
        func typeWithoutEndingTheTurn(_ text: String) {
            set(text)
            if let focused, focused.text == text { focused.reportChange() }
        }

        /// Code sets the binding, as a Clear button does: no input reports a change.
        func setFromCode(_ text: String) {
            set(text)
            endTurn()
        }

        func set(_ text: String) {
            settled.set(text, read: { value }, propose: propose)
        }

        private func propose(_ text: String) {
            proposals.append(text)
            value = answer(text)
        }

        /// UIKit changes the field's text to `text` and reports it, and SwiftUI sets nothing, as for a key that comes
        /// while SwiftUI is about to give the field a value it read.
        func typeUnset(_ text: String) {
            fieldText = text
            input.reportChange()
            endTurn()
        }

        func endTurn() {
            let bodies = turnEnd
            turnEnd = []
            for body in bodies { body() }
        }

        /// One keystroke as SwiftUI reports it: a set, a read, the same set again and a read.
        func keystroke(_ text: String) {
            type(text)
            _ = shown
            type(text)
            _ = shown
        }

        /// What SwiftUI would show.
        var shown: String { settled.read(value) }

        /// SwiftUI writes what it reads into the field, as it does after a release (see `FakeInput.write`).
        func writeShown(nested: Bool = false) {
            input.write(shown, nested: nested)
        }

        /// One keystroke, as SwiftUI and UIKit report it, after which the field's whole text is `field` and its
        /// selection `selection`, in UTF-16 offsets. `field` is not the key typed: passing one character replaces the
        /// field's whole text with it.
        func key(_ field: String, selection: Range<Int>) {
            fieldText = field
            input.selection = selection
            keystroke(field)
        }

        /// Moves the clock on, running what falls due on the way at its own time, earliest first.
        func advance(milliseconds: Int) {
            let end = now + milliseconds
            while let next = due.indices.filter({ due[$0].0 <= end }).min(by: { due[$0].0 < due[$1].0 }) {
                let (time, body) = due.remove(at: next)
                now = max(now, time)
                body()
            }
            now = end
        }
    }

    @available(macOS 14, *)
    @Test func aSwitchDuringAHoldEditsOnlyTheNewRecord() {
        let editor = SettledEditor()
        let a = Harness(), b = Harness()
        a.answer = { $0.uppercased() }
        b.value = "Bob"
        let (first, old) = editor.session(for: 1).bind(a.binding)
        a.drive(first)
        old.wrappedValue = "Alice"
        #expect(a.value == "ALICE")
        #expect(old.wrappedValue == "Alice")
        let (same, refreshed) = editor.session(for: 1).bind(a.binding)
        #expect(same === first)
        #expect(refreshed.wrappedValue == "Alice")

        let (second, new) = editor.session(for: 2).bind(b.binding)
        b.drive(second)
        #expect(new.wrappedValue == "Bob")
        var typed = new.wrappedValue
        typed.insert("x", at: typed.index(typed.startIndex, offsetBy: 3))
        new.wrappedValue = typed
        #expect(b.proposals == ["Bobx"])
        #expect(first.held == nil)
        #expect(!first.checking)
        let revision = first.revision
        a.advance(milliseconds: 150)
        #expect(first.revision == revision)
        #expect(new.wrappedValue == "Bobx")

        // The original callbacks are still stale after switching back to the first ID.
        let (_, again) = editor.session(for: 1).bind(a.binding)
        old.wrappedValue = "Alixce"
        new.wrappedValue = "Bobxy"
        #expect(again.wrappedValue == "ALICE")
        #expect(a.proposals == ["Alice"])
        #expect(b.proposals == ["Bobx"])
    }

    @available(macOS 14, *)
    @Test func aStringAnOptionalAndAKeyWithTheSameBytesAreDifferentTargets() {
        let string = AnyHashable("17")
        let optional = AnyHashable(Optional.some("17"))
        let key = AnyHashable(OahuKey("17"))
        for (source, destination) in [(string, optional), (optional, string), (string, key), (key, string)] {
            #expect(source != destination)
            let editor = SettledEditor()
            let a = Harness(), b = Harness()
            a.answer = { $0.uppercased() }
            b.value = "Bob"
            let (first, old) = editor.session(for: source).bind(a.binding)
            a.drive(first)
            old.wrappedValue = "Alice"
            let (same, refreshed) = editor.session(for: source).bind(a.binding)
            #expect(first === same)
            #expect(refreshed.wrappedValue == "Alice")

            let (second, new) = editor.session(for: destination).bind(b.binding)
            #expect(first !== second)
            #expect(new.wrappedValue == "Bob")
            #expect(old.wrappedValue == "ALICE")
            old.wrappedValue = "Late"
            #expect(a.proposals == ["Alice"])
            #expect(b.proposals.isEmpty)
        }
    }

    @available(macOS 14, *)
    @Test func optionalStringIDsAlsoDistinguishExactSpellings() {
        let editor = SettledEditor()
        let composed = AnyHashable(Optional.some("\u{E9}"))
        let decomposed = AnyHashable(Optional.some("e\u{301}"))
        #expect(composed == decomposed)
        let first = editor.session(for: composed)
        #expect(editor.session(for: decomposed) !== first)
    }

    @available(macOS 14, *)
    @Test func aBindingSurvivesRemovalUntilItsLastCommit() {
        let model = Harness()
        model.value = "Alpha"
        let (_, shown) = SettledEditor().session(for: nil).bind(model.binding)
        #expect(shown.wrappedValue == "Alpha")
        shown.wrappedValue = "Committed"
        #expect(model.value == "Committed")
    }

    @available(macOS 14, *)
    @Test func aSwitchForgetsTheComposingInputAndPendingSelectionEvenWhenRecordsHaveTheSameText() {
        for composing in [true, false] {
            let editor = SettledEditor()
            let a = Harness(), b = Harness()
            a.answer = { $0.uppercased() }
            let (first, old) = editor.session(for: "\u{E9}").bind(a.binding)
            a.drive(first)
            a.fieldText = "Abc"
            old.wrappedValue = "Abc"
            a.input.reportChange()
            a.endTurn()
            if composing { a.composing = "Abc" }
            a.advance(milliseconds: 50)
            #expect(a.input.watching == 1)
            #expect(a.input.watchingWrites == (composing ? 0 : 1))

            b.value = a.value
            let (second, new) = editor.session(for: "e\u{301}").bind(b.binding)
            b.drive(second)
            #expect(first !== second)
            #expect(new.wrappedValue == "ABC")
            #expect(a.input.watching == 0)
            #expect(a.input.watchingWrites == 0)
            a.typeUnset("Abcd")
            a.input.write("ABC")
            a.advance(milliseconds: 150)
            #expect(a.input.selects == 0)
            #expect(a.proposals == ["Abc"])
            #expect(b.proposals.isEmpty)
            new.wrappedValue = "Abc"
            #expect(b.proposals == ["Abc"])
        }
    }

    @available(macOS 14, *)
    @Test func exactDuplicatesAreDroppedAndCanonicalVariantsAreNewEditsInBothDirections() {
        let harness = Harness()
        let texts = ["\u{E9}", "e\u{301}", "\u{E9}"]
        for text in texts { harness.keystroke(text) }
        #expect(harness.proposals.map { Array($0.utf8) } == texts.map { Array($0.utf8) })
        #expect(harness.value.utf8.elementsEqual(texts.last!.utf8))
        #expect(harness.settled.held == nil)
    }

    @available(macOS 14, *)
    @Test func aRefusedSpellingCanBeRetriedAndAnUnsetChangeOfSpellingIsProposed() {
        let harness = Harness()
        let composed = "\u{E9}x", decomposed = "e\u{301}x"
        harness.value = composed
        harness.answer = { _ in composed }
        harness.key(decomposed, selection: 2..<2)
        #expect(harness.shown.utf8.elementsEqual(decomposed.utf8))
        harness.advance(milliseconds: 50)
        harness.writeShown()
        #expect(harness.shown.utf8.elementsEqual(composed.utf8))
        #expect(harness.settled.proposal == nil)
        #expect(harness.input.selects == 1)
        #expect(harness.input.selection == 1..<1)
        harness.typeUnset(decomposed)
        harness.typeUnset(decomposed)
        #expect(harness.proposals.map { Array($0.utf8) } == Array(repeating: Array(decomposed.utf8), count: 2))
        harness.typeUnset(composed)
        #expect(harness.settled.held == nil)
    }

    @available(macOS 14, *)
    @Test func aFieldThatKeepsItsSpellingAfterNormalizationNeedsNoSecondRelease() {
        let harness = Harness()
        let composed = "\u{E9}", decomposed = "e\u{301}"
        harness.answer = { _ in composed }
        harness.key(decomposed, selection: 2..<2)
        harness.advance(milliseconds: 50)
        let revision = harness.settled.revision
        #expect(harness.shown.utf8.elementsEqual(composed.utf8))
        // SwiftUI read the settled value but skipped the write to the focused field.
        #expect(harness.input.text.utf8.elementsEqual(decomposed.utf8))
        harness.advance(milliseconds: 50)
        #expect(!harness.settled.checking)
        #expect(harness.input.watchingWrites == 0)
        harness.advance(milliseconds: 300)
        #expect(harness.settled.revision == revision)
        #expect(harness.proposals.count == 1)
    }

    @available(macOS 14, *)
    @Test func typingDuringNormalizationRebasesOntoTheExactSettledSpelling() {
        let harness = Harness()
        let composed = "\u{E9}", decomposed = "e\u{301}"
        harness.answer = { _ in composed }
        harness.keystroke(decomposed)
        #expect(harness.shown.utf8.elementsEqual(decomposed.utf8))
        harness.keystroke(decomposed + "x")
        #expect(harness.proposals.map { Array($0.utf8) } == [Array(decomposed.utf8), Array((composed + "x").utf8)])

        // A spelling change and another key can arrive together, as in a paste during a hold.
        let edit = TextDifference.rebase("a" + decomposed + "x", from: "a" + composed, onto: "A" + composed)
        #expect(edit?.utf8.elementsEqual(("A" + decomposed + "x").utf8) == true)
    }

    @available(macOS 14, *)
    @Test func anAnswerEqualToTheTextHoldsNothing() {
        let harness = Harness()
        harness.type("a")
        #expect(harness.shown == "a")
        #expect(harness.settled.held == nil)
        #expect(!harness.settled.checking)
    }

    @available(macOS 14, *)
    @Test func aDifferingAnswerShowsWhatWasTypedUntilTheHoldEndsAndThenTheAnswer() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.type("ab")
        #expect(harness.value == "AB")
        #expect(harness.shown == "ab")
        let revision = harness.settled.revision
        harness.advance(milliseconds: 49)
        #expect(harness.shown == "ab")
        harness.advance(milliseconds: 1)
        #expect(harness.shown == "AB")
        #expect(harness.settled.revision == revision + 1)
    }

    @available(macOS 14, *)
    @Test func eachKeystrokeRestartsTheHoldAndAnOlderCheckDoesNothing() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.type("a")
        harness.advance(milliseconds: 30)
        harness.type("Ab")
        harness.advance(milliseconds: 30)
        #expect(harness.shown == "Ab")
        harness.advance(milliseconds: 20)
        #expect(harness.shown == "AB")
    }

    @available(macOS 14, *)
    @Test func aSecondIdenticalSetIsDropped() {
        let harness = Harness()
        harness.type("a")
        harness.type("a")
        harness.type("ab")
        harness.type("ab")
        #expect(harness.proposals == ["a", "ab"])
    }

    @available(macOS 14, *)
    @Test func aSecondIdenticalSetOfARefusedEditIsDroppedAndTheHoldGoesOn() {
        let harness = Harness()
        harness.answer = { $0.contains(where: \.isNumber) ? harness.value : $0 }
        harness.type("ab")
        harness.type("ab1")
        harness.type("ab1")
        #expect(harness.proposals == ["ab", "ab1"])
        #expect(harness.shown == "ab1")
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "ab")
    }

    /// The commit of a composition sets the text last marked, which was proposed already: it is not proposed again,
    /// but the hold starts again, as the field has just drawn the commit.
    @available(macOS 14, *)
    @Test func aSetNotProposedAgainStillRestartsTheHold() {
        let harness = Harness()
        harness.answer = { String($0.prefix(5)) }
        harness.type("abcd日本")
        harness.advance(milliseconds: 40)
        harness.type("abcd日本")
        #expect(harness.proposals == ["abcd日本"])
        harness.advance(milliseconds: 40)
        #expect(harness.shown == "abcd日本")
        harness.advance(milliseconds: 10)
        #expect(harness.shown == "abcd日")
    }

    @available(macOS 14, *)
    @Test func theSameTextAfterTheModelChangedIsProposedAgain() {
        let harness = Harness()
        harness.type("a")
        harness.value = "b"
        #expect(harness.shown == "b")
        harness.type("a")
        #expect(harness.proposals == ["a", "a"])
        #expect(harness.value == "a")
    }

    // "1" is refused, and "c" comes while the field still shows "ab1": the user's change, "c" after "ab1", is made to
    // the model's "ab", so "abc" is proposed, and the field ends showing it.
    @available(macOS 14, *)
    @Test func aKeyTypedDuringTheHoldOfARefusedEditIsMadeToTheModelsValue() {
        let harness = Harness()
        harness.answer = { $0.contains(where: \.isNumber) ? harness.value : $0 }
        harness.type("ab")
        harness.type("ab1")
        harness.type("ab1c")
        #expect(harness.proposals == ["ab", "ab1", "abc"])
        #expect(harness.shown == "ab1c")
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "abc")
        #expect(harness.value == "abc")
    }

    @available(macOS 14, *)
    @Test func aHoldWaitsWhileTheFieldComposesAndEndsWhenItStops() {
        let harness = Harness()
        harness.answer = { String($0.prefix(5)) }
        harness.type("abcd")
        harness.composing = "abcdにほん"
        harness.type("abcdにほん")
        #expect(harness.value == "abcdに")
        harness.advance(milliseconds: 500)
        #expect(harness.shown == "abcdにほん")
        #expect(harness.settled.phase == .holding)
        harness.composing = nil
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "abcdに")
        harness.advance(milliseconds: 50)
        #expect(!harness.settled.checking)
    }

    @available(macOS 14, *)
    @Test func aChangeFromTheViewModelWaitsForTheCompositionAndThenShows() {
        let harness = Harness()
        harness.type("a")
        harness.composing = "aにほん"
        harness.type("aにほん")
        harness.value = "Server"
        #expect(harness.shown == "aにほん")
        harness.advance(milliseconds: 200)
        #expect(harness.shown == "aにほん")
        let revision = harness.settled.revision
        harness.composing = nil
        harness.advance(milliseconds: 50)
        #expect(harness.settled.revision == revision + 1)
        #expect(harness.shown == "Server")
    }

    /// The composition is committed as last marked, which sets nothing, and the field does not take the released
    /// value: the view gives it its own text, then the value again.
    @available(macOS 14, *)
    @Test func aReleaseTheFieldDidNotTakeIsMadeAgain() {
        let harness = Harness()
        harness.answer = { String($0.prefix(5)) }
        harness.composing = "abcd日本"
        harness.type("abcd日本")
        harness.advance(milliseconds: 200)
        harness.composing = nil
        harness.fieldText = "abcd日本"
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "abcd日")
        let revision = harness.settled.revision
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "abcd日本")
        #expect(harness.settled.revision == revision + 1)
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "abcd日")
        harness.fieldText = "abcd日"
        harness.advance(milliseconds: 50)
        #expect(!harness.settled.checking)
    }

    /// A field that never takes the value, as one wrongly counted as this view's would: the view releases three
    /// times, then stops until the next edit.
    @available(macOS 14, *)
    @Test func aReleaseIsMadeAtMostThreeTimes() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.fieldText = "ab"
        harness.type("ab")
        harness.advance(milliseconds: 1000)
        #expect(!harness.settled.checking)
        #expect(harness.shown == "AB")
        #expect(harness.settled.revision == 6)
    }

    @available(macOS 14, *)
    @Test func anEditInsideAnApplyIsHeldUntilTheApplyHasSetTheValue() {
        let harness = Harness()
        // The model takes the edit only after the current apply: during the set it still reads the old value.
        harness.answer = { _ in harness.value }
        harness.type("Auto")
        #expect(harness.shown == "Auto")
        harness.value = "Auto"
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "Auto")
        #expect(harness.settled.held == nil)
    }

    // raf:37102ad102: the refusal of "ab1" is released to the field, which ends the record of "ab1"; once the view
    // model takes digits, typing "1" again reaches it. The two sets of each keystroke still make one edit.
    @available(macOS 14, *)
    @Test func aRetryAfterARefusalIsProposedAgain() {
        let harness = Harness()
        var digits = false
        harness.answer = { proposed in !digits && proposed.contains(where: \.isNumber) ? harness.value : proposed }
        harness.keystroke("ab")
        harness.keystroke("ab1")
        #expect(harness.proposals == ["ab", "ab1"])
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "ab")
        harness.advance(milliseconds: 200)
        #expect(!harness.settled.checking)
        digits = true
        harness.keystroke("ab1")
        #expect(harness.proposals == ["ab", "ab1", "ab1"])
        #expect(harness.shown == "ab1")
    }

    // raf:36c7d7a517: an edit inside an apply reads the old value at the set, and settles to the text after the
    // apply. The field was given the text throughout, so SwiftUI's later sets of it are not edits.
    @available(macOS 14, *)
    @Test func anEditInsideAnApplyIsNotProposedAgainOnARepeatedSet() {
        let harness = Harness()
        harness.keystroke("old")
        harness.answer = { _ in harness.value }
        harness.keystroke("Auto")
        harness.value = "Auto"
        harness.advance(milliseconds: 100)
        #expect(harness.shown == "Auto")
        harness.keystroke("Auto")
        #expect(harness.proposals == ["old", "Auto"])
    }

    // The value changes elsewhere to B and back to A. Given B in between, the field's next set of A is an edit; not
    // given B (no read between), it is a repeat.
    @available(macOS 14, *)
    @Test func aValueChangedAwayAndBackIsANewEditOnlyIfTheFieldWasGivenTheOther() {
        let harness = Harness()
        harness.keystroke("a")
        harness.value = "b"
        harness.value = "a"
        harness.type("a")
        #expect(harness.proposals == ["a"])
        harness.value = "b"
        #expect(harness.shown == "b")
        harness.value = "a"
        harness.type("a")
        #expect(harness.proposals == ["a", "a"])
    }

    // raf:b0a87410df: the view is reset while its field composes, and the field lives on (a list keeps it for
    // another row). The first read after the reset, before any set, gives the model's value, not that text.
    @available(macOS 14, *)
    @Test func resetForgetsTheField() {
        let harness = Harness()
        harness.value = "mine"
        harness.composing = "rowにほん"
        harness.type("rowにほん")
        #expect(harness.shown == "rowにほん")
        harness.settled.reset()
        harness.value = "mine"
        #expect(harness.shown == "mine")
    }

    // A field that loses focus is forgotten: focused again, it is not the view's until it sets the binding.
    @available(macOS 14, *)
    @Test func aFieldThatLostFocusIsForgottenUntilItSetsAgain() {
        let harness = Harness()
        harness.composing = "aにほん"
        harness.type("aにほん")
        harness.composing = nil
        #expect(harness.shown == "aにほん")
        harness.value = "b"
        harness.composing = "bにほん"
        #expect(harness.shown == "b")
        harness.type("bにほん")
        #expect(harness.shown == "bにほん")
    }

    // Another input has focus and composes, holding the very text of this view's binding: it is not this view's
    // field, as it never set this view's binding.
    @available(macOS 14, *)
    @Test func anotherInputIsNeverTheViewsField() {
        let harness = Harness()
        harness.type("x")
        harness.other = FakeInput(isFocused: true, text: "x", composing: true)
        harness.value = "Server"
        #expect(harness.shown == "Server")
    }

    // raf:c76d3bd597: SwiftUI's two sets for one keystroke wrap the same input twice. The second set finds that
    // input already watched, by what the wrappers wrap, and does not watch it again.
    @available(macOS 14, *)
    @Test func theSecondSetOfAKeystrokeWatchesTheSameInputOnce() {
        let harness = Harness()
        harness.fieldText = "a"
        harness.settled.set("a", read: { harness.value }) { harness.value = $0 }
        harness.settled.set("a", read: { harness.value }) { harness.value = $0 }
        #expect(harness.input.watches == 1)
    }

    // raf:d98462cb06, raf:875da02d0b: a Clear button writes "" through this view's binding while another, empty
    // input has focus. That input holds the text set but reported no change, so it is not taken; when it then
    // composes and this view's model changes, the view shows the model's value at once.
    @available(macOS 14, *)
    @Test func aSetFromCodeTakesNoFieldEvenWhenTheFocusedInputHoldsItsText() {
        let harness = Harness()
        harness.value = "draft"
        let other = FakeInput(isFocused: true, text: "")
        harness.other = other
        harness.setFromCode("")
        other.text = "にほん"
        other.composing = true
        harness.value = "Server"
        #expect(harness.shown == "Server")
        #expect(!harness.settled.checking)
    }

    // The same input, reporting its change at the set, is taken: its composition then holds a change back.
    @available(macOS 14, *)
    @Test func anInputThatReportsItsChangeAtTheSetIsTaken() {
        let harness = Harness()
        let other = FakeInput(isFocused: true, text: "にほん", composing: true)
        harness.other = other
        harness.type("にほん")
        harness.value = "Server"
        #expect(harness.shown == "にほん")
        #expect(harness.settled.checking)
    }

    // raf:f354539e58, raf:f4a69e7d3b: a field that view A took is reused, still focused, for view B, and other code
    // changes its text between B's sets and the report. The report is not A's edit, and A forgets the field.
    @available(macOS 14, *)
    @Test func aReusedFieldWhoseTextOtherCodeChangesLeavesTheEarlierViewsModel() {
        let a = Harness()
        a.fieldText = "first"
        a.type("first")
        let b = Harness()
        b.value = "secon"
        b.other = a.input
        a.fieldText = "second"
        b.set("second")
        b.set("second")
        a.fieldText = "SECOND"
        a.input.reportChange()
        a.endTurn()
        b.endTurn()
        #expect(a.value == "first")
        #expect(a.proposals == ["first"])
        #expect(b.value == "second")
        #expect(a.input.watching == 1)
        a.input.text = "SECOND!"
        a.input.reportChange()
        #expect(a.value == "first")
        #expect(b.value == "SECOND!")
    }

    // raf:1065bf5727: code in A's window clears A, whose focused field shows "w" and was not taken yet, while the
    // field B took, in another window, is empty. B's field then reports changes SwiftUI does not set: they are B's.
    @available(macOS 14, *)
    @Test func aClearByCodeDoesNotTakeAnotherWindowsEmptyField() {
        let a = Harness()
        let b = Harness()
        b.fieldText = ""
        b.type("")
        a.value = "w"
        a.fieldText = "w"
        a.set("")
        b.typeUnset("y")
        #expect(b.value == "y")
        a.endTurn()
        b.typeUnset("yz")
        #expect(a.value == "")
        #expect(b.value == "yz")
        #expect(a.input.watching == 0)
        #expect(b.input.watching == 1)
    }

    // raf:1ade52497c: code clears A while B's empty field is the first responder, and in the same turn B's field reports
    // a change SwiftUI does not set. That change and the next should be B's. It is a known limit that they are not (see
    // "Text fields in SwiftUI" in docs/architecture.md): "y" reaches no model, and "yz" goes to A's. The next change
    // SwiftUI sets gives B its field back.
    @available(macOS 14, *)
    @Test func aClearByCodeLeavesAnotherViewsFocusedEmptyFieldToThatView() {
        let a = Harness()
        let b = Harness()
        b.fieldText = ""
        b.type("")
        a.value = "w"
        a.other = b.input
        a.set("")
        b.typeUnset("y")
        let first = b.value
        a.endTurn()
        b.typeUnset("yz")
        withKnownIssue("A clear by code can take another view's focused field that is empty too") {
            #expect(first == "y")
            #expect(a.value == "")
            #expect(b.value == "yz")
        }
        let cleared = a.value
        b.fieldText = "yzx"
        b.type("yzx")
        #expect(b.value == "yzx")
        b.typeUnset("yzxw")
        #expect(b.value == "yzxw")
        #expect(a.value == cleared)
        #expect(b.input.watching == 1)
    }

    // raf:f947a2d2a7: the user types "x" in A's field, and A's proposal types "y" after the "x" of the field B took,
    // in another window, which sets and reports before A's field reports. Each view keeps its own field.
    @available(macOS 14, *)
    @Test func anEditOfAnotherWindowsFieldInsideAProposalIsNotThisViews() {
        let a = Harness()
        let b = Harness()
        b.fieldText = "x"
        b.type("x")
        // The first responder the application answers with is A's field throughout.
        b.other = a.input
        a.fieldText = "x"
        a.answer = { text in
            b.fieldText = "xy"
            b.set("xy")
            b.input.reportChange()
            return text
        }
        a.typeWithoutEndingTheTurn("x")
        a.endTurn()
        b.endTurn()
        #expect(a.input.watching == 1)
        #expect(b.input.watching == 1)
        #expect(b.proposals == ["x", "xy"])
        b.typeUnset("xyz")
        #expect(a.value == "x")
        #expect(b.value == "xyz")
    }

    // raf:83f2cdbc89: B took its empty field; code clears A, and in the same turn the user deletes the last character
    // of C's field, in a third window. Then B's field reports a change SwiftUI does not set: it is B's, and so is the
    // next.
    @available(macOS 14, *)
    @Test func aThirdViewsEditLeavesAnotherWindowsFieldToItsView() {
        let a = Harness()
        let b = Harness()
        let c = Harness()
        b.fieldText = ""
        b.type("")
        // The first responder the application answers with is C's field.
        c.value = "c"
        c.fieldText = "c"
        a.other = c.input
        a.value = "w"
        a.set("")
        c.fieldText = ""
        c.typeWithoutEndingTheTurn("")
        b.typeUnset("y")
        a.endTurn()
        c.endTurn()
        b.typeUnset("yz")
        #expect(a.value == "")
        #expect(b.value == "yz")
        #expect(c.value == "")
        #expect(a.input.watching == 0)
        #expect(b.input.watching == 1)
        #expect(c.input.watching == 1)
    }

    // A change reported in a later turn does not take the input.
    @available(macOS 14, *)
    @Test func aChangeReportedAfterTheTurnDoesNotTakeTheInput() {
        let harness = Harness()
        let other = FakeInput(isFocused: true, text: "x")
        harness.other = other
        harness.setFromCode("x")
        other.reportChange()
        other.composing = true
        harness.value = "Server"
        #expect(harness.shown == "Server")
    }

    // A set whose text the focused input does not hold (a set from code) takes no field.
    @available(macOS 14, *)
    @Test func aSetThatTheFocusedInputDoesNotHoldTakesNoField() {
        let harness = Harness()
        harness.other = FakeInput(isFocused: true, text: "typed", composing: true)
        harness.type("from code")
        harness.value = "Server"
        #expect(harness.shown == "Server")
    }

    // Typing faster than the hold with an uppercasing view model: each key is typed into the held text, and made to
    // the model's value, which is upper case up to it; the field ends showing the answer to the last.
    @available(macOS 14, *)
    @Test func keysTypedFasterThanTheHoldEndWithTheLastAnswer() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.keystroke("a")
        harness.advance(milliseconds: 20)
        harness.keystroke("ab")
        harness.advance(milliseconds: 20)
        harness.keystroke("abc")
        #expect(harness.shown == "abc")
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "ABC")
        #expect(harness.proposals == ["a", "Ab", "ABc"])
    }

    // The same with a release between keys, as on a slow machine: each key is typed into the answer shown.
    @available(macOS 14, *)
    @Test func keysTypedAcrossReleasesEndWithTheLastAnswer() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.keystroke("a")
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "A")
        harness.keystroke("Ab")
        harness.advance(milliseconds: 50)
        harness.keystroke("ABc")
        harness.advance(milliseconds: 100)
        #expect(harness.shown == "ABC")
        #expect(harness.proposals == ["a", "Ab", "ABc"])
    }

    // Keys that UIKit puts in the field after a release, while SwiftUI has read the settled value and not yet given
    // it to the field, are not set: the field's report of each is proposed and held as a set would be, and SwiftUI is
    // told to read again, so it gives the field the held text rather than the value it read.
    @available(macOS 14, *)
    @Test func aChangeTheFieldReportsWithoutASetIsProposedAndHeld() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.fieldText = "a"
        harness.keystroke("a")
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "A")
        let revision = harness.settled.revision
        harness.typeUnset("ab")
        harness.typeUnset("abc")
        #expect(harness.proposals == ["a", "ab", "abc"])
        #expect(harness.settled.revision != revision)
        #expect(harness.shown == "abc")
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "ABC")
    }

    // raf:5162507738, raf:d2fe525dc9: SwiftUI sets "ab", and before the main-queue turn ends the field reports "abc",
    // with no set. That this view set in the turn does not make the second report the set's: its text is not what was
    // set, so it is proposed. The set, made during the hold of "a", is made to the model's "A"; the report is proposed
    // as the field's text.
    @available(macOS 14, *)
    @Test func aReportAfterThisViewsSetInTheSameTurnIsProposed() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.fieldText = "a"
        harness.keystroke("a")
        harness.fieldText = "ab"
        harness.typeWithoutEndingTheTurn("ab")
        harness.typeUnset("abc")
        #expect(harness.proposals == ["a", "Ab", "abc"])
        #expect(harness.shown == "abc")
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "ABC")
    }

    // raf:fe95142db4: a field that view A took is reused, still focused, for view B, as a list does with its cells. B's
    // set takes it, and its report in the same turn is B's: A forgets the field before acting on it, so A's model is
    // not edited, and a later report goes to B alone.
    @available(macOS 14, *)
    @Test func aFieldReusedForAnotherViewReportsToThatViewAlone() {
        let a = Harness()
        a.fieldText = "first"
        a.keystroke("first")
        #expect(a.input.watching == 1)
        let b = Harness()
        b.other = a.input
        a.input.text = "second"
        b.keystroke("second")
        #expect(a.value == "first")
        #expect(a.proposals == ["first"])
        #expect(b.proposals == ["second"])
        #expect(a.input.watching == 1)
        a.input.text = "second!"
        a.input.reportChange()
        #expect(a.proposals == ["first"])
        #expect(b.proposals == ["second", "second!"])
    }

    // raf:1fb4077e0d: with a one-character limit, "ab" settles to "a". After the release the field reports "abc", then
    // "ab" and "a", none of them set: the last is the model's value, so what was held is retired and nothing is
    // proposed; the field is given "a", and typing "ab" again is a new edit.
    @available(macOS 14, *)
    @Test func aReportBackToTheModelsValueRetiresWhatWasHeld() {
        let harness = Harness()
        harness.answer = { String($0.prefix(1)) }
        harness.fieldText = "ab"
        harness.keystroke("ab")
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "a")
        harness.typeUnset("abc")
        harness.typeUnset("ab")
        harness.typeUnset("a")
        #expect(harness.proposals == ["ab", "abc", "ab"])
        #expect(harness.settled.held == nil)
        #expect(harness.shown == "a")
        harness.fieldText = "ab"
        harness.keystroke("ab")
        #expect(harness.proposals == ["ab", "abc", "ab", "ab"])
    }

    // A change SwiftUI set is proposed by the set alone: the field's report of it, which follows, is not proposed
    // again, and does not have SwiftUI read the binding again. The set changes the text held, which has SwiftUI read
    // once.
    @available(macOS 14, *)
    @Test func aChangeSwiftUISetIsProposedOnce() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.fieldText = "a"
        harness.keystroke("a")
        let revision = harness.settled.revision
        harness.fieldText = "ab"
        harness.keystroke("ab")
        #expect(harness.proposals == ["a", "Ab"])
        #expect(harness.settled.revision == revision + 1)
    }

    // A report of the model's value is not an edit: were SwiftUI's write of the settled value reported, it would not be
    // proposed.
    @available(macOS 14, *)
    @Test func aReportOfTheModelsValueIsNotProposed() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.fieldText = "a"
        harness.keystroke("a")
        harness.advance(milliseconds: 50)
        let revision = harness.settled.revision
        harness.typeUnset("A")
        #expect(harness.proposals == ["a"])
        #expect(harness.settled.revision == revision)
        #expect(harness.shown == "A")
    }

    // A commit of the text as last marked sets nothing and is reported: that text was proposed when it was set, and is
    // not proposed again.
    @available(macOS 14, *)
    @Test func aCommitThatSetsNothingIsNotProposedAgain() {
        let harness = Harness()
        harness.composing = "aにほん"
        harness.type("aにほん")
        harness.composing = nil
        harness.typeUnset("aにほん")
        #expect(harness.proposals == ["aにほん"])
    }

    // While the field composes, a change it reports that SwiftUI did not set is proposed, as a set while composing is,
    // and the field keeps its own text.
    @available(macOS 14, *)
    @Test func aChangeReportedWhileComposingIsProposedAndTheFieldKeepsItsText() {
        let harness = Harness()
        harness.answer = { String($0.prefix(2)) }
        harness.composing = "aに"
        harness.type("aに")
        harness.composing = "aにほ"
        harness.input.reportChange()
        #expect(harness.proposals == ["aに", "aにほ"])
        #expect(harness.shown == "aにほ")
    }

    // The field is watched once, however often it sets the binding, and no longer once the view is reset or the field
    // loses focus; a change reported after that is not proposed.
    @available(macOS 14, *)
    @Test func theFieldIsWatchedUntilResetOrUntilItLosesFocus() {
        let harness = Harness()
        harness.fieldText = "a"
        harness.keystroke("a")
        harness.fieldText = "ab"
        harness.keystroke("ab")
        #expect(harness.input.watching == 1)
        harness.settled.reset()
        #expect(harness.input.watching == 0)
        harness.typeUnset("abc")
        #expect(harness.proposals == ["a", "ab"])

        harness.fieldText = "abcd"
        harness.keystroke("abcd")
        #expect(harness.input.watching == 1)
        harness.fieldText = nil
        #expect(harness.shown == "abcd")
        #expect(harness.input.watching == 0)
    }

    // The view is given another binding: a change the field reports without a set goes to that binding.
    @available(macOS 14, *)
    @Test func aChangeReportedWithoutASetGoesToTheBindingTheViewShows() {
        let harness = Harness()
        harness.fieldText = "a"
        harness.keystroke("a")
        var other: [String] = []
        harness.settled.binding = (read: { "" }, propose: { other.append($0) })
        harness.typeUnset("ab")
        #expect(other == ["ab"])
        #expect(harness.proposals == ["a"])
    }

    @available(macOS 14, *)
    @Test func resetForgetsTheHoldAndTheLastProposal() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.type("a")
        harness.settled.reset()
        #expect(harness.shown == "A")
        #expect(!harness.settled.checking)
        harness.advance(milliseconds: 50)
        harness.answer = { $0 }
        harness.value = "a"
        harness.type("a")
        #expect(harness.proposals == ["a", "a"])
    }

    @available(macOS 14, *)
    @Test func aTextProposedForAnotherBindingIsProposedToTheNewOne() {
        let harness = Harness()
        harness.type("a")
        // The view now shows another model's value: the same view state, another binding, which SwiftUI reads.
        harness.value = ""
        #expect(harness.shown == "")
        harness.type("a")
        #expect(harness.proposals == ["a", "a"])
    }

    // SwiftUI is told to read the binding again when a hold starts and when the text held changes, so that it records
    // the held text even when the model does not notify; not at an edit settled as typed, which is read again only
    // once the field has drawn it, nor for a set of the text held already.
    @available(macOS 14, *)
    @Test func swiftUIReadsAgainWhenAHoldStartsOrTheHeldTextChangesAndNotAtAnAcceptedEdit() {
        let harness = Harness()
        let start = harness.settled.revision
        harness.type("x")
        #expect(harness.settled.held == nil)
        #expect(harness.settled.revision == start)
        harness.answer = { $0.uppercased() }
        harness.type("xa")
        #expect(harness.settled.revision == start + 1)
        harness.type("xab")
        #expect(harness.settled.revision == start + 2)
        harness.type("xab")
        #expect(harness.settled.revision == start + 2)
    }

    // An edit settled as typed holds nothing, and SwiftUI reads again 50 ms after it, not before: the read updates
    // the field's view, which draws what it was given during the edit, such as a style that reads the model. The two
    // sets of one keystroke ask for one read.
    @available(macOS 14, *)
    @Test func anAcceptedEditHasSwiftUIReadAgainOnceTheHoldTimeHasPassed() {
        let harness = Harness()
        let start = harness.settled.revision
        harness.keystroke("a")
        harness.advance(milliseconds: 49)
        #expect(harness.settled.revision == start)
        harness.advance(milliseconds: 1)
        #expect(harness.settled.revision == start + 1)
        #expect(harness.shown == "a")
        #expect(harness.settled.held == nil)
        #expect(!harness.settled.checking)
        harness.advance(milliseconds: 500)
        #expect(harness.settled.revision == start + 1)
        #expect(harness.proposals == ["a"])
    }

    // "ab" typed 30 ms after "a": the read "a" asked for, due 50 ms after it, is not made, and "ab" has its own.
    @available(macOS 14, *)
    @Test func anAcceptedEditThatFollowsWithinTheWaitTakesTheReadOfTheOneBefore() {
        let harness = Harness()
        let start = harness.settled.revision
        harness.type("a")
        harness.advance(milliseconds: 30)
        harness.type("ab")
        harness.advance(milliseconds: 49)
        #expect(harness.settled.revision == start)
        harness.advance(milliseconds: 1)
        #expect(harness.settled.revision == start + 1)
    }

    // A refused key 30 ms after an accepted one: the accepted key's read is not made, as the refusal's hold reads at
    // its start and at its release, 50 ms after the refused key.
    @available(macOS 14, *)
    @Test func aRefusedEditThatFollowsWithinTheWaitLeavesTheReadToItsRelease() {
        let harness = Harness()
        harness.answer = { $0.contains(where: \.isNumber) ? harness.value : $0 }
        let start = harness.settled.revision
        harness.type("a")
        harness.advance(milliseconds: 30)
        harness.type("a1")
        #expect(harness.settled.revision == start + 1)
        harness.advance(milliseconds: 49)
        #expect(harness.settled.revision == start + 1)
        #expect(harness.shown == "a1")
        harness.advance(milliseconds: 1)
        #expect(harness.settled.revision == start + 2)
        #expect(harness.shown == "a")
    }

    // An accepted key 30 ms after a refused one: the hold's release still comes 50 ms after the refused key, and the
    // accepted key's read 50 ms after it.
    @available(macOS 14, *)
    @Test func anAcceptedEditInsideAHoldIsReadAgainAfterTheRelease() {
        let harness = Harness()
        harness.answer = { $0.contains(where: \.isNumber) ? harness.value : $0 }
        harness.type("1")
        let held = harness.settled.revision
        harness.advance(milliseconds: 30)
        harness.type("a")
        #expect(harness.settled.held == nil)
        harness.advance(milliseconds: 20)
        #expect(harness.settled.revision == held + 1)
        harness.advance(milliseconds: 29)
        #expect(harness.settled.revision == held + 1)
        harness.advance(milliseconds: 1)
        #expect(harness.settled.revision == held + 2)
        #expect(harness.shown == "a")
    }

    // The read of an accepted edit while the field composes gives the field its own text and starts no hold.
    @available(macOS 14, *)
    @Test func theReadOfAnAcceptedEditWhileTheFieldComposesGivesItsOwnTextAndHoldsNothing() {
        let harness = Harness()
        harness.composing = "ka"
        let start = harness.settled.revision
        harness.type("ka")
        harness.advance(milliseconds: 50)
        #expect(harness.settled.revision == start + 1)
        #expect(harness.shown == "ka")
        #expect(harness.settled.held == nil)
        #expect(!harness.settled.checking)
    }

    // The view leaves 30 ms after an accepted edit: its read is not made.
    @available(macOS 14, *)
    @Test func resetForgetsTheReadOfAnAcceptedEdit() {
        let harness = Harness()
        harness.type("a")
        harness.advance(milliseconds: 30)
        harness.settled.reset()
        let revision = harness.settled.revision
        harness.advance(milliseconds: 500)
        #expect(harness.settled.revision == revision)
    }

    // A backspace during the hold of "ab", which the model holds as "AB": the change ends inside the part that
    // differs, so it has no place in "AB", and the field's text "a" is proposed.
    @available(macOS 14, *)
    @Test func aChangeEndingInsideThePartThatDiffersProposesTheFieldsText() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.keystroke("a")
        harness.keystroke("ab")
        harness.keystroke("a")
        #expect(harness.proposals == ["a", "Ab", "a"])
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "A")
    }

    // A key typed between the "a" and the "b" of a held "ab" that the model holds as "AB": both ends of the change are
    // strictly inside the part that differs, and "axb" is proposed.
    @available(macOS 14, *)
    @Test func anInsertionStrictlyInsideThePartThatDiffersProposesTheFieldsText() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.type("ab")
        harness.type("axb")
        #expect(harness.proposals == ["ab", "axb"])
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "AXB")
    }

    // The field reports "ab1c" during the hold of the refused "ab1", with no set: the report is proposed as the field's
    // text, as the model's value read inside SwiftUI's update can be old, and is refused.
    @available(macOS 14, *)
    @Test func aReportDuringAHoldIsProposedAsTheFieldsText() {
        let harness = Harness()
        harness.answer = { $0.contains(where: \.isNumber) ? harness.value : $0 }
        harness.fieldText = "ab"
        harness.keystroke("ab")
        harness.fieldText = "ab1"
        harness.keystroke("ab1")
        harness.typeUnset("ab1c")
        #expect(harness.proposals == ["ab", "ab1", "ab1c"])
        #expect(harness.value == "ab")
    }

    // The model changes by itself to "zab" during the hold of the refused "ab1", and "c" is typed: the key is made to
    // the model's value as it is at the set.
    @available(macOS 14, *)
    @Test func aKeyAfterTheModelChangedByItselfDuringAHoldIsMadeToTheNewValue() {
        let harness = Harness()
        harness.answer = { $0.contains(where: \.isNumber) ? harness.value : $0 }
        harness.type("ab")
        harness.type("ab1")
        harness.value = "zab"
        harness.type("ab1c")
        #expect(harness.proposals == ["ab", "ab1", "zabc"])
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "zabc")
    }

    // "xy" pasted over the "bc" of a held "abcd1", whose "1" was refused: the replaced range lies before the part that
    // differs, so the paste is made to "abcd".
    @available(macOS 14, *)
    @Test func aPasteOverASelectionDuringAHoldIsMadeToTheModelsValue() {
        let harness = Harness()
        harness.answer = { $0.contains(where: \.isNumber) ? harness.value : $0 }
        harness.type("abcd")
        harness.type("abcd1")
        harness.type("axyd1")
        #expect(harness.proposals == ["abcd", "abcd1", "axyd"])
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "axyd")
    }

    // The "b" of a held "ab1", whose "1" was refused, is deleted: the deletion ends where the part that differs
    // starts, so it is made to "ab".
    @available(macOS 14, *)
    @Test func aDeletionEndingWhereThePartThatDiffersStartsIsMadeToTheModelsValue() {
        let harness = Harness()
        harness.answer = { $0.contains(where: \.isNumber) ? harness.value : $0 }
        harness.type("ab")
        harness.type("ab1")
        harness.type("a1")
        #expect(harness.proposals == ["ab", "ab1", "a"])
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "a")
    }

    // A backspace of the refused "1" during its hold gives the model's value, "ab", which is proposed all the same,
    // and the field shows it with nothing held.
    @available(macOS 14, *)
    @Test func aBackspaceOfARefusedKeyDuringItsHoldProposesTheModelsValue() {
        let harness = Harness()
        harness.answer = { $0.contains(where: \.isNumber) ? harness.value : $0 }
        harness.type("ab")
        harness.type("ab1")
        harness.type("ab")
        #expect(harness.proposals == ["ab", "ab1", "ab"])
        #expect(harness.settled.held == nil)
        #expect(harness.shown == "ab")
    }

    // A change the field reported without a set has SwiftUI read the binding again once: when it starts a hold, and
    // when the model settles it as typed, so SwiftUI gives the field the model's value in place of the one it read.
    @available(macOS 14, *)
    @Test func aReportHasSwiftUIReadOnceWhetherItStartsAHoldOrNot() {
        let harness = Harness()
        harness.answer = { $0.count < 3 ? $0.uppercased() : $0 }
        harness.fieldText = "a"
        harness.keystroke("a")
        harness.advance(milliseconds: 100)
        let revision = harness.settled.revision
        harness.typeUnset("ab")
        #expect(harness.settled.held == "ab")
        #expect(harness.settled.revision == revision + 1)
        harness.typeUnset("abc")
        #expect(harness.settled.held == nil)
        #expect(harness.settled.revision == revision + 2)
    }

    // MARK: The selection across the write of a settled value

    // "b" typed between the "A" and the "C" of "AC" settles as "ABC". SwiftUI's write of it after the hold puts the
    // caret at the end; the view sets it after the "B", where it was in "AbC".
    @available(macOS 14, *)
    @Test func theWriteOfAnUpperCasedValueKeepsTheCaretAfterTheKeyTyped() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.value = "AC"
        harness.key("AbC", selection: 2..<2)
        harness.advance(milliseconds: 50)
        harness.writeShown()
        #expect(harness.input.text == "ABC")
        #expect(harness.input.selection == 2..<2)
    }

    // "1" typed between the "a" and the "b" of "ab" is refused: the caret goes back to where the key was typed.
    @available(macOS 14, *)
    @Test func theWriteOfARefusalPutsTheCaretWhereTheKeyWasTyped() {
        let harness = Harness()
        harness.answer = { $0.contains(where: \.isNumber) ? harness.value : $0 }
        harness.value = "ab"
        harness.key("a1b", selection: 2..<2)
        harness.advance(milliseconds: 50)
        harness.writeShown()
        #expect(harness.input.text == "ab")
        #expect(harness.input.selection == 1..<1)
    }

    // "x" typed after the "b" of "abcde" under a cut to five: the cut takes the "e" at the end, and the caret, in the
    // part before it, stays after the "x".
    @available(macOS 14, *)
    @Test func theWriteOfACutAtTheEndLeavesACaretBeforeItWhereItWas() {
        let harness = Harness()
        harness.answer = { String($0.prefix(5)) }
        harness.value = "abcde"
        harness.key("abxcde", selection: 3..<3)
        harness.advance(milliseconds: 50)
        harness.writeShown()
        #expect(harness.input.text == "abxcd")
        #expect(harness.input.selection == 3..<3)
    }

    // A selection from the "1" to the end of "a1bc", the "1" refused: its start is in the common prefix and stays; its
    // end is in the common suffix and keeps its distance from the end.
    @available(macOS 14, *)
    @Test func theWriteMapsEachEndOfASelection() {
        let harness = Harness()
        harness.answer = { $0.contains(where: \.isNumber) ? harness.value : $0 }
        harness.value = "abc"
        harness.key("a1bc", selection: 2..<2)
        harness.advance(milliseconds: 50)
        harness.input.selection = 1..<4
        harness.writeShown()
        #expect(harness.input.text == "abc")
        #expect(harness.input.selection == 1..<3)
    }

    // "ab" pasted between the "X" and the "Y" of "XY" settles as "XABY"; a caret between the "a" and the "b", strictly
    // inside the part that changed, goes to the end of what replaced it.
    @available(macOS 14, *)
    @Test func theWritePutsACaretInsideThePartThatChangedAtTheEndOfWhatReplacedIt() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.value = "XY"
        harness.key("XabY", selection: 2..<2)
        harness.advance(milliseconds: 50)
        harness.writeShown()
        #expect(harness.input.text == "XABY")
        #expect(harness.input.selection == 3..<3)
    }

    // "1" typed after an emoji with a skin tone, two characters and four UTF-16 units, then the caret moved to just
    // after the emoji: UIKit's offsets are UTF-16, and the caret stays at offset 4, after the emoji.
    @available(macOS 14, *)
    @Test func theWriteKeepsACaretAfterAGraphemeOfSeveralScalarsInUTF16Offsets() {
        let harness = Harness()
        harness.answer = { $0.contains(where: \.isNumber) ? harness.value : $0 }
        harness.value = "👍🏽x"
        harness.key("👍🏽x1", selection: 6..<6)
        harness.advance(milliseconds: 50)
        harness.input.selection = 4..<4
        harness.writeShown()
        #expect(harness.input.text == "👍🏽x")
        #expect(harness.input.selection == 4..<4)
    }

    // `UITextView`'s `text` setter calls its `attributedText` setter: the selection is recorded at the outer start
    // and set once, after the outer setter, so that nothing the outer setter does after the inner one undoes it.
    @available(macOS 14, *)
    @Test func aNestedWriteSetsTheSelectionOnceAfterTheOuterSetter() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.value = "AC"
        harness.key("AbC", selection: 2..<2)
        harness.advance(milliseconds: 50)
        harness.writeShown(nested: true)
        #expect(harness.input.selection == 2..<2)
        #expect(harness.input.selects == 1)
    }

    /// A field that held "AbC", caret after the "b", settles on "ABC", and the window of the release is open.
    @available(macOS 14, *)
    private func releasedUpperCase() -> Harness {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.value = "AC"
        harness.key("AbC", selection: 2..<2)
        harness.advance(milliseconds: 50)
        return harness
    }

    // The field starts composing after SwiftUI read the value released and before it writes it: the selection is not
    // touched.
    @available(macOS 14, *)
    @Test func aWriteWhileTheFieldComposesSetsNoSelection() {
        let harness = releasedUpperCase()
        harness.input.composing = true
        harness.input.write("ABC")
        #expect(harness.input.selects == 0)
        #expect(harness.input.selection == 3..<3)
    }

    // The field loses focus after SwiftUI read the value released and before it writes it.
    @available(macOS 14, *)
    @Test func aWriteAfterTheFieldLostFocusSetsNoSelection() {
        let harness = releasedUpperCase()
        harness.input.isFocused = false
        harness.input.write("ABC")
        #expect(harness.input.selects == 0)
    }

    // A write of the text the field shows already changes nothing, and sets nothing.
    @available(macOS 14, *)
    @Test func aWriteThatChangesNothingSetsNoSelection() {
        let harness = releasedUpperCase()
        harness.input.write("AbC")
        #expect(harness.input.selects == 0)
    }

    // Before any release, during the hold, nothing is watched: a write of a value then replaces the text with the
    // caret at the end, as without the view.
    @available(macOS 14, *)
    @Test func aWriteBeforeAnyReleaseSetsNoSelection() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.value = "AC"
        harness.key("AbC", selection: 2..<2)
        #expect(harness.input.watchingWrites == 0)
        harness.input.write("ABC")
        #expect(harness.input.selects == 0)
        #expect(harness.input.selection == 3..<3)
    }

    // The check 50 ms after the release ends the window: a later change from the view model replaces the text with
    // the caret at the end.
    @available(macOS 14, *)
    @Test func aWriteAfterTheCheckThatFollowsTheReleaseSetsNoSelection() {
        let harness = releasedUpperCase()
        harness.writeShown()
        #expect(harness.input.selects == 1)
        harness.advance(milliseconds: 50)
        #expect(!harness.settled.checking)
        harness.value = "SERVER"
        harness.writeShown()
        #expect(harness.input.selects == 1)
        #expect(harness.input.selection == 6..<6)
    }

    // An edit after the release, before SwiftUI's write, ends the window.
    @available(macOS 14, *)
    @Test func aWriteAfterAnEditThatFollowedTheReleaseSetsNoSelection() {
        let harness = releasedUpperCase()
        harness.answer = { $0 }
        harness.key("AbCd", selection: 4..<4)
        harness.input.write("X")
        #expect(harness.input.selects == 0)
    }

    // So does a set by code, which no report follows.
    @available(macOS 14, *)
    @Test func aWriteAfterASetFromCodeThatFollowedTheReleaseSetsNoSelection() {
        let harness = releasedUpperCase()
        harness.setFromCode("")
        #expect(harness.input.watchingWrites == 0)
        harness.input.write("")
        #expect(harness.input.selects == 0)
    }

    // So does a change the field reports with no set.
    @available(macOS 14, *)
    @Test func aWriteAfterAReportThatFollowedTheReleaseSetsNoSelection() {
        let harness = releasedUpperCase()
        harness.typeUnset("AbCd")
        #expect(harness.input.watchingWrites == 0)
        harness.input.write("ABCD")
        #expect(harness.input.selects == 0)
    }

    @available(macOS 14, *)
    @Test func aWriteAfterResetSetsNoSelection() {
        let harness = releasedUpperCase()
        harness.settled.reset()
        harness.writeShown()
        #expect(harness.input.selects == 0)
    }

    // A set from code takes no field: there is nothing to watch, and a write into the focused input sets nothing.
    @available(macOS 14, *)
    @Test func aReleaseWithNoFieldWatchesNothing() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        let other = FakeInput(isFocused: true, text: "ab")
        harness.other = other
        harness.setFromCode("ab")
        harness.advance(milliseconds: 50)
        #expect(other.watchingWrites == 0)
        other.write("AB")
        #expect(other.selects == 0)
    }

    // The field is watched for writes from the release to the check after it, and no longer once it loses focus; a
    // release the check makes again, as the field did not take the value, watches it again.
    @available(macOS 14, *)
    @Test func theWritesAreWatchedFromEachReleaseToTheCheckAfterIt() {
        let harness = Harness()
        harness.answer = { String($0.prefix(5)) }
        harness.composing = "abcd日本"
        harness.type("abcd日本")
        #expect(harness.input.watchingWrites == 0)
        harness.advance(milliseconds: 200)
        harness.composing = nil
        harness.fieldText = "abcd日本"
        #expect(harness.input.watchingWrites == 0)
        harness.advance(milliseconds: 50)
        #expect(harness.input.watchingWrites == 1)
        harness.advance(milliseconds: 50)
        #expect(harness.input.watchingWrites == 0)
        harness.advance(milliseconds: 50)
        #expect(harness.input.watchingWrites == 1)
        harness.fieldText = nil
        _ = harness.shown
        #expect(harness.input.watchingWrites == 0)
    }

    // A refused backspace of the "c" of "abc": the caret, at 2 in "ab", goes back after the "c", where it was before
    // the key, as the text the model added is put before it.
    @available(macOS 14, *)
    @Test func theWriteOfARefusedBackspacePutsTheCaretBackAfterTheCharacter() {
        let harness = Harness()
        harness.answer = { $0.count < 3 ? harness.value : $0 }
        harness.value = "abc"
        harness.key("ab", selection: 2..<2)
        harness.advance(milliseconds: 50)
        harness.writeShown()
        #expect(harness.input.text == "abc")
        #expect(harness.input.selection == 3..<3)
    }

    // raf:3ad1ad571e: a refused backspace after the first "o" of "book" leaves "b|ok". The "o" the model keeps could
    // have been added before or after the caret, and as the edit was refused it was there before, so the caret goes
    // back after it, between the two "o"s, where it was before the key, and an "x" typed next gives "boxok". SwiftUI
    // sets "bok" twice here, as for a keystroke, and once in the test after.
    @available(macOS 14, *)
    @Test func theWriteOfARefusedBackspaceInARunPutsTheCaretBackWhereItWas() throws {
        let harness = Harness()
        harness.answer = { $0.count < harness.value.count ? harness.value : $0 }
        harness.value = "book"
        harness.key("bok", selection: 1..<1)
        harness.advance(milliseconds: 50)
        harness.writeShown()
        #expect(harness.input.text == "book")
        try expectAKeyAtTheCaret("x", gives: "boxok", in: harness)
    }

    @available(macOS 14, *)
    @Test func theWriteOfARefusedBackspaceInARunSetOnceByTheFieldPutsTheCaretBackWhereItWas() throws {
        let harness = Harness()
        harness.answer = { $0.count < harness.value.count ? harness.value : $0 }
        harness.value = "book"
        harness.fieldText = "bok"
        harness.input.selection = 1..<1
        harness.type("bok")
        harness.advance(milliseconds: 50)
        harness.writeShown()
        #expect(harness.input.text == "book")
        try expectAKeyAtTheCaret("x", gives: "boxok", in: harness)
    }

    // A model that keeps two decimals: "." typed between the "5" and the "0" of "50" gives "5.|0", settled as "5.00".
    // The texts allow the caret after either zero the model added, but the edit was not refused, so the caret stays
    // right after the ".", and a "2" typed next gives "5.200" as typed, not "5.020".
    @available(macOS 14, *)
    @Test func theWriteOfDecimalsTheModelAddedLeavesTheCaretAfterTheKeyTyped() throws {
        let harness = Harness()
        harness.answer = { text in
            guard let dot = text.firstIndex(of: ".") else { return text }
            let decimals = text.distance(from: dot, to: text.endIndex) - 1
            return decimals < 2 ? text + String(repeating: "0", count: 2 - decimals) : text
        }
        harness.value = "50"
        harness.key("5.0", selection: 2..<2)
        harness.advance(milliseconds: 50)
        harness.writeShown()
        #expect(harness.input.text == "5.00")
        try expectAKeyAtTheCaret("2", gives: "5.200", in: harness)
    }

    /// Types `key` at the field's caret, which must be a caret, and expects the model to hold `value`.
    @available(macOS 14, *)
    private func expectAKeyAtTheCaret(_ key: Character, gives value: String, in harness: Harness) throws {
        let caret = try #require(harness.input.selection)
        #expect(caret.isEmpty)
        var text = harness.input.text
        text.insert(key, at: text.index(text.startIndex, offsetBy: caret.lowerBound))
        harness.key(text, selection: (caret.lowerBound + 1)..<(caret.lowerBound + 1))
        #expect(harness.value == value)
    }

    // A model that keeps a "$" in front: the field cleared settles as "$", and the caret goes after it.
    @available(macOS 14, *)
    @Test func theWriteOfAPrefixTheModelAddedToAnEmptyFieldPutsTheCaretAfterIt() {
        let harness = Harness()
        harness.answer = { "$" + $0.filter { $0 != "$" } }
        harness.value = "$"
        harness.key("", selection: 0..<0)
        harness.advance(milliseconds: 50)
        harness.writeShown()
        #expect(harness.input.text == "$")
        #expect(harness.input.selection == 1..<1)
    }

    // A model that adds a "/" after two digits: "12" settles as "12/", and the caret goes after the "/".
    @available(macOS 14, *)
    @Test func theWriteOfASeparatorTheModelAddedAtTheCaretPutsTheCaretAfterIt() {
        let harness = Harness()
        harness.answer = { $0.count == 2 ? $0 + "/" : $0 }
        harness.value = "1"
        harness.key("12", selection: 2..<2)
        harness.advance(milliseconds: 50)
        harness.writeShown()
        #expect(harness.input.text == "12/")
        #expect(harness.input.selection == 3..<3)
    }

    // A backspace of the "c" of "abc" is refused, and the user selects all of "ab" before the release: the write of
    // "abc" keeps the selection on "ab", and does not grow it over the "c", which the next key would then replace.
    @available(macOS 14, *)
    @Test func theWriteOfTextAddedAtTheEndOfASelectionLeavesItOutOfTheSelection() {
        let harness = Harness()
        harness.answer = { $0.count < 3 ? harness.value : $0 }
        harness.value = "abc"
        harness.key("ab", selection: 2..<2)
        harness.advance(milliseconds: 50)
        harness.input.selection = 0..<2
        harness.writeShown()
        #expect(harness.input.text == "abc")
        #expect(harness.input.selection == 0..<2)
    }

    // MARK: Which write keeps the selection

    // raf:03fdd5aa8f: "1" typed into the middle of "ab" is refused, and a backspace 20 ms later gives "ab", accepted,
    // which retires the hold; its release still opens the window at 50 ms. A change of the model's own to "abcd" at 60
    // ms is not the value the last edit settled on, so its write leaves the caret at the end.
    @available(macOS 14, *)
    @Test func aModelChangeInTheWindowOfAHoldRetiredByAnAcceptedEditPutsTheCaretAtTheEnd() {
        let harness = Harness()
        harness.answer = { $0.contains(where: \.isNumber) ? harness.value : $0 }
        harness.value = "ab"
        harness.key("a1b", selection: 2..<2)
        harness.advance(milliseconds: 20)
        harness.key("ab", selection: 1..<1)
        #expect(harness.settled.held == nil)
        harness.advance(milliseconds: 30)
        #expect(harness.input.watchingWrites == 1)
        harness.advance(milliseconds: 10)
        harness.value = "abcd"
        harness.writeShown()
        #expect(harness.input.text == "abcd")
        #expect(harness.input.selects == 0)
        #expect(harness.input.selection == 4..<4)
    }

    // raf:5aa2bdbd98: "1" typed into the middle of "ab" is refused, the model changes by itself to "zab", and SwiftUI
    // then sets "a1b" again. The repeated set proposes nothing, so "zab" is not the value the last edit settled on,
    // and its write puts the caret at the end, not at 2, before the common "b".
    @available(macOS 14, *)
    @Test func aRepeatedSetAfterTheModelChangedByItselfDoesNotKeepTheCaretInItsWrite() {
        let harness = Harness()
        harness.answer = { $0.contains(where: \.isNumber) ? harness.value : $0 }
        harness.value = "ab"
        harness.key("a1b", selection: 2..<2)
        harness.value = "zab"
        harness.type("a1b")
        #expect(harness.proposals == ["a1b"])
        harness.advance(milliseconds: 50)
        harness.writeShown()
        #expect(harness.input.text == "zab")
        #expect(harness.input.selects == 0)
        #expect(harness.input.selection == 3..<3)
    }

    // raf:54191da775: "Abc", caret 1, is released as "ABC", and inside the window the view is reused for another
    // binding, whose value "Axyz" SwiftUI writes: it is not the value the last edit settled on, so the caret goes to
    // the end, and not to 1, after the common "A".
    @available(macOS 14, *)
    @Test func anotherBindingsValueWrittenInTheWindowPutsTheCaretAtTheEnd() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.key("Abc", selection: 1..<1)
        harness.advance(milliseconds: 50)
        #expect(harness.input.watchingWrites == 1)
        harness.input.write(harness.settled.read("Axyz"))
        #expect(harness.input.text == "Axyz")
        #expect(harness.input.selects == 0)
        #expect(harness.input.selection == 4..<4)
    }

    // The same rebinding during the hold: the field is given the held text until the release, and the release then
    // writes the other binding's value, with the caret at the end.
    @available(macOS 14, *)
    @Test func anotherBindingsValueReadDuringTheHoldIsWrittenWithTheCaretAtTheEnd() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.key("Abc", selection: 1..<1)
        harness.advance(milliseconds: 20)
        #expect(harness.settled.read("Axyz") == "Abc")
        harness.advance(milliseconds: 30)
        harness.input.write(harness.settled.read("Axyz"))
        #expect(harness.input.text == "Axyz")
        #expect(harness.input.selects == 0)
        #expect(harness.input.selection == 4..<4)
    }

    // The view model changes the value by itself during the hold of "AbC": the release writes that value, which is
    // not the one the edit settled on, with the caret at the end.
    @available(macOS 14, *)
    @Test func aModelChangeDuringTheHoldIsWrittenWithTheCaretAtTheEnd() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.value = "AC"
        harness.key("AbC", selection: 2..<2)
        harness.advance(milliseconds: 20)
        harness.value = "SERVER"
        harness.advance(milliseconds: 30)
        harness.writeShown()
        #expect(harness.input.text == "SERVER")
        #expect(harness.input.selects == 0)
        #expect(harness.input.selection == 6..<6)
    }

    // The field did not take the first release, so the check holds its own text and releases again: the write of the
    // value the edit settled on, at the second release, keeps the caret.
    @available(macOS 14, *)
    @Test func aReleaseTheCheckMakesAgainKeepsTheCaret() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.value = "AC"
        harness.key("AbC", selection: 2..<2)
        harness.advance(milliseconds: 50)
        harness.advance(milliseconds: 50)
        #expect(harness.settled.held == "AbC")
        harness.advance(milliseconds: 50)
        #expect(harness.input.watchingWrites == 1)
        harness.writeShown()
        #expect(harness.input.text == "ABC")
        #expect(harness.input.selection == 2..<2)
    }

    // A composition of "abcd" proposes it, held over the model's cut to "abc"; the commit sets the text last marked,
    // with the caret after the "a". The release after the commit writes the value the edit settled on, and keeps the
    // caret.
    @available(macOS 14, *)
    @Test func theWriteAfterACommitOfMarkedTextKeepsTheCaret() {
        let harness = Harness()
        harness.answer = { String($0.prefix(3)) }
        harness.composing = "abcd"
        harness.type("abcd")
        harness.advance(milliseconds: 100)
        #expect(harness.input.watchingWrites == 0)
        harness.composing = nil
        harness.fieldText = "abcd"
        harness.input.selection = 1..<1
        harness.type("abcd")
        #expect(harness.proposals == ["abcd"])
        harness.advance(milliseconds: 50)
        harness.writeShown()
        #expect(harness.input.text == "abc")
        #expect(harness.input.selection == 1..<1)
    }

    // MARK: A key during a hold over a model that only added text

    /// A model that keeps "abc" over a backspace: it takes the empty text or three characters or more.
    @available(macOS 14, *)
    private func refusedBackspace() -> Harness {
        let harness = Harness()
        harness.answer = { $0.isEmpty || $0.count >= 3 ? $0 : harness.value }
        harness.type("abc")
        harness.type("ab")
        #expect(harness.value == "abc")
        #expect(harness.settled.held == "ab")
        return harness
    }

    // raf:15bf2e5e8b: a backspace of "abc" is refused, and "c" is typed during the hold of "ab": the field's text is
    // the model's value, which is proposed as it is, not with a second "c", and the hold ends.
    @available(macOS 14, *)
    @Test func aKeyThatBringsARefusedBackspaceBackProposesTheModelsValue() {
        let harness = refusedBackspace()
        harness.type("abc")
        #expect(harness.proposals == ["abc", "ab", "abc"])
        #expect(harness.value == "abc")
        #expect(harness.settled.held == nil)
        #expect(harness.shown == "abc")
        harness.advance(milliseconds: 100)
        #expect(!harness.settled.checking)
        #expect(harness.shown == "abc")
    }

    // raf:4c90f59332: a clear button sets "" during the hold of the refused backspace: "" is proposed, not the "c" the
    // model added after "ab", and the hold ends.
    @available(macOS 14, *)
    @Test func aClearDuringTheHoldOfARefusedBackspaceProposesTheEmptyText() {
        let harness = refusedBackspace()
        harness.setFromCode("")
        #expect(harness.proposals == ["abc", "ab", ""])
        #expect(harness.value == "")
        #expect(harness.settled.held == nil)
        #expect(harness.shown == "")
    }

    // A second backspace during the hold of the refused one: "a" is proposed, not "ac", and refused too; the hold ends
    // on "abc".
    @available(macOS 14, *)
    @Test func aSecondBackspaceDuringTheHoldOfARefusedOneProposesTheFieldsText() {
        let harness = refusedBackspace()
        harness.type("a")
        #expect(harness.proposals == ["abc", "ab", "a"])
        #expect(harness.value == "abc")
        harness.advance(milliseconds: 100)
        #expect(!harness.settled.checking)
        #expect(harness.shown == "abc")
    }

    // A backspace after the first "o" of "book" is refused, and "x" is typed after the "b" during the hold of "bok":
    // the "o" the model keeps could have been added on either side of the key, so the field's text "bxok" is proposed,
    // not "bxook".
    @available(macOS 14, *)
    @Test func aKeyDuringTheHoldOfARefusedBackspaceInARunProposesTheFieldsText() {
        let harness = Harness()
        harness.answer = { $0.count < harness.value.count ? harness.value : $0 }
        harness.type("book")
        harness.type("bok")
        #expect(harness.settled.held == "bok")
        harness.type("bxok")
        #expect(harness.proposals == ["book", "bok", "bxok"])
        #expect(harness.value == "bxok")
    }

    // raf:de38818a65: a model that formats with a leading "$" keeps it after the field is cleared, and "5" is typed
    // during the hold of "": it is proposed as "5", not "5$", and the field ends showing "$5".
    @available(macOS 14, *)
    @Test func aKeyIntoAnEmptyHeldTextThatTheModelPrefixedIsProposedAsTyped() {
        let harness = Harness()
        harness.answer = { "$" + $0.filter { $0 != "$" } }
        harness.type("$5")
        harness.type("$")
        harness.type("")
        #expect(harness.value == "$")
        #expect(harness.settled.held == "")
        harness.type("5")
        #expect(harness.proposals == ["$5", "$", "", "5"])
        #expect(harness.value == "$5")
        harness.advance(milliseconds: 100)
        #expect(!harness.settled.checking)
        #expect(harness.shown == "$5")
    }

    // A key away from the place where the model only added text is still made to the model's value: "5" typed at the
    // end of "1234", held over "1,234", proposes "1,2345".
    @available(macOS 14, *)
    @Test func aKeyAwayFromTextTheModelAddedIsMadeToTheModelsValue() {
        let harness = Harness()
        harness.answer = { text in
            let digits = text.filter(\.isNumber)
            return digits.count == 4 ? String(digits.prefix(1)) + "," + String(digits.dropFirst()) : digits
        }
        harness.type("123")
        harness.type("1234")
        #expect(harness.value == "1,234")
        harness.type("12345")
        #expect(harness.proposals == ["123", "1234", "1,2345"])
        #expect(harness.value == "12345")
        harness.advance(milliseconds: 100)
        #expect(harness.shown == "12345")
    }

    // raf:6eeb98663a: the field did not take the value released, so the check holds the field's text "ab" again, and
    // SwiftUI then sets "ab", the record of its proposal gone: the user changed nothing of the held text, so "ab" is
    // proposed, not the model's "AB", and the model takes it this time.
    @available(macOS 14, *)
    @Test func aSetOfTheHeldTextProposesItAndNotTheModelsValue() {
        let harness = Harness()
        harness.answer = { harness.proposals.count == 1 ? $0.uppercased() : $0 }
        harness.fieldText = "ab"
        harness.type("ab")
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "AB")
        harness.advance(milliseconds: 50)
        #expect(harness.settled.held == "ab")
        harness.type("ab")
        #expect(harness.proposals == ["ab", "ab"])
        #expect(harness.value == "ab")
        #expect(harness.settled.held == nil)
    }
}
