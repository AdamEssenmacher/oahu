/// One operation of a keyed list's batch. Its indexes and row keys are checked against the list when the batch is applied.
/// Frozen, so a codec's `switch` over it needs no `@unknown default`; a new operation is a change of the runtime's
/// interface.
@frozen
public enum ListOp<Row> {
    /// Inserts the row at the index. Tag 0.
    case insert(index: Int, item: Row)
    /// Removes the row at the index. Tag 1.
    case remove(index: Int)
    /// Moves the row at one index to another. Tag 2.
    case move(from: Int, to: Int)
    /// Replaces the row at the index with one of the same key. Tag 3.
    case replace(index: Int, item: Row)
    /// Removes every row. Tag 4.
    case clear
}

extension ListOp: Equatable where Row: Equatable {}
extension ListOp: Hashable where Row: Hashable {}
extension ListOp: Sendable where Row: Sendable {}

extension String {
    // A Swift string cannot hold a lone surrogate, so only U+0000 can merge two keys on a runtime without it.
    @inlinable
    var isValidRowKey: Bool { !utf8.contains(0) }
}
