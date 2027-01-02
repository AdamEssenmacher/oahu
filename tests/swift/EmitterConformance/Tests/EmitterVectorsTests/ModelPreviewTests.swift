@testable import EmitterVectors
import Observation
import OahuRuntime
import Testing

// The model of the Hostile contract, played on a preview port: its streams are named as Swift keywords, as the model's
// own members and as its handle, and its types as the standard library's, so this file names the standard library's
// with its module, as generated code does. Each test makes its model with `preview`, so no C# runs.

/// Counts the changes observation reports. Observation calls its closure on the thread that changes the value: here,
/// the main actor, which the tests run on.
private final class Changes: @unchecked Swift.Sendable {
    var count = 0
}

/// Counts every change of what `read` reads from now on. Observation reports only the first change after it starts to
/// track, before the value changes; so each report counts one and tracks again at once, and a second change in the same
/// setter is counted too. The models are on the main actor, where the tests change them, so the report comes there.
/// The registrar keeps the closure for as long as it tracks, so `read` holds its model weakly, or the model outlives its
/// test.
@Swift.MainActor
private func observe(_ read: @escaping @Swift.MainActor @Sendable () -> Swift.Void) -> Changes {
    let changes = Changes()
    track(read, changes)
    return changes
}

@Swift.MainActor
private func track(_ read: @escaping @Swift.MainActor @Sendable () -> Swift.Void, _ changes: Changes) {
    withObservationTracking(read) {
        Swift.MainActor.assumeIsolated {
            changes.count += 1
            track(read, changes)
        }
    }
}

@Swift.MainActor
struct ModelPreviewTests {
    // Each state, editable and keyed list starts with the value given, or the default: nil for a nullable value and
    // [] for a list.
    @Test func aPreviewStartsWithTheValuesGivenAndTheDefaults() {
        let model = Hostile.preview(connection: "c")

        #expect(model.connection == "c")
        #expect(model.default == nil)
        #expect(model.class == [])
        #expect(model.`init`.isEmpty)
        #expect(model.operator == nil)
        #expect(model.registrar == nil)
        model._close()
    }

    // An observed model is released after its test: the tracking it keeps does not hold it, and both its edits count.
    @Test func anObservedModelIsReleasedAfterItsScope() {
        weak var released: Hostile?
        let changes: Changes
        do {
            let model = Hostile.preview(connection: "c")
            released = model
            changes = observe { [weak model] in _ = model?.class }
            model.class = ["a"]
            model.class = ["b"]
            model._close()
        }

        #expect(changes.count == 2)
        #expect(released == nil)
    }

    @Test func aStateTheHandleSetsNotifiesItsObserverOnce() {
        let model = Hostile.preview(
            default: .header(key: "h", maybe: nil),
            connection: "c",
            registrar: [[ID(number: 1), nil]]
        ) { preview in
            preview.onValue { preview, connection in preview.setConnection(connection) }
        }
        #expect(model.default == .header(key: "h", maybe: nil))
        #expect(model.registrar == [[ID(number: 1), nil]])

        let changes = observe { [weak model] in _ = model?.connection }
        model.value("d")

        #expect(model.connection == "d")
        #expect(changes.count == 1)
    }

    // Without a handler, an edit is accepted as proposed: the getter has it when the setter returns, and the change
    // notifies once.
    @Test func anEditIsAcceptedAsProposedByDefault() {
        let model = Hostile.preview(connection: "c")

        let changes = observe { [weak model] in _ = model?.class }
        model.class = ["a", "b"]

        #expect(model.class == ["a", "b"])
        #expect(changes.count == 1)

        model.operator = 3
        #expect(model.operator == 3)
    }

    // An edit the view model refuses leaves the settled value, and notifies once all the same, so a control reads the
    // settled value again.
    @Test func aRefusedEditKeepsTheSettledValueAndNotifiesOnce() {
        var proposed: [Swift.Int32?] = []
        let model = Hostile.preview(connection: "c", operator: 1) { preview in
            preview.onOperator { _, value in proposed.append(value) }
        }

        let changes = observe { [weak model] in _ = model?.operator }
        model.operator = 2

        #expect(model.operator == 1)
        #expect(proposed == [2])
        #expect(changes.count == 1)
    }

