import AppKit

/// What a case found wrong.
struct Failure: Error {
    let message: String
}

/// One screen in a window of its own, and the means to type into it and to look at it.
///
/// Keys are `NSEvent` key events that the app posts to itself or sends to itself, so they need no permission. From the
/// window's `sendEvent` on, each takes the way of a typed key: the text view's input context, then `insertText`. The
/// waits are the harness's own: each is bounded, and none asserts how long something took.
@MainActor
final class Session {
    /// How keys follow each other.
    enum Pace {
        /// Each key is posted once the one before has settled: with `OahuSettled` once the control shows the model's
        /// value, and with a plain binding 150 ms after it.
        case slowly
        /// Each key is posted this long after the one before, whatever that one did.
        case apart(Duration)
        /// All keys are sent in one main-queue turn, so that nothing else runs between them.
        case inOneTurn
    }

    /// How long a wait for something that must happen lasts at most. A hosted runner can stall for seconds.
    static let patience: Duration = .seconds(15)
    /// How long a state that must last is watched: several holds of `OahuSettled` and its check after a release.
    static let watch: Duration = .milliseconds(300)

    let control: Control
    let form: Form
    let exporter: Exporter
    let note: Note
    let window: ScreenWindow
    private var keysSent = 0
    /// How many edits the model had received when the control took focus.
    private var proposalsAtFocus = 0

    init(
        _ control: Control, _ form: Form, _ answer: Answer, title: String = "", styled: Bool = false,
        other: Bool = false,
        active: Bool
    ) async throws {
        self.control = control
        self.form = form
        exporter = Exporter(answer: answer, title: title)
        note = exporter.makeModel()
        Trace.shared.clear()
        window = ScreenWindow(Screen(note: note, control: control, form: form, styled: styled, other: other))
        do {
            if active {
                window.makeKeyAndOrderFront(nil)
                try await wait("the window is key") { window.isKeyWindow }
            } else {
                window.orderFrontRegardless()
            }
            try await wait("the window has the control") { window.input(control) != nil }
        } catch {
            close()
            throw error
        }
    }

    func close() {
        window.makeFirstResponder(nil)
        window.close()
        window.contentViewController = nil
        note.close()
    }

    /// What the control shows, whether it is edited or not.
    var shown: String {
        if let editing = window.editing { return editing.string }
        return window.input(control)?.text ?? "no control"
    }

    /// The value the model holds.
    var title: String { note.title }

    /// The edits the model received since the control took focus. The key that starts an editing session makes SwiftUI
    /// set the text from before it, and so does taking focus, in some controls (measured on macOS 27.2); a set that
    /// comes with the focus is not counted.
    var proposals: [String] { Array(exporter.proposals.dropFirst(proposalsAtFocus)) }

    var selection: NSRange? { window.editing?.selectedRange() }

    var state: String {
        "shows \(Trace.quoted(shown)), \(selection.map(Self.words) ?? "not focused"), model \(Trace.quoted(title)), "
            + "marked \(window.editing?.hasMarkedText() ?? false), proposals \(proposals)"
    }

    private static func words(_ range: NSRange) -> String {
        range.length == 0 ? "caret \(range.location)" : "selection \(range.location)+\(range.length)"
    }

    // MARK: Focus

    /// Gives the control focus, and puts the caret at `caret`, or at the end.
    func focus(caret: Int? = nil, other: Bool = false) async throws {
        window.makeFirstResponder(window.input(control, other: other))
        try await wait("the control has focus") { window.editing != nil }
        // What SwiftUI does with the focus is done before the first key.
        try await sleep(.milliseconds(100))
        proposalsAtFocus = exporter.proposals.count
        moveCaret(to: caret ?? shown.utf16.count)
    }

    func moveCaret(to place: Int) {
        window.editing?.setSelectedRange(NSRange(location: place, length: 0))
    }

    func select(_ range: Range<Int>) {
        window.editing?.setSelectedRange(NSRange(range))
    }

    /// Takes the focus from the control, as a click elsewhere in the window does.
    func leave() {
        window.makeFirstResponder(nil)
    }

    // MARK: Keys

    static let backspace: Character = "\u{7f}"
    static let enter: Character = "\r"

    /// The key codes of a US keyboard for the keys the cases type.
    private static let keyCodes: [Character: UInt16] = [
        "a": 0, "b": 11, "c": 8, "d": 2, "e": 14, "f": 3, "g": 5, "h": 4, "x": 7,
        "A": 0, "1": 18, "2": 19, "3": 20, "4": 21, backspace: 51, enter: 36,
    ]

    private func keyDown(_ key: Character) throws -> NSEvent {
        guard let code = Self.keyCodes[key] else { throw Failure(message: "the harness has no key code for '\(key)'") }
        let event = NSEvent.keyEvent(
            with: .keyDown, location: .zero, modifierFlags: [], timestamp: ProcessInfo.processInfo.systemUptime,
            windowNumber: window.windowNumber, context: nil, characters: String(key),
            charactersIgnoringModifiers: String(key), isARepeat: false, keyCode: code)
        guard let event else { throw Failure(message: "AppKit made no event for '\(key)'") }
        keysSent += 1
        return event
    }

    /// Sends one key and returns when the control has handled it, in the caller's main-queue turn.
    func send(_ key: Character) throws {
        NSApp.sendEvent(try keyDown(key))
    }

