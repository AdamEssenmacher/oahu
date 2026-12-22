import Foundation
import Observation

#if canImport(UIKit)
import UIKit
#endif

/// The state behind `OahuSettled`: what the field is given to show, and when SwiftUI is told to read it again. The
/// view's type comment states the model; this type is the model, with its clock and its field injected, so
/// `swift test` can drive it without UIKit.
@available(macOS 14, iOS 17, *)
@MainActor
@Observable
final class SettledText {
    /// How long the field keeps showing what was typed, after the last edit, before it shows a settled value that
    /// differs. A focused `TextField` draws such a value only as a change after it has drawn what was typed. Measured
    /// on the iOS 17.5, 18.6 and 27.2 simulators: a release one main-queue turn after the edit loses the value on
    /// iOS 17.5 (the field keeps what was typed), and 50 ms shows it on all three, also under fast typing. The
    /// prototype measured the same. Why a turn is not enough is not known, so this is a measured value, not a
    /// derived one.
    static let hold: Duration = .milliseconds(50)

    /// How many times a release is made, when the field did not take it, before the view gives up until the next
    /// set. The second release has shown the value in every case measured; the bound only stops a loop where the
    /// field shows something the model never will.
    static let releases = 3

    /// Read by the binding's getter, so that changing it makes SwiftUI read the binding again.
    private(set) var revision = 0

    /// The text the field is given while the transform holds it, or nil when it is given the model's value.
    @ObservationIgnored private(set) var held: String?
    /// The last text proposed, while the field has been given that text ever since; nil otherwise.
    @ObservationIgnored private(set) var proposal: String?
    /// The model's value at the last read.
    @ObservationIgnored private var model: String?
    /// The value the last edit settled on, read from the model right after it proposed: the only text whose write
    /// keeps the selection (see `writeEnded`). It is not the value at the last read, which a binding the view is
    /// reused for replaces, nor one read at a repeated set, which proposes nothing, as the model may have changed by
    /// itself since; nil before the first edit and after a reset.
    @ObservationIgnored private var settledByLastEdit: String?
    /// The model's value read just before the last edit proposed; nil before the first edit and after a reset. Where
    /// it equals `settledByLastEdit`, the edit was refused (see `writeEnded`). A repeated set, which proposes nothing,
    /// leaves it.
    @ObservationIgnored private var valueBeforeLastEdit: String?
    /// What the next check does, the number of the check that counts (an older one does nothing), and the releases
    /// made since the last set.
    @ObservationIgnored private(set) var phase = Phase.idle
    @ObservationIgnored private var generation = 0
    @ObservationIgnored private var released = 0
    /// How many edits ran: the number of the last one, so that the read an edit settled as typed asks for (see
    /// `readAgainOnceDrawn`) is made only if no edit followed it.
    @ObservationIgnored private var edits = 0

    enum Phase: Equatable {
        /// No check is due.
        case idle
        /// The field is given `held`, or its own text while it composes; the check releases the hold.
        case holding
        /// The hold was released; the check looks whether the field took the model's value.
        case verifying
    }

    /// Whether a check is due.
    var checking: Bool { phase != .idle }

    /// The text inputs that have focus now: on iOS, the text fields and text views being edited, each the first
    /// responder of its window (see `EditingInput`); none on macOS.
    @ObservationIgnored var focusedInputs: @MainActor () -> [any SettledInput]
    /// The view's field: the input whose own text change made the last such set. It is forgotten when it loses focus
    /// or is freed, and at reset; the next set from it takes it again.
    @ObservationIgnored private var captured: (any SettledInput)?
    /// For each input whose text a set in the current main-queue turn was, the view that set: the one thing views
    /// share, so that a report of the input in that turn is known to be that view's. An entry is removed at the next
    /// turn, and one whose view is gone counts for nothing.
    private static var setsThisTurn: [ObjectIdentifier: Setter] = [:]

