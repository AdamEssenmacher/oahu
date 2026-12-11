import OahuRuntime

// A hand-written stand-in for the model milestone 9 generates, for this contract:
//
//     public interface ITasks
//     {
//         IOahuState<string> Title { get; }          // stream 0
//         IOahuEvents<string> Messages { get; }      // stream 1
//         IOahuKeyedList<TaskRow> Tasks { get; }     // stream 2
//         void Add(string title);                    // member 0
//     }
//
// It uses only the runtime's public API, as generated code does: it imports the runtime without @testable. A
// generated model is also @Observable; this one is not, because Observation needs macOS 14 and the package's tests
// run from macOS 13.

/// The model: one state, one events stream, one keyed list and one method.
@MainActor
final class TasksModel {
    private(set) var title: String
    let messages: OahuEvents<String>
    private(set) var tasks: OahuKeyedList<TaskRow>
    let connection: OahuConnection

    init(connection: OahuConnection) {
        self.connection = connection
        let title = connection.openState(0, read: Self.readTitle)
        messages = connection.openEvents(1, read: Self.readMessage)
        let tasks = connection.openList(2, readRow: TaskRow.read)
        self.title = title.initial
        self.tasks = tasks.initial
        title.onChange { [weak self] in self?.title = $0 }
        tasks.onChange { [weak self] in self?.tasks = $0 }
    }

    func add(title: String) {
        connection.run(0) { writer throws(OahuWriteError) in try writer.writeString(title) }
    }

    func close() {
        connection.close()
    }

    // The codecs, one function per stream and member, shared by the model and its preview.
    nonisolated static func readTitle(_ reader: inout OahuReader) throws(OahuFormatError) -> String {
        try reader.readString()
    }
    nonisolated static func writeTitle(_ writer: inout OahuWriter, _ value: String) throws(OahuWriteError) {
        try writer.writeString(value)
    }
    nonisolated static func readMessage(_ reader: inout OahuReader) throws(OahuFormatError) -> String {
        try reader.readString()
    }
    nonisolated static func writeMessage(_ writer: inout OahuWriter, _ value: String) throws(OahuWriteError) {
        try writer.writeString(value)
    }
    nonisolated static func readAddArgument(_ reader: inout OahuReader) throws(OahuFormatError) -> String {
        try reader.readString()
    }

    /// A model wired to a preview port, which starts with these values. `configure` answers members and keeps the
    /// handle to change the values later.
    static func preview(
        title: String, tasks: [TaskRow], configure: (Preview) -> Void = { _ in }
    ) -> TasksModel {
        let port = OahuPreviewPort()
        let preview = Preview(port)
        preview.setTitle(title)
        preview.setTasks(tasks)
        configure(preview)
        return TasksModel(connection: OahuConnection(previewPort: port))
    }

    /// Plays the view model in a preview: changes the values the screen shows and answers the members it runs.
    ///
    /// It holds the port weakly, so a handler can keep it without keeping the port alive; once the model is gone, its
    /// calls do nothing.
    @MainActor
    struct Preview {
        private weak var port: OahuPreviewPort?

        init(_ port: OahuPreviewPort) { self.port = port }

        func setTitle(_ value: String) {
            port?.setState(0) { writer throws(OahuWriteError) in try TasksModel.writeTitle(&writer, value) }
        }

        func emitMessage(_ value: String) {
            port?.emit(1) { writer throws(OahuWriteError) in try TasksModel.writeMessage(&writer, value) }
        }

        func setTasks(_ rows: [TaskRow]) {
            port?.setRows(2, rows, writeRow: TaskRow.write)
        }

        func updateTasks(_ operations: [ListOp<TaskRow>]) {
            port?.updateRows(2, operations, writeRow: TaskRow.write)
        }

        func onAdd(_ perform: @escaping @MainActor (Preview, String) -> Void) {
            port?.on(0, read: TasksModel.readAddArgument) { port, title in perform(Preview(port), title) }
        }

        /// The titles `add(title:)` was called with, in order.
        var addCalls: [String] {
            (port?.calls ?? []).filter { $0.member == 0 }.compactMap { try? $0.read(TasksModel.readAddArgument) }
        }
    }
}
