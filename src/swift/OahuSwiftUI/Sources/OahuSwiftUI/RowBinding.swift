import OahuRuntime
import SwiftUI

extension Binding {
    /// A binding to a value of one row of a keyed list, which an ordinary method of the contract changes. A text
    /// field in a row uses it inside ``OahuSettled``, as a text field of the screen's own uses an editable's binding:
    ///
    /// ```swift
    /// ForEach(model.answers) { answer in
    ///     OahuSettled(.row(answer, \.text, in: { model.answers }) {
    ///         model.setText(AnswerText(key: answer.key, text: $0))
    ///     }, id: answer.id) { TextField("Answer", text: $0) }
    /// }
    /// ```
    ///
    /// `rows` returns the list this `ForEach` shows, as the model holds it now, and the binding reads the row there,
    /// by its key, each time. So straight after `set` it gives what the view model made of the edit. A binding that
    /// reads `answer.text` instead gives the text from before the edit until the screen draws again, which
    /// ``OahuSettled`` takes for a refusal. The view model must replace the row before the method returns: one that
    /// replaces it later, as after an `await`, is read as refusing the edit, and then as changing the text itself.
    ///
    /// Once the row is gone from the list, the binding gives the value of `row`, the row as it was last drawn, so the
    /// field does not change as its row leaves the screen, and drops what it is set to, so nothing typed there
    /// reaches the view model, or a row added later with the same key.
    ///
    /// `value` reads the value of a row: a key path, or for a row that is a union a closure that reads it from each
    /// case. Finding the row takes time in proportion to the rows before it.
    @MainActor
    public static func row<Row: OahuKeyedRow>(
        _ row: Row, _ value: @escaping @MainActor (Row) -> Value,
        in rows: @escaping @MainActor () -> OahuKeyedList<Row>,
        set: @escaping @MainActor (Value) -> Void
    ) -> Binding<Value> {
        let key = row.id
        return Binding(
            get: { value(rows()[key: key] ?? row) },
            set: { proposed in
                guard rows().contains(key: key) else { return }
                set(proposed)
            })
    }
}