    private struct Setter {
        weak var view: SettledText?
        /// The text set, when the view has reason to think the set was not this input's, because several focused
        /// inputs held the text or the view's field is another one that still has focus: a report of the input
        /// showing another text is then not of this set. Nil otherwise, as other code that hears of the user's edit
        /// first can change the text of the one field there is before it reports.
        let text: String?
    }

    /// Stops watching the view's field for a change of its text that SwiftUI did not set.
    @ObservationIgnored private var stopWatchingField: (@MainActor () -> Void)?
    /// Stops watching the view's field for writes of its text by code: set from a release until the check after it,
    /// the next edit, a reset or the field being forgotten, the window in which SwiftUI writes the released value
    /// into the field; nil outside it.
    @ObservationIgnored private var stopWatchingWrites: (@MainActor () -> Void)?
    /// The field's text and selection just before the outermost write in progress, and how many writes are in
    /// progress: a setter of the text can call another (SwiftUI sets the `text` of `TextEditor`'s text view, which
    /// calls its `attributedText` setter), and the selection is set once, after the outermost.
    @ObservationIgnored private var write: (text: String, selection: Range<Int>?)?
    @ObservationIgnored private var writes = 0
    /// The binding a change of the field that SwiftUI did not set is proposed to: how to read the model's value, and
    /// how to propose a text. The view gives it at each evaluation of its body, so it is the binding it shows.
    @ObservationIgnored var binding: (read: @MainActor () -> String, propose: @MainActor (String) -> Void)?
    /// The focused inputs whose text was the text set at the last set that found any, until one confirms the set came
    /// from it by reporting its own text change in the same main-queue turn; each with the means to stop watching it.
    @ObservationIgnored private var candidates: [(input: any SettledInput, stop: @MainActor () -> Void)] = []
    /// Runs `body` on the main actor in a later main-queue turn.
    @ObservationIgnored var nextTurn: @MainActor (_ body: @escaping @MainActor () -> Void) -> Void = { body in
        DispatchQueue.main.async { MainActor.assumeIsolated(body) }
    }
    /// Runs `body` on the main actor after `delay`.
    @ObservationIgnored var schedule: @MainActor (_ delay: Duration, _ body: @escaping @MainActor () -> Void) -> Void =
        { delay, body in
            let (seconds, attoseconds) = delay.components
            let interval = Double(seconds) + Double(attoseconds) / 1e18
            DispatchQueue.main.asyncAfter(deadline: .now() + interval) { MainActor.assumeIsolated(body) }
        }

    init() {
        #if canImport(UIKit)
        // Read here so that the tracker observes before the field this view wraps exists.
        let editing = EditingInput.shared
        focusedInputs = { editing.current.compactMap { ($0 as? UIResponder & UITextInput).map(UIKitInput.init) } }
        #else
        focusedInputs = { [] }
        #endif
    }

    /// The view's field while it has focus: its whole text, and whether it has marked text. A field that lost focus
    /// or was freed is forgotten here.
    private func field() -> (text: String, composing: Bool)? {
        guard let captured else { return nil }
        guard captured.isFocused else {
            forgetField()
            return nil
        }
        return (captured.text, captured.composing)
    }

    /// What the field is given: while it composes, its own text, so that nothing is pushed into a composition; while
    /// a hold lasts, what was typed; otherwise the model's value. Giving it another text than the last proposal ends
    /// the record of that proposal.
    func read(_ model: String) -> String {
        _ = revision
        self.model = model
        let given: String
        if let field = field(), field.composing {
            // Something may differ once the composition ends: hold until then, and have SwiftUI read again.
            if field.text != model, phase == .idle { hold() }
            given = field.text
        } else {
            given = held ?? model
        }
        if given != proposal { proposal = nil }
        return given
    }

