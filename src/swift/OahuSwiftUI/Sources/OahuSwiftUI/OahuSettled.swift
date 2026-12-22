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
/// - SwiftUI sets T otherwise: T goes to the model, which runs the edit; the model settles on S before the set returns.
///   If S equals T, nothing is held: the field shows T, which is the model's value, and the caret stays where it is. If
///   S differs, the field is given T until the hold ends, 50 ms after the last set; then it is given S, and SwiftUI
///   replaces the text, and the view keeps the caret's place in the text that did not change (see the caret, below). A
///   set not proposed starts a new hold too when S differs, as the field has just drawn T. When a hold starts, or the
///   text held changes, SwiftUI is told to read the binding again, so that it records T even from a model that does not
///   notify when it settles on the value it held already, as a native `@Observable` model refusing an edit; without
///   that, such a refusal showed at the second release, about 160 ms after the key, and with it at the first, 53 to 67
///   ms after (iOS 17.5, 18.6 and 27.2).
/// - An edit settled as typed: nothing is held, and 50 ms after the last set SwiftUI is told to read the binding
///   again, which updates the field's view. A focused field did not draw a `foregroundStyle` it was given during its
///   own edit, so a modifier that reads the model, as one that turns a value red when it fails a check, kept the
///   style from before the key until the field's view was next updated, as when focus left it (iOS 17.5 and 27.2);
///   with this read a `TextField` drew the style while the user typed, whether the modifier was in the content or on
///   this view. The read is asked for once, and nothing checks that the field drew the style: this view does not
///   know what its content draws. The read gives the field the text it shows, so nothing is written and the caret
///   stays. A field with no `OahuSettled` has no such read, and draws the style at its next update.
/// - A second keystroke during a hold: the field shows the held text B, so SwiftUI sets B with the key, while the
///   model holds S. The view finds the user's change from B to that text, as one replacement, and makes it to the
///   model's value, read just before, which it proposes: after a refusal of "ab1" over "ab", a "c" proposes "abc", and
///   under upper case "a", "b", "c" typed fast propose "a", "Ab" and "ABc". The set itself is still the text recorded
///   as the last proposal. The field's whole text is proposed instead when it is B, as the user changed nothing of
///   the held text, and when an end of the change has no place in S: when it lies strictly inside the part where B
///   and S differ, as a backspace under upper case of "ab" held over "AB" proposes "a"; and when S only added text to B
///   and the end is where it may have added it, as anywhere in a run of equal characters, where it cannot be told
///   whether the change goes before or after the added text, so a key that brings a refused backspace of "abc" back to
///   "abc" proposes "abc", not "abcc", and "5" typed into an empty field held over "$" proposes "5", not "5$". A change
///   elsewhere is still made to S: "5" at the end of "1234" held over "1,234" proposes "1,2345". A key SwiftUI did not
///   set, which the field reports (see below), is proposed as the field's text, so after a refusal such a key can still
///   be refused with the refused text, and lost. Typed after the hold, a key is a new edit of the value the field
///   shows.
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
/// The caret. SwiftUI writes a value it gives the field through the field's own setter, and UIKit then puts the caret
/// at the end of the text. So from each release until the check 50 ms after it, the next set or report, a reset or the
/// field being forgotten, the view key-value observes its field's `text` and `attributedText`. Just before a write it
/// records the field's text and selection; just after the outermost one (a `UITextView`'s `text` setter calls its
/// `attributedText` setter, so that nothing the outer setter does after the inner one returns undoes it), if the field
/// still has focus, does not compose, shows another text than before, and that text is the value the last edit settled
/// on, it maps each end of the selection from the text before to the text after, and sets the selection there. An end
/// in the common suffix keeps its distance from the end; one in the common prefix stays; one strictly inside the part
/// that changed goes to the end of what replaced it. At the place where the view model only added text, which is in
/// both, a caret or the start of a selection goes after the added text, and the end of a selection stays before it, so
/// a selection never grows over text the user did not select: "ab" all selected, settled as "abc", stays "ab" selected.
/// Where the edit was refused, the model settling on the value it held before, a caret also goes after it anywhere in
/// a run of equal characters the text may have been added in: "bo|ok" giving "b|ok", settled as "book", puts it back
/// between the two "o"s. An accepted edit keeps to the one place: "5|0" typed as "5.|0", settled as "5.00", leaves it
/// after the ".".
/// So a refused backspace of the "c" of "abc" puts the caret back after the "c", "" settled as "$" leaves it after the
/// "$", "12" settled as "12/" after the "/", and a caret at the end of "5", settled as "5.00", goes to the end, as
/// SwiftUI's write alone puts it. Two cases are wrong: a refused forward delete of the "c" of "abcd", with the caret
/// after the "b", gives the same texts and the same caret as a refused backspace from after the "c", so the caret goes
/// after the "c"; and one of the first "o" of "book" puts it between the two "o"s. Only the selection before the edit
/// could tell the two apart, and the view first learns of an edit after it; the backspace is preferred, as it is the
/// key the software keyboard has. And a model that settles "12" as "12/" makes a backspace after the "/" seem to do
/// nothing, as it looks the same as a refused backspace; so it does without the view too. UIKit counts UTF-16 units and
/// the mapping characters; an offset inside a character goes to its start. So "b" typed between the "A" and the "C" of
/// "AC", settled as "ABC", leaves the caret after the "B", and "1" typed into the middle of "ab" and refused leaves it
/// between the "a" and the "b". The observation saw SwiftUI's write of the settled value, and kept the caret, for
/// `TextField`, `TextField(axis: .vertical)`, `SecureField`, `TextEditor` and `.searchable` on iOS 17.5, 18.6 and 27.2;
/// the write came in the turn of the release or a frame later, inside Core Animation's commit. The next main-queue turn
/// and a run-loop observer came before the write in some runs, and a transaction's completion came after the user's
/// next tap; none is used. A write that comes another way, which no observation sees, sets nothing, and the caret goes
/// to the end; nothing else is tried. The value the last edit settled on is recorded when the edit reads it, and not
/// taken from the binding's last read, which a rebound binding replaces. So a write of any other text in the window
/// sets nothing, and replaces the text with the caret at the end, as without the view: a value the view model changes
/// to by itself during the hold or the window, another binding's value when the view is reused for it, and the value
/// left by an apply that finishes after the edit. Outside the window nothing is observed, so a value the view model
/// changes by itself at another time does the same; and a view with no field observes nothing.
///
/// Which field is this view's. A binding does not know its field, but when SwiftUI sets the binding because the user
/// changed the text, the field being edited is a first responder at that moment, and UIKit reports the change: a text
/// field or view posts its text-did-change notification after SwiftUI's sets for that edit and before the next
/// main-queue turn, for typing and for marked text alike (measured on iOS 17.5, 18.6 and 27.2, for `TextField`,
/// `TextField(axis: .vertical)` and `.searchable`). A text put by code posts none. The view finds the first responders
/// without asking the application, which an app extension cannot reach: they are the text fields and text views that
/// posted UIKit's begin-editing notification and have not ended editing, while they are still first responders. There
/// is one in each window at most, and a window keeps its own while the user is in another. A text input of another kind
/// posts no such notification and is never found. UIKit posts a field's begin after the sets SwiftUI makes as it takes
/// focus, so those do not find it (see `EditingInput`). So at each set, each first responder whose whole text is the
/// text set becomes a candidate, and the one that posts its text-did-change notification in the same turn becomes the
/// view's field, held weakly; the others are dropped, and all of them at the next turn if none does. A candidate is
/// asked nothing before then, and the notification comes in the same call as the edit, before any read or check. From
/// then on the view asks its field, while it is still the first responder, whether it has marked text and what text it
/// shows. A field elsewhere on the screen, in the same list, the navigation bar, a sheet or another screen, is not this
/// view's unless its own edit made a set of this view's binding. When two views set from one field in a turn, a report
/// is the later one's; and a report of a field that no longer shows the text set is not of that set. So a proposal can
/// edit another window's field, and each view keeps its own.
///
/// The view and the text are all that tells whose a report is, so three orders give a field to the wrong view. Each
/// needs both views to have the same text in one main-queue turn, and the next set that comes from the field puts it
/// right. The last two need two focused fields, in different windows; the first can come with one:
/// - Set by code: code sets this view's binding to the very text another view's field has just been edited to, after
///   that view's last set and before the field reports the edit. This view takes the field, and the other view, which
///   would otherwise have kept it, loses it.
/// - Unchanged report: a view was set to the text another view's field shows, and in the same turn that field reports a
///   change that SwiftUI does not set, still showing that text. The view that was set takes the field, or its own view
///   forgets it.
/// - Late report: two fields are edited to the same text and the one set last reports last. No edit does this, as a
///   field reports in the call that sets its view.
///
/// With one window there is a cost too: when other code changes the field's text between SwiftUI's set and the field's
/// report, a view that has no field yet does not take it at that key. It takes it at the next key whose text is not
/// changed so, and never if every key's is. A view that has its field keeps it.
///
/// What else gives the view no field, or ends it:
/// - A set by code, such as a clear button in the wrapped content or `onSubmit`, writing through this view's
///   binding: no input reported a change, so the view takes no field, even when the focused input holds the same
///   text, and holds by its timer alone, as on macOS. Nothing is needed from the app: such a set is proposed like
///   any other, and the view keeps the field it had, if it is still focused.
/// - A set whose text no first responder holds: no field is taken, as above.
/// - The field loses focus or is freed: the view forgets it at its next look, and has no field until the next set
///   from one. Focused again, the field is the view's again only once it sets the binding.
/// - The view leaves the hierarchy: it forgets its field with the rest of its state.
/// - SwiftUI reuses a field for another wrapped view, as a list does with its cells: a field that lost focus on the
///   way is forgotten already, and the next set from it makes it the new view's field. A field reused while it keeps
///   focus is still counted by the earlier view until an edit of it sets the new view's binding, when the earlier
///   view forgets it (see the reports below); until then the earlier view waits for a composition there, or gives it
///   its own text for 50 ms at a release, at most three times, and each view ends showing its model's value. One
///   case remains: when the first change of the reused field is one SwiftUI did not set (see the reports below), no
///   set in that turn names the new view, so the earlier view takes the change as its own and proposes the new
///   view's text to its own model. It needs both a field reused while it keeps focus and its first change there
///   coming unset.
/// - A view whose field has never set its binding has no field and holds nothing back: a change from the view model
///   shows at once.
///
/// The field's reports. Keys that reach the field just after a release, while SwiftUI has read the settled value and
/// not yet given it to the field, are not set, and SwiftUI's later write of the settled value replaced them (measured
/// on iOS 27.2 with the main thread kept busy after the first key). So a view also watches its field's reports:
/// - Who watches: the view whose field it is, from when it takes the field until it forgets it, at reset, when the
///   field loses focus or is freed, or when another view's set takes it. Each set that comes from a field's own text
///   notes, for the rest of the main-queue turn, which view it was; views share nothing else. The watching view may
///   get a report before a new view's candidate is confirmed by it, so it looks at that note: a report in a turn in
///   which another view set from its field is that view's, and the watching view forgets the field there, without
///   acting on it.
/// - Any other report, in a turn with no set from the field or after this view's own set, is compared with the
///   view's state; a turn can hold a set and then a later key that SwiftUI did not set:
///   - its text is the last proposal: it reports the text a set of this turn proposed, or the field shows what was
///     proposed; nothing is done;
///   - its text is the model's value: the field is back at that value; the last proposal ends, and a held text is
///     retired, with SwiftUI told to read again, so the field is not given back what the user deleted; nothing is
///     proposed, so a write of the model's value, were it reported, is never taken for an edit;
///   - otherwise: it is a change SwiftUI did not set, an edit all the same, held as a set's text would be, and
///     SwiftUI is told to read again, so it gives the field the held text in place of the value it read. It is
///     proposed as the field's text, not made to the model's value: a report can come inside SwiftUI's update of the
///     view, where the binding gives the value it cached when it was made, and the harness saw it give an old value.
/// - A set after such a report is any set: a set of the last proposal is dropped, any other is proposed. In seven
///   traces of the text-editing harness, title field and search field, with the main thread kept busy for 45 to 120
///   ms after the first key on iOS 27.2, no set followed a report that SwiftUI did not set, so no other record of
///   reported texts is kept.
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