    @Test func aListEditNormalizedToAnotherSpellingNotifiesAgainForTheCorrection() {
        let model = Hostile.preview(connection: "c") { preview in
            preview.onClass { preview, _ in preview.setClass(["\u{E9}"]) }
        }
        let changes = observe { [weak model] in _ = model?.class }
        model.class = ["e\u{301}"]
        #expect(model.class.first?.utf8.elementsEqual("\u{E9}".utf8) == true)
        #expect(changes.count == 2)
        model._close()
    }

    // An edit the view model settles otherwise gives the settled value.
    @Test func anEditSettledOtherwiseGivesTheSettledValue() {
        let model = Hostile.preview(connection: "c") { preview in
            preview.onClass { preview, value in preview.setClass(value.map { $0 + "!" }) }
        }

        model.class = ["a"]

        #expect(model.class == ["a!"])
    }

    @Test func valuedAndUnitEventsArrive() async {
        var handle: Hostile.Preview?
        let model = Hostile.preview(connection: "c") { handle = $0 }

        var previews = model.preview.makeAsyncIterator()
        var repeats = model.repeat.makeAsyncIterator()
        handle?.emitPreview(ID(number: 7))
        handle?.emitRepeat()
        // Closing ends both streams, so each iterator gives what it holds and then nil: an occurrence that did not
        // arrive fails here at once instead of waiting forever.
        model._close()

        #expect(await previews.next() == ID(number: 7))
        #expect(await previews.next() == nil)
        #expect(await repeats.next() != nil)
        #expect(await repeats.next() == nil)
    }

    @Test func aKeyedListTheHandleSetsAndUpdates() {
        var handle: Hostile.Preview?
        let model = Hostile.preview(init: [.header(key: "a", maybe: nil)], connection: "c") { handle = $0 }
        #expect(model.`init`.count == 1)

        let changes = observe { [weak model] in _ = model?.`init` }
        handle?.updateInit([.insert(index: 1, item: .card(key: "b", owner: ID(number: 2), others: []))])

        #expect(model.`init`.count == 2)
        #expect(model.`init`[1].id == OahuKey("b"))
        #expect(changes.count == 1)
    }

    // Methods named as keywords and as the model's own members can be called, and a parameter named self is passed.
    @Test func methodsNamedAsKeywordsReachTheirHandlers() {
        var returned: [Preview?] = []
        var closes = 0
        var runs: [[ID]] = []
        let model = Hostile.preview(connection: "c") { preview in
            preview.onReturn { _, value in returned.append(value) }
            preview.onClose { _ in closes += 1 }
            preview.onRun { _, value in runs.append(value) }
        }

        model.return(.header(key: "r", maybe: ID(number: 3)))
        model.close()
        model.run([ID(number: 4)])
        model.return(nil)

        #expect(returned == [.header(key: "r", maybe: ID(number: 3)), nil])
        #expect(closes == 1)
        #expect(runs == [[ID(number: 4)]])
    }

    // A method that returns a Task, awaited on a preview, returns once its handler has, with what the handler gave on
    // the model: the preview port answers that the call has completed. Keyword names and a parameter named self are
    // awaited as they are called.
    @Test func anAwaitedMethodReturnsWhenItsHandlerHas() async {
        var returned: [Preview?] = []
        var closes = 0
        let model = Hostile.preview(connection: "c") { preview in
            preview.onReturn { preview, value in
                returned.append(value)
                preview.setConnection("returned")
            }
            preview.onClose { _ in closes += 1 }
        }

        await model.return(.header(key: "r", maybe: nil))
        #expect(model.connection == "returned")
        await model.close()

        #expect(returned == [.header(key: "r", maybe: nil)])
        #expect(closes == 1)
    }

    // Once the model has closed its connection, the handle does nothing.
    @Test func aClosedModelIgnoresTheHandle() {
        var handle: Hostile.Preview?
        let model = Hostile.preview(connection: "c") { handle = $0 }

        model._close()
        handle?.setConnection("d")

        #expect(model.connection == "c")
    }
}
