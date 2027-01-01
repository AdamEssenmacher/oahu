import AppKit

/// One check: what it types into which control, and what must come of it.
struct Case {
    /// `<form>/<what>/<control>`, by which the command line names it.
    let name: String
    /// The promises of the iOS harness it checks (see README.md), or `platform` for what SwiftUI does with a plain
    /// binding.
    let promise: String

    /// Whether another outcome is a failure: always, but for a case of the platform on a major version of macOS other
    /// than the one it was measured on.
    var expected: Bool {
        promise != Self.platform || ProcessInfo.processInfo.operatingSystemVersion.majorVersion == 27
    }
    static let platform = "platform"

    let body: @MainActor (_ active: Bool) async throws -> Void
}

@MainActor
enum Cases {
    static let all = settled + plain

    /// A case per control: `body` gets a session with a screen of the control, not yet focused.
    private static func each(
        _ what: String, _ promise: String, _ form: Form, _ answer: Answer, title: String = "", styled: Bool = false,
        in controls: [Control] = Control.allCases, _ body: @escaping @MainActor (Session) async throws -> Void
    ) -> [Case] {
        controls.map { control in
            Case(name: "\(form.rawValue)/\(what)/\(control.rawValue)", promise: promise) { active in
                let session = try await Session(control, form, answer, title: title, styled: styled, active: active)
                defer { session.close() }
                Reports.shared.window = session.window
                try await body(session)
            }
        }
    }

    // MARK: With OahuSettled

    private static let settled: [Case] = [
        // Promise 1: an edit settled as typed never resets the field or the caret.
        each("accepted-in-the-middle", "1", .settled, .accept, title: "ac") { session in
            try await session.focus(caret: 1)
            try await session.type("b", .slowly)
            try await session.expect("abc", caret: 2)
        },
        each("slow-answer-in-one-turn", "1", .settled, .slowAccept) { session in
            try await session.focus()
            try await session.type("abcd", .inOneTurn)
            try await session.expect("abcd")
        },
        // Promises 1 and 4, for a composition no settled value and no change of the view model falls into.
        each("accepted-composition", "1, 4", .settled, .accept, in: Control.allCases.filter(\.composes)) { session in
            try await session.focus()
            session.mark("に")
            try await session.stays("the marked text に") {
                session.shown == "に" && session.window.editing?.hasMarkedText() == true
            }
            session.commit("日")
            try await session.expect("日")
        },
        // Promise 2: a changed or refused edit shows the settled value while editing.
        each("uppercased", "2", .settled, .uppercase) { session in
            try await session.focus()
            try await session.type("ab", .slowly)
            try await session.expect("AB")
        },
        each("refused", "2", .settled, .refuseDigits) { session in
            try await session.focus()
            try await session.type("a1b", .slowly)
            try await session.expect("ab")
        },
        each("cut", "2", .settled, .cutToFive, title: "abcd") { session in
            try await session.focus()
            try await session.type("ef", .slowly)
            try await session.expect("abcde")
            // The model held "abcde" before the "f" too, so only the proposal shows that the key reached it.
            try session.require("\"abcdef\" was proposed", session.proposals.contains("abcdef"))
        },
        each("refused-backspace", "2", .settled, .refuseDeletions, title: "abc") { session in
            try await session.focus()
            try await session.type(String(Session.backspace), .slowly)
            try await session.expect("abc")
            // The model held "abc" before the key too, so only the proposal shows that the key reached it.
            try session.require("\"ab\" was proposed", session.proposals.contains("ab"))
        },
        each("left-inside-a-hold", "2", .settled, .uppercase) { session in
            try await session.focus()
            try session.send("a")
            session.leave()
            let shows = { session.window.editing == nil && session.shown == "A" && session.title == "A" }
            try await session.wait("the control without focus shows \"A\"", until: shows)
            try await session.stays("the control without focus shows \"A\"", shows)
        },
        // Promise 2 under fast typing: no letter is lost with a refused digit.
        each("refused-in-one-turn", "2", .settled, .refuseDigits) { session in
            try await session.focus()
            try await session.type("a1b2c3d4", .inOneTurn)
            try await session.expect("abcd")
        },
        each("refused-5-ms-apart", "2", .settled, .refuseDigits) { session in
            try await session.focus()
            try await session.type("a1b2c3d4", .apart(.milliseconds(5)))
            try await session.expect("abcd")
        },
        each("uppercased-in-one-turn", "2", .settled, .uppercase) { session in
            try await session.focus()
            try await session.type("abcdefgh", .inOneTurn)
            try await session.expect("ABCDEFGH")
        },
        each("uppercased-5-ms-apart", "2", .settled, .uppercase) { session in
            try await session.focus()
            try await session.type("abcdefgh", .apart(.milliseconds(5)))
            try await session.expect("ABCDEFGH")
        },
        // Promise 3: a change of the view model shows while editing, and typing goes on from it.
        each("changed-by-the-view-model", "3", .settled, .accept) { session in
            try await session.focus()
            try await session.type("ab", .slowly)
            session.exporter.setTitle("Server")
            try await session.expect("Server")
            try await session.type("x", .slowly)
            try await session.expect("Serverx")
        },
        // Promise 5: one edit per distinct proposal.
        each("one-edit-per-key", "5", .settled, .accept) { session in
            try await session.focus()
            try await session.type("abc", .slowly)
            try await session.expect("abc")
            try session.expectProposals(["a", "ab", "abc"])
        },
        each("one-edit-per-key-in-one-turn", "5", .settled, .accept) { session in
            try await session.focus()
            try await session.type("abc", .inOneTurn)
            try await session.expect("abc")
            try session.expectProposals(["a", "ab", "abc"])
        },
        each("retried-after-a-refusal", "5", .settled, .refuseDigitsOnce) { session in
            try await session.focus()
            try await session.type("1", .slowly)
            try await session.expect("")
            try await session.type("1", .slowly)
            try await session.expect("1")
            try session.expectProposals(["1", "1"])
        },
        // Promise 6: the control draws what the screen makes of the settled value while editing.
        each("styled-by-the-settled-value", "6", .settled, .accept, styled: true) {
            session in
            try await session.focus()
            try await session.type("a", .slowly)
            try await session.expect("a")
            try session.require("the text is not red", session.drawsAnotherColor)
            try await session.type("1", .slowly)
            try await session.wait("the text is red") { session.drawsRed }
            try await session.type(String(Session.backspace), .slowly)
            try await session.wait("the focused control shows \"a\", no longer red") {
                session.shown == "a" && session.drawsAnotherColor
            }
        },
    ].flatMap { $0 }

