@testable import OahuSwiftUI
import Testing

/// Two views, A and B, each over a field that has focus in a window of its own, in one main-queue turn in which A sets
/// "x": every order in which B's field or binding can take part before A's field reports (raf:f947a2d2a7).
///
/// UIKit gives the orders their bounds. A field's edit is one call: the text changes, the view's binding is set, and
/// the field reports. So something of B's comes before A's report only inside A's set, from A's proposal, or between
/// A's set and A's report, from an observer that hears A's report first; and an edit of B's field begun there is over,
/// its report included, before A's goes on. The orders in which B's report comes late are here too, though no edit
/// makes them.
@MainActor
struct TwoViewTurnTests {
    /// What sets A's binding to "x".
    enum Setter: String {
        /// The user's edit of A's field, which reports it, with the two sets SwiftUI makes for one edit.
        case edit
        /// The same with one set.
        case editSetOnce
        /// Code, which no field reports; A's field shows "w".
        case code
    }

    /// When B takes part.
    enum Place: String {
        case insideTheProposal
        case beforeTheReport
        case afterTheReport
    }

    /// What B's field does, or what is done to B's binding.
    enum Part: Equatable {
        case nothing
        /// The user's edit of B's field to the text: a set and a report.
        case edit(String)
        /// A change of B's field to the text that it reports and SwiftUI does not set, such as the commit of marked
        /// text where the text stays the same.
        case unsetChange(String)
        /// A set of B's binding to the text by code.
        case code(String)
        /// An edit of B's field to the text whose report comes only after A's.
        case editReportedLast(String)
    }

    enum Known {
        case never, whenTaken, whenNotTaken, always
    }

    struct Row: CustomTestStringConvertible {
        let setter: Setter
        /// What B's field shows before the turn.
        let other: String
        let place: Place
        let part: Part
        /// The model of B after the turn; nil for what it was before.
        var otherModel: String?
        /// Whether B's field is B's after the turn when it was not before.
        var takesOther = false
        /// From which starts the outcome is known to be wrong.
        var known = Known.never

        var testDescription: String { "A \(setter), B shows \(other), \(place): \(part)" }
    }

    nonisolated static let rows: [Row] = [
        // B takes no part. Its field is a candidate of A's when it shows "x".
        Row(setter: .edit, other: "q", place: .insideTheProposal, part: .nothing),
        Row(setter: .edit, other: "x", place: .insideTheProposal, part: .nothing),
        Row(setter: .code, other: "q", place: .insideTheProposal, part: .nothing),
        Row(setter: .code, other: "x", place: .insideTheProposal, part: .nothing),
    ] + rows(.edit, .insideTheProposal) + rows(.edit, .beforeTheReport) + rows(.edit, .afterTheReport)
        + rows(.editSetOnce, .insideTheProposal) + rows(.editSetOnce, .beforeTheReport)
        + rows(.editSetOnce, .afterTheReport)
        + rows(.code, .insideTheProposal) + rows(.code, .beforeTheReport) + rows(.code, .afterTheReport)

    nonisolated private static func rows(_ setter: Setter, _ place: Place) -> [Row] {
        let code = setter == .code
        // Whether A's field reports its edit after B took part.
        let reportsAfter = !code && place != .afterTheReport
        // The same with no set of A's in between: the second set of an edit comes after its proposal.
        let setsBefore = reportsAfter && !(setter == .edit && place == .insideTheProposal)
        return [
            Row(setter: setter, other: "x", place: place, part: .edit("xy"), otherModel: "xy", takesOther: true),
            Row(setter: setter, other: "q", place: place, part: .edit("qy"), otherModel: "qy", takesOther: true),
            Row(setter: setter, other: "q", place: place, part: .edit("x"), otherModel: "x", takesOther: true),
            Row(setter: setter, other: "x", place: place, part: .edit("x"), takesOther: true),
            // When only code sets A and A has no field yet, B's field is the one candidate and is taken as A's.
            Row(
                setter: setter, other: "x", place: place, part: .unsetChange("xy"), otherModel: "xy",
                known: code ? .whenNotTaken : .never),
            Row(setter: setter, other: "q", place: place, part: .unsetChange("x"), otherModel: "x"),
            // The report shows the text A set, after A's set and with no set of B's: it reads as A's. A's field is A's
            // again at its own report, if A sets once more before it.
            Row(
                setter: setter, other: "x", place: place, part: .unsetChange("x"),
                known: code || setsBefore ? .always : reportsAfter ? .whenTaken : .never),
            // Code sets B to the text of A's edit before A's field reports it: the exception `OahuSettled` states.
            Row(
                setter: setter, other: "q", place: place, part: .code("x"), otherModel: "x",
                known: setsBefore ? .always : .never),
            Row(
                setter: setter, other: "x", place: place, part: .code("x"),
                known: setsBefore ? .always : .never),
            Row(setter: setter, other: "x", place: place, part: .code("z"), otherModel: "z"),
            Row(
                setter: setter, other: "x", place: place, part: .editReportedLast("xy"), otherModel: "xy",
                takesOther: true),
            // No edit makes this order: B's report comes in the call that sets B.
            Row(
                setter: setter, other: "q", place: place, part: .editReportedLast("x"), otherModel: "x",
                takesOther: true, known: setsBefore ? .always : .never),
        ]
    }

