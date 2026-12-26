import XCTest

/// Types into SwiftUI text fields bound to editables, with the simulator's keyboard, and checks what each field shows
/// against the text-editing promises of milestone 8. The fields are wrapped in `OahuSettled` unless a test launches
/// the plain screen (`-plain`), and bound to the generated-style model unless it launches the native one (`-native`):
/// 1. an edit settled as typed never resets the field, the caret or marked text;
/// 2. an edit the view model changes or refuses shows the settled value while editing, the caret kept in the text the
///    view model did not change;
/// 3. a change from the view model shows at once, except during a composition, after which it shows;
/// 4. a composition is never ended by a settled value or a view-model change;
/// 5. one edit per distinct proposal;
/// 6. the field is asked to draw what the screen makes of the settled value while editing, which for a
///    `foregroundStyle` on a `TextField` in a row shows it.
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

    /// The number of edits of the title the view model received.
    private func proposalCount() -> Int {
        app.buttons["read"].tap()
        return Int(app.staticTexts["proposals"].label.prefix { $0.isNumber }) ?? -1
    }

    /// Taps the field and waits up to fifteen seconds, as `waitFor` does, for it to have keyboard focus, tapping once
    /// more if the first tap did not give it: on a hosted runner a tap once left the field without focus, and the
    /// typing that followed failed. The wait only waits: after the second tap the test goes on either way, and the
    /// typing that follows fails as before if the field still has no focus.
    private func focus() {
        focus(field)
    }

    private func focus(_ element: XCUIElement) {
        let focused = NSPredicate(format: "hasKeyboardFocus == true")
        for _ in 0..<2 {
            element.tap()
            let expectation = XCTNSPredicateExpectation(predicate: focused, object: element)
            if XCTWaiter.wait(for: [expectation], timeout: 15) == .completed { return }
        }
    }

    /// Waits up to fifteen seconds for `element` to show `value`, the hold being 50 ms. The limit is for a hosted
    /// runner, where finding the element once took from one to twelve seconds, so two seconds allowed a single look,
    /// which could come before the answer showed. A failure also gives the title's proposals and the focused field's
    /// state, which tell a proposal the wrapper dropped from a key that never reached the field, the edits UIKit made,
    /// which tell a key UIKit never received from one it put in the field and the binding then lost, and the app's
    /// timed trace of the title (see `Trace` in the app), which tells in what order those happened.
    private func waitFor(
        _ element: XCUIElement, toShow value: String, file: StaticString = #filePath, line: UInt = #line
    ) {
        let shown = XCTNSPredicateExpectation(predicate: NSPredicate(format: "value == %@", value), object: element)
        _ = XCTWaiter.wait(for: [shown], timeout: 15)
        // The wait only waits: what the field shows is decided on one reading after it, which the failure reports.
        let actual = element.value as? String ?? "nil"
        guard actual != value else { return }
        if app.buttons["read"].isHittable { app.buttons["read"].tap() }
        XCTFail(
            "shows \(actual), not \(value); proposals \(app.staticTexts["proposals"].label); "
                + "\(app.staticTexts["state"].label); UIKit edits \(keysLabel.exists ? keysLabel.label : "not shown"); "
                + "trace \(traceLabel.exists ? traceLabel.label : "not shown")",
            file: file, line: line)
    }

    /// The `trace` label, over the `keys` label: what the app recorded of the title, as `Read` last copied it (see
    /// `Trace`).
    private var traceLabel: XCUIElement { app.staticTexts["trace"].firstMatch }

    /// The `keys` label, below the screen: `<count> [<field's text after each edit UIKit made>|…]`.
    private var keysLabel: XCUIElement { app.staticTexts["keys"].firstMatch }

    /// The field's text after each edit UIKit made to a text field, from one reading of the `keys` label, or nil if
    /// it cannot be read.
    private static func edits(in label: String) -> [String]? {
        guard let count = Int(label.prefix { $0.isNumber }), let open = label.firstIndex(of: "["),
            label.hasSuffix("]")
        else { return nil }
        let texts = label[label.index(after: open)..<label.index(before: label.endIndex)]
            .split(separator: "|", omittingEmptySubsequences: false).map(String.init)
        if count == 0 { return [] }
        return texts.count == count ? texts : nil
    }

    /// How many of `keys` UIKit received, from one reading of the `keys` label: the number of edits after the first
    /// `before`, if the field's text after each ends with the key typed for it, in order, and there are no more
    /// edits than keys; otherwise nil. Every decision of `type` is taken on one reading, so the count it acts on is
    /// the one it checked.
    private static func received(_ keys: [String], since before: Int, in label: String) -> Int? {
        guard let texts = edits(in: label), texts.count >= before else { return nil }
        let typed = texts.dropFirst(before)
        guard typed.count <= keys.count, zip(typed, keys).allSatisfy({ $0.hasSuffix($1) }) else { return nil }
        return typed.count
    }

    /// Types `keys` into `element` in one go, as `typeText` does, and waits up to fifteen seconds for UIKit to have
    /// made one edit per key. On slow hosted runners the keys after the first of a `typeText` whose first key drew a
    /// differing answer have several times never reached the view model (iOS 17.5 and 27.2), which received only the
    /// first, while the field held its settled value; 80 local runs, some with the main thread busy and every core
    /// loaded, did not lose one.
    ///
    /// The keys are typed again only when UIKit received a prefix of them: the field's text after the i-th edit ends
    /// with the i-th key. The caret is at the end in these tests, so a key is the last character after its edit, and
    /// an answer, which comes after the edit, can only have rewritten the text before it. Measured on iOS 17.5 and
    /// 27.2: a `typeText` of "abc" posts `a|ab|abc`, every key before the first answer shows, and the next, of "d",
    /// posts `ABCd`; a cut posts `a|ab|…|abcdefg`. The rest is then typed again, once, under an activity named
    /// "UIKit received …", which the log keeps. Any other trace, a gap or a key out of order, fails with it, so a
    /// retry neither types a key UIKit had twice nor hides one it lost; and a key UIKit received but the wrapper or
    /// SwiftUI lost still fails the test, at the wait for what the field shows.
    private func type(_ keys: String, into element: XCUIElement, file: StaticString = #filePath, line: UInt = #line) {
        let keys = keys.map(String.init)
        let start = keysLabel.label
        guard let before = Self.edits(in: start)?.count else {
            XCTFail("cannot read UIKit's edits from '\(start)'", file: file, line: line)
            return
        }
        element.typeText(keys.joined())
        // Each wait only waits: every decision is taken on one reading of the trace after it.
        waitForKeys(before + keys.count)
        var trace = keysLabel.label
        guard let received = Self.received(keys, since: before, in: trace) else {
            XCTFail(
                "UIKit's edits for the keys '\(keys.joined())' are not a prefix of them: \(trace)",
                file: file, line: line)
            return
        }
        var retyped = ""
        if received < keys.count {
            retyped = keys.dropFirst(received).joined()
            XCTContext.runActivity(
                named: "UIKit received \(received) of the keys of '\(keys.joined())'; typing '\(retyped)' again"
            ) { _ in
                element.typeText(retyped)
            }
            waitForKeys(before + keys.count)
            trace = keysLabel.label
        }
        guard Self.received(keys, since: before, in: trace) == keys.count else {
            XCTFail(
                "UIKit's edits for the keys '\(keys.joined())'"
                    + (retyped.isEmpty ? "" : ", with '\(retyped)' typed again,") + " are not them in order: \(trace)",
                file: file, line: line)
            return
        }
    }

    /// Waits up to fifteen seconds for the `keys` label to count `count` edits. It decides nothing: the caller reads
    /// the trace once after it and decides on that.
    private func waitForKeys(_ count: Int) {
        let received = XCTNSPredicateExpectation(
            predicate: NSPredicate(format: "label.integerValue >= %d", count), object: keysLabel)
        _ = XCTWaiter.wait(for: [received], timeout: 15)
    }

    /// The retry's decision on one reading of the label, without the app: a trace that has become complete by the
    /// time it is read is not typed again, a prefix gives the keys still missing, and a gap gives none.
    func testTheKeysReceivedAreCountedOnTheTraceTheyAreCheckedOn() {
        let keys = ["a", "b", "c"]
        XCTAssertEqual(Self.received(keys, since: 0, in: "3 [a|ab|abc]"), 3)
        XCTAssertEqual(Self.received(keys, since: 0, in: "3 [a|Ab|ABc]"), 3)
        XCTAssertEqual(Self.received(keys, since: 0, in: "1 [a]"), 1)
        XCTAssertEqual(Self.received(keys, since: 1, in: "2 [x|a]"), 1)
        XCTAssertNil(Self.received(keys, since: 0, in: "2 [a|ac]"))
        XCTAssertNil(Self.received(keys, since: 0, in: "4 [a|ab|abc|abcc]"))
        XCTAssertNil(Self.received(keys, since: 0, in: "2 [a]"))
    }

    // MARK: Promise 1: edits settled as typed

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

    // MARK: Promise 2: edits the view model changes or refuses, shown while editing

    func testAnUppercasedAnswerShowsWhileEditing() {
        launch("uppercase")
        focus()
        type("abc", into: field)
        waitFor(field, toShow: "ABC")
        type("d", into: field)
        waitFor(field, toShow: "ABCD")
        XCTAssertEqual(state(), "field=ABCD caret=4 marked=false title=ABCD")
    }

    /// With the main thread stalled after the first key (`-stall`, see `KeyLog` in the app), the keys after it reach
    /// the field after the wrapper's first release, while SwiftUI has read "A" and not yet given it to the field.
    /// SwiftUI does not set the binding for them, and its later write of "A" replaced them: the field showed "A". Each
    /// still reaches the view model, and the field ends showing "ABC". The stall is 80 ms here and 45 ms in the search
    /// field, unless the test runner's environment gives `STALL` (`TEST_RUNNER_STALL` for xcodebuild). Below about
    /// 45 ms the keys come before the release and the test passes either way; on iOS 27.2 the title field needed more
    /// than 45 ms to fail without the fix, the search field failed at 45 and 80 ms. In the search field on iOS 17.5 a
    /// stall of 60 or 80 ms kept the keys after the first from reaching UIKit at all (see `checkKeysAfterARelease`),
    /// and one of 45 ms did not, in two runs.
    func testKeysAfterAReleaseThatSwiftUIDoesNotSetReachTheViewModel() {
        launch("uppercase", ["-stall", Self.stall(default: 80)])
        focus()
        checkKeysAfterARelease(field)
    }

    /// The same in the search field of `.searchable`.
    func testKeysAfterAReleaseThatSwiftUIDoesNotSetReachTheViewModelInASearchField() {
        launch("uppercase", ["-search", "-stall", Self.stall(default: 45)])
        let search = app.searchFields.firstMatch
        focus(search)
        checkKeysAfterARelease(search)
    }

    private static func stall(default milliseconds: Int) -> String {
        ProcessInfo.processInfo.environment["STALL"] ?? String(milliseconds)
    }

    /// Types "abc" as `type` does, waits for "ABC", and checks that the view model's last three edits were the three
    /// keys, one each (the tap that focuses the field may set "" first). Which case they have depends on the run: keys
    /// that come before SwiftUI gives the field "A" are proposed as typed, `a|ab|abc`, and a key that comes after it
    /// is typed into "A", as in `a|Ab|ABc`; nothing is lost either way.
    ///
    /// What the retry may hide. In the search field on iOS 17.5 the keys typed while the stall blocks the main thread
    /// can never reach UIKit, which then has only "a" (a hosted run and three local runs with an 80 ms stall, one
    /// with 60 ms; none of two without a stall or of two with 45 ms). `type` then types the rest again, under an
    /// activity named "UIKit received …", which the log keeps. Those keys come long after the first release and are
    /// set by SwiftUI as any typing is, so such a run checks nothing beyond the other typing tests: the activity tells
    /// it. A key UIKit received and the binding then lost is never typed again, and still fails the test at the wait
    /// for "ABC".
    private func checkKeysAfterARelease(_ element: XCUIElement, file: StaticString = #filePath, line: UInt = #line) {
        type("abc", into: element, file: file, line: line)
        waitFor(element, toShow: "ABC", file: file, line: line)
        _ = proposalCount()
        let proposals = app.staticTexts["proposals"].label
        let edits = proposals.firstIndex(of: "[").map { proposals[proposals.index(after: $0)...].dropLast() }
            .map { $0.split(separator: "|", omittingEmptySubsequences: false).map { $0.lowercased() } } ?? []
        XCTAssertEqual(Array(edits.suffix(3)), ["a", "ab", "abc"], proposals, file: file, line: line)
        XCTAssertTrue(edits.dropLast(3).allSatisfy(\.isEmpty), proposals, file: file, line: line)
    }

    func testARefusedEditShowsTheSettledTextWhileEditing() {
        launch("refuseDigits")
        focus()
        field.typeText("ab")
        field.typeText("1")
        waitFor(field, toShow: "ab")
        field.typeText("c")
        waitFor(field, toShow: "abc")
        XCTAssertEqual(state(), "field=abc caret=3 marked=false title=abc")
    }

    func testACutShowsTheSettledTextWhileEditing() {
        launch("cutToFive")
        focus()
        type("abcdefg", into: field)
        waitFor(field, toShow: "abcde")
        XCTAssertEqual(state(), "field=abcde caret=5 marked=false title=abcde")
    }

    func testAnUppercasedAnswerShowsWhileEditingAMultiLineField() {
        launch("uppercase", ["-vertical"])
        focus()
        type("abc", into: field)
        waitFor(field, toShow: "ABC")
    }

    func testARefusedEditShowsWhileEditingAMultiLineField() {
        launch("refuseDigits", ["-vertical"])
        focus()
        field.typeText("ab")
        field.typeText("1")
        waitFor(field, toShow: "ab")
    }

    // MARK: A native model, wrapped or not, and the generated-style one

    /// The forms an edit settled as typed must not tell apart: a native `@Observable` model on a plain binding, as an
    /// app without Oahu has it, the same model wrapped in `OahuSettled`, and the generated-style model wrapped.
    private static let forms = [
        ("native plain", ["-native", "-plain"]), ("native wrapped", ["-native"]), ("generated wrapped", []),
    ]

    /// Launches each form with `arguments`, makes `edit` in it, and checks the focused field's state after it against
    /// `expected`, naming the form that differs.
    private func checkEachForm(
        _ arguments: [String] = [], shows expected: String, after edit: () -> Void, file: StaticString = #filePath,
        line: UInt = #line
    ) {
        for (name, form) in Self.forms {
            launch("accept", form + arguments)
            focus()
            edit()
            XCTAssertEqual(state(), expected, name, file: file, line: line)
        }
    }

    /// "b" typed between "a" and "c": in every form the field shows "abc" with the caret after the "b", and the model
    /// holds "abc".
    func testAnInsertInTheMiddleShowsTheSameTextCaretAndValueInEveryForm() {
        checkEachForm(shows: "field=abc caret=2 marked=false title=abc") {
            field.typeText("ac")
            app.buttons["caret1"].tap()
            field.typeText("b")
        }
    }

    /// "xy" pasted over the "bc" of "abcd", through UIKit's paste: in every form the field shows "axyd" with the caret
    /// after the "y", and the model holds "axyd".
    func testAPasteOverASelectionShowsTheSameTextCaretAndValueInEveryForm() {
        checkEachForm(shows: "field=axyd caret=3 marked=false title=axyd") {
            field.typeText("abcd")
            app.buttons["select13"].tap()
            app.buttons["pasteXY"].tap()
        }
    }

    /// The insert in the middle in a multi-line field.
    func testAnInsertInTheMiddleOfAMultiLineFieldShowsTheSameTextCaretAndValueInEveryForm() {
        checkEachForm(["-vertical"], shows: "field=abc caret=2 marked=false title=abc") {
            field.typeText("ac")
            app.buttons["caret1"].tap()
            field.typeText("b")
        }
    }

    /// Focus leaves the title one main-queue turn after "a", inside the hold of its upper-cased answer (`Leave on
    /// key`): in both wrapped forms the title still held "a" when UIKit reported its editing ended (the `ended`
    /// label), so focus left inside the hold and not after it; the title field ends showing "A", the model holds "A",
    /// and the model received the key's edit alone, after the one the focusing tap makes, so leaving neither loses the
    /// settled value nor proposes it back (measured on iOS 17.5 and 27.2). A native model on a plain binding is left
    /// out, as it differs by OS: on iOS 27.2 its field showed "A" and set "A" back twice as editing ended, and on iOS
    /// 17.5 it kept "a".
    func testLeavingTheFieldInsideAHoldShowsTheSettledValueAndProposesNothingMore() {
        for (name, form) in Self.forms where name != "native plain" {
            launch("uppercase", form)
            focus()
            app.buttons["leaveOnKey"].tap()
            type("a", into: field)
            let subtitle = app.textFields["subtitle"]
            let focused = XCTNSPredicateExpectation(
                predicate: NSPredicate(format: "hasKeyboardFocus == true"), object: subtitle)
            XCTAssertEqual(XCTWaiter.wait(for: [focused], timeout: 15), .completed, name)
            // UIKit reports the end of the title's editing before the subtitle has focus, but SwiftUI may draw the
            // label after it. The wait only waits: the text is checked on one reading after it.
            let ended = app.staticTexts["ended"].firstMatch
            let reported = XCTNSPredicateExpectation(
                predicate: NSPredicate(format: "label.integerValue >= 1"), object: ended)
            _ = XCTWaiter.wait(for: [reported], timeout: 15)
            XCTAssertEqual(ended.label, "1 [a]", name)
            waitFor(field, toShow: "A")
            XCTAssertEqual(state(), "field= caret=0 marked=false title=A", name)
            XCTAssertEqual(app.staticTexts["proposals"].label, "2 [|a]", name)
        }
    }

    /// "1" is refused, and "c" follows in the same `typeText`, 14 to 33 ms later on the iOS 17.5 and 27.2 simulators,
    /// inside the 50 ms hold, while the field still shows "ab1": in both wrapped forms the key is made to the model's
    /// "ab", and the field and the model end with "abc". Proposed as the field's text, "ab1c", it was refused too.
    func testAKeyTypedRightAfterARefusedKeyIsKeptInEachWrappedForm() {
        for (name, form) in Self.forms where name != "native plain" {
            launch("refuseDigits", form)
            focus()
            field.typeText("ab")
            field.typeText("1c")
            waitFor(field, toShow: "abc")
            XCTAssertEqual(state(), "field=abc caret=3 marked=false title=abc", name)
        }
    }

    /// "1" typed into the middle of "ab" is refused, and the field shows "ab" within 100 ms of the key, by the app's
    /// own clock (`-sample`, see `KeyLog` in the app). A native model does not notify when it stores the value it
    /// held: without the wrapper telling SwiftUI to read again when a hold starts, its field showed the refusal only at
    /// the second release, 156 to 166 ms after the key, and with it at the first, 53 to 67 ms after (iOS 17.5, 18.6
    /// and 27.2). Of the offsets sampled in those measurements (a turn, 20, 60, 100, 150 and 300 ms), 100 ms has the
    /// widest margin from both: 33 ms after the latest first release and 56 ms before the earliest second.
    func testARefusalShowsAtTheFirstReleaseInEachWrappedForm() {
        for (name, form) in Self.forms where name != "native plain" {
            launch("refuseDigits", form + ["-sample"])
            focus()
            field.typeText("ab")
            app.buttons["caret1"].tap()
            guard let before = Self.edits(in: keysLabel.label)?.count else {
                XCTFail("\(name): cannot read UIKit's edits from '\(keysLabel.label)'")
                continue
            }
            field.typeText("1")
            waitFor(field, toShow: "ab")
            let entry = "sample 100 ms after edit \(before + 1): "
            var sample: String?
            for _ in 0..<5 where sample == nil {
                app.buttons["read"].tap()
                sample = traceLabel.label.components(separatedBy: "; ").first { $0.contains(entry) }
                    .map { String($0[$0.range(of: entry)!.upperBound...]) }
            }
            XCTAssertEqual(sample, "\"ab\"", "\(name): trace \(traceLabel.label)")
        }
    }

    // MARK: The caret across a settled value that differs

    /// Waits up to fifteen seconds for the focused field's state, read in the app (see `state`), to be `expected`, and
    /// checks it on one reading after the wait. A `SecureField` shows dots, so the text and the caret are read from
    /// the app's state line for every control alike.
    private func waitForState(_ expected: String, _ message: String, file: StaticString = #filePath, line: UInt = #line) {
        let deadline = Date().addingTimeInterval(15)
        while state() != expected, Date() < deadline { usleep(100_000) }
        XCTAssertEqual(
            state(), expected, "\(message); proposals \(app.staticTexts["proposals"].label); UIKit edits "
                + "\(keysLabel.exists ? keysLabel.label : "not shown")", file: file, line: line)
    }

    /// In both wrapped forms, with `answer` and `arguments`: types `start` into the title's control, which `element`
    /// finds, and waits for `started`; taps `caret` to put the caret inside the text; types `first`, which the view
    /// model settles on another value, and waits for `afterFirst`, the caret where the key left it in the text the view
    /// model did not change; then types `second`, which must land at that caret, and waits for `afterSecond`.
    private func checkTheCaretInEachWrappedForm(
        _ answer: String, _ arguments: [String] = [], in element: () -> XCUIElement, start: String, started: String,
        caret: String, first: String, afterFirst: String, second: String, afterSecond: String,
        file: StaticString = #filePath, line: UInt = #line
    ) {
        for (name, form) in Self.forms where name != "native plain" {
            launch(answer, form + arguments)
            focus(element())
            type(start, into: element(), file: file, line: line)
            waitForState(started, name, file: file, line: line)
            app.buttons[caret].tap()
            element().typeText(first)
            waitForState(afterFirst, name, file: file, line: line)
            element().typeText(second)
            waitForState(afterSecond, name, file: file, line: line)
        }
    }

    /// "b" typed between the "A" and the "C" of "AC" settles as "ABC": the caret stays after the "B", and a "d" typed
    /// next lands there. Without the wrapper keeping it, SwiftUI's write of "ABC" put the caret at the end, and the
    /// "d" gave "ABCD".
    func testAnUppercasedKeyInTheMiddleKeepsTheCaretAfterItInEachWrappedForm() {
        checkTheCaretInEachWrappedForm(
            "uppercase", in: { field }, start: "ac", started: "field=AC caret=2 marked=false title=AC", caret: "caret1",
            first: "b", afterFirst: "field=ABC caret=2 marked=false title=ABC",
            second: "d", afterSecond: "field=ABDC caret=3 marked=false title=ABDC")
    }

    /// "1" typed between the "a" and the "b" of "ab" is refused: the caret goes back between them, and a "c" lands
    /// there.
    func testARefusedKeyInTheMiddlePutsTheCaretBackWhereItWasTypedInEachWrappedForm() {
        checkTheCaretInEachWrappedForm(
            "refuseDigits", in: { field }, start: "ab", started: "field=ab caret=2 marked=false title=ab",
            caret: "caret1", first: "1", afterFirst: "field=ab caret=1 marked=false title=ab",
            second: "c", afterSecond: "field=acb caret=2 marked=false title=acb")
    }

    /// "x" typed after the "b" of "abcde" under a cut to five: the cut takes the "e" at the end, the caret stays after
    /// the "x", and a "y" lands there.
    func testACutAtTheEndKeepsACaretBeforeItInEachWrappedForm() {
        checkTheCaretInEachWrappedForm(
            "cutToFive", in: { field }, start: "abcde", started: "field=abcde caret=5 marked=false title=abcde",
            caret: "caret2", first: "x", afterFirst: "field=abxcd caret=3 marked=false title=abxcd",
            second: "y", afterSecond: "field=abxyc caret=4 marked=false title=abxyc")
    }

    /// The upper-case case in each other control `OahuSettled` names: SwiftUI writes each through another setter of
    /// another UIKit class (see `UIKitInput.watchWrites` in the library), and the caret is kept in each.
    private func checkAnUppercasedKeyInTheMiddle(_ arguments: [String], in element: () -> XCUIElement) {
        checkTheCaretInEachWrappedForm(
            "uppercase", arguments, in: element, start: "ac", started: "field=AC caret=2 marked=false title=AC",
            caret: "caret1", first: "b", afterFirst: "field=ABC caret=2 marked=false title=ABC",
            second: "d", afterSecond: "field=ABDC caret=3 marked=false title=ABDC")
    }

    func testAnUppercasedKeyInTheMiddleOfAMultiLineFieldKeepsTheCaret() {
        checkAnUppercasedKeyInTheMiddle(["-vertical"]) { field }
    }

    func testAnUppercasedKeyInTheMiddleOfASearchFieldKeepsTheCaret() {
        checkAnUppercasedKeyInTheMiddle(["-search"]) { app.searchFields.firstMatch }
    }

    func testAnUppercasedKeyInTheMiddleOfASecureFieldKeepsTheCaret() {
        checkAnUppercasedKeyInTheMiddle(["-secure"]) { app.secureTextFields["title"] }
    }

    func testAnUppercasedKeyInTheMiddleOfATextEditorKeepsTheCaret() {
        checkAnUppercasedKeyInTheMiddle(["-editor"]) { field }
    }

    /// A backspace after the "b" of "abcd" is refused (`refuseDeletions`): in both wrapped forms the field shows "abcd"
    /// again with the caret back after the "b", at 2, where it was before the key, and not at 1, where the key left
    /// it, nor at the end, where SwiftUI's write alone puts it. The same after the first "o" of "book", where the "o"
    /// the view model keeps could have been added on either side of the caret, which goes back between the two.
    func testARefusedBackspaceInTheMiddleLeavesTheCaretWhereItWasInEachWrappedForm() {
        for text in ["abcd", "book"] {
            for (name, form) in Self.forms where name != "native plain" {
                launch("refuseDeletions", form)
                focus()
                field.typeText(text)
                app.buttons["caret2"].tap()
                guard let before = Self.edits(in: keysLabel.label)?.count else {
                    XCTFail("\(name): cannot read UIKit's edits from '\(keysLabel.label)'")
                    continue
                }
                field.typeText(XCUIKeyboardKey.delete.rawValue)
                waitForKeys(before + 1)
                waitFor(field, toShow: text)
                XCTAssertEqual(state(), "field=\(text) caret=2 marked=false title=\(text)", "\(name), \(text)")
            }
        }
    }

    // MARK: The plain binding, without OahuSettled

    /// Before iOS 18, a focused SwiftUI `TextField` on a plain binding keeps what was typed after editing ends, while
    /// the model holds the settled value (measured on iOS 17.5; iOS 18.6 and 27.2 show the settled value).
    private func expectThePlainFieldToKeepTheTypedTextBeforeIOS18() {
        if #unavailable(iOS 18) {
            XCTExpectFailure("Before iOS 18 a plain binding keeps the typed text after editing ends.")
        }
    }

    func testOnAPlainBindingAnUppercasedAnswerShowsByTheEndOfEditing() {
        launch("uppercase", ["-plain"])
        focus()
        field.typeText("abc")
        app.buttons["done"].tap()
        expectThePlainFieldToKeepTheTypedTextBeforeIOS18()
        XCTAssertEqual(field.value as? String, "ABC")
    }

    func testOnAPlainBindingARefusedEditShowsTheSettledTextByTheEndOfEditing() {
        launch("refuseDigits", ["-plain"])
        focus()
        field.typeText("ab1")
        app.buttons["done"].tap()
        expectThePlainFieldToKeepTheTypedTextBeforeIOS18()
        XCTAssertEqual(field.value as? String, "ab")
    }

    func testOnAPlainBindingACutShowsTheSettledTextByTheEndOfEditing() {
        launch("cutToFive", ["-plain"])
        focus()
        field.typeText("abcdefg")
        app.buttons["done"].tap()
        expectThePlainFieldToKeepTheTypedTextBeforeIOS18()
        XCTAssertEqual(field.value as? String, "abcde")
    }

    // MARK: Promise 3: changes from the view model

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

    // MARK: Promise 4: marked text

    /// An answer equal to the text does not break a composition: the marked text stays marked until it is committed,
    /// and the commit reaches the model.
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

    /// The view model cuts the composing text: the field keeps composing, and shows the settled value once the
    /// composition is committed, here by `commit`, which is `insertText` or `unmarkText`.
    private func checkADifferingAnswerWaitsForTheComposition(committingWith commit: String) {
        launch("cutToFive")
        focus()
        field.typeText("abcd")
        app.buttons["mark"].tap()
        sleep(1)
        XCTAssertEqual(state(), "field=abcdにほん caret=7 marked=true title=abcdに")
        app.buttons["convert"].tap()
        sleep(1)
        XCTAssertEqual(state(), "field=abcd日本 caret=6 marked=true title=abcd日")
        app.buttons[commit].tap()
        waitFor(field, toShow: "abcd日")
        XCTAssertEqual(state(), "field=abcd日 caret=5 marked=false title=abcd日")
    }

    /// Committed by inserting the text last marked: the field sets nothing new, and takes the value only when it is
    /// released again.
    func testADifferingAnswerWaitsForACompositionCommittedByInsertingIt() {
        checkADifferingAnswerWaitsForTheComposition(committingWith: "commit")
    }

    /// Committed by unmarking, as a Japanese input method confirms a conversion.
    func testADifferingAnswerWaitsForACompositionCommittedByUnmarkingIt() {
        checkADifferingAnswerWaitsForTheComposition(committingWith: "unmark")
    }

    /// An input method commits a conversion and starts the next composition in one event. The answer to the commit
    /// differs (upper case), and must not end the new composition.
    func testACommitAndANewCompositionInOneEventKeepTheNewComposition() {
        launch("uppercase")
        focus()
        app.buttons["commitMark"].tap()
        sleep(1)
        XCTAssertTrue(state().hasPrefix("field=abcdef caret=6 marked=true title="), app.staticTexts["state"].label)
        app.buttons["commit"].tap()
        waitFor(field, toShow: "ABC日本")
        XCTAssertEqual(state(), "field=ABC日本 caret=5 marked=false title=ABC日本")
    }

    /// The view model changes the value during a composition: the field keeps composing. The commit then proposes
    /// the field's text, and the field ends showing the model's value.
    func testAChangeFromTheViewModelWaitsForTheComposition() {
        launch()
        focus()
        field.typeText("a")
        app.buttons["mark"].tap()
        app.buttons["server"].tap()
        sleep(1)
        XCTAssertEqual(state(), "field=aにほん caret=4 marked=true title=Server")
        app.buttons["commit"].tap()
        sleep(1)
        XCTAssertEqual(state(), "field=a日本 caret=3 marked=false title=a日本")
    }

    /// Two wrapped fields: the subtitle holds "xy"; the title composes "xy" (an "x" and a marked "y"). A change of
    /// the subtitle from the view model shows at once: the subtitle's field is not the one composing, although the
    /// composing field holds the same text. A check by text alone would hold it.
    func testAChangeShowsInAFieldThatDoesNotComposeAlthoughAnotherComposesTheSameText() {
        launch()
        let subtitle = app.textFields["subtitle"]
        focus(subtitle)
        subtitle.typeText("xy")
        focus()
        field.typeText("x")
        app.buttons["markY"].tap()
        XCTAssertTrue(state().hasPrefix("field=xy caret=2 marked=true"), app.staticTexts["state"].label)
        app.buttons["serverSubtitle"].tap()
        waitFor(subtitle, toShow: "Server")
        XCTAssertTrue(state().hasPrefix("field=xy caret=2 marked=true"), app.staticTexts["state"].label)
    }

    /// raf:d98462cb06, raf:875da02d0b: the title's Clear button writes "" through the title's binding while the empty
    /// subtitle field has focus. The subtitle field holds the text set but did not change, so it does not become the
    /// title's field: when it composes and the title changes, the title field shows the change at once.
    func testAClearFromCodeDoesNotTakeTheFocusedEmptyFieldOfAnotherWrapper() {
        launch()
        let subtitle = app.textFields["subtitle"]
        focus(subtitle)
        app.buttons["clear"].tap()
        app.buttons["mark"].tap()
        app.buttons["server"].tap()
        waitFor(field, toShow: "Server")
        XCTAssertTrue(state().hasPrefix("field=にほん caret=3 marked=true"), app.staticTexts["state"].label)
    }

    // MARK: Promise 5: one edit per distinct proposal

    /// SwiftUI sets the binding twice for each keystroke; the view model receives one edit per keystroke, plus one
    /// when the field takes focus.
    func testEachKeystrokeIsOneEdit() {
        launch()
        focus()
        field.typeText("abcd")
        XCTAssertEqual(proposalCount(), 5)
    }

    /// The field proposes "a", the view model changes the value to "Server", and the field proposes "a" again: that
    /// is a new edit, not a repeat.
    func testTheSameTextAfterAChangeIsProposedAgain() {
        launch()
        focus()
        field.typeText("a")
        app.buttons["server"].tap()
        app.buttons["replaceA"].tap()
        XCTAssertEqual(state(), "field=a caret=1 marked=false title=a")
    }

    /// One wrapped field, switched from the title to the subtitle after "a" was proposed for the title: an "a" in the
    /// subtitle is proposed to the subtitle.
    func testAFieldSwitchedToAnotherEditableProposesToIt() {
        launch("accept", ["-switch"])
        focus()
        field.typeText("a")
        app.buttons["switch"].tap()
        focus()
        XCTAssertTrue(state().hasPrefix("field= "), app.staticTexts["state"].label)
        field.typeText("a")
        app.buttons["read"].tap()
        XCTAssertTrue(
            app.staticTexts["subtitleState"].label.hasPrefix("subtitle=a "), app.staticTexts["subtitleState"].label)
        XCTAssertEqual(field.value as? String, "a")
    }

    /// The field can keep the user's spelling if SwiftUI skips a write between equivalent graphemes.
    /// Read the bytes in the app so that Swift string equality cannot hide what reached the setter.
    func testAFieldProposesTheExactSpellingBeforeNormalization() {
        launch("normalize")
        focus()
        app.buttons["insertAcute"].tap()
        let result = state()
        XCTContext.runActivity(named: result) { _ in
            XCTAssertTrue(result.hasSuffix("proposed=[101, 204, 129] title=[195, 169]"), result)
            XCTAssertTrue(result.hasPrefix("field=[101, 204, 129] ") || result.hasPrefix("field=[195, 169] "), result)
        }
    }

    // MARK: .searchable

    /// The search field is in the navigation bar, outside the wrapped list: the answer still shows while editing.
    func testASearchFieldShowsAnUppercasedAnswerWhileEditing() {
        launch("uppercase", ["-search"])
        let search = app.searchFields.firstMatch
        focus(search)
        type("abc", into: search)
        waitFor(search, toShow: "ABC")
    }

    /// The search field composes: a differing answer waits for the composition, found by text.
    func testASearchFieldKeepsItsComposition() {
        launch("cutToFive", ["-search"])
        let search = app.searchFields.firstMatch
        focus(search)
        search.typeText("abcd")
        app.buttons["mark"].tap()
        sleep(1)
        XCTAssertTrue(state().hasPrefix("field=abcdにほん caret=7 marked=true"), app.staticTexts["state"].label)
        app.buttons["commit"].tap()
        waitFor(search, toShow: "abcd日")
    }

    /// raf:e38a78ed5a: a row of the searched list has its own `TextField`, not wrapped. While it composes, the view
    /// model changes the query: the search field shows the new query, and the row keeps its composition.
    func testARowFieldComposingInASearchedListIsNotTheSearchFields() {
        launch("accept", ["-search"])
        let row = app.textFields["row"]
        focus(row)
        row.typeText("x")
        app.buttons["mark"].tap()
        app.buttons["server"].tap()
        sleep(1)
        XCTAssertTrue(state().hasPrefix("field=xにほん caret=4 marked=true"), app.staticTexts["state"].label)
        XCTAssertEqual(app.searchFields.firstMatch.value as? String, "Server")
    }

    // MARK: A sheet over a wrapped row

    /// raf:5e9af0c40e: a sheet, whose whole form is wrapped, covers a wrapped row of the screen. The sheet's field
    /// composes and the view model cuts the text: the composition is kept, and the cut shows when it is committed.
    func testAFieldInASheetOverAWrappedRowKeepsItsComposition() {
        launch("cutToFive", ["-sheet"])
        app.buttons["open"].tap()
        let sheetField = app.textFields["sheetField"]
        XCTAssertTrue(sheetField.waitForExistence(timeout: 5))
        focus(sheetField)
        sheetField.typeText("abcd")
        app.buttons["mark"].tap()
        sleep(1)
        XCTAssertTrue(state().hasPrefix("field=abcdにほん caret=7 marked=true"), app.staticTexts["state"].label)
        app.buttons["unmark"].tap()
        waitFor(sheetField, toShow: "abcdに")
    }

    // MARK: Promise 5, a retry

    /// raf:37102ad102: "1" is refused, the field shows "ab", and the view model is then told to take digits: typing
    /// "1" again is a new edit, and shows.
    func testARetryAfterARefusalReachesTheViewModel() {
        launch("refuseDigitsOnce")
        focus()
        field.typeText("ab1")
        waitFor(field, toShow: "ab")
        field.typeText("1")
        waitFor(field, toShow: "ab1")
        XCTAssertEqual(state(), "field=ab1 caret=3 marked=false title=ab1")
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
        waitFor(field, toShow: "Auto")
    }

    // MARK: Text fields in keyed rows

    /// The field of the row with `key`, on the `-rows` screen.
    private func row(_ key: String) -> XCUIElement {
        app.textFields[key]
    }

    /// The rows screen's three labels, read in the app after a tap of `Read rows`: the focused field's
    /// `field=… caret=…` or `no field`, the rows as `<key>:<text>,…`, and the edits proposed, `<key>=<text>|…`.
    private func rowsRead() -> (state: String, rows: String, proposals: String) {
        app.buttons["readRows"].tap()
        return (
            app.staticTexts["rowsState"].label, app.staticTexts["rowsRows"].label,
            app.staticTexts["rowsProposals"].label
        )
    }

    /// Waits up to fifteen seconds for the focused field's state and the rows to be `state` and `rows`, and checks both
    /// on one reading after the wait, with the proposals and UIKit's edits in the message.
    private func waitForRows(
        _ state: String, rows: String, file: StaticString = #filePath, line: UInt = #line
    ) {
        let deadline = Date().addingTimeInterval(15)
        var read = rowsRead()
        while (read.state != state || read.rows != rows), Date() < deadline {
            usleep(100_000)
            read = rowsRead()
        }
        XCTAssertEqual(
            "\(read.state) rows=\(read.rows)", "\(state) rows=\(rows)",
            "proposals \(read.proposals); UIKit edits \(keysLabel.label)", file: file, line: line)
    }

    /// Waits up to fifteen seconds for `element` to have keyboard focus, and fails if it does not get it.
    private func expectFocus(
        _ element: XCUIElement, _ message: String, file: StaticString = #filePath, line: UInt = #line
    ) {
        let focused = XCTNSPredicateExpectation(
            predicate: NSPredicate(format: "hasKeyboardFocus == true"), object: element)
        XCTAssertEqual(XCTWaiter.wait(for: [focused], timeout: 15), .completed, message, file: file, line: line)
    }

    /// The edits proposed, from one reading, without the empty ones a focusing tap may make: `<key>=<text>` each.
    private func typedProposals() -> [String] {
        rowsRead().proposals.split(separator: "|").map(String.init).filter { !$0.hasSuffix("=") }
    }

    /// Types "ab" into row a, puts the caret after the "a", moves row a to the end with the button `move`, and types
    /// "X": the field keeps its focus, its text and its caret through the move, the key goes to row a alone, and
    /// only row a's view model row receives edits.
    private func checkTypingFollowsAMove(
        _ move: String, _ arguments: [String], file: StaticString = #filePath, line: UInt = #line
    ) {
        launch("accept", ["-rows"] + arguments)
        focus(row("a"))
        type("ab", into: row("a"), file: file, line: line)
        waitForRows("field=ab caret=2", rows: "a:ab,b:,c:", file: file, line: line)
        app.buttons["caret1"].tap()
        waitForRows("field=ab caret=1", rows: "a:ab,b:,c:", file: file, line: line)
        app.buttons[move].tap()
        expectFocus(row("a"), "row a after the move", file: file, line: line)
        waitForRows("field=ab caret=1", rows: "b:,c:,a:ab", file: file, line: line)
        // Typed into the app, so the key goes to whichever field has focus. It lands inside the text, which `type`
        // does not check.
        app.typeText("X")
        waitForRows("field=aXb caret=2", rows: "b:,c:,a:aXb", file: file, line: line)
        XCTAssertEqual(typedProposals(), ["a=a", "a=ab", "a=aXb"], file: file, line: line)
        XCTAssertEqual(row("b").value as? String, "Answer", file: file, line: line)
        XCTAssertEqual(row("c").value as? String, "Answer", file: file, line: line)
    }

    func testTypingFollowsAPlainMoveOfTheRowInAList() {
        checkTypingFollowsAMove("movePlain", [])
    }

    func testTypingFollowsAnAnimatedMoveOfTheRowInAList() {
        checkTypingFollowsAMove("move", [])
    }

    func testTypingFollowsAPlainMoveOfTheRowInAStack() {
        checkTypingFollowsAMove("movePlain", ["-stack"])
    }

    func testTypingFollowsAnAnimatedMoveOfTheRowInAStack() {
        checkTypingFollowsAMove("move", ["-stack"])
    }

    /// Under upper case, "a" typed into row a, and row a moved to the end one main-queue turn after the key, inside
    /// the hold of its answer: the field keeps its focus, shows the settled "A", and "b" typed after it gives "AB"
    /// in row a alone.
    private func checkAMoveInsideAHold(_ arguments: [String], file: StaticString = #filePath, line: UInt = #line) {
        launch("uppercase", ["-rows"] + arguments)
        focus(row("a"))
        app.buttons["moveOnKey"].tap()
        type("a", into: row("a"), file: file, line: line)
        expectFocus(row("a"), "row a after the move", file: file, line: line)
        waitForRows("field=A caret=1", rows: "b:,c:,a:A", file: file, line: line)
        type("b", into: app, file: file, line: line)
        waitForRows("field=AB caret=2", rows: "b:,c:,a:AB", file: file, line: line)
        XCTAssertEqual(typedProposals(), ["a=a", "a=Ab"], file: file, line: line)
    }

    func testAMoveInsideAHoldKeepsTheFieldInAList() {
        checkAMoveInsideAHold([])
    }

    func testAMoveInsideAHoldKeepsTheFieldInAStack() {
        checkAMoveInsideAHold(["-stack"])
    }

    /// Under upper case, "abc" typed fast into row a: the field shows "ABC" while editing, and the view model received
    /// each key once, in row a alone, whatever case each was typed in (see `checkKeysAfterARelease`).
    func testAnUppercasedAnswerShowsWhileEditingARowAndFastTypingLosesNothing() {
        launch("uppercase", ["-rows"])
        focus(row("a"))
        type("abc", into: row("a"))
        waitForRows("field=ABC caret=3", rows: "a:ABC,b:,c:")
        XCTAssertEqual(typedProposals().map { $0.lowercased() }, ["a=a", "a=ab", "a=abc"])
    }

    /// Under upper case, "b" typed into row a between the "A" and the "C" of "AC": the field shows "ABC" with the
    /// caret after the "B", and the view model received each key once, in row a alone. The caret is kept because the
    /// binding reads the row's settled value straight after the edit; a binding that read the row as drawn would
    /// record the text from before the edit as the settled value, and the caret would go to the end.
    func testAnUppercasedKeyInTheMiddleOfARowKeepsTheCaretAfterIt() {
        launch("uppercase", ["-rows"])
        focus(row("a"))
        type("ac", into: row("a"))
        waitForRows("field=AC caret=2", rows: "a:AC,b:,c:")
        app.buttons["caret1"].tap()
        waitForRows("field=AC caret=1", rows: "a:AC,b:,c:")
        // Typed into the app, as the key lands inside the text, which `type` does not check.
        app.typeText("b")
        waitForRows("field=ABC caret=2", rows: "a:ABC,b:,c:")
        XCTAssertEqual(typedProposals().map { $0.lowercased() }, ["a=a", "a=ac", "a=abc"])
    }

    /// "1" typed after "ab" in row a is refused: the field shows "ab" while editing, and "c" after it gives "abc".
    func testARefusedEditShowsWhileEditingARow() {
        launch("refuseDigits", ["-rows"])
        focus(row("a"))
        row("a").typeText("ab")
        row("a").typeText("1")
        waitForRows("field=ab caret=2", rows: "a:ab,b:,c:")
        row("a").typeText("c")
        waitForRows("field=abc caret=3", rows: "a:abc,b:,c:")
        XCTAssertEqual(typedProposals(), ["a=a", "a=ab", "a=ab1", "a=abc"])
    }

    /// The color the focused field draws its text in, read in the app after a tap of `Read color`: `red`, `primary`,
    /// or `no field`. The read updates its own label and nothing of the rows, so it does not make a field draw a
    /// style it had not drawn.
    private func colorRead() -> String {
        app.buttons["readColor"].tap()
        return app.staticTexts["rowsColor"].label
    }

    /// Waits up to fifteen seconds for the focused field to draw its text in `color`, and checks it on one reading
    /// after the wait.
    private func waitForColor(_ color: String, _ message: String, file: StaticString = #filePath, line: UInt = #line) {
        let deadline = Date().addingTimeInterval(15)
        var read = colorRead()
        while read != color, Date() < deadline {
            usleep(100_000)
            read = colorRead()
        }
        XCTAssertEqual(read, color, "\(message); UIKit edits \(keysLabel.label)", file: file, line: line)
    }

    /// A row's text is red while it holds a digit, by a modifier that reads the row (`-style`). "a", "1" and a
    /// backspace typed into row a: the focused field draws "a1" in red and "a" in the primary color again, without
    /// losing focus, and the view model received each key once. Every edit here settles as typed, so nothing is held:
    /// the field draws the style because the wrapper has SwiftUI read again after each edit.
    private func checkAStyleFromTheModelShowsWhileEditing(
        _ style: String, file: StaticString = #filePath, line: UInt = #line
    ) {
        launch("accept", ["-rows", "-style", style])
        focus(row("a"))
        type("a", into: row("a"))
        waitForColor("primary", "'a' holds no digit", file: file, line: line)
        type("1", into: row("a"))
        waitForColor("red", "'a1' holds a digit, and the field has focus", file: file, line: line)
        row("a").typeText(XCUIKeyboardKey.delete.rawValue)
        waitForColor("primary", "'a' holds no digit again, and the field has focus", file: file, line: line)
        waitForRows("field=a caret=1", rows: "a:a,b:,c:", file: file, line: line)
        XCTAssertEqual(typedProposals(), ["a=a", "a=a1", "a=a"], file: file, line: line)
    }

    func testAStyleFromTheModelInTheWrappedContentShowsWhileEditingARow() {
        checkAStyleFromTheModelShowsWhileEditing("inside")
    }

    func testAStyleFromTheModelOnTheWrapperShowsWhileEditingARow() {
        checkAStyleFromTheModelShowsWhileEditing("outside")
    }

    /// The same style on a field with no wrapper: the focused field goes on drawing "a1" in the color from before
    /// the key (measured on iOS 17.5 and 27.2), and draws it in red at the next update of its view, which `Read rows`
    /// causes. The first check is an expected failure that need not fail, so a system that draws the style at once
    /// passes too; the second is what the wrapper's read relies on.
    func testOnAPlainBindingAStyleFromTheModelShowsAtTheNextUpdateOfTheField() {
        launch("accept", ["-rows", "-style", "plain"])
        focus(row("a"))
        type("a", into: row("a"))
        type("1", into: row("a"))
        usleep(1_000_000)
        let options = XCTExpectedFailure.Options()
        options.isStrict = false
        XCTExpectFailure("A focused plain field keeps the style from before the key.", options: options) {
            XCTAssertEqual(colorRead(), "red")
        }
        _ = rowsRead()
        waitForColor("red", "the rows were drawn again")
    }

    /// The view model replaces the focused row's text with "Server": the field shows it at once, keeps its focus, and
    /// typing goes on from it.
    func testTheViewModelReplacingTheFocusedRowShowsAndTypingGoesOnFromIt() {
        launch("accept", ["-rows"])
        focus(row("a"))
        type("ab", into: row("a"))
        app.buttons["replace"].tap()
        waitForRows("field=Server caret=6", rows: "a:Server,b:,c:")
        expectFocus(row("a"), "row a after the replace")
        type("X", into: app)
        waitForRows("field=ServerX caret=7", rows: "a:ServerX,b:,c:")
        XCTAssertEqual(typedProposals(), ["a=a", "a=ab", "a=ServerX"])
    }

    /// Row a is removed while its field has focus: no field has focus after it, and the view model receives nothing
    /// more. A row added back with the key a starts from the view model's text, "New", and typing goes on from it.
    func testARowRemovedWhileFocusedSendsNothingMoreAndOneAddedBackStartsFromTheModel() {
        launch("accept", ["-rows"])
        focus(row("a"))
        type("ab", into: row("a"))
        app.buttons["remove"].tap()
        XCTAssertTrue(row("a").waitForNonExistence(timeout: 15))
        waitForRows("no field", rows: "b:,c:")
        XCTAssertEqual(typedProposals(), ["a=a", "a=ab"])
        app.buttons["add"].tap()
        waitFor(row("a"), toShowRow: "New")
        focus(row("a"))
        app.typeText("x")
        waitForRows("field=Newx caret=4", rows: "a:Newx,b:,c:")
        // On iOS 17.5 the tap that focuses the new row's field sets its binding with the text it shows, "New", which
        // changes nothing; on 27.2 it did not.
        XCTAssertEqual(typedProposals().filter { $0 != "a=New" }, ["a=a", "a=ab", "a=Newx"])
    }

    /// Under upper case, "abc" typed into row a in one go, and row a removed one main-queue turn after the "a", inside
    /// the hold of its answer. Nothing orders the removal against the keys after the "a": a key that comes before it
    /// is an edit of row a, which still exists, and one that comes after it can still reach the removed row's field,
    /// whose binding SwiftUI then sets (on iOS 27.2 UIKit's edits were `a|ab` in some runs and `a|ab|abc` in others).
    /// So the view model must receive no edit for the gone row, the edits it received must be a prefix of those of
    /// the three keys, whatever case each was typed in (see `checkKeysAfterARelease`), and rows b and c must be
    /// untouched. A binding that does not drop a set for a gone row fails whenever a key reaches the removed field;
    /// `aGoneRowGivesItsLastDrawnValueAndDropsASet` in the SwiftUI library's tests checks the drop every time. The keys
    /// are typed once, not through `type`, as those after the removal cannot be typed again.
    func testARowRemovedInsideAHoldSendsNothingMore() {
        launch("uppercase", ["-rows"])
        focus(row("a"))
        app.buttons["removeOnKey"].tap()
        row("a").typeText("abc")
        XCTAssertTrue(row("a").waitForNonExistence(timeout: 15))
        waitForRows("no field", rows: "b:,c:")
        // Past several holds, so a set the hold's end could make has been made.
        usleep(500_000)
        let read = rowsRead()
        let message = "proposals \(read.proposals); UIKit edits \(keysLabel.label)"
        let proposals = read.proposals.split(separator: "|").map(String.init)
        XCTAssertEqual(proposals.filter { $0.hasPrefix("gone ") }, [], message)
        // The tap that focuses the field may set "" first.
        let edits = proposals.filter { !$0.hasSuffix("=") }.map { $0.lowercased() }
        let keys = ["a=a", "a=ab", "a=abc"]
        XCTAssertFalse(edits.isEmpty, message)
        XCTAssertEqual(edits, Array(keys.prefix(edits.count)), message)
        XCTAssertEqual(read.rows, "b:,c:", message)
    }

    /// Waits up to fifteen seconds for the row field `element` to show `value`, and checks it on one reading after.
    private func waitFor(
        _ element: XCUIElement, toShowRow value: String, file: StaticString = #filePath, line: UInt = #line
    ) {
        let shown = XCTNSPredicateExpectation(predicate: NSPredicate(format: "value == %@", value), object: element)
        _ = XCTWaiter.wait(for: [shown], timeout: 15)
        XCTAssertEqual(element.value as? String, value, "rows \(rowsRead().rows)", file: file, line: line)
    }

    // MARK: Focus

    /// Types "b" between the two letters `element` shows, upper-cased by the view model, and checks that `settled`
    /// shows with the caret after the "B". Only a view that took the field, which it finds by asking the application,
    /// keeps the caret there: without it the answer shows all the same, 50 ms later, and SwiftUI's
    /// write puts the caret at the end, at 3.
    private func checkAKeyInTheMiddleKeepsTheCaret(
        in element: XCUIElement, settled: String, file: StaticString = #filePath, line: UInt = #line
    ) {
        app.buttons["caret1"].tap()
        element.typeText("b")
        waitFor(element, toShow: settled, file: file, line: line)
        XCTAssertTrue(
            state().hasPrefix("field=\(settled) caret=2 marked=false"), app.staticTexts["state"].label, file: file,
            line: line)
    }

    /// A wrapped field focused as its screen appears, before any key: the caret is kept where a key was typed.
    func testAFieldFocusedAsTheScreenAppearsShowsAnUppercasedAnswer() {
        launch("uppercase", ["-focusOnAppear"])
        let subtitle = app.textFields["subtitle"]
        let focused = XCTNSPredicateExpectation(
            predicate: NSPredicate(format: "hasKeyboardFocus == true"), object: subtitle)
        XCTAssertEqual(XCTWaiter.wait(for: [focused], timeout: 15), .completed)
        type("ac", into: subtitle)
        waitFor(subtitle, toShow: "AC")
        checkAKeyInTheMiddleKeepsTheCaret(in: subtitle, settled: "ABC")
    }

    /// Each field kind, left and focused again while it holds text: the caret is kept where the next key was typed.
    func testAFieldFocusedAgainWithTextShowsAnUppercasedAnswerInEachKind() {
        for kind in [[], ["-vertical"], ["-search"]] {
            launch("uppercase", kind)
            let element = kind.contains("-search") ? app.searchFields.firstMatch : field
            focus(element)
            type("ac", into: element)
            waitFor(element, toShow: "AC")
            app.buttons["done"].tap()
            focus(element)
            checkAKeyInTheMiddleKeepsTheCaret(in: element, settled: "ABC")
        }
    }

    /// Each field kind, with an observer the app registered first typing "x" as the field begins editing. The answer to
    /// each key shows, and the caret is kept where a later one was typed.
    func testAKeyTypedByCodeAsTheFieldTakesFocusShowsItsAnswerInEachKind() {
        for kind in [[], ["-vertical"], ["-search"]] {
            launch("uppercase", kind + ["-insertOnFocus"])
            let element = kind.contains("-search") ? app.searchFields.firstMatch : field
            focus(element)
            waitFor(element, toShow: "X")
            element.typeText("y")
            waitFor(element, toShow: "XY")
            XCTAssertTrue(state().hasPrefix("field=XY caret=2 marked=false"), app.staticTexts["state"].label)
            checkAKeyInTheMiddleKeepsTheCaret(in: element, settled: "XBY")
        }
    }

    /// Two windows each keep a focused field with the same text. The first field is left and focused again, so its view
    /// has let go of it, and is not typed into before the user goes to the second window. UIKit posts no begin-editing
    /// notification on the return: the library asks the application which field has focus, so the view takes the field
    /// at the next key, and the caret is kept where that key was typed.
    func testAFieldReturnedToInAnotherWindowKeepsTheCaret() {
        launch("uppercase", ["-twoWindows"])
        focus()
        type("ac", into: field)
        waitFor(field, toShow: "AC")
        app.buttons["done"].tap()
        focus()
        let second = app.textFields["second"]
        focus(second)
        type("ac", into: second)
        waitFor(second, toShow: "AC")
        // The first field still has the focus of its window: the tap only makes that window the key one again.
        field.tap()
        checkAKeyInTheMiddleKeepsTheCaret(in: field, settled: "ABC")
        XCTAssertEqual(second.value as? String, "AC")
    }
}
