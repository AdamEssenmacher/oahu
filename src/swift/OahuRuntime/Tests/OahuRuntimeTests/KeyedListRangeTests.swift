import Foundation
@testable import OahuRuntime
import Testing

/// A list of rows with the keys `a`, `b` and `c`.
private func list() -> OahuKeyedList<TaskRow> {
    let rows = [TaskRow("a"), TaskRow("b"), TaskRow("c")]
    return OahuKeyedList(rows: rows, keys: Set(rows.map(\.id)))
}

/// How many items `items` has in `bounds`, read as any collection is.
private func count<Items: Collection>(_ items: Items, _ bounds: Range<Items.Index>) -> Int { items[bounds].count }

/// How many items `items` has up to and with the one at `last`, read as any collection is.
private func count<Items: Collection>(_ items: Items, through last: Items.Index) -> Int { items[...last].count }

// Reads of a keyed list by index and by range: inside the list they give its rows, and outside it they end the process
// with a message.
struct KeyedListRangeTests {
    @Test func readsInsideTheListGiveItsRows() {
        let list = list()

        #expect(list.map(\.key) == ["a", "b", "c"])
        #expect(list.indices.map { list[$0].key } == ["a", "b", "c"])
        #expect([list[0].key, list[2].key] == ["a", "c"])
        #expect(list.first?.key == "a")
        #expect(list.last?.key == "c")
        #expect(list.reversed().map(\.key) == ["c", "b", "a"])
    }

    @Test func rangesInsideTheListGiveTheirRowsAtTheListsPositions() {
        let list = list()

        #expect(list[1..<3].map(\.key) == ["b", "c"])
        #expect(list[1..<3].indices == 1..<3)
        #expect(list[1..<3][2].key == "c")
        #expect(list[0..<3].map(\.key) == ["a", "b", "c"])
        #expect(list[...].count == 3)
        #expect(list[1...].map(\.key) == ["b", "c"])
        #expect(list[...1].map(\.key) == ["a", "b"])
        #expect(list[0...2].count == 3)
        #expect(list.prefix(2).map(\.key) == ["a", "b"])
        #expect(list.prefix(9).count == 3)
        #expect(list.suffix(2).map(\.key) == ["b", "c"])
        #expect(list.dropFirst().map(\.key) == ["b", "c"])
        #expect(list.dropFirst(9).isEmpty)
    }

    @Test func closedRangesInsideTheListGiveTheirRows() {
        let list = list()

        #expect(list[0...0].map(\.key) == ["a"])
        #expect(list[1...2].map(\.key) == ["b", "c"])
        #expect(list[...2].map(\.key) == ["a", "b", "c"])
        #expect(list.prefix(through: 1).map(\.key) == ["a", "b"])
        #expect(count(list, through: 2) == 3)
    }

    @Test func stepsVisitEachRowInBothDirections() {
        let list = list()

        #expect(list.index(after: 0) == 1)
        #expect(list.index(after: 2) == list.count)
        #expect(list.index(before: list.endIndex) == 2)
        #expect(list.index(before: 1) == 0)

        var forwards: [String] = []
        var index = list.startIndex
        while index < list.endIndex, forwards.count < 9 {
            forwards.append(list[index].key)
            list.formIndex(after: &index)
        }
        #expect(forwards == ["a", "b", "c"])
        #expect(index == 3)

        var backwards: [String] = []
        while index > list.startIndex, backwards.count < 9 {
            list.formIndex(before: &index)
            backwards.append(list[index].key)
        }
        #expect(backwards == ["c", "b", "a"])
        #expect(index == 0)
        #expect(list.reversed().map(\.key) == ["c", "b", "a"])
        #expect(list.lastIndex { $0.key == "a" } == 0)
    }

    @Test func theEmptyRangeIsValidAnywhereInTheListAndAtItsEnd() {
        let list = list()
        let empty = OahuKeyedList<TaskRow>(rows: [], keys: [])

        #expect(list[0..<0].isEmpty)
        #expect(list[3..<3].isEmpty)
        #expect(empty[0..<0].isEmpty)
        #expect(empty.first == nil)
        #expect(empty.prefix(2).isEmpty)
    }

