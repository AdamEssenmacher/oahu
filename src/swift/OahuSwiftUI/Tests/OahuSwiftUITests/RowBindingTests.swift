import OahuRuntime
import SwiftUI
import Testing
@testable import OahuSwiftUI

/// `Binding.row`, against a preview model whose view model settles each edit of a row before the edit returns.
@MainActor
struct RowBindingTests {
    /// The binding a `ForEach` over `viewModel`'s rows makes for `row`, which edits the row's text.
    @available(macOS 14, iOS 17, *)
    private func text(of row: TextRow, in viewModel: RowsViewModel<TextRow>) -> Binding<String> {
        let model = viewModel.model
        return .row(row, \.text, in: { model.rows }) { model.edit(TextRow(key: row.key, text: $0)) }
    }

    @available(macOS 14, iOS 17, *)
    private func texts(_ viewModel: RowsViewModel<TextRow>) -> [String] {
        viewModel.model.rows.map { "\($0.key):\($0.text)" }
    }

    // Straight after each set the binding gives the value the view model settled on: the text as typed, the text
    // changed, or, refused, the text from before.
    @available(macOS 14, iOS 17, *)
    @Test func aSetGivesTheSettledValueAtOnce() {
        let viewModel = RowsViewModel([TextRow(key: "a", text: ""), TextRow(key: "b", text: "")]) { edit, current in
            if edit.text.contains(where: \.isNumber) { return current }
            return TextRow(key: edit.key, text: edit.text.hasPrefix("up") ? edit.text.uppercased() : edit.text)
        }
        let drawn = viewModel.model.rows[0]
        let binding = text(of: drawn, in: viewModel)
        binding.wrappedValue = "ab"
        #expect(binding.wrappedValue == "ab")
        binding.wrappedValue = "upab"
        #expect(binding.wrappedValue == "UPAB")
        binding.wrappedValue = "UPAB1"
        #expect(binding.wrappedValue == "UPAB")
        #expect(texts(viewModel) == ["a:UPAB", "b:"])
        #expect(viewModel.edits.map(\.text) == ["ab", "upab", "UPAB1"])
    }

    // The row moves, and the view model then changes its text: the binding made before the move reads the row
    // where it is now, and its set edits that row.
    @available(macOS 14, iOS 17, *)
    @Test func theBindingFollowsItsRowAfterAMove() {
        let viewModel = RowsViewModel(["a", "b", "c"].map { TextRow(key: $0, text: $0) })
        let binding = text(of: viewModel.model.rows[0], in: viewModel)
        viewModel.apply(.move(from: 0, to: 2), .replace(index: 2, item: TextRow(key: "a", text: "moved")))
        #expect(binding.wrappedValue == "moved")
        binding.wrappedValue = "moved!"
        #expect(binding.wrappedValue == "moved!")
        #expect(texts(viewModel) == ["b:b", "c:c", "a:moved!"])
        #expect(viewModel.edits == [TextRow(key: "a", text: "moved!")])
    }

    // Once the row is gone, the binding gives the row as it was last drawn, and a set sends nothing.
    @available(macOS 14, iOS 17, *)
    @Test func aGoneRowGivesItsLastDrawnValueAndDropsASet() {
        let viewModel = RowsViewModel([TextRow(key: "a", text: "kept"), TextRow(key: "b", text: "")])
        let binding = text(of: viewModel.model.rows[0], in: viewModel)
        viewModel.remove("a")
        #expect(binding.wrappedValue == "kept")
        binding.wrappedValue = "lost"
        #expect(binding.wrappedValue == "kept")
        #expect(viewModel.edits.isEmpty)
        #expect(texts(viewModel) == ["b:"])
    }

    // A row added back with the same key is the row the key names: the binding gives the model's text for it, not
    // the text it was drawn with, and edits it again.
    @available(macOS 14, iOS 17, *)
    @Test func aRowAddedBackWithTheSameKeyGivesTheModelsText() {
        let viewModel = RowsViewModel([TextRow(key: "a", text: "old"), TextRow(key: "b", text: "")])
        let binding = text(of: viewModel.model.rows[0], in: viewModel)
        viewModel.remove("a")
        viewModel.apply(.insert(index: 1, item: TextRow(key: "a", text: "new")))
        #expect(binding.wrappedValue == "new")
        binding.wrappedValue = "newer"
        #expect(binding.wrappedValue == "newer")
        #expect(texts(viewModel) == ["b:", "a:newer"])
    }

    // "é" as one scalar and as "e" with a combining accent are one `String` but two keys: each binding reads and
    // edits its own row.
    @available(macOS 14, iOS 17, *)
    @Test func canonicallyEquivalentKeysAreTwoRows() {
        let composed = "\u{E9}"
        let decomposed = "e\u{301}"
        let viewModel = RowsViewModel([TextRow(key: composed, text: "one"), TextRow(key: decomposed, text: "two")])
        let first = text(of: viewModel.model.rows[0], in: viewModel)
        let second = text(of: viewModel.model.rows[1], in: viewModel)
        #expect(first.wrappedValue == "one")
        #expect(second.wrappedValue == "two")
        second.wrappedValue = "two!"
        #expect(first.wrappedValue == "one")
        #expect(second.wrappedValue == "two!")
        #expect(viewModel.model.rows.map { Array($0.key.utf8) } == [Array(composed.utf8), Array(decomposed.utf8)])
        #expect(viewModel.model.rows.map(\.text) == ["one", "two!"])
        // Gone, the row gives the value it was drawn with, which for a binding made before the edit is "two".
        viewModel.remove(decomposed)
        #expect(first.wrappedValue == "one")
        #expect(second.wrappedValue == "two")
        second.wrappedValue = "gone"
        #expect(viewModel.edits.map(\.text) == ["two!"])
    }

    // A row that is a union is read through a closure, and edited as its case.
    @available(macOS 14, iOS 17, *)
    @Test func aUnionRowIsReadThroughAClosure() {
        let viewModel = RowsViewModel<EntryRow>([.flag(key: "a", on: false), .note(key: "b", text: "x")]) { edit, _ in
            .note(key: edit.key, text: edit.text.uppercased())
        }
        let model = viewModel.model
        let row = model.rows[1]
        let binding = Binding<String>.row(row, { $0.text }, in: { model.rows }) {
            model.edit(.note(key: row.key, text: $0))
        }
        #expect(binding.wrappedValue == "x")
        binding.wrappedValue = "xy"
        #expect(binding.wrappedValue == "XY")
        #expect(model.rows.map(\.self) == [.flag(key: "a", on: false), .note(key: "b", text: "XY")])
    }

    // A value that is not text: a flag, which the view model refuses to turn on for row b.
    @available(macOS 14, iOS 17, *)
    @Test func aFlagIsBoundToo() {
        let viewModel = RowsViewModel([FlagRow(key: "a", on: false), FlagRow(key: "b", on: false)]) { edit, current in
            edit.key == "b" ? current : edit
        }
        let model = viewModel.model
        let bindings = model.rows.map { row in
            Binding<Bool>.row(row, \.on, in: { model.rows }) { model.edit(FlagRow(key: row.key, on: $0)) }
        }
        bindings[0].wrappedValue = true
        bindings[1].wrappedValue = true
        #expect(bindings.map(\.wrappedValue) == [true, false])
        #expect(viewModel.edits.count == 2)
    }
}
