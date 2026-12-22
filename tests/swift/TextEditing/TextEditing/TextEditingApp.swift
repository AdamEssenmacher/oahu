import OahuSwiftUI
import SwiftUI
import UIKit

/// The text-editing harness: one screen with a SwiftUI `TextField` bound to an editable title, mounted through the
/// SwiftUI library as a .NET host would mount it, over a stand-in exporter. TextEditingUITests types into it with the
/// simulator's keyboard and reads what the field holds back from a label.
///
/// Launch arguments: `-answer <name>` picks how the exporter answers an edit (see `Answer`); `-vertical` makes the
/// field a multi-line one (`axis: .vertical`); `-secure` and `-editor` make it a `SecureField` or a `TextEditor`;
/// `-native` binds the title and the subtitle to a native model that answers the same way, with no Oahu runtime under
/// it (see `NativeNote`); `-rows` shows a list with a text field in each row in place of that screen (see
/// `AnswersScreen`); `-insertOnFocus` types "x" into each text field or text view as it begins editing, from an
/// observer of UIKit's begin-editing notifications that the app registers before any `OahuSettled` view is made;
/// `-focusOnAppear` focuses the subtitle as the default form appears (see `NoteScreen`); `-twoWindows` shows, over the
/// lower half of that screen, a second window of the scene with a wrapped field of its own (see `SecondWindow`).
@main
struct TextEditingApp: App {
    @State private var mount = Mount(arguments: ProcessInfo.processInfo.arguments)

    var body: some Scene {
        WindowGroup {
            OahuMountView(id: mount.id)
                .safeAreaInset(edge: .bottom) { KeyLogLabel() }
                .onAppear {
                    if ProcessInfo.processInfo.arguments.contains("-twoWindows") { SecondWindow.show() }
                }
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
        if arguments.contains("-insertOnFocus") { Self.insertOnFocus() }
        screen = arguments.contains("-rows") ? Self.rows(answer) : Self.note(answer, arguments)
        id = OahuMounts.register(screen)
    }

    /// Inserts "x" into each text input as it begins editing, in the same main-queue turn as the focus, as an app's
    /// own observer that edits a field on focus would.
    private static func insertOnFocus() {
        for name in [UITextField.textDidBeginEditingNotification, UITextView.textDidBeginEditingNotification] {
            _ = NotificationCenter.default.addObserver(forName: name, object: nil, queue: nil) { notification in
                nonisolated(unsafe) let input = notification.object as? UIKeyInput
                MainActor.assumeIsolated { input?.insertText("x") }
            }
        }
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

/// A second window over the lower half of the scene, with one wrapped field, `second`, on a model that answers in upper
/// case. Each window keeps its own first responder, so the field of the window the user leaves keeps its focus.
@MainActor
enum SecondWindow {
    private static var window: UIWindow?

    static func show() {
        let scenes = UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }
        guard window == nil, let scene = scenes.first else { return }
        let bounds = scene.coordinateSpace.bounds
        let second = UIWindow(windowScene: scene)
        second.frame = CGRect(x: 0, y: bounds.midY, width: bounds.width, height: bounds.height / 2)
        second.rootViewController = UIHostingController(rootView: SecondWindowScreen())
        second.isHidden = false
        window = second
    }
}

private struct SecondWindowScreen: View {
    @State private var model = NativeNote(answer: .uppercase, title: "")

    var body: some View {
        @Bindable var model = model
        VStack {
            OahuSettled($model.title) {
                TextField("Second", text: $0)
                    .autocorrectionDisabled()
                    .textInputAutocapitalization(.never)
                    .accessibilityIdentifier("second")
            }
            Spacer()
        }
        .padding()
        .background(Color(.secondarySystemBackground))
    }
}
