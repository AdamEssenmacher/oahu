@testable import OahuSwiftUI
import Testing

#if os(macOS)
import AppKit
#endif

/// The rule `ReportedInput` follows, with fake inputs, and on macOS `AppKitInput` with AppKit's own fields and views.
@MainActor
struct ReportedInputTests {
    final class Input: SettledField {
        var isFocused = true
        var text: String
        init(_ text: String) { self.text = text }
        var identity: ObjectIdentifier? { ObjectIdentifier(self) }
        var composing: Bool { false }
        var selection: Range<Int>? { nil }
        func select(_ range: Range<Int>) {}
        func watchWrites(before: @escaping @MainActor () -> Void, after: @escaping @MainActor () -> Void)
            -> @MainActor () -> Void
        { {} }
    }

    private final class View {}

    @MainActor
    private final class Turn {
        var bodies: [@MainActor () -> Void] = []
        /// Runs what was put off `count` times, the earliest first.
        func end(_ count: Int = 1) {
            for _ in 0..<count { bodies.removeFirst()() }
        }
    }

    @Test func aReportLastsUntilTheNextTurn() {
        let turn = Turn()
        let tracker = ReportedInput { turn.bodies.append($0) }
        let view = View()
        #expect(tracker.claim("a", by: view) == nil)
        let input = Input("a")
        tracker.reported(input)
        #expect(tracker.claim("a", by: view) === input)
        #expect(tracker.claim("a", by: view) === input)
        turn.end()
        #expect(tracker.claim("a", by: view) == nil)
    }

    @Test func theEndOfAnEarlierReportsTurnLeavesTheLaterOne() {
        let turn = Turn()
        let tracker = ReportedInput { turn.bodies.append($0) }
        let first = Input("a"), second = Input("b")
        tracker.reported(first)
        tracker.reported(second)
        turn.end()
        #expect(tracker.claim("b", by: View()) === second)
    }

    @Test func aReportIsClaimedByOneViewWithTheTextOfAFocusedInput() {
        let turn = Turn()
        let tracker = ReportedInput { turn.bodies.append($0) }
        let input = Input("a"), first = View(), second = View()
        tracker.reported(input)
        #expect(tracker.claim("b", by: second) == nil)
        input.isFocused = false
        #expect(tracker.claim("a", by: second) == nil)
        input.isFocused = true
        #expect(tracker.claim("a", by: first) === input)
        #expect(tracker.claim("a", by: second) == nil)
        tracker.reported(input)
        #expect(tracker.claim("a", by: second) === input)
    }

