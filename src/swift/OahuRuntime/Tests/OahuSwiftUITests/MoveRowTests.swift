import Foundation
import OahuRuntime
import Testing
@testable import OahuSwiftUI

/// The steps `onMoveRow` takes for a drag, against a preview model whose view model settles each move.
@MainActor
struct MoveRowTests {
    /// Runs the drag the way the modifier does.
    @available(macOS 14, iOS 17, *)
    private func drag(
        _ offsets: [Int], to toOffset: Int, in model: OrderModel
    ) {
        RowDrag(offsets: IndexSet(offsets), toOffset: toOffset, rows: model.items)
            .perform(rows: { model.items }, move: model.move)
    }

    // Every drag of a five-row list, accepted move by move, leaves the rows as SwiftUI's own move does, and never
    // asks for a move that changes nothing.
    @available(macOS 14, iOS 17, *)
    @Test func everyAcceptedDragMatchesSwiftUIsMove() {
        let keys = ["a", "b", "c", "d", "e"]
        for mask in 1..<(1 << keys.count) {
            let offsets = keys.indices.filter { mask & (1 << $0) != 0 }
            for toOffset in 0...keys.count {
                let log = MoveLog()
                let model = OrderModel.preview(keys, answer: log.accepting())
                drag(offsets, to: toOffset, in: model)
                var expected = keys
                expected.move(fromOffsets: IndexSet(offsets), toOffset: toOffset)
                #expect(model.keys == expected, "\(offsets) to \(toOffset)")
                #expect(log.moves.allSatisfy { $0[0] != $0[1] }, "\(offsets) to \(toOffset)")
                if expected == keys { #expect(log.moves.isEmpty, "\(offsets) to \(toOffset)") }
            }
        }
    }

    // The contract's example: on [a, b, c, d], Move(0, 2) gives [b, c, a, d], and SwiftUI's offset for it is 3.
    @available(macOS 14, iOS 17, *)
    @Test func oneRowMovesWithTheContractsIndexes() {
        let log = MoveLog()
        let model = OrderModel.preview(["a", "b", "c", "d"], answer: log.accepting())
        drag([0], to: 3, in: model)
        #expect(log.moves == [[0, 2]])
        #expect(model.keys == ["b", "c", "a", "d"])
        drag([2], to: 0, in: model)
        #expect(log.moves == [[0, 2], [2, 0]])
        #expect(model.keys == ["a", "b", "c", "d"])
    }

    @available(macOS 14, iOS 17, *)
    @Test func rowsAtBothEndsMoveToTheOtherEnd() {
        let log = MoveLog()
        let model = OrderModel.preview(["a", "b", "c", "d"], answer: log.accepting())
        drag([0], to: 4, in: model)
        #expect(log.moves == [[0, 3]])
        drag([3], to: 0, in: model)
        #expect(log.moves == [[0, 3], [3, 0]])
        #expect(model.keys == ["a", "b", "c", "d"])
    }

    @available(macOS 14, iOS 17, *)
    @Test func aDropInPlaceOrOfNoRowsCallsNothing() {
        let log = MoveLog()
        let model = OrderModel.preview(["a", "b", "c", "d"], answer: log.accepting())
        drag([1], to: 1, in: model)
        drag([1], to: 2, in: model)
        drag([1, 2], to: 1, in: model)
        drag([], to: 0, in: model)
        drag([2, 3], to: 4, in: model)
        #expect(log.moves.isEmpty)
    }

    // The view model refuses c's move to the end; a then goes just before c, where it stayed.
    @available(macOS 14, iOS 17, *)
    @Test func aRefusedMoveDoesNotStopTheRest() {
        let log = MoveLog()
        var first = true
        let model = OrderModel.preview(["a", "b", "c", "d"]) { from, to in
            log.record(from, to)
            defer { first = false }
            return first ? [] : [.move(from: from, to: to)]
        }
        drag([0, 2], to: 4, in: model)
        #expect(log.moves == [[2, 3], [0, 1]])
        #expect(model.keys == ["b", "a", "c", "d"])
    }

    // The view model puts every moved row first. Each next step is worked out from where it put the last one.
    @available(macOS 14, iOS 17, *)
    @Test func aMoveTheViewModelChangedIsFollowedFromWhereItSettled() {
        let log = MoveLog()
        let model = OrderModel.preview(["a", "b", "c", "d"]) { from, to in
            log.record(from, to)
            return [.move(from: from, to: 0)]
        }
        drag([2, 3], to: 1, in: model)
        #expect(log.moves == [[3, 1], [3, 0]])
        #expect(model.keys == ["c", "d", "a", "b"])
    }

    @available(macOS 14, iOS 17, *)
    @Test func aDraggedRowRemovedOnTheWayIsSkipped() {
        let log = MoveLog()
        let model = OrderModel.preview(["a", "b", "c", "d"]) { from, to in
            log.record(from, to)
            // Moves b to the end, then removes a, the other dragged row.
            return [.move(from: from, to: to), .remove(index: 0)]
        }
        drag([0, 1], to: 4, in: model)
        #expect(log.moves == [[1, 3]])
        #expect(model.keys == ["c", "d", "b"])
    }

    // The view model removes b and d, the drop row, instead of moving b before d: a has nothing to land before.
    @available(macOS 14, iOS 17, *)
    @Test func theRestStaysWhenTheRowsToLandBeforeAreRemovedOnTheWay() {
        let log = MoveLog()
        let model = OrderModel.preview(["a", "b", "c", "d"]) { from, to in
            log.record(from, to)
            return [.remove(index: 3), .remove(index: 1)]
        }
        drag([0, 1], to: 3, in: model)
        #expect(log.moves == [[1, 2]])
        #expect(model.keys == ["a", "c"])
    }

    @available(macOS 14, iOS 17, *)
    @Test func offsetsOutsideTheListAreIgnoredAndTheDropIsClamped() {
        let log = MoveLog()
        let model = OrderModel.preview(["a", "b", "c"], answer: log.accepting())
        drag([0, 7], to: 9, in: model)
        #expect(log.moves == [[0, 2]])
        drag([2], to: -1, in: model)
        #expect(log.moves == [[0, 2], [2, 0]])
        #expect(model.keys == ["a", "b", "c"])
    }
}
