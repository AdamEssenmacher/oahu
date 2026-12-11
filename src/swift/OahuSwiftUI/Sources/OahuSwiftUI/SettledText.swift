import Foundation
import Observation

/// The state behind `OahuSettled`: what the field is given to show, and when SwiftUI is told to read it again. The
/// view's type comment states the model; this type is the model, with its clock and its view of the field injected,
/// so `swift test` can drive it without UIKit.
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

    /// How many times a release is made again when the field did not take it, before the view gives up until the
    /// next edit. The second release has shown the value in every case measured; the bound only stops a loop where
    /// the field is wrongly counted as this view's.
    static let releases = 3

    /// Read by the binding's getter, so that changing it makes SwiftUI read the binding again.
    private(set) var revision = 0

    /// The text the field shows while the transform holds it, or nil when the field shows the model's value.
    @ObservationIgnored private(set) var held: String?
    /// The last text SwiftUI set through the binding, which is the field's text while the user edits it.
    @ObservationIgnored private(set) var lastSet: String?
    /// The model's value at the last read.
    @ObservationIgnored private var model: String?
    /// The last text proposed to the model, and the model's value just after that proposal.
    @ObservationIgnored private var lastProposal: String?
    @ObservationIgnored private var settledAfterLastProposal: String?
    /// What the next check does, the number of the check that counts (an older one does nothing), and the releases
    /// made since the last edit.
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

    /// The focused field, when it is the one this view wraps: its whole text and whether it has marked text. On iOS
    /// the view sets it to ask UIKit; on macOS it stays nil, and a hold ends by its timer alone.
    @ObservationIgnored var field: @MainActor () -> (text: String, composing: Bool)? = { nil }
    /// Runs `body` on the main actor after `delay`.
    @ObservationIgnored var schedule: @MainActor (_ delay: Duration, _ body: @escaping @MainActor () -> Void) -> Void =
        { delay, body in
            let (seconds, attoseconds) = delay.components
            let interval = Double(seconds) + Double(attoseconds) / 1e18
            DispatchQueue.main.asyncAfter(deadline: .now() + interval) { MainActor.assumeIsolated(body) }
        }

    /// What the field is given: while it composes, its own text, so that nothing is pushed into a composition; while
    /// a hold lasts, what was typed; otherwise the model's value.
    func read(_ model: String) -> String {
        _ = revision
        self.model = model
        if let field = field(), field.composing {
            // Something may differ once the composition ends: hold until then, and have SwiftUI read again.
            if field.text != model, phase == .idle { hold() }
            return field.text
        }
        return held ?? model
    }

    /// SwiftUI set the field's text to `typed`. A set equal to the last proposal is not proposed again when the model
    /// still holds what it settled on after that proposal; otherwise `typed` is proposed. Either way, when the model's
    /// value differs, the field goes on showing `typed` until a new hold ends: the field has just drawn its own
    /// edit, so a value given now would not be drawn.
    func set(_ typed: String, read model: () -> String, propose: (String) -> Void) {
        lastSet = typed
        released = 0
        if typed != lastProposal || model() != settledAfterLastProposal {
            propose(typed)
            lastProposal = typed
            settledAfterLastProposal = model()
        }
        self.model = model()
        if model() == typed {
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
        lastSet = nil
        model = nil
        lastProposal = nil
        settledAfterLastProposal = nil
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
