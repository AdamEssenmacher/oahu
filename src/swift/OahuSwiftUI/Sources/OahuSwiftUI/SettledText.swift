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
    /// derived one. On macOS a hold is shorter, and this is the time from a release to the check after it, and how
    /// long a field that did not take a release is given its own text (see `SettledRules`).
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

    /// What differs between UIKit and AppKit.
    @ObservationIgnored private let rules: SettledRules
    /// The text input that has focus now, if any: UIKit's first responder, or in an app extension the text input
    /// `EditingInput` tracks. Asked only where `rules` names no `ReportedInput`.
    @ObservationIgnored var focusedInput: @MainActor () -> (any SettledInput)?
    /// The view's field: the input whose own text change made the last such set. It is forgotten when it loses focus
    /// or is freed, and at reset; the next set from it takes it again.
    @ObservationIgnored private var captured: (any SettledField)?
    /// For each input whose text a set in the current main-queue turn was, the view that set: the one thing views
    /// share, so that a report of the input in that turn is known to be that view's. An entry is removed at the next
    /// turn, and one whose view is gone counts for nothing.
    private static var setsThisTurn: [ObjectIdentifier: Setter] = [:]

    private struct Setter {
        weak var view: SettledText?
    }

    /// Under AppKit's rules, for each input that is a view's field, that view: another view whose set takes the input
    /// has it forget its field at once. An entry is removed when its view forgets the field, and one whose view is gone
    /// counts for nothing.
    private static var fieldHolders: [ObjectIdentifier: Setter] = [:]
    /// The key of this view's entry in `fieldHolders`: the field may be freed by the time it is forgotten.
    @ObservationIgnored private var heldField: ObjectIdentifier?

    /// Stops watching the view's field for a change of its text that SwiftUI did not set.
    @ObservationIgnored private var stopWatchingField: (@MainActor () -> Void)?
    /// Stops watching the view's field for writes of its text by code: set from a release until the check after it,
    /// the next edit, a reset or the field being forgotten, the window in which SwiftUI writes the released value
    /// into the field; nil outside it.
    @ObservationIgnored private var stopWatchingWrites: (@MainActor () -> Void)?
    /// The field's text and selection just before the outermost write in progress, with the `reads` made by then, and
    /// how many writes are in progress: a setter of the text can call another (SwiftUI sets the `text` of
    /// `TextEditor`'s text view, which calls its `attributedText` setter), and the selection is set once, after the
    /// outermost.
    @ObservationIgnored private var write: (text: String, selection: Range<Int>?, reads: Int)?
    @ObservationIgnored private var writes = 0
    /// How many times SwiftUI read the binding, by which a change of the field's whole text by the user is told from
    /// SwiftUI's write under AppKit's rules (see `writeEnded`).
    @ObservationIgnored private var reads = 0
    /// Under AppKit's rules, the text a release took from the field, until SwiftUI has written the value released: the
    /// field shows it till then, so a key typed in between is a change of this text (see `edit`). Nil once the write
    /// came, and when the window after the release ends.
    @ObservationIgnored private var unwritten: String?
    /// The binding a change of the field that SwiftUI did not set is proposed to: how to read the model's value, and
    /// how to propose a text. The view gives it at each evaluation of its body, so it is the binding it shows.
    @ObservationIgnored var binding: (read: @MainActor () -> String, propose: @MainActor (String) -> Void)?
    /// The focused input at the last set, when its text was the text set, until it confirms the set came from it by
    /// reporting its own text change in the same main-queue turn; with the means to stop watching it.
    @ObservationIgnored private var candidate: (input: any SettledInput, stop: @MainActor () -> Void)?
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

    /// With UIKit's rules unless given others; on macOS `OahuSettled` gives AppKit's.
    init(inAppExtension: Bool = EditingInput.inAppExtension(), rules: SettledRules = .uiKit) {
        self.rules = rules
        #if canImport(UIKit)
        focusedInput = FirstResponder.lookup(inAppExtension: inAppExtension)
        #else
        focusedInput = { nil }
        #endif
    }

    /// The view's field while it has focus: its whole text, and whether it has marked text. A field that lost focus
    /// or was freed is forgotten here; under AppKit's rules, in the next turn if it does not have focus again by then.
    /// Where the rules do not wait for compositions, a field that composes is none.
    private func field() -> (text: String, composing: Bool)? {
        guard let captured else { return nil }
        guard captured.isFocused else {
            if rules.reports == nil { forgetField() } else { forgetFieldUnlessFocusedAgain() }
            return nil
        }
        let composing = captured.composing
        if composing, !rules.waitsForCompositions { return nil }
        return (captured.text, composing)
    }

    /// What the field is given: while it composes, its own text, so that nothing is pushed into a composition; while
    /// a hold lasts, what was typed; otherwise the model's value. Giving it another text than the last proposal ends
    /// the record of that proposal.
    func read(_ model: String) -> String {
        _ = revision
        reads &+= 1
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
        // What the field showed before the user's change, where that is not the model's value.
        let shown = held ?? unwritten
        stopWatchingTheWrites()
        if let reports = rules.reports {
            takeTheInputThatReported(typed, to: reports)
        } else {
            watchForTheTextChange(of: typed)
        }
        edit(typed, from: shown, read: model, propose: propose)
    }

    /// Runs an edit of the field to `typed`, set by SwiftUI or reported by the field alone, and returns whether it
    /// told SwiftUI to read the binding again. `base` is the text a set by SwiftUI changed, where that may not be the
    /// model's value; nil for a change the field reported.
    ///
    /// During a hold, and under AppKit's rules after it until SwiftUI has written the value released (see
    /// `unwritten`), the field shows the held text B while the model holds another value M, so a key typed then gives B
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
        _ typed: String, from base: String?, read model: () -> String, propose: (String) -> Void
    ) -> Bool {
        released = 0
        edits &+= 1
        let proposes = typed != proposal
        let heldBefore = held
        // SwiftUI updates a `TextEditor` inside the model's own change, so inside the proposal. There it wrote the
        // value of a release it had not written yet over the key, and then the key back with the caret at the end
        // (measured on macOS 27.2). The field shows `typed`, so it is given that.
        if rules.reports != nil { held = typed }
        if proposes {
            var proposed = typed
            let current = model()
            valueBeforeLastEdit = current
            if let base, current != base,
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
            if rules.readsAgainOnceDrawn { readAgainOnceDrawn() }
            return false
        }
        let changed = (rules.reports == nil ? held : heldBefore) != typed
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
        candidate?.stop()
        candidate = nil
    }

    /// Makes the focused input the view's field if the set of `typed` came from its own text change. UIKit reports
    /// an edit of a text field or view, marked text included, with a text-did-change notification, which comes after
    /// SwiftUI's sets for that edit and before the next main-queue turn (measured on iOS 17.5, 18.6 and 27.2, for
    /// `TextField`, `TextField(axis: .vertical)` and `.searchable`); a text put by code, such as a set of the binding
    /// from a button or a value SwiftUI gives the field, reports none. So the focused input whose text is `typed`
    /// becomes a candidate, is taken as the field when it reports a change in this turn, and is dropped at the next.
    /// Until then it is not asked about anything: the report comes in the same call as the edit, before any read or
    /// check runs.
    private func watchForTheTextChange(of typed: String) {
        guard let input = focusedInput(), input.text == typed else { return }
        if let identity = input.identity {
            Self.setsThisTurn[identity] = Setter(view: self)
            nextTurn { [weak self] in
                if Self.setsThisTurn[identity]?.view === self { Self.setsThisTurn[identity] = nil }
            }
        }
        // SwiftUI sets the binding twice for one edit, and each set wraps the first responder anew: the same
        // responder is already being watched.
        if let candidate, let identity = input.identity, candidate.input.identity == identity { return }
        candidate?.stop()
        let stop = input.watchTextChange { [weak self, weak input] in
            guard let self, let input, let candidate = self.candidate, candidate.input === input else { return }
            candidate.stop()
            self.candidate = nil
            // A known limit: after a set by code of the text another view's focused field already holds, a change of
            // that field that SwiftUI did not set, in the same turn, passes for this view's own edit and is taken
            // here (see "Text fields in SwiftUI" in docs/architecture.md).
            take(input)
        }
        candidate = (input, stop)
        nextTurn { [weak self, weak input] in
            guard let self, let candidate = self.candidate, candidate.input === input else { return }
            candidate.stop()
            self.candidate = nil
        }
    }

    /// Under AppKit's rules, makes the input that reported a change in this main-queue turn the view's field, if its
    /// text, without marked text, is the text set and no other view's set took that report. AppKit reports a change
    /// before SwiftUI's sets for it, so the report has come and nothing is left to wait for. A view that had the input
    /// as its field forgets it.
    private func takeTheInputThatReported(_ typed: String, to reports: ReportedInput) {
        guard let input = reports.claim(typed, by: self), let identity = input.identity else { return }
        if let captured, captured.identity == identity, captured.isFocused { return }
        forgetField()
        if let holder = Self.fieldHolders[identity]?.view { holder.forgetField() }
        Self.fieldHolders[identity] = Setter(view: self)
        heldField = identity
        captured = input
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
        if let heldField { Self.fieldHolders[heldField] = nil }
        heldField = nil
        captured = nil
    }

    /// Forgets the view's field in the next main-queue turn, unless it has focus again by then. Return in a macOS text
    /// field ends its editing and begins it again in one call, with all its text selected, and SwiftUI reads the
    /// binding in between: a field forgotten then would lose that selection to the write of the settled value, as no
    /// report makes it the view's again.
    private func forgetFieldUnlessFocusedAgain() {
        nextTurn { [weak self] in
            guard let self, let captured, !captured.isFocused else { return }
            forgetField()
        }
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
        unwritten = nil
    }

    /// Code is about to write the field's text: at the outermost write, its text and selection are recorded.
    private func writeBegins() {
        writes += 1
        guard writes == 1, let captured else { return }
        let (text, selection) = captured.stateBeforeWrite
        write = (text, selection, reads)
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
    ///
    /// Under AppKit's rules a change of a field's whole text by the user is bracketed as a write is: a key, a paste or
    /// a drop over all of it. SwiftUI sets the binding for one that makes another text than the binding gives, which
    /// ends the watch before this runs. For one that makes the very text it gives, SwiftUI sets nothing, but it has
    /// read the binding to find that out, in its handling of the control's report. It reads nothing while it writes,
    /// as it writes a value it read before (measured on macOS 27.2). So a read inside the bracket says that the change
    /// is the user's, and its caret is left alone.
    private func writeEnded() {
        guard writes > 0 else { return }
        writes -= 1
        guard writes == 0, let write else { return }
        self.write = nil
        unwritten = nil
        if rules.reports != nil, write.reads != reads { return }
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
        if let setter = Self.setsThisTurn[identity]?.view, setter !== self {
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
        if !edit(field.text, from: nil, read: binding.read, propose: binding.propose) { revision &+= 1 }
    }

    /// Holds for the rules' hold from now, in place of any check still due.
    private func hold() {
        check(.holding, after: rules.hold)
    }

    /// Makes the next check, after `delay`.
    private func check(_ next: Phase, after delay: Duration) {
        generation &+= 1
        phase = next
        let due = generation
        schedule(delay) { [weak self] in self?.checkDue(due) }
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
            if rules.reports != nil, stopWatchingWrites != nil { unwritten = held }
            held = nil
            released += 1
            revision &+= 1
            check(.verifying, after: Self.hold)
        case .verifying:
            if let field, let model, field.text != model, released < Self.releases {
                // The field did not take the value, as after a commit of the text last marked, which sets nothing:
                // give it its own text, then the value again, as for an edit.
                held = field.text
                revision &+= 1
                check(.holding, after: Self.hold)
            } else {
                phase = .idle
            }
        }
    }
}

