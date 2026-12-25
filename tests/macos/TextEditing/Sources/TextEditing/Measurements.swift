import AppKit
import ObjectiveC

/// Prints what the design of text editing on macOS depends on, for the log of a run on each macOS version. It checks
/// nothing. The names of SwiftUI's private classes are printed and never compared.
@MainActor
enum Measurements {
    private typealias Kind = Trace.Kind

    static func print(active: Bool) async {
        for control in Control.allCases {
            line("== \(control.rawValue)")
            await attempt { try await classes(control, active) }
            for form in [Form.plain, .settled] {
                await attempt { try await events(control, form, active) }
            }
            // Observing a property by key path replaces the class of the object, so what follows is apart from it.
            await attempt { try await write(control, .settled, observed: false, active) }
            await attempt { try await write(control, .settled, observed: true, active) }
            await attempt { try await writeWithoutFocus(control, active) }
            for form in [Form.plain, .settled] {
                await attempt { try await delays(control, form, active) }
            }
        }
        line("== editors")
        await attempt { try await editors(active) }
        line("Measured.")
    }

    private static func line(_ text: String) {
        TextEditingApp.print(text)
    }

    private static func attempt(_ measure: () async throws -> Void) async {
        do {
            try await measure()
        } catch {
            line("not measured: \((error as? Failure)?.message ?? "\(error)")")
        }
    }

    private static func with(
        _ control: Control, _ form: Form, _ answer: Answer, title: String = "", _ active: Bool,
        _ body: (Session) async throws -> Void
    ) async throws {
        let session = try await Session(control, form, answer, title: title, active: active)
        defer { session.close() }
        Reports.shared.window = session.window
        try await session.focus()
        try await body(session)
    }

    // MARK: Classes

    private static func classes(_ control: Control, _ active: Bool) async throws {
        try await with(control, .plain, .accept, active) { session in
            let editing = session.window.editing
            line("first responder: \(chain(editing))")
            line("storage: \(chain(editing?.textStorage))")
            line("its delegate: \(chain(editing?.delegate))")
            line("field editor: \(editing?.isFieldEditor ?? false)")
            guard let field = session.window.input(control) as? NSTextField else { return }
            line("delegate is the control: \(editing?.delegate === field)")
            line("control's current editor is the first responder: \(field.currentEditor() === editing)")
        }
    }

    private static func chain(_ object: AnyObject?) -> String {
        guard let object else { return "none" }
        var names: [String] = []
        var next: AnyClass? = type(of: object)
        while let current = next, current != NSObject.self, current != NSResponder.self {
            names.append(NSStringFromClass(current))
            next = class_getSuperclass(current)
        }
        return names.joined(separator: " > ")
    }

    // MARK: Editors

    private static func editors(_ active: Bool) async throws {
        let first = try await Session(.field, .plain, .accept, other: true, active: active)
        defer { first.close() }
        try await first.focus()
        let editor = first.window.editing
        line("editor is the one the window gives any control: \(editor === first.window.fieldEditor(false, for: nil))")
        try await first.focus(other: true)
        line("same editor for two fields of a window: \(editor === first.window.editing)")
        try await first.focus()
        let second = try await Session(.field, .plain, .accept, active: active)
        defer { second.close() }
        try await second.focus()
        line("same editor for fields of two windows: \(editor === second.window.editing)")
        line("the first window's field is edited still: \(first.window.editing != nil)")
        try await first.focus()
        line(
            "the second window's field is edited still, once the first one's is again: \(second.window.editing != nil)")
    }

    // MARK: Events

    /// The order of what happens for a key, the first after the focus and the second.
    private static func events(_ control: Control, _ form: Form, _ active: Bool) async throws {
        try await with(control, form, .accept, title: "x", active) { session in
            for (name, key) in [("first", "a"), ("second", "b")] {
                Trace.shared.clear()
                try await session.type(key, .slowly)
                let kinds: [Kind] = [.storageChanged, .textReport, .controlReport, .bindingSet]
                let events = Trace.shared.entries.filter { kinds.contains($0.kind) }
                let order = events.map { "\($0.kind.rawValue) \(Trace.quoted($0.text))" }.joined(separator: ", ")
                line("\(form.rawValue), \(name) key: \(order)")
            }
        }
    }

    // MARK: Writes

    /// How SwiftUI writes a settled value into the focused control, with the caret before the last character, and
    /// where the caret is then.
    private static func write(_ control: Control, _ form: Form, observed: Bool, _ active: Bool) async throws {
        try await with(control, form, .uppercase, title: "AC", active) { session in
            session.moveCaret(to: 1)
            Trace.shared.clear()
            let observer = Observer()
            var stopRecording: () -> Void = {}
            if observed {
                if let editing = session.window.editing { observer.watch(editing, "string") }
                if let field = session.window.input(control) as? NSTextField {
                    for key in ["stringValue", "attributedStringValue", "objectValue"] { observer.watch(field, key) }
                }
            } else {
                stopRecording = recordSetters(of: [session.window.input(control), session.window.editing])
                Reports.shared.recordsCallers = true
            }
            defer {
                observer.stop()
                stopRecording()
                Reports.shared.recordsCallers = false
            }
            try session.send("b")
            line(observed ? "observed by key path, a typed \"b\" in \"A|C\":" : "a typed \"b\" in \"A|C\":")
            let typed = Trace.shared.entries.count
            try await session.wait("the control shows the settled value") { session.shown == session.title }
            try await session.sleep(Session.watch)
            for text in Trace.shared.lines[typed...] { line("  \(text)") }
            line("  then \(session.state)")
        }
    }

