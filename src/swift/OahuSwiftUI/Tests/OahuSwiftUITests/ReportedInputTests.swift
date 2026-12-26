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

    // The whole text replaced is a write; a key's change of part of it is not, nor is a key's change of all of it.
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
        #expect(editor.string == "k")
        #expect(before.isEmpty && after.isEmpty)
        // As SwiftUI writes a field, here right after a key.
        let replaceAll = { (text: String) in
            let whole = NSRange(location: 0, length: editor.string.utf16.count)
            #expect(editor.performValidatedReplacement(in: whole, with: NSAttributedString(string: text)))
        }
        replaceAll("new")
        #expect(before.map(\.text) == ["k"])
        #expect(before.first?.selection == 1..<1)
        #expect(after == ["new"])
        stop()
        replaceAll("later")
        #expect(after == ["new"])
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