/// What `SettledText` does differently under UIKit and under AppKit. They are values, so that `swift test` can drive
/// either on any host.
@available(macOS 14, iOS 17, *)
@MainActor
struct SettledRules {
    /// How long a hold lasts after the last set.
    let hold: Duration
    /// Whether SwiftUI is told to read the binding again once the field has drawn an edit settled as typed (see
    /// `SettledText.readAgainOnceDrawn`).
    let readsAgainOnceDrawn: Bool
    /// Whether the field is given its own text, and a release waits, while it composes. If not, a field that composes
    /// is no field: the view holds by its timer alone.
    let waitsForCompositions: Bool
    /// Where inputs report a change of their text before SwiftUI sets it, what hears those reports. Nil where they
    /// report after the sets: then the focused input is watched from the set on.
    let reports: ReportedInput?

    static let uiKit = SettledRules(
        hold: SettledText.hold, readsAgainOnceDrawn: true, waitsForCompositions: true, reports: nil)

    /// - The hold, 5 ms, measured on macOS 27.2 in `TextField`, `TextField(axis: .vertical)`, `SecureField`,
    ///   `TextEditor` and `.searchable`: the first release showed the settled value for all of 1,080 keys, each typed
    ///   0 to 120 ms after the value of the one before showed, and for all but one of 1,500 with other work on the
    ///   main thread for 4 to 40 ms after the key. Holds of 10 and 17 ms did no better. A release in the next
    ///   main-queue turn is too early for a key that comes within about 30 ms of the last write: `TextField` missed 4
    ///   of 432 of the 1,080 keys, on one line and on several, and `SecureField` 69 of 216, and they showed the value
    ///   at the second release, about 100 ms after the key. `.searchable` needs no longer hold: SwiftUI writes it
    ///   turns after the release, and what that takes is a window for the caret that stays open until then, and
    ///   `SettledText.unwritten` for the keys.
    /// - The read again: the five controls drew a style given during their own edit without it (macOS 27.2).
    /// - Compositions: SwiftUI writes a field's own text over its marked text, which ends the composition (macOS 27.2).
    static func appKit(_ reports: ReportedInput) -> SettledRules {
        SettledRules(
            hold: .milliseconds(5), readsAgainOnceDrawn: false, waitsForCompositions: false, reports: reports)
    }

