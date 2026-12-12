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
    /// What the next check does, the number of the check that counts (an older one does nothing), and the releases
    /// made since the last set.
    @ObservationIgnored private(set) var phase = Phase.idle
    @ObservationIgnored private var generation = 0
    @ObservationIgnored private var released = 0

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

    /// The text input that has focus now, if any: on iOS, UIKit's first responder; nil on macOS.
    @ObservationIgnored var focusedInput: @MainActor () -> (any SettledInput)?
    /// The view's field: the focused input at the last set whose text was the text set. It is forgotten when it
    /// loses focus or is freed, and at reset; the next set from it takes it again.
    @ObservationIgnored private var captured: (any SettledInput)?
    /// Runs `body` on the main actor after `delay`.
    @ObservationIgnored var schedule: @MainActor (_ delay: Duration, _ body: @escaping @MainActor () -> Void) -> Void =
        { delay, body in
            let (seconds, attoseconds) = delay.components
            let interval = Double(seconds) + Double(attoseconds) / 1e18
            DispatchQueue.main.asyncAfter(deadline: .now() + interval) { MainActor.assumeIsolated(body) }
        }

    init() {
        #if canImport(UIKit)
        focusedInput = { FirstResponder.input() }
        #else
        focusedInput = { nil }
        #endif
    }

    /// The view's field while it has focus: its whole text, and whether it has marked text. A field that lost focus
    /// or was freed is forgotten here.
    private func field() -> (text: String, composing: Bool)? {
        guard let captured else { return nil }
        guard captured.isFocused else {
            self.captured = nil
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
    /// Either way, when the model's value differs from `typed`, the field goes on showing `typed` until a new hold
    /// ends: the field has just drawn its own edit, so a value given now would not be drawn.
    func set(_ typed: String, read model: () -> String, propose: (String) -> Void) {
        if let input = focusedInput(), input.text == typed { captured = input }
        released = 0
        if typed != proposal {
            propose(typed)
            proposal = typed
        }
        let settled = model()
        self.model = settled
        if settled == typed {
            // The field shows the model's value; a check still due finds nothing held.
            held = nil
        } else {
            held = typed
            hold()
        }
    }

    /// Forgets everything: the view left the hierarchy. A check still due does nothing.
    func reset() {
        generation &+= 1
        phase = .idle
        released = 0
        held = nil
        proposal = nil
        model = nil
        captured = nil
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
    /// Whether it still exists and is the first responder.
    var isFocused: Bool { get }
    /// Its whole text, marked text included.
    var text: String { get }
    /// Whether it has marked text.
    var composing: Bool { get }
}

#if canImport(UIKit)
/// A UIKit text input, held weakly.
@MainActor
private final class UIKitInput: SettledInput {
    private weak var input: (UIResponder & UITextInput)?

    init(_ input: UIResponder & UITextInput) {
        self.input = input
    }

    var isFocused: Bool { input?.isFirstResponder ?? false }

    var text: String {
        guard let input, let range = input.textRange(from: input.beginningOfDocument, to: input.endOfDocument) else {
            return ""
        }
        return input.text(in: range) ?? ""
    }

    var composing: Bool { input?.markedTextRange != nil }
}

/// Finds the first responder without taking the focus from it.
@MainActor
private enum FirstResponder {
    static weak var found: UIResponder?

    /// The first responder, when it is a text input.
    static func input() -> (any SettledInput)? {
        found = nil
        UIApplication.shared.sendAction(#selector(UIResponder.oahuSettledReportFocus), to: nil, from: nil, for: nil)
        return (found as? UIResponder & UITextInput).map(UIKitInput.init)
    }
}

extension UIResponder {
    @objc fileprivate func oahuSettledReportFocus() {
        MainActor.assumeIsolated { FirstResponder.found = self }
    }
}
#endif