    /// SwiftUI set the field's text to `typed`. Whether it is proposed:
    ///
    /// | Last proposal P | Text set T | Field given since P was set | Result                       |
    /// |-----------------|------------|-----------------------------|------------------------------|
    /// | none            | any        | -                           | propose T                    |
    /// | P               | T == P     | only P                      | drop: the second set of one  |
    /// |                 |            |                             | keystroke, or a repeat       |
    /// | P               | T != P     | only P                      | propose T                    |
    /// | (expired)       | T == P     | another text                | propose T: record is gone    |
    ///
    /// The model's value M, and what it settled on R after P, do not enter: SwiftUI repeats a set only while the field
    /// shows P, and once the field is given another text, whatever M is, a set of P is the user's again. So a
    /// refusal released to the field ends the record, and a retry is proposed; an edit inside an apply settles to P
    /// after the apply, the field is given P throughout, and a repeat is dropped; a value changed to B and back to A
    /// is a new edit of A only if the field was given B in between.
    ///
    /// The text proposed for T is T itself, except while a text B is held and M differs from B: then it is the user's
    /// change from B to T made to M, unless T equals B or the change has no place in M (see `edit`). The record above
    /// is of T either way, as T is what SwiftUI sets again.
    ///
    /// Either way, when the model's value differs from `typed`, the field goes on showing `typed` until a new hold
    /// ends: the field has just drawn its own edit, so a value given now would not be drawn.
    func set(_ typed: String, read model: () -> String, propose: (String) -> Void) {
        stopWatchingTheWrites()
        watchForTheTextChange(of: typed)
        edit(typed, read: model, propose: propose, setBySwiftUI: true)
    }

    /// Runs an edit of the field to `typed`, set by SwiftUI or reported by the field alone, and returns whether it
    /// told SwiftUI to read the binding again.
    ///
    /// During a hold the field shows the held text B while the model holds another value M, so a key typed then gives B
    /// with the key, and proposing that whole text would propose B again: after a refusal of B the key would be refused
    /// with it. An edit is a change of the model's value, so the user's change from B to `typed`, found as one
    /// replacement, is made to M, read just before (see `TextDifference.rebase`). `typed` is proposed as it is when it
    /// equals B, as the user changed nothing of the held text, and when an end of the change has no place in M: it lies
    /// strictly inside the part where B and M differ, or M only added text to B and the end is where it may have added
    /// it, where it cannot be told whether the change goes before or after the added text. This is done
    /// for a set alone, not for a change the field reported: a report can come inside SwiftUI's update of the view,
    /// where the binding gives the value it cached when it was made, so M read there can be old (in the text-editing
    /// harness it gave "A" while the model held "AB", and a key was lost). The last proposal recorded is `typed`, which
    /// is what SwiftUI sets again.
    ///
    /// SwiftUI is told to read again when the edit starts a hold or changes the text held. The binding gives SwiftUI
    /// the value it cached when it was made while a view update runs, and SwiftUI writes the field only when that
    /// value changed between its own updates. A model that does not notify when it settles on the value it already
    /// held, as a native `@Observable` model storing an equal value, makes SwiftUI read nothing new: it never records
    /// the held text, so the release, which gives the old value, looks like no change, and the field showed the
    /// refused text until the second release, about 160 ms after the key (measured on iOS 17.5, 18.6 and 27.2). Read
    /// again at the hold, it shows the refusal at the first release, 53 to 67 ms after the key. An edit settled as
    /// typed holds nothing and is not read again here: it is read again once the field has drawn it (see
    /// `readAgainOnceDrawn`), which the value returned does not count.
    @discardableResult
    private func edit(
        _ typed: String, read model: () -> String, propose: (String) -> Void, setBySwiftUI: Bool
    ) -> Bool {
        released = 0
        edits &+= 1
        let proposes = typed != proposal
        if proposes {
            var proposed = typed
            let current = model()
            valueBeforeLastEdit = current
            if setBySwiftUI, let base = held, current != base,
                let rebased = TextDifference.rebase(typed, from: base, onto: current)
            {
                proposed = rebased
            }
            propose(proposed)
            proposal = typed
        }
        let settled = model()
        self.model = settled
        if proposes { settledByLastEdit = settled }
        if settled == typed {
            // The field shows the model's value; a check still due finds nothing held.
            held = nil
            readAgainOnceDrawn()
            return false
        }
        let changed = held != typed
        held = typed
        hold()
        if changed { revision &+= 1 }
        return changed
    }

