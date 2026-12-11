import XCTest

/// Types into a SwiftUI `TextField` bound to an editable, with the simulator's keyboard, and checks what the field
/// shows against the text-editing promises of milestone 8: an edit accepted as typed never resets the field, the
/// caret or marked text; the model's value is the settled one when the setter returns; a change from the view model
/// shows; a refused or changed edit shows the settled text no later than the end of editing.
@MainActor
final class TextEditingUITests: XCTestCase {
    private var app: XCUIApplication!

    private func launch(_ answer: String = "accept", _ arguments: [String] = []) {
        continueAfterFailure = false
        app = XCUIApplication()
        app.launchArguments = ["-answer", answer] + arguments
        app.launch()
    }

    private var field: XCUIElement {
        let lines = app.textViews["title"]
        return lines.exists ? lines : app.textFields["title"]
    }

    /// What UIKit's focused field holds, read in the app: `field=… caret=… marked=… title=…`.
    private func state() -> String {
        app.buttons["read"].tap()
        return app.staticTexts["state"].label
    }

    private func focus() {
        field.tap()
    }

    // MARK: Accepted edits

    /// Each keystroke blocks the main thread for 40 ms while the view model answers. Every character arrives, in
    /// order, and the caret stays after the last one.
    func testFastTypingWithASlowAnswerKeepsEveryCharacterAndTheCaret() {
        launch("slowAccept")
        focus()
        let typed = "The quick brown fox jumps"
        field.typeText(typed)
        XCTAssertEqual(state(), "field=\(typed) caret=\(typed.count) marked=false title=\(typed)")
    }

    /// Typing in the middle: the answer equals what was typed, so the field keeps the caret where the user put it.
    func testAnAnswerEqualToTheTypedTextLeavesTheCaretWhereItWas() {
        launch("slowAccept")
        focus()
        field.typeText("abcdef")
        app.buttons["caret2"].tap()
        field.typeText("XY")
        XCTAssertEqual(state(), "field=abXYcdef caret=4 marked=false title=abXYcdef")
    }

    /// The same in a multi-line field, a different UIKit view underneath.
    func testAMultiLineFieldKeepsTheCaretToo() {
        launch("slowAccept", ["-vertical"])
        focus()
        field.typeText("abcdef")
        app.buttons["caret2"].tap()
        field.typeText("XY")
        XCTAssertEqual(state(), "field=abXYcdef caret=4 marked=false title=abXYcdef")
    }

    // MARK: Changes from the view model

    /// The view model replaces the title while the user is typing. The field shows the view model's value, and the
    /// next keystroke edits that value: the model is the one source of the text.
    func testAChangeFromTheViewModelWhileTypingShowsAndTypingGoesOnFromIt() {
        launch()
        focus()
        field.typeText("abc")
        app.buttons["server"].tap()
        XCTAssertEqual(state(), "field=Server caret=6 marked=false title=Server")
        field.typeText("d")
        XCTAssertEqual(state(), "field=Serverd caret=7 marked=false title=Serverd")
    }

    // MARK: Edits the view model changes or refuses

    /// Before iOS 18, a focused SwiftUI `TextField` on a plain binding keeps what was typed after editing ends, while
    /// the model holds the settled value (measured on iOS 17.5; iOS 18.6 and 27.2 show the settled value).
    private func expectThePlainFieldToKeepTheTypedTextBeforeIOS18() {
        if #unavailable(iOS 18) {
            XCTExpectFailure("Before iOS 18 a plain binding keeps the typed text after editing ends.")
        }
    }

    /// Promise 4: by the end of editing at the latest, the field shows the settled text, not what was typed.
    func testAnUppercasedAnswerShowsByTheEndOfEditing() {
        launch("uppercase")
        focus()
        field.typeText("abc")
        app.buttons["done"].tap()
        expectThePlainFieldToKeepTheTypedTextBeforeIOS18()
        XCTAssertEqual(field.value as? String, "ABC")
    }

    func testARefusedEditShowsTheSettledTextByTheEndOfEditing() {
        launch("refuseDigits")
        focus()
        field.typeText("ab1")
        app.buttons["done"].tap()
        expectThePlainFieldToKeepTheTypedTextBeforeIOS18()
        XCTAssertEqual(field.value as? String, "ab")
    }

    func testACutShowsTheSettledTextByTheEndOfEditing() {
        launch("cutToFive")
        focus()
        field.typeText("abcdefg")
        app.buttons["done"].tap()
        expectThePlainFieldToKeepTheTypedTextBeforeIOS18()
        XCTAssertEqual(field.value as? String, "abcde")
    }

    // MARK: Marked text

    /// An answer equal to the text does not break a composition: the marked text stays marked until it is committed,
    /// and the commit reaches the model once.
    func testAnAnswerDoesNotBreakMarkedText() {
        launch()
        focus()
        field.typeText("a")
        app.buttons["mark"].tap()
        XCTAssertTrue(state().hasPrefix("field=aにほん caret=4 marked=true title="), app.staticTexts["state"].label)
        app.buttons["convert"].tap()
        XCTAssertTrue(state().hasPrefix("field=a日本 caret=3 marked=true title="), app.staticTexts["state"].label)
        app.buttons["commit"].tap()
        XCTAssertEqual(state(), "field=a日本 caret=3 marked=false title=a日本")
    }

    // MARK: Controls that are not text

    /// A refused edit of a `Toggle` on a plain binding: the switch shows the settled value, off, not the tap.
    func testARefusedToggleShowsTheSettledValue() {
        launch()
        let toggle = app.switches["notify"]
        toggle.switches.firstMatch.tap()
        XCTAssertEqual(app.staticTexts["notifyValue"].label, "notify=false")
        XCTAssertEqual(toggle.value as? String, "0", "the switch must show the refusal, not the tap")
    }

    // MARK: Decision 26

    /// An edit made while another message is being applied settles before the setter returns, but its result waits
    /// behind the current apply: read straight after the edit, the title is still the old one.
    func testAnEditInsideAnApplyShowsTheOldValueUntilTheApplyFinishes() {
        launch()
        focus()
        field.typeText("old")
        app.buttons["applyEdit"].tap()
        let label = app.staticTexts["insideApply"]
        let recorded = XCTNSPredicateExpectation(predicate: NSPredicate(format: "label BEGINSWITH 'inside='"), object: label)
        XCTAssertEqual(XCTWaiter.wait(for: [recorded], timeout: 5), .completed)
        XCTAssertEqual(label.label, "inside=old after=Auto")
        XCTAssertEqual(field.value as? String, "Auto")
    }
}