    // Exit tests run on the build machine only.
    #if compiler(>=6.2) && os(macOS)
    @Test func anIndexAtTheCountEndsTheProcess() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            _ = list()[3]
        }
        expectStop(result, "Row index 3 is out of range for a keyed list of size 3.")
    }

    @Test func aNegativeIndexEndsTheProcess() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            _ = list()[-1]
        }
        expectStop(result, "Row index -1 is out of range for a keyed list of size 3.")
    }

    // The largest and the smallest integer have no next and no previous one, so the step itself stops.
    @Test func aClosedRangeToTheLargestIndexEndsTheProcess() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            _ = list()[...Int.max]
        }
        expectStop(result, "Row index \(Int.max) is out of range for a keyed list of size 3.")
    }

    @Test func aStepAfterTheLargestIndexEndsTheProcess() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            _ = list().index(after: Int.max)
        }
        expectStop(result, "Row index \(Int.max) is out of range for a keyed list of size 3.")
    }

    @Test func aStepBeforeTheSmallestIndexEndsTheProcess() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            _ = list().index(before: Int.min)
        }
        expectStop(result, "Row index \(Int.min) is out of range for a keyed list of size 3.")
    }

    @Test func aClosedRangeFromTheSmallestIndexEndsTheProcess() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            _ = list()[Int.min...0]
        }
        expectStop(result, "Row range \(Int.min)..<1 is out of range for a keyed list of size 3.")
    }

    /// A step out of the list is not a stop. The read of the position it gives is.
    @Test func aReadAStepBeforeTheFirstRowEndsTheProcess() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            let list = list()
            _ = list[list.index(before: 0)]
        }
        expectStop(result, "Row index -1 is out of range for a keyed list of size 3.")
    }

    @Test func aRangePastTheEndEndsTheProcess() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            _ = list()[2..<4]
        }
        expectStop(result, "Row range 2..<4 is out of range for a keyed list of size 3.")
    }

    @Test func aRangeStartingBelowZeroEndsTheProcess() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            _ = list()[-1..<2]
        }
        expectStop(result, "Row range -1..<2 is out of range for a keyed list of size 3.")
    }

    // Swift turns a closed range into a half-open one with the step after its upper bound, and the message names that.
    @Test func aClosedRangeWithTheCountAsItsEndEndsTheProcess() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            _ = list()[...3]
        }
        expectStop(result, "Row range 0..<4 is out of range for a keyed list of size 3.")
    }

    @Test func aClosedRangePastTheEndEndsTheProcess() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            _ = list()[...9]
        }
        expectStop(result, "Row range 0..<10 is out of range for a keyed list of size 3.")
    }

    @Test func aClosedRangeFromARowPastTheEndEndsTheProcess() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            _ = list()[1...9]
        }
        expectStop(result, "Row range 1..<10 is out of range for a keyed list of size 3.")
    }

    @Test func aPrefixThroughAnIndexPastTheEndEndsTheProcess() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            _ = list().prefix(through: 9)
        }
        expectStop(result, "Row range 0..<10 is out of range for a keyed list of size 3.")
    }

    @Test func aClosedRangePastTheEndInGenericCodeEndsTheProcess() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            _ = count(list(), through: 9)
        }
        expectStop(result, "Row range 0..<10 is out of range for a keyed list of size 3.")
    }

    @Test func aClosedRangeStartingBelowZeroEndsTheProcess() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            _ = list()[(-1)...1]
        }
        expectStop(result, "Row range -1..<2 is out of range for a keyed list of size 3.")
    }

    /// Generic code reaches the same check: the list's subscript is the collection's own, not one beside it.
    @Test func aRangePastTheEndInGenericCodeEndsTheProcess() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            _ = count(list(), 2..<4)
        }
        expectStop(result, "Row range 2..<4 is out of range for a keyed list of size 3.")
    }
    #endif
}