    /// Has SwiftUI read the binding again `hold` after an edit that settled as typed, unless another edit ran first.
    ///
    /// A focused SwiftUI text field did not draw a `foregroundStyle` it was given during its own edit. The view
    /// model settles the edit inside the set, so what the screen makes of the settled value reaches the field's view
    /// in that same update: a modifier that reads the model, such as a `foregroundStyle` for a value that fails a
    /// check, is given to the field then, and the field went on drawing the style from before the key until its view
    /// was next updated, as when focus left it or the screen's own state changed. That was so wherever the modifier
    /// was, in the wrapped content, on the wrapper or on a field with no wrapper (measured on iOS 17.5 and 27.2 in a
    /// `List`, and on iOS 27.2 in a `VStack`). An edit that settled differently already has SwiftUI read again at its
    /// release, which updates the field's view as this read does. An edit settled as typed held nothing and read
    /// nothing again, so this read is its update. It gives the field the text it shows, so SwiftUI writes nothing and
    /// the caret stays; while the field composes it gives the field's own text.
    ///
    /// The wait is the hold's, and as measured as the hold's is: a read one main-queue turn after the edit drew the
    /// style for a typed key and not for a backspace on iOS 27.2, and for neither on iOS 17.5; a read 50 ms after it
    /// drew it for both on both, in 23 of 24 readings taken 0.6 s after the key (the other, a backspace on iOS 27.2,
    /// was read on a machine under heavy load). Nothing checks that the field drew the style, as a release checks
    /// that the field took its text: the view does not know what its content draws. An edit that follows within the
    /// wait takes this one's place: if it settles as typed its own read does, and if not, its release.
    private func readAgainOnceDrawn() {
        let edit = edits
        schedule(Self.hold) { [weak self] in
            guard let self, edit == edits else { return }
            revision &+= 1
        }
    }

    /// Forgets everything: the view left the hierarchy. A check or a read still due does nothing.
    func reset() {
        generation &+= 1
        edits &+= 1
        phase = .idle
        released = 0
        held = nil
        proposal = nil
        model = nil
        settledByLastEdit = nil
        valueBeforeLastEdit = nil
        forgetField()
        dropCandidates()
    }

    /// Makes a focused input the view's field if the set of `typed` came from its own text change. UIKit reports
    /// an edit of a text field or view, marked text included, with a text-did-change notification, which comes after
    /// SwiftUI's sets for that edit and before the next main-queue turn (measured on iOS 17.5, 18.6 and 27.2, for
    /// `TextField`, `TextField(axis: .vertical)` and `.searchable`); a text put by code, such as a set of the binding
    /// from a button or a value SwiftUI gives the field, reports none. So each focused input whose text is `typed`
    /// becomes a candidate, the one that reports a change in this turn is taken as the field and the others are
    /// dropped, and with no report all are dropped at the next turn. There are several only when several windows each
    /// have a focused input with that text. A report is not of this set when another view has set from that input
    /// since, or when the input shows another text by then and there was another input the set may have come from: a
    /// proposal can edit another window's field, which sets and reports first. The view then waits on for its own
    /// field's report. Until then none is asked about anything: the report comes in the same call
    /// as the edit, before any read or check runs. At the sets SwiftUI makes as a field takes focus it is not yet among
    /// the focused inputs, as UIKit reports its begin after them, so it is taken at its next set (see `EditingInput`).
    private func watchForTheTextChange(of typed: String) {
        let inputs = focusedInputs().filter { $0.text == typed }
        guard !inputs.isEmpty else { return }
        dropCandidates { candidate in !inputs.contains { $0.identity == candidate.identity } }
        let field = captured.flatMap { $0.isFocused ? $0.identity : nil }
        for input in inputs {
            let another = inputs.count > 1 || (field != nil && field != input.identity)
            watchForTheTextChange(from: input, of: another ? typed : nil)
        }
    }

