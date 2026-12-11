@testable import OahuSwiftUI
import Testing

/// Drives `SettledText`, the state behind `OahuSettled`, with a clock and a composing field the test controls.
@MainActor
struct SettledTextTests {
    /// A model whose edit settles as `answer` says, a clock that runs only when told, and a field that composes when
    /// `composing` is set.
    @available(macOS 14, *)
    @MainActor
    final class Harness {
        let settled = SettledText()
        var value = ""
        var answer: (String) -> String = { $0 }
        var proposals: [String] = []
        /// The focused field's text while it composes.
        var composing: String?
        /// The focused field's text when it does not compose; nil when the field does not have focus.
        var fieldText: String?
        private var due: [(Int, @MainActor () -> Void)] = []
        private var now = 0

        init() {
            settled.schedule = { [unowned self] delay, body in
                due.append((now + Int(delay.components.attoseconds / 1_000_000_000_000_000), body))
            }
            settled.field = { [unowned self] in
                if let composing { return (composing, true) }
                return fieldText.map { ($0, false) }
            }
        }

        /// SwiftUI sets the field's text.
        func type(_ text: String) {
            settled.set(text, read: { value }) { proposed in
                proposals.append(proposed)
                value = answer(proposed)
            }
        }

        /// What SwiftUI would show.
        var shown: String { settled.read(value) }

        /// Moves the clock on, running what falls due on the way at its own time, earliest first.
        func advance(milliseconds: Int) {
            let end = now + milliseconds
            while let next = due.indices.filter({ due[$0].0 <= end }).min(by: { due[$0].0 < due[$1].0 }) {
                let (time, body) = due.remove(at: next)
                now = max(now, time)
                body()
            }
            now = end
        }
    }

    @available(macOS 14, *)
    @Test func anAnswerEqualToTheTextHoldsNothing() {
        let harness = Harness()
        harness.type("a")
        #expect(harness.shown == "a")
        #expect(harness.settled.held == nil)
        #expect(!harness.settled.checking)
    }