    /// The setters SwiftUI calls to show a change of the view model in the control while it has no focus.
    private static func writeWithoutFocus(_ control: Control, _ active: Bool) async throws {
        let session = try await Session(control, .settled, .accept, title: "AC", active: active)
        defer { session.close() }
        Reports.shared.window = session.window
        // AppKit gives a window's first text field the focus when it orders the window in.
        session.leave()
        let stopRecording = recordSetters(of: [session.window.input(control)])
        defer { stopRecording() }
        Trace.shared.clear()
        session.exporter.setTitle("ABC")
        try await session.wait("the control shows the view model's change") { session.shown == "ABC" }
        line("a change of \"AC\" to \"ABC\" by the view model, without focus:")
        for text in Trace.shared.lines { line("  \(text)") }
    }

    /// Records each call of a setter of the text of `views`, in every class of their chains that has one of its own.
    /// A call on another object of such a class, as another field of the window, is not recorded. The setters stay
    /// replaced, and the closure returned stops the recording.
    private static func recordSetters(of views: [NSView?]) -> () -> Void {
        // The input and the text view edited are one view for a `TextEditor`.
        let views = Set(views.compactMap { $0 })
        let recording = Recording(of: Set(views.map(ObjectIdentifier.init)))
        for view in views {
            for name in ["setStringValue:", "setAttributedStringValue:", "setObjectValue:", "setString:"] {
                let selector = NSSelectorFromString(name)
                var next: AnyClass? = type(of: view)
                while let current = next, current != NSObject.self {
                    next = class_getSuperclass(current)
                    let inherited = next.flatMap { class_getInstanceMethod($0, selector) }
                    guard let method = class_getInstanceMethod(current, selector), method != inherited else { continue }
                    record(method, selector, "of \(NSStringFromClass(current)): \(name)", recording)
                }
            }
        }
        return { recording.isOn = false }
    }

    private static func record(_ method: Method, _ selector: Selector, _ name: String, _ recording: Recording) {
        typealias Setter = @convention(c) (AnyObject, Selector, AnyObject?) -> Void
        let original = unsafeBitCast(method_getImplementation(method), to: Setter.self)
        let replacement: @convention(block) (AnyObject, AnyObject?) -> Void = { object, value in
            let text = (value as? NSAttributedString)?.string ?? (value as? String) ?? "nil"
            MainActor.assumeIsolated {
                if recording.isOn, recording.objects.contains(ObjectIdentifier(object)) {
                    Trace.shared.record(.controlSetter, text, name)
                }
            }
            original(object, selector, value)
        }
        method_setImplementation(method, imp_implementationWithBlock(replacement))
    }

    private final class Recording {
        var isOn = true
        /// The objects whose setters are recorded. They outlive the recording, which their session's end stops.
        let objects: Set<ObjectIdentifier>

        init(of objects: Set<ObjectIdentifier>) {
            self.objects = objects
        }
    }

    // MARK: Delays

    /// How long after a key the control shows the settled value: ten keys, each typed once the last has settled, and
    /// ten keys 10 ms apart, from the last one.
    private static func delays(_ control: Control, _ form: Form, _ active: Bool) async throws {
        let keys = "abcdefabcd"
        try await with(control, form, .uppercase, active) { session in
            var slow: [Double?] = []
            for key in keys {
                Trace.shared.clear()
                try await session.type(String(key), .slowly)
                slow.append(delay(session))
            }
            line("\(form.rawValue), ms from a key to its settled value, typed slowly: \(list(slow))")
        }
        try await with(control, form, .uppercase, active) { session in
            Trace.shared.clear()
            try await session.type(keys, .apart(.milliseconds(10)))
            try await session.sleep(.milliseconds(500))
            line("\(form.rawValue), ms from the last of ten fast keys to the settled value: \(list([delay(session)]))")
        }
    }

    /// The time from the last key to the first change of the storage after it that gave the model's value, or nil if
    /// none did.
    private static func delay(_ session: Session) -> Double? {
        let entries = Trace.shared.entries
        guard let key = entries.lastIndex(where: { $0.kind == .key }) else { return nil }
        let settled = entries[key...].first { $0.kind == .storageChanged && $0.text == session.title }
        return settled.map { $0.milliseconds - entries[key].milliseconds }
    }

    private static func list(_ delays: [Double?]) -> String {
        delays.map { $0.map { String(format: "%.0f", $0) } ?? "never" }.joined(separator: " ")
    }
}

/// Observes properties by key path, before and after each change, into the trace.
private final class Observer: NSObject {
    private var watched: [(object: NSObject, key: String)] = []

    func watch(_ object: NSObject, _ key: String) {
        object.addObserver(self, forKeyPath: key, options: [.prior, .new], context: nil)
        watched.append((object, key))
    }

    func stop() {
        for (object, key) in watched { object.removeObserver(self, forKeyPath: key) }
        watched = []
    }

    override func observeValue(
        forKeyPath keyPath: String?, of object: Any?, change: [NSKeyValueChangeKey: Any]?,
        context: UnsafeMutableRawPointer?
    ) {
        let prior = change?[.notificationIsPriorKey] != nil
        let key = keyPath ?? ""
        MainActor.assumeIsolated {
            let editing = Reports.shared.window?.editing
            let caret = editing?.selectedRange().location ?? -1
            let when = prior ? "before" : "after"
            Trace.shared.record(.valueObserved, editing?.string ?? "", "\(when) a change of \(key), caret \(caret)")
        }
    }
}