    private func watchForTheTextChange(from input: any SettledInput, of typed: String?) {
        guard let identity = input.identity else { return }
        Self.setsThisTurn[identity] = Setter(view: self, text: typed)
        nextTurn { [weak self] in
            if Self.setsThisTurn[identity]?.view === self { Self.setsThisTurn[identity] = nil }
        }
        // SwiftUI sets the binding twice for one edit, and each set wraps the input anew: the same input is already
        // being watched.
        if candidates.contains(where: { $0.input.identity == identity }) { return }
        let stop = input.watchTextChange { [weak self, weak input] in
            guard let self, let input, candidates.contains(where: { $0.input === input }) else { return }
            // An edit of this view's proposal in another window's field sets and reports before the edit it came in
            // does. That report is of the other view's set, or of another text than the one set here, and this view
            // goes on waiting for its own.
            if let setter = Self.setsThisTurn[identity], let view = setter.view {
                if view !== self { return }
                if let text = setter.text, text != input.text { return }
            }
            // The set was this input's, so it was not another candidate's: a change that one reports in this turn is
            // its own view's.
            for other in candidates where other.input !== input {
                if let identity = other.input.identity, Self.setsThisTurn[identity]?.view === self {
                    Self.setsThisTurn[identity] = nil
                }
            }
            dropCandidates()
            take(input)
        }
        candidates.append((input, stop))
        nextTurn { [weak self, weak input] in self?.dropCandidates { $0 === input } }
    }

    /// Stops watching the candidates that `dropped` picks, and forgets them.
    private func dropCandidates(where dropped: (any SettledInput) -> Bool = { _ in true }) {
        for candidate in candidates where dropped(candidate.input) { candidate.stop() }
        candidates.removeAll { dropped($0.input) }
    }

    /// Makes `input` the view's field, and watches it for a change of its text that SwiftUI does not set. The same
    /// input taken again is already watched.
    private func take(_ input: any SettledInput) {
        if let captured, let identity = input.identity, captured.identity == identity { return }
        forgetField()
        captured = input
        stopWatchingField = input.watchTextChange { [weak self] in self?.fieldChanged() }
    }

    private func forgetField() {
        stopWatchingTheWrites()
        stopWatchingField?()
        stopWatchingField = nil
        captured = nil
    }

    /// Watches the view's field, if it has one, for writes of its text by code, so that the write that shows the
    /// value released keeps the selection (see `writeEnded`). Only the window after a release is watched, so a value
    /// the view model changes by itself at another time replaces the text with the caret at the end, as without the
    /// view.
    private func watchTheWrites() {
        stopWatchingTheWrites()
        guard let captured else { return }
        stopWatchingWrites = captured.watchWrites(
            before: { [weak self] in self?.writeBegins() }, after: { [weak self] in self?.writeEnded() })
    }

    private func stopWatchingTheWrites() {
        stopWatchingWrites?()
        stopWatchingWrites = nil
        write = nil
        writes = 0
    }

    /// Code is about to write the field's text: at the outermost write, its text and selection are recorded.
    private func writeBegins() {
        writes += 1
        guard writes == 1, let captured else { return }
        write = (captured.text, captured.selection)
    }