    /// Whether the views took their fields in an earlier turn, and whether A's field began editing last.
    struct Start: CustomTestStringConvertible {
        let taken: Bool
        let firstBeganLast: Bool
        var testDescription: String {
            "\(taken ? "fields taken" : "no field taken"), \(firstBeganLast ? "A" : "B") last"
        }
        static let all = [
            Start(taken: true, firstBeganLast: true), Start(taken: true, firstBeganLast: false),
            Start(taken: false, firstBeganLast: true), Start(taken: false, firstBeganLast: false),
        ]
    }

    @available(macOS 14, *)
    @Test(arguments: rows, Start.all)
    func eachReportIsItsOwnViews(row: Row, start: Start) {
        let known =
            switch row.known {
            case .never: false
            case .whenTaken: start.taken
            case .whenNotTaken: !start.taken
            case .always: true
            }
        if known {
            withKnownIssue { check(row, start) }
        } else {
            check(row, start)
        }
    }

    @available(macOS 14, *)
    private func check(_ row: Row, _ start: Start) {
        typealias Harness = SettledTextTests.Harness
        let a = Harness()
        let b = Harness()
        a.fieldText = "w"
        b.fieldText = row.other
        a.value = "w"
        b.value = row.other
        if start.taken {
            a.type("w")
            b.type(row.other)
        }
        // Each harness lists the other windows' fields before its own.
        if start.firstBeganLast { a.otherWindows = [b.input] } else { a.input.isFocused = true }
        let inputs = start.firstBeganLast ? [b.input, a.input] : [a.input, b.input]
        for view in [a, b] {
            view.settled.focusedInputs = { inputs.filter(\.isFocused).map(SettledTextTests.FakeWrapper.init) }
        }

        var reportsLast = false
        func play() {
            switch row.part {
            case .nothing:
                break
            case .edit(let text):
                b.fieldText = text
                b.set(text)
                b.input.reportChange()
            case .unsetChange(let text):
                b.fieldText = text
                b.input.reportChange()
            case .code(let text):
                b.set(text)
            case .editReportedLast(let text):
                b.fieldText = text
                b.set(text)
                reportsLast = true
            }
        }
        var played = false
        a.answer = { text in
            if row.place == .insideTheProposal, !played {
                played = true
                play()
            }
            return text
        }
        if row.setter != .code { a.fieldText = "x" }
        a.set("x")
        if row.setter == .edit { a.set("x") }
        if row.place == .beforeTheReport { play() }
        if row.setter != .code { a.input.reportChange() }
        if row.place == .afterTheReport { play() }
        if reportsLast { b.input.reportChange() }
        a.endTurn()
        b.endTurn()

        // A change SwiftUI did not set reaches B only when B had taken its field.
        var model = row.otherModel ?? row.other
        if case .unsetChange = row.part, !start.taken { model = row.other }
        #expect(a.value == "x", "A's model after the turn")
        #expect(b.value == model, "B's model after the turn")

        // Whose a field is shows in whose model a key changes that the field reports and SwiftUI does not set.
        let first = start.taken || row.setter != .code
        let second = start.taken || row.takesOther
        #expect(a.input.watching == (first ? 1 : 0), "watchers of A's field")
        #expect(b.input.watching == (second ? 1 : 0), "watchers of B's field")
        a.typeUnset("1")
        #expect(a.value == (first ? "1" : "x"), "A's model after a key in A's field")
        #expect(b.value == model, "B's model after a key in A's field")
        b.typeUnset("2")
        #expect(a.value == (first ? "1" : "x"), "A's model after a key in B's field")
        #expect(b.value == (second ? "2" : model), "B's model after a key in B's field")
    }
}