    #if os(macOS)
    /// A window, not shown, with two text fields and a text view.
    private func window() -> (NSWindow, NSTextField, NSTextField, NSTextView) {
        _ = NSApplication.shared
        let window = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 300, height: 200), styleMask: [.titled], backing: .buffered,
            defer: true)
        window.isReleasedWhenClosed = false
        let first = NSTextField(string: "one"), second = NSTextField(string: "two")
        let view = NSTextView(frame: NSRect(x: 0, y: 0, width: 300, height: 50))
        for (index, field) in [first, second].enumerated() {
            field.frame = NSRect(x: 0, y: 60 + 40 * index, width: 200, height: 24)
            window.contentView?.addSubview(field)
        }
        window.contentView?.addSubview(view)
        return (window, first, second, view)
    }

    @Test func twoFieldsOfOneEditorAreTwoInputs() throws {
        let (window, first, second, _) = window()
        #expect(window.makeFirstResponder(first))
        let editor = try #require(window.firstResponder as? NSTextView)
        let one = try #require(AppKitInput(editor))
        #expect(one.identity == ObjectIdentifier(first))
        #expect(one.isFocused)
        #expect(window.makeFirstResponder(second))
        #expect(window.firstResponder === editor)
        #expect(!one.isFocused)
        let two = try #require(AppKitInput(editor))
        #expect(two.identity == ObjectIdentifier(second))
        #expect(two.isFocused)
        #expect(window.makeFirstResponder(nil))
        #expect(!two.isFocused)
        #expect(AppKitInput(editor) == nil)
    }

    @Test func aTextViewIsAnInputOfItsOwn() throws {
        let (window, _, _, view) = window()
        let input = try #require(AppKitInput(view))
        #expect(input.identity == ObjectIdentifier(view))
        #expect(!input.isFocused)
        #expect(window.makeFirstResponder(view))
        #expect(input.isFocused)
    }

    @Test func theTextWithoutTheMarkedOneIsWhatSwiftUISets() throws {
        let (window, _, _, view) = window()
        #expect(window.makeFirstResponder(view))
        let input = try #require(AppKitInput(view))
        view.string = "ab"
        view.setSelectedRange(NSRange(location: 1, length: 0))
        view.setMarkedText(
            "にほ", selectedRange: NSRange(location: 2, length: 0),
            replacementRange: NSRange(location: NSNotFound, length: 0))
        #expect(input.composing)
        #expect(input.text == "aにほb")
        #expect(input.unmarkedText == "ab")
        view.insertText("日", replacementRange: NSRange(location: NSNotFound, length: 0))
        #expect(!input.composing)
        #expect(input.unmarkedText == "a日b")
    }

    @Test func aKeyInAFieldIsReportedToTheSharedTracker() throws {
        let tracker = ReportedInput.shared
        let (window, first, _, _) = window()
        #expect(window.makeFirstResponder(first))
        let editor = try #require(window.firstResponder as? NSTextView)
        editor.setSelectedRange(NSRange(location: 3, length: 0))
        editor.insertText("s", replacementRange: NSRange(location: NSNotFound, length: 0))
        #expect(tracker.claim("ones", by: View())?.identity == ObjectIdentifier(first))
    }

    /// Stands in for SwiftUI behind a field: reads the binding when the field reports a change, and sets it if the text
    /// is another.
    @available(macOS 14, *)
    @MainActor
    private final class Binder: NSObject, NSTextFieldDelegate {
        let settled: SettledText
        var value = ""
        var due: [@MainActor () -> Void] = []

        init(_ settled: SettledText) {
            self.settled = settled
            super.init()
            settled.schedule = { [unowned self] _, body in due.append(body) }
        }

        func controlTextDidChange(_ notification: Notification) {
            guard let text = (notification.object as? NSTextField)?.currentEditor()?.string else { return }
            guard settled.read(value) != text else { return }
            settled.set(text, read: { value }, propose: { value = $0.uppercased() })
        }
    }

    // What the user puts over the whole selected text, after a release and before SwiftUI writes the value released, is
    // no write, also where it makes that value: the caret stays after it. The pasteboard is a private one.
    @Test(arguments: [true, false])
    func whatTheUserPutsOverTheWholeTextIsNotSelected(pasted: Bool) throws {
        _ = ReportedInput.shared
        let (window, first, _, _) = window()
        let binder = Binder(SettledText(rules: .appKit(.shared)))
        first.delegate = binder
        first.stringValue = ""
        #expect(window.makeFirstResponder(first))
        let editor = try #require(window.firstResponder as? NSTextView)
        let none = NSRange(location: NSNotFound, length: 0)
        editor.insertText("a", replacementRange: none)
        #expect(binder.value == "A")
        #expect(binder.settled.held == "a")
        editor.selectAll(nil)
        binder.due.removeFirst()()
        #expect(binder.settled.held == nil)
        if pasted {
            let pasteboard = NSPasteboard.withUniqueName()
            defer { pasteboard.releaseGlobally() }
            pasteboard.clearContents()
            #expect(pasteboard.setString("A", forType: .string))
            #expect(editor.readSelection(from: pasteboard, type: .string))
        } else {
            editor.insertText("A", replacementRange: none)
        }
        #expect(editor.string == "A")
        #expect(editor.selectedRange() == NSRange(location: 1, length: 0))
        editor.insertText("c", replacementRange: none)
        #expect(editor.string == "Ac")
        #expect(binder.value == "AC")
    }

    // The whole text replaced is bracketed, by a key as by a write; a key's change of part of it is not.
    @Test func aWriteOfAFieldsWholeTextIsBracketedWithWhatWasThereBefore() throws {
        let (window, first, _, _) = window()
        #expect(window.makeFirstResponder(first))
        let editor = try #require(window.firstResponder as? NSTextView)
        let input = try #require(AppKitInput(editor))
        var before: [(text: String, selection: Range<Int>?)] = [], after: [String] = []
        let stop = input.watchWrites(
            before: { before.append(input.stateBeforeWrite) }, after: { after.append(input.text) })
        editor.setSelectedRange(NSRange(location: 1, length: 0))
        editor.insertText("x", replacementRange: NSRange(location: NSNotFound, length: 0))
        #expect(before.isEmpty && after.isEmpty)
        editor.selectAll(nil)
        editor.insertText("k", replacementRange: NSRange(location: NSNotFound, length: 0))
        #expect(before.map(\.text) == ["oxne"])
        #expect(before.first?.selection == 0..<4)
        #expect(after == ["k"])
        // As SwiftUI writes a field, here right after a key.
        let replaceAll = { (text: String) in
            let whole = NSRange(location: 0, length: editor.string.utf16.count)
            #expect(editor.performValidatedReplacement(in: whole, with: NSAttributedString(string: text)))
        }
        replaceAll("new")
        #expect(before.map(\.text) == ["oxne", "k"])
        #expect(before.last?.selection == 1..<1)
        #expect(after == ["k", "new"])
        stop()
        replaceAll("later")
        #expect(before.count == 2)
        #expect(after == ["k", "new"])
    }

    // Two changes of the text storage and one report are one change, from what was there before the first.
    @Test func changesOfAFieldReportedOnceAreOneBracket() throws {
        let (window, first, _, _) = window()
        #expect(window.makeFirstResponder(first))
        let editor = try #require(window.firstResponder as? NSTextView)
        let input = try #require(AppKitInput(editor))
        var before: [String] = [], after: [String] = []
        let stop = input.watchWrites(
            before: { before.append(input.stateBeforeWrite.text) }, after: { after.append(input.text) })
        defer { stop() }
        for text in ["two", "three"] {
            let whole = NSRange(location: 0, length: editor.string.utf16.count)
            editor.textStorage?.replaceCharacters(in: whole, with: text)
        }
        editor.didChangeText()
        #expect(before == ["one"])
        #expect(after == ["three"])
    }

    @Test func aWriteOfATextViewIsBracketedWithWhatWasThereBefore() throws {
        let (window, _, _, view) = window()
        #expect(window.makeFirstResponder(view))
        view.string = "abc"
        view.setSelectedRange(NSRange(location: 1, length: 1))
        let input = try #require(AppKitInput(view))
        var before: [(text: String, selection: Range<Int>?)] = [], after: [String] = []
        let stop = input.watchWrites(
            before: { before.append(input.stateBeforeWrite) }, after: { after.append(input.text) })
        view.string = "ABC!"
        #expect(before.map(\.text) == ["abc"])
        #expect(before.first?.selection == 1..<2)
        #expect(after == ["ABC!"])
        stop()
        view.string = "later"
        #expect(after == ["ABC!"])
    }
    #endif
}
