import SwiftUI

#if canImport(UIKit)
import UIKit
#endif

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
/// The view keeps, in its own state: what the field shows while held, the last text set, and the last proposal with
/// the model's value right after it.
///
/// - SwiftUI sets text T, and T equals the last proposal while the model still holds what it settled on after that
///   proposal: T is not proposed again. SwiftUI sets the binding twice for one keystroke, so this sends one edit
///   per keystroke. A set of T after the model changed in between, by the view model or for another binding, is a
///   new proposal and is sent. A set not proposed still starts a new hold when the model's value differs from T, as
///   the field has just drawn T: a composition committed as it was last marked is such a set.
/// - SwiftUI sets T otherwise: T goes to the model, which runs the edit; the model settles on S before the set
///   returns. If S equals T, nothing is held: the field shows T, which is the model's value, and the caret stays
///   where it is. If S differs, the field is given T until the hold ends, `hold` after the last edit (50 ms); then it
///   is given S, and SwiftUI replaces the text, with the caret at the end.
/// - A second keystroke during a hold: the field's text is the held text plus the key, and that is proposed. After a
///   refused edit, a key typed within the hold is proposed on top of the refused text, so the view model refuses it
///   too and the field ends showing the settled value: the key is lost. A cut or a dropped character loses nothing.
/// - The view model changes the value by itself: the field is given the new value at once, except during a hold,
///   which shows it when it ends, and during a composition.
/// - The field has marked text (an input method is composing): it is given its own text, so no value, settled or
///   from the view model, is pushed into the composition, which would end it. A hold that ends while the field
///   composes goes on, and is checked again every 50 ms; so is a view-model change. It ends at the first check that
///   finds the marked text gone or the field no longer focused, or when the view leaves the hierarchy; then the
///   field is given the model's value. A commit that sets a new text is proposed, and the field ends showing what
///   the model settled. A composition can last minutes; nothing is lost by waiting, as the model holds the value
///   throughout.
/// - After each release, 50 ms later, the view looks at the field again. If it is still focused, does not compose and
///   shows other text than the model's value, the field did not take the value: a commit of the text as last marked
///   sets nothing, so the release can come too soon after the field's own edit. The view then gives the field its own
///   text and, 50 ms later, the value again, as for an edit; at most three releases in all until the next edit.
/// - Focus gained: SwiftUI sets the current text, which is proposed once and then dropped as above. Focus lost: a
///   hold ends at its next check, as the field no longer composes.
/// - The view leaves the hierarchy: its state is forgotten, and a hold or check still due does nothing. Shown again,
///   the field reads the model.
/// - An edit made while the model applies another message (from code a change runs): the model gives the old
///   value until the apply finishes, so S reads as different and T is held; when the hold ends the field is given
///   the value the apply left.
/// - The view is reused for another binding: nothing ties its state to the binding. A text proposed for the earlier
///   binding is not dropped for the new one, because the new model does not hold what the earlier one settled on
///   (unless both hold the same text, where the dropped set would change nothing). A hold for the earlier binding
///   shows its text for at most 50 ms. Give the view an `.id` of the model to start afresh.
///
/// Every path ends with the field showing the model's value: a hold ends by its timer unless the field composes, a
/// composition ends by the user, by focus or with the view, and a release the field did not take is made again.
///
/// Which field composes. UIKit knows which view has focus and whether it has marked text, but a binding does not
/// know its field. So at each check the view looks up the focused text view, and counts it as its own when its centre
/// lies within the frame of this view's content, in the same window; where several wrapped contents contain it, the
/// smallest one owns it. A field outside every wrapped content, as `.searchable`'s is in the navigation bar, counts as
/// this view's own when its text is the last text this view's binding was set to. Where the check is wrong:
/// - Another text field inside this view's content, not wrapped itself, composes: this view waits for that
///   composition too, so its settled value shows when that composition ends, not after 50 ms.
/// - Two `.searchable` fields outside every wrapped content hold the same text: the one that does not compose may
///   wait for the other's composition, as above, or give its field the other's text for 50 ms after a release, up to
///   three times; neither loses text, and each ends showing its model's value.
/// - A focused field that is not this view's own is counted as its own, as above, and shows other text than this
///   view's model: the view releases three times, each time giving its own field that text for 50 ms, then stops.
/// On macOS, where there is no UIKit, nothing composes: a hold ends by its timer.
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
        let text = text
        let shown = Binding<String>(
            get: { settled.read(text.wrappedValue) },
            set: { typed in
                settled.set(typed, read: { text.wrappedValue }, propose: { text.wrappedValue = $0 })
            })
        #if canImport(UIKit)
        content(shown)
            .background(SettledProbe(settled: settled))
            .onDisappear { settled.reset() }
        #else
        content(shown)
            .onDisappear { settled.reset() }
        #endif
    }
}

#if canImport(UIKit)
/// An empty view behind the wrapped content, whose frame tells which focused field is the content's.
@available(iOS 17, *)
private struct SettledProbe: UIViewRepresentable {
    let settled: SettledText

    func makeUIView(context: Context) -> ProbeView {
        let probe = ProbeView()
        probe.isUserInteractionEnabled = false
        probe.isAccessibilityElement = false
        ProbeView.all.add(probe)
        connect(probe)
        return probe
    }

    func updateUIView(_ probe: ProbeView, context: Context) {
        connect(probe)
    }

    private func connect(_ probe: ProbeView) {
        settled.field = { [weak probe, weak settled] in
            guard let probe, let settled else { return nil }
            return probe.field(lastSet: settled.lastSet)
        }
    }
}

@available(iOS 17, *)
private final class ProbeView: UIView {
    /// Every probe on screen, held weakly.
    @MainActor static let all = NSHashTable<ProbeView>.weakObjects()

    /// The focused field's text and whether it has marked text, when it is this probe's field.
    func field(lastSet: String?) -> (text: String, composing: Bool)? {
        guard let field = FocusedField.find(), let window, field.window === window,
            let range = field.textRange(from: field.beginningOfDocument, to: field.endOfDocument)
        else { return nil }
        let text = field.text(in: range) ?? ""
        let composing = field.markedTextRange != nil
        let centre = field.convert(CGPoint(x: field.bounds.midX, y: field.bounds.midY), to: nil)
        let owners = Self.all.allObjects.filter { probe in
            probe.window === window && probe.convert(probe.bounds, to: nil).contains(centre)
        }
        if let owner = owners.min(by: { $0.bounds.width * $0.bounds.height < $1.bounds.width * $1.bounds.height }) {
            return owner === self ? (text, composing) : nil
        }
        return text == lastSet ? (text, composing) : nil
    }
}

/// Finds the focused text view without taking the focus from it.
@MainActor
private enum FocusedField {
    static weak var found: UIResponder?

    static func find() -> (UIView & UITextInput)? {
        found = nil
        UIApplication.shared.sendAction(#selector(UIResponder.oahuSettledReportFocus), to: nil, from: nil, for: nil)
        return found as? UIView & UITextInput
    }
}

extension UIResponder {
    @objc fileprivate func oahuSettledReportFocus() {
        MainActor.assumeIsolated { FocusedField.found = self }
    }
}
#endif
