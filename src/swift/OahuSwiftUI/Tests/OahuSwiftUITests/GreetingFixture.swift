import Observation
import OahuRuntime
import SwiftUI

// A hand-written stand-in for the model milestone 9 generates, for this contract:
//
//     public interface IGreeting
//     {
//         IOahuState<string> Title { get; }   // stream 0
//         void Rename(string title);         // member 0
//     }
//
// It uses only the runtime's public API, as generated code does. Like a generated model it is @Observable, so its
// tests need macOS 14; the package's floor is macOS 13.

@available(macOS 14, iOS 17, *)
@Observable
@MainActor
final class Greeting {
    private(set) var title: String
    let connection: OahuConnection

    init(connection: OahuConnection) {
        self.connection = connection
        let title = connection.openState(0, read: Self.readTitle)
        self.title = title.initial
        title.onChange { [weak self] in self?.title = $0 }
    }

    func rename(_ title: String) {
        connection.run(0) { writer throws(OahuWriteError) in try writer.writeString(title) }
    }

    func close() {
        connection.close()
    }

    nonisolated static func readTitle(_ reader: inout OahuReader) throws(OahuFormatError) -> String {
        try reader.readString()
    }

    nonisolated static func writeTitle(_ writer: inout OahuWriter, _ value: String) throws(OahuWriteError) {
        try writer.writeString(value)
    }

    /// A model on a preview port that starts with `title`; `configure` keeps the handle to change it later.
    static func preview(title: String, configure: (Preview) -> Void = { _ in }) -> Greeting {
        let port = OahuPreviewPort()
        let preview = Preview(port)
        preview.setTitle(title)
        configure(preview)
        return Greeting(connection: OahuConnection(previewPort: port))
    }

    /// Plays the view model: changes the title the screen shows. It holds the port weakly.
    @MainActor
    struct Preview {
        private weak var port: OahuPreviewPort?

        init(_ port: OahuPreviewPort) { self.port = port }

        func setTitle(_ value: String) {
            port?.setState(0) { writer throws(OahuWriteError) in try Greeting.writeTitle(&writer, value) }
        }
    }
}

/// The app's screen for the contract. It records each title its body draws, so a test can see what was drawn without
/// reading pixels.
@available(macOS 14, iOS 17, *)
struct GreetingScreen: View {
    let model: Greeting
    let log: DrawLog

    var body: some View {
        let title = model.title
        let _ = log.record(title)
        Text(title)
            .onDisappear { log.recordLeaving() }
    }
}

/// What a screen did, in order: each title its body drew, and `DrawLog.left` when it left the hierarchy. Not
/// observed: the body writes it while SwiftUI draws.
@MainActor
final class DrawLog {
    static let left = "<left>"

    private(set) var events: [String] = []

    /// The titles the body drew, in order.
    var titles: [String] { events.filter { $0 != Self.left } }

    var last: String? { titles.last }

    func record(_ title: String) {
        events.append(title)
    }

    func recordLeaving() {
        events.append(Self.left)
    }
}