    /// Code wrote the field's text. After the outermost write, if the field still has focus, does not compose, shows
    /// another text than before, and that text is the value the last edit settled on, each end of the selection
    /// recorded is mapped from the text before to the text after (see `TextDifference.map`), and the field's selection
    /// set there: the caret keeps its place in the text before and after the part that changed, and one inside that
    /// part goes to the end of what replaced it; where the edit was refused, the model settling on the value it held
    /// before, a caret goes after text the model added anywhere it may have been added. A write that changed nothing
    /// sets nothing. A write of another text sets nothing either, and the caret goes to the end, as without the view:
    /// in the window such a write is not the settled value's but a value the view model changed to by itself, during
    /// the hold or the window, another binding's value when the view is reused for it, or the value left by an apply
    /// that finished after the edit read the model. A hold that an accepted edit retired still opens the window at its
    /// release, and this check is what keeps an unrelated change in it from moving the caret. A write that comes
    /// another way, which no watch sees, sets nothing, and the caret goes where UIKit puts it, at the end; nothing else
    /// is tried.
    private func writeEnded() {
        guard writes > 0 else { return }
        writes -= 1
        guard writes == 0, let write else { return }
        self.write = nil
        guard let captured, captured.isFocused, !captured.composing, let selection = write.selection else { return }
        let text = captured.text
        guard text != write.text, text == settledByLastEdit else { return }
        let refused = settledByLastEdit == valueBeforeLastEdit
        captured.select(TextDifference.map(selection, from: write.text, to: text, refused: refused))
    }

    /// The view's field reported a change of its text; what that means is stated in the view's type comment.
    private func fieldChanged() {
        stopWatchingTheWrites()
        guard let identity = captured?.identity, let field = field() else { return }
        if let setter = Self.setsThisTurn[identity], let view = setter.view, view !== self,
            setter.text == nil || setter.text == field.text
        {
            // Another view's set in this turn took the field: the change is that view's, and the field no longer this
            // one's. After this view's own set, a report of the text set is the last proposal, checked below.
            forgetField()
            return
        }
        guard let binding, field.text != proposal else { return }
        if field.text == binding.read() {
            // The field is back at the model's value: the last proposal is not shown, and a held text is retired, with
            // SwiftUI told to read the model's value in its place.
            proposal = nil
            if held != nil {
                held = nil
                revision &+= 1
            }
            return
        }
        // SwiftUI reads again once, whether the edit told it to or not.
        if !edit(field.text, read: binding.read, propose: binding.propose, setBySwiftUI: false) { revision &+= 1 }
    }

    /// Holds for `hold` from now, in place of any check still due.
    private func hold() {
        schedule(.holding)
    }

    private func schedule(_ next: Phase) {
        generation &+= 1
        phase = next
        let generation = generation
        schedule(Self.hold) { [weak self] in self?.checkDue(generation) }
    }

    private func checkDue(_ due: Int) {
        guard due == generation else { return }
        // The window of the last release, if one is open, ends here.
        stopWatchingTheWrites()
        let field = field()
        if let field, field.composing {
            // Never push into a composition: look again later. The hold ends when the marked text is gone, the
            // field loses focus or the view leaves.
            hold()
            return
        }
        switch phase {
        case .idle:
            return
        case .holding:
            // SwiftUI writes the value released into the field in this main-queue turn or in a later one, inside
            // Core Animation's commit (measured on iOS 17.5, 18.6 and 27.2): the field is watched from before the
            // change of `revision` until the check after it.
            watchTheWrites()
            held = nil
            released += 1
            revision &+= 1
            schedule(.verifying)
        case .verifying:
            if let field, let model, field.text != model, released < Self.releases {
                // The field did not take the value, as after a commit of the text last marked, which sets nothing:
                // give it its own text, then the value again, as for an edit.
                held = field.text
                revision &+= 1
                hold()
            } else {
                phase = .idle
            }
        }
    }
}

