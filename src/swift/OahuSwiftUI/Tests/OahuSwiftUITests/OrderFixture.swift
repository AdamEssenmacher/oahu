import Observation
import OahuRuntime

// A hand-written stand-in for the model milestone 9 generates, for this contract:
//
//     public interface IOrder
//     {
//         IOahuKeyedList<Item> Items { get; }   // stream 0
//         void Move(Reorder move);             // member 0, a record of two ints
//     }

/// A row with nothing but its key.
struct ItemRow: OahuKeyedRow, Equatable {
    let key: String

    nonisolated static func read(_ reader: inout OahuReader) throws(OahuFormatError) -> ItemRow {
        ItemRow(key: try reader.readString())
    }

    nonisolated static func write(_ writer: inout OahuWriter, _ row: ItemRow) throws(OahuWriteError) {
        try writer.writeString(row.key)
    }
}

@available(macOS 14, iOS 17, *)
@Observable
@MainActor
final class OrderModel {
    private(set) var items: OahuKeyedList<ItemRow>
    let connection: OahuConnection

    init(connection: OahuConnection) {
        self.connection = connection
        let items = connection.openList(0, readRow: ItemRow.read)
        self.items = items.initial
        items.onChange { [weak self] in self?.items = $0 }
    }

    func move(from: Int, to: Int) {
        connection.run(0) { writer throws(OahuWriteError) in
            try writer.writeInt(exactly: from)
            try writer.writeInt(exactly: to)
        }
    }

    /// The keys in order.
    var keys: [String] { items.map(\.key) }

    nonisolated static func readMove(_ reader: inout OahuReader) throws(OahuFormatError) -> (Int, Int) {
        let from = try reader.readInt()
        let to = try reader.readInt()
        return (Int(from), Int(to))
    }

    /// A model on a preview port that starts with rows of `keys`. The view model answers each move with the batch
    /// `answer` gives, which may be the move itself, nothing, or something else.
    static func preview(
        _ keys: [String], answer: @escaping @MainActor (_ from: Int, _ to: Int) -> [ListOp<ItemRow>]
    ) -> OrderModel {
        let port = OahuPreviewPort()
        port.setRows(0, keys.map(ItemRow.init), writeRow: ItemRow.write)
        port.on(0, read: readMove) { port, move in port.updateRows(0, answer(move.0, move.1)) }
        return OrderModel(connection: OahuConnection(previewPort: port))
    }
}

/// The moves a model's member received, in order.
@MainActor
final class MoveLog {
    private(set) var moves: [[Int]] = []

    func record(_ from: Int, _ to: Int) {
        moves.append([from, to])
    }

    /// A view model that accepts every move as proposed.
    func accepting() -> @MainActor (Int, Int) -> [ListOp<ItemRow>] {
        { from, to in
            self.record(from, to)
            return [.move(from: from, to: to)]
        }
    }
}
