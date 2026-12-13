import Observation
import SwiftUI

/// What the harness saw happen to the title, in order, for a failure to explain itself: each read and set of the
/// wrapped field's binding, with the text read or set, each set of the model's title that `OahuSettled` makes (not
/// its reads, which come with every field read and say nothing more), each settled answer, each change from the view
/// model, each evaluation of the screen's body with the title's revision, and each edit UIKit made to a text field.
/// Each entry has the time since launch, in milliseconds. Only the last `limit` entries are kept, and a run of
/// identical entries is one entry with its count.
///
/// Each traced binding is named with the number of the body pass that made it, counted per name: `field#3`. A `get`
/// is recorded whenever the getter runs, which includes reads made while a binding is being made, not only SwiftUI's
/// reads for the field; and a binding of an earlier pass can give that pass's text, not the one the wrapper gives now
/// (a hosted run recorded `field get ""` while the model was "A" and the wrapper held "a"). So read the gets of the
/// highest number: a hold's release in `OahuSettled` shows as such a get that gives another text than the set before
/// it. The library's own state, such as what it holds or whether a set was proposed, is not visible here.
///
/// Recording reads nothing that SwiftUI observes and changes nothing it observes, so the app draws and re-renders as
/// it would without it. What it recorded is shown only when `Read` is tapped, which copies it into `TraceLabel`.
@MainActor
final class Trace {
    static let shared = Trace()
    // One key typed into a wrapped field makes about thirty entries, most of them reads: this keeps six keys.
    static let limit = 200

    private let start = ContinuousClock.now
    private var entries: [(milliseconds: Int64, event: String, count: Int)] = []
    /// How many bindings `traced` has made under each name.
    private var made: [String: Int] = [:]

    private init() {}

    func record(_ event: String) {
        let elapsed = ContinuousClock.now - start
        let milliseconds = elapsed.components.seconds * 1000 + elapsed.components.attoseconds / 1_000_000_000_000_000
        // A repeat of the last event, such as SwiftUI reading the binding again, keeps the first one's time.
        if let last = entries.last, last.event == event {
            entries[entries.count - 1].count += 1
            return
        }
        entries.append((milliseconds, event, 1))
        if entries.count > Self.limit { entries.removeFirst(entries.count - Self.limit) }
    }

    /// The entries, oldest first, each `+<ms> <event>`, with `×<count>` after a repeated one, set apart by `; `.
    var text: String {
        entries.map { "+\($0.milliseconds) \($0.event)" + ($0.count > 1 ? " ×\($0.count)" : "") }
            .joined(separator: "; ")
    }

    /// `binding`, recording each set with the text set, and each read with what it gave unless `reads` is false, under
    /// `name` and the number of bindings made under that name so far: `name#n`.
    static func traced(_ binding: Binding<String>, _ name: String, reads: Bool = true) -> Binding<String> {
        let number = shared.made[name, default: 0] + 1
        shared.made[name] = number
        let name = "\(name)#\(number)"
        return Binding(
            get: {
                let value = binding.wrappedValue
                if reads { Trace.shared.record("\(name) get \(quoted(value))") }
                return value
            },
            set: { value in
                Trace.shared.record("\(name) set \(quoted(value))")
                binding.wrappedValue = value
            })
    }

    static func quoted(_ text: String) -> String { "\"\(text)\"" }
}

/// The trace as `Read` last copied it, for `TraceLabel`.
@MainActor
@Observable
final class TraceSnapshot {
    static let shared = TraceSnapshot()
    private(set) var text = ""

    private init() {}

    func update() {
        text = Trace.shared.text
    }
}

/// The trace as `Read` last copied it, in a label the UI tests read. It is one point in size, over the key log, so it
/// takes no room on the screen; its text still reaches the tests through accessibility.
struct TraceLabel: View {
    var body: some View {
        Text(verbatim: TraceSnapshot.shared.text)
            .accessibilityIdentifier("trace")
            .frame(width: 1, height: 1)
            .clipped()
    }
}