    /// The rules of the platform the library is built for.
    static var platform: SettledRules {
        #if canImport(UIKit)
        return .uiKit
        #else
        return .appKit(.shared)
        #endif
    }
}

/// A text input as the wrapper sees the one that is its field.
@MainActor
protocol SettledField: AnyObject {
    /// The identity of the input this wraps, or nil once it is freed. Two wrappers of one input have the same.
    var identity: ObjectIdentifier? { get }
    /// Whether it still exists and is the first responder.
    var isFocused: Bool { get }
    /// Its whole text, marked text included.
    var text: String { get }
    /// Its text without the marked text: what SwiftUI sets the binding with on macOS, where it sets no marked text.
    var unmarkedText: String { get }
    /// Whether it has marked text.
    var composing: Bool { get }
    /// Its selection in UTF-16 offsets, a caret being an empty range; nil when it has none.
    var selection: Range<Int>? { get }
    /// Sets its selection to `range`, in UTF-16 offsets.
    func select(_ range: Range<Int>)
    /// Calls `before` just before code sets its text, and `after` just after the setter returns, until the returned
    /// closure is called. A setter that calls another gives a nested pair. An input that learns of the write only once
    /// its text has changed calls `before` then, and answers `stateBeforeWrite` with what it had. One that cannot tell
    /// a write from the user's change calls both for either, `after` once SwiftUI has handled the change.
    func watchWrites(before: @escaping @MainActor () -> Void, after: @escaping @MainActor () -> Void)
        -> @MainActor () -> Void
    /// Its text and selection from before the write in progress. Asked for only while `before` runs.
    var stateBeforeWrite: (text: String, selection: Range<Int>?) { get }
}

