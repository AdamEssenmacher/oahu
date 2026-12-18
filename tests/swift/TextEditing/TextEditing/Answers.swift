import Observation
import OahuRuntime
import OahuSwiftUI
import SwiftUI
import UIKit

// A hand-written stand-in, as `Note` is, for the model of this contract, whose rows hold an editable text:
//
//     public interface IAnswers
//     {
//         IOahuKeyedList<AnswerRow> Rows { get; }  // stream 0
//         void SetText(AnswerRow edit);             // member 0
//     }

struct AnswerRow: OahuKeyedRow, Equatable {
    let key: String
    let text: String

    nonisolated static func read(_ reader: inout OahuReader) throws(OahuFormatError) -> AnswerRow {
        AnswerRow(key: try reader.readString(), text: try reader.readString())
    }

    nonisolated static func write(_ writer: inout OahuWriter, _ row: AnswerRow) throws(OahuWriteError) {
        try writer.writeString(row.key)
        try writer.writeString(row.text)
    }
}

@Observable
@MainActor
final class Answers {
    private(set) var rows: OahuKeyedList<AnswerRow>
    private let connection: OahuConnection

    init(connection: OahuConnection) {
        self.connection = connection
        let rows = connection.openList(0, readRow: AnswerRow.read)
        self.rows = rows.initial
        rows.onChange { [weak self] in self?.rows = $0 }
    }

    func setText(_ edit: AnswerRow) {
        connection.run(0) { writer throws(OahuWriteError) in try AnswerRow.write(&writer, edit) }
    }

    func close() {
        connection.close()
    }
}

/// Plays the C# view model of `Answers`: it replaces the row an edit names before the edit returns, by the text
/// `answer` settles on, and can move, replace, remove and add rows on its own.
@MainActor
final class AnswersExporter {
    private let port = OahuPreviewPort()
    private let answer: Answer
    private var rows = ["a", "b", "c"].map { AnswerRow(key: $0, text: "") }
    private(set) var proposals: [String] = []

    init(answer: Answer) {
        self.answer = answer
        port.setRows(0, rows, writeRow: AnswerRow.write)
        port.on(0, read: AnswerRow.read) { [weak self] _, edit in
            guard let self else { return }
            // An edit for a key no row has is recorded apart, as `gone <key>=<text>`, and changes nothing.
            guard let index = index(of: edit.key) else {
                proposals.append("gone \(edit.key)=\(edit.text)")
                return
            }
            proposals.append("\(edit.key)=\(edit.text)")
            let current = rows[index].text
            let settled = answer.settle(edit.text, current: current, refusals: 0)
            // As `KeyedListSource.Reconcile` does, a row equal to the one there changes nothing.
            if settled != current { apply(.replace(index: index, item: AnswerRow(key: edit.key, text: settled))) }
        }
    }

    func makeModel() -> Answers {
        Answers(connection: OahuConnection(previewPort: port))
    }

    private func index(of key: String) -> Int? {
        rows.firstIndex { $0.key == key }
    }

    private func apply(_ operations: ListOp<AnswerRow>...) {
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

    /// Moves row a to the end, or back to the start when it is there.
    func moveA() {
        guard let from = index(of: "a") else { return }
        apply(.move(from: from, to: from == rows.count - 1 ? 0 : rows.count - 1))
    }

    /// Replaces the text of row a, as a server would.
    func replaceA() {
        guard let index = index(of: "a") else { return }
        apply(.replace(index: index, item: AnswerRow(key: "a", text: "Server")))
    }

    /// Removes row a.
    func removeA() {
        guard let index = index(of: "a") else { return }
        apply(.remove(index: index))
    }

    /// Adds a new row with the key a at the start.
    func addA() {
        guard index(of: "a") == nil else { return }
        apply(.insert(index: 0, item: AnswerRow(key: "a", text: "New")))
    }

    /// The rows, `<key>:<text>` each, in order.
    var rowsSummary: String {
        rows.map { "\($0.key):\($0.text)" }.joined(separator: ",")
    }

    /// The edits proposed, in order.
    var proposalsSummary: String {
        proposals.joined(separator: "|")
    }
}

/// The screen of the launch argument `-rows`: a list with a wrapped `TextField` in each of the rows a, b and c, whose
/// accessibility identifier is the row's key; with `-stack` too, a `VStack` in place of the `List`. The view model can
/// change the rows at a tap, or, with the buttons `… on key`, one main-queue turn after the next edit UIKit makes,
/// inside the hold of an edit that settled differently. `Move` moves row a with an animation, `Move plain` without.
/// `Caret 1` puts the focused field's caret after its first character. `Read rows` writes the focused field's text and
/// caret into the `rowsState` label, the rows into `rowsRows`, and the edits proposed, `<key>=<text>` each, or
/// `gone <key>=<text>` for a key no row had, into `rowsProposals`.
struct AnswersScreen: View {
    let model: Answers
    let exporter: AnswersExporter
    @State private var state = ""
    @State private var rows = ""
    @State private var proposals = ""

    var body: some View {
        VStack {
            controls
            if ProcessInfo.processInfo.arguments.contains("-stack") {
                VStack { fields }.padding()
                Spacer()
            } else {
                List { fields }
            }
        }
    }

    private var fields: some View {
        ForEach(model.rows) { row in
            OahuSettled(.row(row, \.text, in: { model.rows }) { model.setText(AnswerRow(key: row.key, text: $0)) }) {
                TextField("Answer", text: $0)
                    .autocorrectionDisabled()
                    .textInputAutocapitalization(.never)
                    .accessibilityIdentifier(row.key)
            }
        }
    }

    private var controls: some View {
        VStack {
            HStack {
                Button("Read rows") { read() }.accessibilityIdentifier("readRows")
                Button("Caret 1") { caretAfterFirst() }.accessibilityIdentifier("caret1")
                Button("Replace") { exporter.replaceA() }.accessibilityIdentifier("replace")
                Button("Add") { exporter.addA() }.accessibilityIdentifier("add")
            }
            HStack {
                Button("Move") { withAnimation { exporter.moveA() } }.accessibilityIdentifier("move")
                Button("Move plain") { exporter.moveA() }.accessibilityIdentifier("movePlain")
                Button("Move on key") { KeyLog.shared.afterNextEdit = { exporter.moveA() } }
                    .accessibilityIdentifier("moveOnKey")
            }
            HStack {
                Button("Remove") { withAnimation { exporter.removeA() } }.accessibilityIdentifier("remove")
                Button("Remove on key") { KeyLog.shared.afterNextEdit = { exporter.removeA() } }
                    .accessibilityIdentifier("removeOnKey")
            }
            Text(verbatim: state).accessibilityIdentifier("rowsState")
            Text(verbatim: rows).accessibilityIdentifier("rowsRows")
            Text(verbatim: proposals).accessibilityIdentifier("rowsProposals")
        }
        .buttonStyle(.borderless)
    }

    private func read() {
        state = "no field"
        if let field = FirstResponder.find() as? UITextInput,
            let all = field.textRange(from: field.beginningOfDocument, to: field.endOfDocument)
        {
            state = "field=\(field.text(in: all) ?? "") caret=\(caret(of: field))"
        }
        rows = exporter.rowsSummary
        proposals = exporter.proposalsSummary
    }

    private func caretAfterFirst() {
        guard let field = FirstResponder.find() as? UITextInput,
            let place = field.position(from: field.beginningOfDocument, offset: 1)
        else { return }
        field.selectedTextRange = field.textRange(from: place, to: place)
    }
}
