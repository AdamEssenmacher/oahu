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
/// time they become the first responder. A text input of another kind reports nothing, and is never the answer.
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
