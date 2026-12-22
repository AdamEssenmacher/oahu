#if canImport(UIKit)
import UIKit
#endif

/// The text inputs being edited now, found from UIKit's begin-editing and end-editing notifications instead of by
/// asking the application for its first responder, which an app extension cannot reach (`UIApplication.shared` is
/// unavailable there).
///
/// The rule: an input is held, weakly, from its begin until its end, and is one of the answers while it exists and is a
/// first responder. There can be several: each window keeps its own first responder, and UIKit posts no new begin when
/// the user returns to a window. So this does not say which of them the user is typing into. `SettledText` finds that
/// out: of the answers that hold the text SwiftUI set, it takes the one that reports a change of its text in that
/// main-queue turn. Whether an input's window is key does not tell either: with two scenes on an iPad, each scene's
/// window was key, and the fields in both were first responders (measured on iOS 27.2, where one scene covered the
/// other).
///
/// Where that differs from asking UIKit for the first responder:
/// - A text input that is neither a `UITextField` nor a `UITextView`, such as a custom `UITextInput`, reports
///   nothing and is never an answer, so `OahuSettled` never takes it as its field and holds by its timer alone, as
///   on macOS. Asking UIKit found it.
/// - The begin comes late. As a field takes focus, SwiftUI sets the binding with the field's text once or twice before
///   UIKit posts the field's begin, 1 to 27 ms later, in the same main-queue turn (measured on iOS 17.5, 18.6 and 27.2
///   for `TextField`, `TextField(axis: .vertical)` and `.searchable`, focused by a tap or by code, and a `TextField`
///   also focused as its screen appears). At those sets the field is no answer, where asking UIKit gave it. Those
///   sets change no text, so the field reports no change in that turn and the view takes nothing either way; it takes
///   its field at the next set, the first key. The one sequence measured to differ: code that changes the field's text
///   in the focus turn before the begin reaches this tracker, such as an observer of the begin registered before the
///   first `OahuSettled` view (the text-editing harness's `-insertOnFocus`). Asking UIKit took the field at that
///   change; here the view takes it at the next set, and until then a hold that change starts ends by its timer alone:
///   it does not wait for marked text, nor keep the caret where the settled value is written. With the field's answer
///   shown as expected on all three versions in that harness, this was accepted.
///
/// Not measured: two scenes visible side by side, and a field in an app extension's window.
///
/// The type knows no UIKit, so `swift test` can drive the rule; `EditingInput.shared` feeds it UIKit's notifications.
@MainActor
final class EditingInput {
    private struct Held {
        weak var input: AnyObject?
    }

    private var held: [Held] = []
    private let isFocused: @MainActor (AnyObject) -> Bool

    /// `isFocused` tells whether an input is a first responder now.
    init(isFocused: @escaping @MainActor (AnyObject) -> Bool) {
        self.isFocused = isFocused
    }

    /// `input` began editing.
    func began(_ input: AnyObject) {
        ended(input)
        held.append(Held(input: input))
    }

    /// `input` ended editing. The inputs freed since are let go too.
    func ended(_ input: AnyObject) {
        held.removeAll { $0.input == nil || $0.input === input }
    }

    /// The inputs being edited now: those that began and have not ended, exist and are first responders, in the order
    /// they began.
    var current: [AnyObject] {
        held.compactMap(\.input).filter { isFocused($0) }
    }
}

#if canImport(UIKit)
extension EditingInput {
    /// The tracker of UIKit's text fields and text views. It starts observing when it is first read: `SettledText`
    /// reads it as it is made, which is when an `OahuSettled` view is made, before the content it wraps, and with it
    /// any field of that content, exists, so before that field can begin editing.
    static let shared: EditingInput = {
        let tracker = EditingInput { ($0 as? UIResponder)?.isFirstResponder ?? false }
        let center = NotificationCenter.default
        // `UISearchTextField`, the field of `.searchable`, is a `UITextField` and posts the text field's
        // notifications. A text input of another kind posts neither pair, and is never an answer.
        let notifications: [(Notification.Name, began: Bool)] = [
            (UITextField.textDidBeginEditingNotification, true),
            (UITextView.textDidBeginEditingNotification, true),
            (UITextField.textDidEndEditingNotification, false),
            (UITextView.textDidEndEditingNotification, false),
        ]
        for (name, began) in notifications {
            // The observers stay for the life of the process, as the tracker does.
            _ = center.addObserver(forName: name, object: nil, queue: nil) { notification in
                guard let input = notification.object as? UIResponder & UITextInput else { return }
                let object = ObjectReference(input)
                MainActor.assumeIsolated {
                    guard let input = object.value else { return }
                    if began { tracker.began(input) } else { tracker.ended(input) }
                }
            }
        }
        return tracker
    }()
}

/// Carries the object of a notification UIKit posts on the main thread into the main actor's isolation.
private struct ObjectReference: @unchecked Sendable {
    weak var value: (UIResponder & UITextInput)?

    init(_ value: UIResponder & UITextInput) {
        self.value = value
    }
}
#endif
