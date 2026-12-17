import OahuSwiftUI
import SwiftUI

/// The text-editing harness: one screen with a SwiftUI `TextField` bound to an editable title, mounted through the
/// SwiftUI library as a .NET host would mount it, over a stand-in exporter. TextEditingUITests types into it with the
/// simulator's keyboard and reads what the field holds back from a label.
///
/// Launch arguments: `-answer <name>` picks how the exporter answers an edit (see `Answer`); `-vertical` makes the
/// field a multi-line one (`axis: .vertical`); `-secure` and `-editor` make it a `SecureField` or a `TextEditor`;
/// `-native` binds the title and the subtitle to a native model that answers the same way, with no Oahu runtime under
/// it (see `NativeNote`); `-rows` shows a list with a text field in each row in place of that screen (see
/// `AnswersScreen`).
@main
struct TextEditingApp: App {
    @State private var mount = Mount(arguments: ProcessInfo.processInfo.arguments)

    var body: some Scene {
        WindowGroup {
            OahuMountView(id: mount.id)
                .safeAreaInset(edge: .bottom) { KeyLogLabel() }
        }
    }
}

@MainActor
final class Mount {
    let id: Int64
    private let screen: OahuScreen

    init(arguments: [String]) {
        let answer = arguments.firstIndex(of: "-answer").flatMap { index in
            arguments.indices.contains(index + 1) ? Answer(rawValue: arguments[index + 1]) : nil
        } ?? .accept
        // Recording starts before the screen shows, so no edit goes unrecorded.
        _ = KeyLog.shared
        _ = Trace.shared
        screen = arguments.contains("-rows") ? Self.rows(answer) : Self.note(answer, arguments)
        id = OahuMounts.register(screen)
    }

    // The screen's content keeps its exporter.
    private static func rows(_ answer: Answer) -> OahuScreen {
        let exporter = AnswersExporter(answer: answer)
        let model = exporter.makeModel()
        return OahuScreen(onClose: model.close) { AnswersScreen(model: model, exporter: exporter) }
    }

    private static func note(_ answer: Answer, _ arguments: [String]) -> OahuScreen {
        let exporter = Exporter(answer: answer, title: "")
        let model = exporter.makeModel()
        let native = arguments.contains("-native") ? NativeNote(answer: answer, title: "") : nil
        let vertical = arguments.contains("-vertical")
        return OahuScreen(onClose: model.close) {
            NoteScreen(model: model, native: native, exporter: exporter, vertical: vertical)
        }
    }
}
