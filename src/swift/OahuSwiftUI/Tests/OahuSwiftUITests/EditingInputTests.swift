@testable import OahuSwiftUI
import Testing

#if os(iOS)
import UIKit
#endif

/// The rule `EditingInput` follows, with inputs whose focus the test sets, and on iOS with UIKit's own text fields
/// and text views posting their notifications.
@MainActor
struct EditingInputTests {
    final class Input {
        var isFocused = true
    }

    private func tracker() -> EditingInput {
        EditingInput { ($0 as? Input)?.isFocused ?? false }
    }

    /// Whether the inputs being edited are `expected`, in that order.
    private func edited(_ tracker: EditingInput, are expected: [Input]) -> Bool {
        tracker.current.map(ObjectIdentifier.init) == expected.map(ObjectIdentifier.init)
    }

    @Test func nothingIsEditedBeforeABegin() {
        #expect(tracker().current.isEmpty)
    }

    @Test func theInputThatBeganIsTheAnswerWhileFocused() {
        let tracker = tracker()
        let input = Input()
        tracker.began(input)
        #expect(edited(tracker, are: [input]))
        input.isFocused = false
        #expect(tracker.current.isEmpty)
    }

    @Test func anEndOfTheInputClearsIt() {
        let tracker = tracker()
        let input = Input()
        tracker.began(input)
        tracker.ended(input)
        #expect(tracker.current.isEmpty)
    }

    // raf:c56c7084c8: two windows each keep a first responder, and a return to a window posts no new begin.
    @Test func everyInputThatBeganIsAnAnswerUntilItsOwnEnd() {
        let tracker = tracker()
        let first = Input()
        let second = Input()
        tracker.began(first)
        tracker.began(second)
        #expect(edited(tracker, are: [first, second]))
        tracker.ended(second)
        #expect(edited(tracker, are: [first]))
        tracker.ended(first)
        #expect(tracker.current.isEmpty)
    }

    @Test func anInputThatBeginsAgainIsOneAnswer() {
        let tracker = tracker()
        let first = Input()
        let second = Input()
        tracker.began(first)
        tracker.began(second)
        tracker.began(first)
        #expect(edited(tracker, are: [second, first]))
        tracker.ended(first)
        #expect(edited(tracker, are: [second]))
    }

    @Test func aFreedInputIsNotAnAnswer() {
        let tracker = tracker()
        let kept = Input()
        var input: Input? = Input()
        weak let freed = input
        tracker.began(kept)
        tracker.began(input!)
        input = nil
        #expect(freed == nil)
        #expect(edited(tracker, are: [kept]))
    }

    #if os(iOS)
    /// Whether UIKit's tracker has `input`. Other tests' windows may hold inputs of their own meanwhile.
    private func isTracked(_ input: UIView) -> Bool {
        EditingInput.shared.current.contains { $0 === input }
    }

    /// A window with a text field and a text view, either of which the test focuses.
    private func window() -> (UIWindow, UITextField, UITextView) {
        let window = UIWindow(frame: CGRect(x: 0, y: 0, width: 320, height: 480))
        let root = UIViewController()
        let field = UITextField(frame: CGRect(x: 0, y: 0, width: 200, height: 40))
        let view = UITextView(frame: CGRect(x: 0, y: 60, width: 200, height: 80))
        root.view.addSubview(field)
        root.view.addSubview(view)
        window.rootViewController = root
        window.makeKeyAndVisible()
        return (window, field, view)
    }

    @Test func uikitFieldsAndViewsAreTrackedThroughTheirNotifications() {
        let (window, field, view) = window()
        defer {
            window.endEditing(true)
            window.isHidden = true
        }
        _ = EditingInput.shared
        #expect(field.becomeFirstResponder())
        #expect(isTracked(field))
        #expect(view.becomeFirstResponder())
        #expect(isTracked(view))
        #expect(field.becomeFirstResponder())
        #expect(isTracked(field))
        #expect(field.resignFirstResponder())
        #expect(!isTracked(field) && !isTracked(view))
        #expect(view.becomeFirstResponder())
        #expect(isTracked(view))
        #expect(view.resignFirstResponder())
        #expect(!isTracked(field) && !isTracked(view))
    }

    @Test func settledTextFindsTheFieldBeingEdited() {
        let (window, field, _) = window()
        defer {
            window.endEditing(true)
            window.isHidden = true
        }
        let settled = SettledText()
        #expect(!settled.focusedInputs().contains { $0.identity == ObjectIdentifier(field) })
        #expect(field.becomeFirstResponder())
        #expect(settled.focusedInputs().contains { $0.identity == ObjectIdentifier(field) })
    }

    @Test func aSearchFieldIsTracked() {
        let (window, _, _) = window()
        defer {
            window.endEditing(true)
            window.isHidden = true
        }
        let search = UISearchTextField(frame: CGRect(x: 0, y: 160, width: 200, height: 40))
        window.rootViewController?.view.addSubview(search)
        // The tracker observes from its first read, as `SettledText` makes it before its field exists: read after
        // the focus, it missed the begin whenever this test ran before the others that read it.
        _ = EditingInput.shared
        #expect(search.becomeFirstResponder())
        #expect(isTracked(search))
        #expect(search.resignFirstResponder())
        #expect(!isTracked(search))
    }
    #endif
}
