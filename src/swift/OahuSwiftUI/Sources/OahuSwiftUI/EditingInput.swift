#if canImport(UIKit)
import UIKit
#endif

/// The text input being edited now, found from UIKit's begin-editing and end-editing notifications instead of by
/// asking the application for its first responder, which an app extension cannot reach (`UIApplication.shared` is
/// unavailable there).
///
/// The rule: the input that last began editing is held, weakly, until that same input ends editing. An end of
/// another input leaves it, so that the order in which a move of focus from one field to another reports the old
/// field's end and the new one's begin does not matter. It is the answer while it still exists and is the first
/// responder; otherwise there is none. So the answer is the first responder whenever the first responder is a text
/// input that reported its begin, which a `UITextField` (a `.searchable` field included) and a `UITextView` do each
/// time they become the first responder.
///
/// Where that differs from asking UIKit for the first responder:
/// - A text input that is neither a `UITextField` nor a `UITextView`, such as a custom `UITextInput`, reports
///   nothing and is never the answer, so `OahuSettled` never takes it as its field and holds by its timer alone, as
///   on macOS. Asking UIKit found it.
/// - The begin comes late. As a field takes focus, SwiftUI sets the binding with the field's text once or twice before
///   UIKit posts the field's begin, 1 to 27 ms later, in the same main-queue turn (measured on iOS 17.5, 18.6 and 27.2
///   for `TextField`, `TextField(axis: .vertical)` and `.searchable`, focused by a tap or by code, and a `TextField`
///   also focused as its screen appears). At those sets the answer is none, where asking UIKit gave the field. Those
///   sets change no text, so the field reports no change in that turn and the view takes nothing either way; it takes
///   its field at the next set, the first key. The one sequence measured to differ: code that changes the field's text
///   in the focus turn before the begin reaches this tracker, such as an observer of the begin registered before the
///   first `OahuSettled` view (the text-editing harness's `-insertOnFocus`). Asking UIKit took the field at that
///   change; here the view takes it at the next set, and until then a hold that change starts ends by its timer alone:
///   it does not wait for marked text, nor keep the caret where the settled value is written. With the field's answer
///   shown as expected on all three versions in that harness, this was accepted.
/// - With several windows or scenes, asking UIKit gave the first responder it sends actions to; this gives the input
///   that began editing last. The two were not compared.
///
/// The type knows no UIKit, so `swift test` can drive the rule; `EditingInput.shared` feeds it UIKit's notifications.
@MainActor
final class EditingInput {
    private weak var input: AnyObject?
    private let isFocused: @MainActor (AnyObject) -> Bool

    /// `isFocused` tells whether an input is the first responder now.
    init(isFocused: @escaping @MainActor (AnyObject) -> Bool) {
        self.isFocused = isFocused
    }

    /// `input` began editing.
    func began(_ input: AnyObject) {
        self.input = input
    }

    /// `input` ended editing.
    func ended(_ input: AnyObject) {
        if self.input === input { self.input = nil }
    }

    /// The input being edited now: the last that began and has not ended, while it exists and is the first responder.
    var current: AnyObject? {
        guard let input, isFocused(input) else { return nil }
        return input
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
        // notifications. A text input of another kind posts neither pair, and is never the answer.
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
