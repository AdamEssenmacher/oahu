import OahuRuntime
import SwiftUI

extension DynamicViewContent {
    /// Lets the user reorder a keyed list's rows, and hands each move to the view model in the contract's terms:
    /// `from`, the row's index before the move, and `to`, its index after it, as a keyed list's `Move` operation has
    /// them.
    ///
    /// ```swift
    /// ForEach(model.tasks) { TaskCell(task: $0) }
    ///     .onMoveRow(in: { model.tasks }) { from, to in model.move(from: from, to: to) }
    /// ```
    ///
    /// `rows` returns the list this `ForEach` shows, as the model holds it now. A drag of several rows becomes one
    /// call of `perform` for each row that has to move, last row first: each goes just before the dragged row after
    /// it, wherever the view model left that row, and the last just before the row the drop landed on, or at the end.
    /// The view model settles each call before the next, and the next is worked out again, by key, from the rows it
    /// settled on, so a move it refused or changed does not derail the rest. A dragged row that is no longer in the
    /// list is skipped. If the row the drop landed on is gone too, the rows not yet moved stay where they are. A row
    /// already in place calls nothing, so a drop that changes nothing calls nothing.
    @MainActor
    public func onMoveRow<Row: OahuKeyedRow>(
        in rows: @escaping @MainActor () -> OahuKeyedList<Row>,
        perform: @escaping @MainActor (_ from: Int, _ to: Int) -> Void
    ) -> some DynamicViewContent {
        onMove { offsets, toOffset in
            // SwiftUI reports a move on the main thread.
            MainActor.assumeIsolated {
                RowDrag(offsets: offsets, toOffset: toOffset, rows: rows()).perform(rows: rows, move: perform)
            }
        }
    }
}

/// A drag of rows in a keyed list, as SwiftUI reports it, held by key: the rows dragged, in list order, and the row
/// they land before.
struct RowDrag: Equatable {
    /// The dragged rows, in the order they had in the list.
    let keys: [OahuKey]
    /// The first row at or after the drop offset that was not dragged, or nil when the drop was at the end.
    let anchor: OahuKey?

    /// The drag SwiftUI's `onMove` reports: `offsets` of the dragged rows and `toOffset`, the drop offset in the list
    /// before the rows are removed. Offsets outside the list are ignored, and the drop offset is clamped to it.
    init<Row: OahuKeyedRow>(offsets: IndexSet, toOffset: Int, rows: OahuKeyedList<Row>) {
        keys = offsets.filter { rows.indices.contains($0) }.map { rows[$0].id }
        let start = min(max(toOffset, 0), rows.count)
        anchor = (start..<rows.count).first { !offsets.contains($0) }.map { rows[$0].id }
    }

    enum Step: Equatable {
        /// Run the member with these indexes.
        case move(from: Int, to: Int)
        /// Nothing to do for this row: it is gone, or already in place.
        case skip
        /// The row to land before is gone: move nothing more.
        case stop
    }

    /// The move that puts the row with `key` just before the row with key `before` in `rows`, or at the end when
    /// `before` is nil.
    func step<Row: OahuKeyedRow>(for key: OahuKey, before: OahuKey?, in rows: OahuKeyedList<Row>) -> Step {
        guard let from = rows.index(forKey: key) else { return .skip }
        let insertion: Int
        if let before {
            guard let index = rows.index(forKey: before) else { return .stop }
            insertion = index
        } else {
            insertion = rows.count
        }
        // SwiftUI's offset counts the row itself; the contract's `to` is the index after the row is removed.
        let to = from < insertion ? insertion - 1 : insertion
        return to == from ? .skip : .move(from: from, to: to)
    }

    /// Moves each dragged row in turn, last first, reading the rows again before each step.
    @MainActor
    func perform<Row: OahuKeyedRow>(
        rows: @MainActor () -> OahuKeyedList<Row>, move: @MainActor (_ from: Int, _ to: Int) -> Void
    ) {
        // The dragged row handled last that is in the list: the next one goes just before it.
        var next: OahuKey?
        for key in keys.reversed() {
            let current = rows()
            let before = next.flatMap { current.contains(key: $0) ? $0 : nil } ?? anchor
            switch step(for: key, before: before, in: current) {
            case let .move(from, to):
                move(from, to)
                next = key
            case .skip:
                if current.contains(key: key) { next = key }
            case .stop:
                return
            }
        }
    }
}