/// A text input that has focus, and reports a change of its text after SwiftUI set it, as UIKit's do: it becomes a
/// view's field when it reports.
@MainActor
protocol SettledInput: SettledField {
    /// Calls `body` each time the input reports a change of its text made by the user or an input method, until the
    /// returned closure is called.
    func watchTextChange(_ body: @escaping @MainActor () -> Void) -> @MainActor () -> Void
}

extension SettledField {
    var unmarkedText: String { text }
    /// The input still holds both where `before` runs before the write.
    var stateBeforeWrite: (text: String, selection: Range<Int>?) { (text, selection) }
}

#if canImport(UIKit)
/// A UIKit text input, held weakly.
@MainActor
private final class UIKitInput: SettledInput {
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

/// Finds the first responder without taking the focus from it.
@MainActor
private enum FirstResponder {
    static weak var found: UIResponder?

    /// How to find the first responder, when it is a text input: by asking the application, or, in an app extension
    /// and in a process that has no application, by the editing notifications (see `EditingInput`), which are observed
    /// from this call on.
    static func lookup(inAppExtension: Bool) -> @MainActor () -> (any SettledInput)? {
        if !inAppExtension, let application { return { input(from: application) } }
        let editing = EditingInput.shared
        return { (editing.current as? UIResponder & UITextInput).map(UIKitInput.init) }
    }

    /// The application, or nil when the process has none. It is reached by its selector, as the compiler refuses
    /// `UIApplication.shared` in code built for app extensions, and this is not called in one.
    private static var application: UIApplication? {
        let shared = NSSelectorFromString("sharedApplication")
        let type = UIApplication.self as AnyObject
        guard type.responds(to: shared) else { return nil }
        return type.perform(shared)?.takeUnretainedValue() as? UIApplication
    }

    private static func input(from application: UIApplication) -> (any SettledInput)? {
        found = nil
        application.sendAction(#selector(UIResponder.oahuSettledReportFocus), to: nil, from: nil, for: nil)
        return (found as? UIResponder & UITextInput).map(UIKitInput.init)
    }
}

extension UIResponder {
    @objc fileprivate func oahuSettledReportFocus() {
        MainActor.assumeIsolated { FirstResponder.found = self }
    }
}
#endif
