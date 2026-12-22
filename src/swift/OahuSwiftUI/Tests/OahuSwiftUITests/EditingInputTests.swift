@testable import OahuSwiftUI
import Foundation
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

    @Test func nothingIsEditedBeforeABegin() {
        #expect(tracker().current == nil)
    }

    @Test func theInputThatBeganIsTheAnswerWhileFocused() {
        let tracker = tracker()
        let input = Input()
        tracker.began(input)
        #expect(tracker.current === input)
        input.isFocused = false
        #expect(tracker.current == nil)
    }

    @Test func anEndOfTheInputClearsIt() {
        let tracker = tracker()
        let input = Input()
        tracker.began(input)
        tracker.ended(input)
        #expect(tracker.current == nil)
    }

    @Test func theLastBeginWinsAndAnEndOfAnotherInputLeavesIt() {
        let tracker = tracker()
        let first = Input()
        let second = Input()
        tracker.began(first)
        tracker.began(second)
        #expect(tracker.current === second)
        tracker.ended(first)
        #expect(tracker.current === second)
    }

    // UIKit posts no begin when the user returns to a window whose field kept its focus: a limit the type states.
    @Test func aReturnToAFieldThatKeptItsFocusIsFoundOnlyOnceItBeginsAgain() {
        let tracker = tracker()
        let first = Input()
        let second = Input()
        tracker.began(first)
        tracker.began(second)
        #expect(tracker.current === second)
        tracker.ended(second)
        #expect(tracker.current == nil)
        tracker.began(first)
        #expect(tracker.current === first)
    }

    @Test func anAppExtensionIsKnownByItsBundle() {
        let app = URL(fileURLWithPath: "/Applications/Notes.app", isDirectory: true)
        let share = app.appendingPathComponent("PlugIns/Share.appex", isDirectory: true)
        #expect(EditingInput.inAppExtension(bundle: share))
        #expect(!EditingInput.inAppExtension(bundle: app))
        #expect(!EditingInput.inAppExtension())
    }

    @Test func aFreedInputIsNotTheAnswer() {
        let tracker = tracker()
        var input: Input? = Input()
        tracker.began(input!)
        input = nil
        #expect(tracker.current == nil)
    }

    #if os(iOS)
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
        let shared = EditingInput.shared
        #expect(field.becomeFirstResponder())
        #expect(shared.current === field)
        #expect(view.becomeFirstResponder())
        #expect(shared.current === view)
        #expect(field.becomeFirstResponder())
        #expect(shared.current === field)
        #expect(field.resignFirstResponder())
        #expect(shared.current == nil)
        #expect(view.becomeFirstResponder())
        #expect(shared.current === view)
        #expect(view.resignFirstResponder())
        #expect(shared.current == nil)
    }

    // As in an app extension, and as in an app without its application object, which this test process has not. The
    // answer of an application is tested in the text-editing harness, an app.
    @available(iOS 17, *)
    @Test(arguments: [true, false])
    func settledTextWithNoApplicationFindsTheFieldBeingEdited(inAppExtension: Bool) {
        let (window, field, _) = window()
        defer {
            window.endEditing(true)
            window.isHidden = true
        }
        let settled = SettledText(inAppExtension: inAppExtension)
        #expect(settled.focusedInput() == nil)
        #expect(field.becomeFirstResponder())
        #expect(settled.focusedInput()?.identity == ObjectIdentifier(field))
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
        let shared = EditingInput.shared
        #expect(search.becomeFirstResponder())
        #expect(shared.current === search)
        #expect(search.resignFirstResponder())
        #expect(shared.current == nil)
    }
    #endif
}
