import SwiftUI

/// Gives a text control a binding that shows the view model's settled value while the user types, without losing
/// what was typed or breaking a composition.
///
/// Wrap the control that takes the binding, and bind it to the closure's argument:
///
/// ```swift
/// OahuSettled($model.title) { TextField("Title", text: $0) }
/// OahuSettled($model.notes) { TextField("Notes", text: $0, axis: .vertical) }
/// OahuSettled($model.pin) { SecureField("PIN", text: $0) }
/// OahuSettled($model.body) { TextEditor(text: $0) }
/// OahuSettled($model.query) { List(model.results) { Text($0.name) }.searchable(text: $0) }
/// ```
///
/// A focused SwiftUI text field draws a value given during its own edit only when editing ends, and before iOS 18 not
/// even then. It draws a value given after it has drawn what was typed. So when the view model settles an edit on a
/// different value, this view has the field show what was typed for a short hold, then the settled value. Any
/// binding works; with one that is not an Oahu editable, the settled value is the one the binding gives back.
///
/// The model. SwiftUI reads the binding to know what to show, and sets it with the field's text after each change.
/// The view keeps, in its own state: what the field is given while held, the last proposal while the field is given
/// that text, and the field it was typed into.
///
/// - SwiftUI sets text T, and T equals the last proposal P, which the field has been given ever since: T is not
///   proposed again. SwiftUI sets the binding twice for one keystroke, so this sends one edit per keystroke. The
///   record of P lasts only while the field is given P: once it is given another text (a settled value that
///   differs, a change from the view model, another binding's value), a set of P is a new edit. The truth table is
///   on `SettledText.set`.
/// - SwiftUI sets T otherwise: T goes to the model, which runs the edit; the model settles on S before the set
///   returns. If S equals T, nothing is held: the field shows T, which is the model's value, and the caret stays
///   where it is. If S differs, the field is given T until the hold ends, 50 ms after the last set; then it is given
///   S, and SwiftUI replaces the text, with the caret at the end. A set not proposed starts a new hold too when S
///   differs, as the field has just drawn T.
/// - A second keystroke during a hold: the field's text is the held text plus the key, and that is proposed. After a
///   refused edit, a key typed within the hold is proposed on top of the refused text, so the view model refuses it
///   too and the field ends showing the settled value: the key is lost. A cut or a dropped character loses nothing.
///   Typed after the hold, the same key is a new edit, and reaches the view model.
/// - The view's field reports a change of its text (see "Which field is this view's" below) that SwiftUI did not
///   set: its text is neither the last proposal nor the model's value. It is an edit all the same, proposed and held
///   as a set's text would be, and SwiftUI is told to read the binding again. Keys that reach the field just after a
///   release, while SwiftUI has read the settled value and not yet given it to the field, are not set, and that
///   later write of the settled value replaced them; read again, SwiftUI gives the field the held text instead
///   (measured on iOS 27.2 with the main thread kept busy after the first key). A text SwiftUI set was proposed by
///   that set, which comes before the report, and is not proposed again; a text equal to the model's value changes
///   nothing, so a write of that value is never taken for an edit.
/// - The view model changes the value by itself: the field is given the new value at once, except during a hold,
///   which shows it when it ends, and during a composition.
/// - The field has marked text (an input method is composing): it is given its own text, so no value, settled or
///   from the view model, is pushed into the composition, which would end it. A hold that ends while the field
///   composes goes on, and is checked again every 50 ms; so is a view-model change. It ends at the first check that
///   finds the marked text gone or the field no longer focused, or when the view leaves the hierarchy; then the
///   field is given the model's value. A commit that sets a new text is proposed, and the field ends showing what
///   the model settled. A composition can last minutes; nothing is lost by waiting, as the model holds the value
///   throughout.
/// - After each release, 50 ms later, the view looks at its field again. If it is still focused, does not compose and
///   shows other text than the model's value, the field did not take the value: a commit of the text as last marked
///   sets nothing, so the release can come too soon after the field's own edit. The view then gives the field its own
///   text and, 50 ms later, the value again, as for an edit; at most three releases in all until the next set.
/// - The view leaves the hierarchy: its state is forgotten, and a hold or check still due does nothing. Shown again,
///   the field reads the model.
/// - An edit made while the model applies another message (from code a change runs): the model gives the old
///   value until the apply finishes, so S reads as different and T is held; when the hold ends the field is given
///   the value the apply left. If that is T, the field was given T throughout, so a later set of T is not proposed
///   again.
/// - The view is reused for another binding: nothing ties its state to the binding. When the field is given the new
///   binding's value, the record of the last proposal ends, so a text set for the new binding is proposed to it. A
///   hold for the earlier binding shows its text for at most 50 ms. Give the view an `.id` of the model to start
///   afresh.
///
/// Every path ends with the field showing the model's value: a hold ends by its timer unless the field composes, a
/// composition ends by the user, by focus or with the view, and a release the field did not take is made again.
///
/// Which field is this view's. A binding does not know its field, but when SwiftUI sets the binding because the user
/// changed the text, the field being edited is UIKit's first responder at that moment, and UIKit reports the change:
/// a text field or view posts its text-did-change notification after SwiftUI's sets for that edit and before the
/// next main-queue turn, for typing and for marked text alike (measured on iOS 17.5, 18.6 and 27.2, for `TextField`,
/// `TextField(axis: .vertical)` and `.searchable`). A text put by code posts none. So at each set the first
/// responder, if its whole text is the text set, becomes a candidate, and becomes the view's field, held weakly, when
/// it posts that notification in the same turn; otherwise it is dropped at the next turn. It is asked nothing before
/// then, and the notification comes in the same call as the edit, before any read or check. From then on the view
/// asks its field, while it is still the first responder, whether it has marked text and what text it shows. A field
/// elsewhere on the screen, in the same list, the navigation bar, a sheet or another screen, is not this view's
/// unless its own edit made a set of this view's binding; the one exception is a set of this view's binding by code,
/// of the very text that field's edit gave it, during the call that reports that edit.
/// - A set by code, such as a clear button in the wrapped content or `onSubmit`, writing through this view's
///   binding: no input reported a change, so the view takes no field, even when the focused input holds the same
///   text, and holds by its timer alone, as on macOS. Nothing is needed from the app: such a set is proposed like
///   any other, and the view keeps the field it had, if it is still focused.
/// - A set whose text the first responder does not hold: no field is taken, as above.
/// - The field loses focus or is freed: the view forgets it at its next look, and has no field until the next set
///   from one. Focused again, the field is the view's again only once it sets the binding.
/// - The view leaves the hierarchy: it forgets its field with the rest of its state.
/// - SwiftUI reuses a field for another wrapped view, as a list does with its cells: a field that lost focus on the
///   way is forgotten already, and the next set from it makes it the new view's field. Only a field reused while it
///   keeps focus, and before the view looked at it, is still counted by the earlier view: it then waits for a
///   composition there, or gives it its own text for 50 ms at a release, at most three times; nothing is lost, and
///   each view ends showing its model's value.
/// - A view whose field has never set its binding has no field and holds nothing back: a change from the view model
///   shows at once.
/// On macOS, where there is no UIKit, the view has no field: nothing composes, and a hold ends by its timer.
@available(macOS 14, iOS 17, *)
public struct OahuSettled<Content: View>: View {
    private let text: Binding<String>
    private let content: (Binding<String>) -> Content
    @State private var settled = SettledText()

    /// Wraps the control `content` makes, which shows `text` through the binding it is given.
    public init(_ text: Binding<String>, @ViewBuilder content: @escaping (Binding<String>) -> Content) {
        self.text = text
        self.content = content
    }

    public var body: some View {
        let settled = settled
        content(shown())
            .onDisappear { settled.reset() }
    }

    /// The binding the control is given, after telling the view's state which binding it shows.
    private func shown() -> Binding<String> {
        let settled = settled
        let text = text
        settled.binding = (read: { text.wrappedValue }, propose: { text.wrappedValue = $0 })
        return Binding<String>(
            get: { settled.read(text.wrappedValue) },
            set: { typed in
                settled.set(typed, read: { text.wrappedValue }, propose: { text.wrappedValue = $0 })
            })
    }
}
