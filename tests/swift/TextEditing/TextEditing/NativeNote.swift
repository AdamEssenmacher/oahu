import Observation

/// The title and subtitle of `Note` on a native Swift model, with no Oahu runtime under it, written as an app developer
/// would write one: the setter settles the edit as `answer` says before it returns, and the getter returns the settled
/// value. It is the screen's model with `-native`, so the same field can be measured over a native model and over the
/// generated-style one.
///
/// It notifies SwiftUI as `@Observable` does and nothing more: storing the settled value notifies when it differs from
/// the value stored before and not when it equals it, as the macro of Swift 6.2 and later compares an `Equatable`
/// value before notifying (checked with the Swift 6.4 compiler of Xcode 27.2). So an edit accepted as typed and an
/// edit settled on another new value, as upper case, notify; a refused edit, whose settled value is the one stored
/// already, does not, although it differs from what was set. Unlike `Note`, it has no revision to bump.
@Observable
@MainActor
final class NativeNote {
    private let answer: Answer
    private var settledTitle: String
    private var settledSubtitle = ""
    @ObservationIgnored private var refusals = 0
    @ObservationIgnored private(set) var proposals: [String] = []
    @ObservationIgnored private(set) var subtitleProposals: [String] = []

    init(answer: Answer, title: String) {
        self.answer = answer
        settledTitle = title
    }

    var title: String {
        get { settledTitle }
        set {
            proposals.append(newValue)
            let settled = answer.settle(newValue, current: settledTitle, refusals: refusals)
            if settled == settledTitle, settled != newValue { refusals += 1 }
            settledTitle = settled
            Trace.shared.record("title set \(Trace.quoted(newValue)) settled \(Trace.quoted(settledTitle))")
        }
    }

    var subtitle: String {
        get { settledSubtitle }
        set {
            subtitleProposals.append(newValue)
            settledSubtitle = answer.settle(newValue, current: settledSubtitle, refusals: 0)
        }
    }

    /// A change of the model's own, as `Exporter.setTitle` makes one for `Note`.
    func setTitle(_ value: String) {
        Trace.shared.record("title changed to \(Trace.quoted(value))")
        settledTitle = value
    }

    func setSubtitle(_ value: String) {
        settledSubtitle = value
    }
}
