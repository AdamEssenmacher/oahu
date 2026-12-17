import Observation
import OahuRuntime

// A hand-written stand-in for the model milestone 9 generates, for a contract whose rows hold a value the screen
// edits, of any of the row types below:
//
//     public interface IRows
//     {
//         IOahuKeyedList<Row> Rows { get; }  // stream 0
//         void Edit(Row edit);               // member 0
//     }

/// A row type the fixture can send and receive.
protocol FixtureRow: OahuKeyedRow, Equatable, Sendable {
    nonisolated static func read(_ reader: inout OahuReader) throws(OahuFormatError) -> Self
    nonisolated static func write(_ writer: inout OahuWriter, _ row: Self) throws(OahuWriteError)
}

/// A row with a text.
struct TextRow: FixtureRow {
    let key: String
    let text: String

    nonisolated static func read(_ reader: inout OahuReader) throws(OahuFormatError) -> TextRow {
        TextRow(key: try reader.readString(), text: try reader.readString())
    }

    nonisolated static func write(_ writer: inout OahuWriter, _ row: TextRow) throws(OahuWriteError) {
        try writer.writeString(row.key)
        try writer.writeString(row.text)
    }
}

/// A row with a flag.
struct FlagRow: FixtureRow {
    let key: String
    let on: Bool

    nonisolated static func read(_ reader: inout OahuReader) throws(OahuFormatError) -> FlagRow {
        FlagRow(key: try reader.readString(), on: try reader.readBool())
    }

    nonisolated static func write(_ writer: inout OahuWriter, _ row: FlagRow) throws(OahuWriteError) {
        try writer.writeString(row.key)
        writer.writeBool(row.on)
    }
}

/// A row that is a union, as generated Swift has one: an enum whose cases each carry the key.
enum EntryRow: FixtureRow {
    case note(key: String, text: String)
    case flag(key: String, on: Bool)

    var key: String {
        switch self {
        case .note(let key, _), .flag(let key, _): key
        }
    }

    /// The text of a note, and "" for a flag.
    var text: String {
        if case .note(_, let text) = self { text } else { "" }
    }

    nonisolated static func read(_ reader: inout OahuReader) throws(OahuFormatError) -> EntryRow {
        switch try reader.readInt() {
        case 0: .note(key: try reader.readString(), text: try reader.readString())
        default: .flag(key: try reader.readString(), on: try reader.readBool())
        }
    }

    nonisolated static func write(_ writer: inout OahuWriter, _ row: EntryRow) throws(OahuWriteError) {
        switch row {
        case .note(let key, let text):
            writer.writeInt(0)
            try writer.writeString(key)
            try writer.writeString(text)
        case .flag(let key, let on):
            writer.writeInt(1)
            try writer.writeString(key)
            writer.writeBool(on)
        }
    }
}

@available(macOS 14, iOS 17, *)
@Observable
@MainActor
final class RowsModel<Row: FixtureRow> {
    private(set) var rows: OahuKeyedList<Row>
    let connection: OahuConnection

    init(connection: OahuConnection) {
        self.connection = connection
        let rows = connection.openList(0, readRow: Row.read)
        self.rows = rows.initial
        rows.onChange { [weak self] in self?.rows = $0 }
    }

    func edit(_ row: Row) {
        connection.run(0) { writer throws(OahuWriteError) in try Row.write(&writer, row) }
    }
}

/// Plays the C# view model: each edit names its row by key, and the row is replaced, before the edit returns, by
/// what `answer` makes of it, unless that equals the row there, as `KeyedListSource.Reconcile` changes nothing
/// then. An edit for a key no row has changes nothing. It can also change the rows on its own, as a server would.
@available(macOS 14, iOS 17, *)
@MainActor
final class RowsViewModel<Row: FixtureRow> {
    private let port = OahuPreviewPort()
    private var rows: [Row]
    /// Every edit received, in order.
    private(set) var edits: [Row] = []
    let model: RowsModel<Row>

    /// `answer` gets the edit and the row there, and gives the row the view model settles on.
    init(_ rows: [Row], answer: @escaping @MainActor (_ edit: Row, _ current: Row) -> Row = { edit, _ in edit }) {
        self.rows = rows
        port.setRows(0, rows, writeRow: Row.write)
        model = RowsModel(connection: OahuConnection(previewPort: port))
        port.on(0, read: Row.read) { [weak self] _, edit in
            guard let self else { return }
            edits.append(edit)
            guard let index = index(of: edit.key) else { return }
            let settled = answer(edit, self.rows[index])
            if settled != self.rows[index] { apply(.replace(index: index, item: settled)) }
        }
    }

    private func index(of key: String) -> Int? {
        rows.firstIndex { OahuKey($0.key) == OahuKey(key) }
    }

    func apply(_ operations: ListOp<Row>...) {
        for operation in operations {
            switch operation {
            case .insert(let index, let item): rows.insert(item, at: index)
            case .remove(let index): rows.remove(at: index)
            case .move(let from, let to): rows.insert(rows.remove(at: from), at: to)
            case .replace(let index, let item): rows[index] = item
            case .clear: rows = []
            }
        }
        port.updateRows(0, operations)
    }

    /// Removes the row with `key`.
    func remove(_ key: String) {
        guard let index = index(of: key) else { return }
        apply(.remove(index: index))
    }
}