    /// Types `keys` at `pace`, and returns once the window has received them all.
    func type(_ keys: String, _ pace: Pace) async throws {
        for key in keys {
            switch pace {
            case .inOneTurn:
                try send(key)
            case .apart(let gap):
                NSApp.postEvent(try keyDown(key), atStart: false)
                try await sleep(gap)
            case .slowly:
                NSApp.postEvent(try keyDown(key), atStart: false)
                try await received()
                switch form {
                case .settled: try await wait("the control shows the model's value after '\(key)'") { shown == title }
                case .plain: try await sleep(.milliseconds(150))
                }
            }
        }
        try await received()
    }

    /// Types `keys` in one main-queue turn, and `last` as `type(_:selecting:andAsTheReleaseIsMade:)` runs its `body`.
    func type(_ keys: String, selecting selected: Range<Int>? = nil, thenAsTheReleaseIsMade last: Character)
        async throws
    {
        try await type(keys, selecting: selected) { session in try session.send(last) }
    }

    /// Types `keys` in one main-queue turn, and runs `body` right after the release that follows, once the model's
    /// value is due in the control and before SwiftUI has looked at it. The order is made and not hoped for: the turn
    /// blocks the main thread until both the release, whose hold is at most 50 ms on any platform, and the block that
    /// runs `body` are due, and the main queue runs them in the order they fell due, with nothing of the run loop in
    /// between. `selected`, if given, is selected before the release, so what `body` types or pastes replaces it.
    func type(
        _ keys: String, selecting selected: Range<Int>? = nil,
        andAsTheReleaseIsMade body: @escaping @MainActor (Session) throws -> Void
    ) async throws {
        for key in keys { try send(key) }
        if let selected { select(selected) }
        var result: Result<Void, any Error>?
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.06) {
            MainActor.assumeIsolated { result = Result { try body(self) } }
        }
        Self.block(seconds: 0.1)
        try await wait("what comes as the release is made has run") { result != nil }
        try result?.get()
        try await received()
    }

    /// Types `keys` in one main-queue turn, and `last` in the turn after SwiftUI wrote the settled value into the
    /// control.
    func type(_ keys: String, thenAsTheValueIsWritten last: Character) async throws {
        for key in keys { try send(key) }
        let written = Trace.shared.entries.count
        try await wait("the control shows the model's value") {
            Trace.shared.entries[written...].contains { $0.kind == .storageChanged }
        }
        try send(last)
    }

    private static func block(seconds: Double) {
        Thread.sleep(forTimeInterval: seconds)
    }

    private func received() async throws {
        try await wait("the window received \(keysSent) keys") { window.keysReceived >= keysSent }
    }

    /// Pastes `text` over the selection, as Paste does once it has found a pasteboard. The pasteboard is one of its own
    /// and gone afterwards: the general one is the clipboard of whoever is at the Mac.
    func paste(_ text: String) throws {
        let pasteboard = NSPasteboard.withUniqueName()
        defer { pasteboard.releaseGlobally() }
        pasteboard.clearContents()
        try require("the pasteboard holds \(Trace.quoted(text))", pasteboard.setString(text, forType: .string))
        try require(
            "the control takes the paste", window.editing?.readSelection(from: pasteboard, type: .string) == true)
    }

    // MARK: Compositions

    /// Marks `text`, as an input method does with what it composes. No real input method runs.
    func mark(_ text: String) {
        window.editing?.setMarkedText(
            text, selectedRange: NSRange(location: text.utf16.count, length: 0),
            replacementRange: NSRange(location: NSNotFound, length: 0))
    }

    /// Commits `text` in place of the marked text.
    func commit(_ text: String) {
        window.editing?.insertText(text, replacementRange: NSRange(location: NSNotFound, length: 0))
    }

    // MARK: Expectations

    func sleep(_ duration: Duration) async throws {
        try await Task.sleep(for: duration)
    }

    /// Waits until `condition` holds, for `patience` at most.
    func wait(_ what: String, until condition: () -> Bool) async throws {
        let deadline = ContinuousClock.now + Self.patience
        while !condition() {
            guard ContinuousClock.now < deadline else {
                throw Failure(message: "expected within \(Self.patience): \(what); \(state)")
            }
            try await sleep(.milliseconds(5))
        }
    }

    /// Checks that the focused control comes to show `text`, the model to hold `model`, or `text` too if that is nil,
    /// and the caret to be at `caret`, or at the end, or `selected` to be selected; and that all three stay so.
    func expect(_ text: String, model: String? = nil, caret: Int? = nil, selected: Range<Int>? = nil) async throws {
        let model = model ?? text
        let caret = caret ?? text.utf16.count
        let range = NSRange(selected ?? caret..<caret)
        let holds = { [self] in shown == text && title == model && selection == range }
        let expected =
            "the focused control shows \(Trace.quoted(text)), \(Self.words(range)), model \(Trace.quoted(model))"
        try await wait(expected, until: holds)
        try await stays(expected, holds)
    }

    /// Checks at intervals that `condition` holds for as long as `watch`.
    func stays(_ what: String, _ condition: () -> Bool) async throws {
        let end = ContinuousClock.now + Self.watch
        repeat {
            guard condition() else { throw Failure(message: "did not last: \(what); \(state)") }
            try await sleep(.milliseconds(10))
        } while ContinuousClock.now < end
    }

    /// Checks the edits the model received since the control took focus.
    func expectProposals(_ expected: [String]) throws {
        guard proposals != expected else { return }
        throw Failure(message: "expected the proposals \(expected); \(state)")
    }

    func require(_ what: String, _ condition: Bool) throws {
        guard condition else { throw Failure(message: "expected: \(what); \(state)") }
    }
}