    // MARK: With a plain binding

    /// What SwiftUI's controls do without the library: the reason `OahuSettled` exists. They say nothing about the
    /// library. They were measured on macOS 27.2, so on another major version an outcome that differs is printed and
    /// fails nothing (see `Case.expected`).
    private static let plain: [Case] = [
        each(
            "platform-keeps-uppercased-text-as-typed", Case.platform, .plain, .uppercase,
            in: [.field, .vertical, .secure]
        ) { session in
            try await session.focus()
            try await session.type("ab", .slowly)
            try await session.expect("ab", model: "AB")
            session.leave()
            try await session.wait("the control without focus shows \"AB\"") { session.shown == "AB" }
        },
        each(
            "platform-keeps-a-refused-key", Case.platform, .plain, .refuseDigits,
            in: [.field, .vertical, .secure, .search]
        ) { session in
            try await session.focus()
            try await session.type("a1", .slowly)
            try await session.expect("a1", model: "a")
        },
        each(
            "platform-loses-keys-after-a-refused-one", Case.platform, .plain, .refuseDigits,
            in: [.field, .vertical, .secure, .search]
        ) { session in
            try await session.focus()
            try await session.type("a1b2c3d4", .inOneTurn)
            // What the control shows is left open: a search field came back to "a" once the letters were lost.
            try await session.stays("the model holds \"a\", without the letters b, c and d") { session.title == "a" }
        },
        each("platform-shows-uppercased-text", Case.platform, .plain, .uppercase, in: [.editor, .search]) { session in
            try await session.focus()
            try await session.type("ab", .slowly)
            try await session.expect("AB")
        },
        each("platform-removes-a-refused-key", Case.platform, .plain, .refuseDigits, in: [.editor]) { session in
            try await session.focus()
            try await session.type("a1b2c3d4", .inOneTurn)
            try await session.expect("abcd")
        },
    ].flatMap { $0 }
}

extension Session {
    /// Whether the text being edited is drawn in red.
    var drawsRed: Bool { isRed == true }

    /// Whether the text being edited is drawn in a color that is not red. False, as `drawsRed` is, when no text is
    /// being edited or its color cannot be read, so that a control that lost its focus passes for neither.
    var drawsAnotherColor: Bool { isRed == false }

    /// Whether the color of the text being edited is red: the color of its first character, or of the text view. Nil
    /// when no text is being edited, or it has no color that can be read.
    private var isRed: Bool? {
        guard let editing = window.editing, let storage = editing.textStorage else { return nil }
        let drawn =
            storage.length > 0 ? storage.attribute(.foregroundColor, at: 0, effectiveRange: nil) as? NSColor : nil
        guard let color = (drawn ?? editing.textColor)?.usingColorSpace(.sRGB) else { return nil }
        return color.redComponent > 0.8 && color.greenComponent < 0.4
    }
}