/// A text input as the wrapper sees it.
@MainActor
protocol SettledInput: AnyObject {
    /// The identity of the input this wraps, or nil once it is freed. Two wrappers of one input have the same.
    var identity: ObjectIdentifier? { get }
    /// Whether it still exists and is the first responder.
    var isFocused: Bool { get }
    /// Its whole text, marked text included.
    var text: String { get }
    /// Whether it has marked text.
    var composing: Bool { get }
    /// Calls `body` each time the input reports a change of its text made by the user or an input method, until the
    /// returned closure is called.
    func watchTextChange(_ body: @escaping @MainActor () -> Void) -> @MainActor () -> Void
    /// Its selection in UTF-16 offsets, a caret being an empty range; nil when it has none.
    var selection: Range<Int>? { get }
    /// Sets its selection to `range`, in UTF-16 offsets.
    func select(_ range: Range<Int>)
    /// Calls `before` just before code sets its text, and `after` just after the setter returns, until the returned
    /// closure is called. A setter that calls another gives a nested pair.
    func watchWrites(before: @escaping @MainActor () -> Void, after: @escaping @MainActor () -> Void)
        -> @MainActor () -> Void
}

#if canImport(UIKit)
/// A UIKit text input, held weakly.
@MainActor
final class UIKitInput: SettledInput {
    private weak var input: (UIResponder & UITextInput)?

    init(_ input: UIResponder & UITextInput) {
        self.input = input
    }

    var identity: ObjectIdentifier? { input.map(ObjectIdentifier.init) }

    var isFocused: Bool { input?.isFirstResponder ?? false }

    var text: String {
        guard let input, let range = input.textRange(from: input.beginningOfDocument, to: input.endOfDocument) else {
            return ""
        }
        return input.text(in: range) ?? ""
    }

    var composing: Bool { input?.markedTextRange != nil }

    func watchTextChange(_ body: @escaping @MainActor () -> Void) -> @MainActor () -> Void {
        guard let input else { return {} }
        let center = NotificationCenter.default
        // `UISearchTextField`, the field of `.searchable`, is a `UITextField` and posts its notification.
        let tokens = [UITextField.textDidChangeNotification, UITextView.textDidChangeNotification].map { name in
            center.addObserver(forName: name, object: input, queue: nil) { _ in MainActor.assumeIsolated(body) }
        }
        return { tokens.forEach(center.removeObserver) }
    }

    var selection: Range<Int>? {
        guard let input, let range = input.selectedTextRange else { return nil }
        let start = input.offset(from: input.beginningOfDocument, to: range.start)
        let end = input.offset(from: input.beginningOfDocument, to: range.end)
        return start..<max(start, end)
    }

    func select(_ range: Range<Int>) {
        guard let input, let start = input.position(from: input.beginningOfDocument, offset: range.lowerBound),
            let end = input.position(from: input.beginningOfDocument, offset: range.upperBound)
        else { return }
        input.selectedTextRange = input.textRange(from: start, to: end)
    }

    /// SwiftUI writes a field's text through its Objective-C setters: `attributedText` of a `UITextField` for
    /// `TextField`, `SecureField` and the field of `.searchable` (`text` for that one on iOS 17.5), `attributedText`
    /// of a `UITextView` for `TextField(axis: .vertical)`, and `text` of a `UITextView`, which calls the
    /// `attributedText` setter, for `TextEditor` (measured on iOS 17.5, 18.6 and 27.2). Key-value observing both
    /// keys with the prior option calls `before` before each setter and `after` once it has returned.
    func watchWrites(before: @escaping @MainActor () -> Void, after: @escaping @MainActor () -> Void)
        -> @MainActor () -> Void
    {
        let observations: [NSKeyValueObservation]
        let options: NSKeyValueObservingOptions = [.prior]
        let report: @Sendable (Bool) -> Void = { prior in
            MainActor.assumeIsolated { prior ? before() : after() }
        }
        if let field = input as? UITextField {
            observations = [
                field.observe(\.text, options: options) { _, change in report(change.isPrior) },
                field.observe(\.attributedText, options: options) { _, change in report(change.isPrior) },
            ]
        } else if let view = input as? UITextView {
            observations = [
                view.observe(\.text, options: options) { _, change in report(change.isPrior) },
                view.observe(\.attributedText, options: options) { _, change in report(change.isPrior) },
            ]
        } else {
            observations = []
        }
        return { observations.forEach { $0.invalidate() } }
    }
}
#endif