    @available(macOS 14, *)
    @Test func aDifferingAnswerShowsWhatWasTypedUntilTheHoldEndsAndThenTheAnswer() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.type("ab")
        #expect(harness.value == "AB")
        #expect(harness.shown == "ab")
        let revision = harness.settled.revision
        harness.advance(milliseconds: 49)
        #expect(harness.shown == "ab")
        harness.advance(milliseconds: 1)
        #expect(harness.shown == "AB")
        #expect(harness.settled.revision == revision + 1)
    }

    @available(macOS 14, *)
    @Test func eachKeystrokeRestartsTheHoldAndAnOlderCheckDoesNothing() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.type("a")
        harness.advance(milliseconds: 30)
        harness.type("Ab")
        harness.advance(milliseconds: 30)
        #expect(harness.shown == "Ab")
        harness.advance(milliseconds: 20)
        #expect(harness.shown == "AB")
    }

    @available(macOS 14, *)
    @Test func aSecondIdenticalSetIsDropped() {
        let harness = Harness()
        harness.type("a")
        harness.type("a")
        harness.type("ab")
        harness.type("ab")
        #expect(harness.proposals == ["a", "ab"])
    }

    @available(macOS 14, *)
    @Test func aSecondIdenticalSetOfARefusedEditIsDroppedAndTheHoldGoesOn() {
        let harness = Harness()
        harness.answer = { $0.contains(where: \.isNumber) ? harness.value : $0 }
        harness.type("ab")
        harness.type("ab1")
        harness.type("ab1")
        #expect(harness.proposals == ["ab", "ab1"])
        #expect(harness.shown == "ab1")
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "ab")
    }

    /// The commit of a composition sets the text last marked, which was proposed already: it is not proposed again,
    /// but the hold starts again, as the field has just drawn the commit.
    @available(macOS 14, *)
    @Test func aSetNotProposedAgainStillRestartsTheHold() {
        let harness = Harness()
        harness.answer = { String($0.prefix(5)) }
        harness.type("abcd日本")
        harness.advance(milliseconds: 40)
        harness.type("abcd日本")
        #expect(harness.proposals == ["abcd日本"])
        harness.advance(milliseconds: 40)
        #expect(harness.shown == "abcd日本")
        harness.advance(milliseconds: 10)
        #expect(harness.shown == "abcd日")
    }

    @available(macOS 14, *)
    @Test func theSameTextAfterTheModelChangedIsProposedAgain() {
        let harness = Harness()
        harness.type("a")
        harness.value = "b"
        #expect(harness.shown == "b")
        harness.type("a")
        #expect(harness.proposals == ["a", "a"])
        #expect(harness.value == "a")
    }

    @available(macOS 14, *)
    @Test func aKeyTypedDuringTheHoldOfARefusedEditIsProposedOnTheRefusedTextAndLost() {
        let harness = Harness()
        harness.answer = { $0.contains(where: \.isNumber) ? harness.value : $0 }
        harness.type("ab")
        harness.type("ab1")
        harness.type("ab1c")
        #expect(harness.proposals == ["ab", "ab1", "ab1c"])
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "ab")
        #expect(harness.value == "ab")
    }

    @available(macOS 14, *)
    @Test func aHoldWaitsWhileTheFieldComposesAndEndsWhenItStops() {
        let harness = Harness()
        harness.answer = { String($0.prefix(5)) }
        harness.type("abcd")
        harness.composing = "abcdにほん"
        harness.type("abcdにほん")
        #expect(harness.value == "abcdに")
        harness.advance(milliseconds: 500)
        #expect(harness.shown == "abcdにほん")
        #expect(harness.settled.phase == .holding)
        harness.composing = nil
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "abcdに")
        harness.advance(milliseconds: 50)
        #expect(!harness.settled.checking)
    }

    @available(macOS 14, *)
    @Test func aChangeFromTheViewModelWaitsForTheCompositionAndThenShows() {
        let harness = Harness()
        harness.type("a")
        harness.composing = "aにほん"
        harness.type("aにほん")
        harness.value = "Server"
        #expect(harness.shown == "aにほん")
        harness.advance(milliseconds: 200)
        #expect(harness.shown == "aにほん")
        let revision = harness.settled.revision
        harness.composing = nil
        harness.advance(milliseconds: 50)
        #expect(harness.settled.revision == revision + 1)
        #expect(harness.shown == "Server")
    }

    /// The composition is committed as last marked, which sets nothing, and the field does not take the released
    /// value: the view gives it its own text, then the value again.
    @available(macOS 14, *)
    @Test func aReleaseTheFieldDidNotTakeIsMadeAgain() {
        let harness = Harness()
        harness.answer = { String($0.prefix(5)) }
        harness.composing = "abcd日本"
        harness.type("abcd日本")
        harness.advance(milliseconds: 200)
        harness.composing = nil
        harness.fieldText = "abcd日本"
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "abcd日")
        let revision = harness.settled.revision
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "abcd日本")
        #expect(harness.settled.revision == revision + 1)
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "abcd日")
        harness.fieldText = "abcd日"
        harness.advance(milliseconds: 50)
        #expect(!harness.settled.checking)
    }

    /// A field that never takes the value, as one wrongly counted as this view's would: the view releases three
    /// times, then stops until the next edit.
    @available(macOS 14, *)
    @Test func aReleaseIsMadeAtMostThreeTimes() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.fieldText = "ab"
        harness.type("ab")
        harness.advance(milliseconds: 1000)
        #expect(!harness.settled.checking)
        #expect(harness.shown == "AB")
        #expect(harness.settled.revision == 5)
    }

    @available(macOS 14, *)
    @Test func anEditInsideAnApplyIsHeldUntilTheApplyHasSetTheValue() {
        let harness = Harness()
        // The model takes the edit only after the current apply: during the set it still reads the old value.
        harness.answer = { _ in harness.value }
        harness.type("Auto")
        #expect(harness.shown == "Auto")
        harness.value = "Auto"
        harness.advance(milliseconds: 50)
        #expect(harness.shown == "Auto")
        #expect(harness.settled.held == nil)
    }

    @available(macOS 14, *)
    @Test func resetForgetsTheHoldAndTheLastProposal() {
        let harness = Harness()
        harness.answer = { $0.uppercased() }
        harness.type("a")
        harness.settled.reset()
        #expect(harness.shown == "A")
        #expect(!harness.settled.checking)
        harness.advance(milliseconds: 50)
        harness.answer = { $0 }
        harness.value = "a"
        harness.type("a")
        #expect(harness.proposals == ["a", "a"])
    }

    @available(macOS 14, *)
    @Test func aTextProposedForAnotherBindingIsProposedToTheNewOne() {
        let harness = Harness()
        harness.type("a")
        // The view now shows another model's value: the same view state, another binding.
        harness.value = ""
        harness.type("a")
        #expect(harness.proposals == ["a", "a"])
    }
}
