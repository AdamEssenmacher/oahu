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

    /// Generic code reaches the same check: the list's subscript is the collection's own, not one beside it.
    @Test func aRangePastTheEndInGenericCodeEndsTheProcess() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            _ = count(list(), 2..<4)
        }
        expectStop(result, "Row range 2..<4 is out of range for a keyed list of size 3.")
    }
    #endif
}
