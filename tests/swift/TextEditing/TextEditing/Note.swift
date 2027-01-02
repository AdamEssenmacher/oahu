import Foundation
import Observation
import OahuRuntime

// A hand-written stand-in for the model milestone 9 generates, for this contract:
//
//     public interface INote
//     {
//         IOahuEditable<string> Title { get; }   // stream 0, edited by member 0
//         IOahuState<int> Counter { get; }       // stream 1
//         IOahuEditable<bool> Notify { get; }    // stream 2, edited by member 1
//         IOahuEditable<string> Subtitle { get; } // stream 3, edited by member 2
//     }
//
// It uses only the runtime's public API, as generated code does. The editable follows the approved design: the getter
// returns the settled value, the setter runs the edit, and when the settled value differs from the proposal a
// revision is bumped so that the screen draws again.

@Observable
@MainActor
final class Note {
    private var settledTitle: String
    private(set) var titleRevision = 0
    private(set) var counter: Int32
    private var settledNotify: Bool
    private(set) var notifyRevision = 0
    private var settledSubtitle: String
    private(set) var subtitleRevision = 0
    let connection: OahuConnection

    var notify: Bool {
        get { settledNotify }
        set {
            connection.run(1) { writer in writer.writeBool(newValue) }
            if settledNotify != newValue { notifyRevision += 1 }
        }
    }

    var subtitle: String {
        get { settledSubtitle }
        set {
            connection.run(2) { writer throws(OahuWriteError) in try writer.writeString(newValue) }
            if !settledSubtitle.utf8.elementsEqual(newValue.utf8) { subtitleRevision += 1 }
        }
    }

    var title: String {
        get { settledTitle }
        set {
            connection.run(0) { writer throws(OahuWriteError) in try writer.writeString(newValue) }
            if !settledTitle.utf8.elementsEqual(newValue.utf8) { titleRevision += 1 }
            Trace.shared.record(
                "title set \(Trace.quoted(newValue)) settled \(Trace.quoted(settledTitle))"
                    + " titleRevision=\(titleRevision)")
        }
    }

    init(connection: OahuConnection) {
        self.connection = connection
        let title = connection.openState(0) { reader throws(OahuFormatError) in try reader.readString() }
        let counter = connection.openState(1) { reader throws(OahuFormatError) in try reader.readInt() }
        let notify = connection.openState(2) { reader throws(OahuFormatError) in try reader.readBool() }
        let subtitle = connection.openState(3) { reader throws(OahuFormatError) in try reader.readString() }
        settledSubtitle = subtitle.initial
        settledTitle = title.initial
        self.counter = counter.initial
        settledNotify = notify.initial
        title.onChange { [weak self] in
            Trace.shared.record("title changed to \(Trace.quoted($0))")
            self?.settledTitle = $0
        }
        notify.onChange { [weak self] in self?.settledNotify = $0 }
        subtitle.onChange { [weak self] in self?.settledSubtitle = $0 }
        counter.onChange { [weak self] in self?.counter = $0 }
    }

    func close() {
        connection.close()
    }
}

/// How the stand-in exporter answers an edit of the title. A launch argument picks one, so each test sees one
/// behaviour.
enum Answer: String, CaseIterable {
    /// Accepts the text as typed.
    case accept
    /// Accepts the text as typed, after blocking the main thread for 40 ms, as a slow view model would: an edit
    /// settles before it returns, so a slow answer is a slow call, not a late one.
    case slowAccept
    /// Settles on the text in upper case.
    case uppercase
    /// Settles on the canonically composed spelling of the text.
    case normalize
    /// Refuses any text with a digit: the title stays what it was.
    case refuseDigits
    /// Refuses the first text with a digit, as `refuseDigits` does, and then takes digits, as a view model that
    /// changed its mind would.
    case refuseDigitsOnce
    /// Cuts the text to five characters.
    case cutToFive
    /// Refuses any text shorter than the title, as a backspace or a cut makes: the title stays what it was.
    case refuseDeletions

    /// The settled value for `proposed`, when the value is `current` and the answer has refused `refusals` times.
    func settle(_ proposed: String, current: String, refusals: Int) -> String {
        switch self {
        case .accept: proposed
        case .slowAccept:
            {
                Thread.sleep(forTimeInterval: 0.04)
                return proposed
            }()
        case .uppercase: proposed.uppercased()
        case .normalize: proposed.precomposedStringWithCanonicalMapping
        case .refuseDigits: proposed.contains(where: \.isNumber) ? current : proposed
        case .refuseDigitsOnce: refusals == 0 && proposed.contains(where: \.isNumber) ? current : proposed
        case .cutToFive: String(proposed.prefix(5))
        case .refuseDeletions: proposed.count < current.count ? current : proposed
        }
    }
}

/// Plays the C# view model with no .NET behind it: a preview port whose edit handlers settle each proposal of the
/// title or the subtitle as `answer` says, and which can change the title, the subtitle or the counter on its own, as
/// a server would.
@MainActor
final class Exporter {
    private let port = OahuPreviewPort()
    private var title = ""
    private var subtitle = ""
    private var counter: Int32 = 0
    private(set) var proposals: [String] = []
    private(set) var subtitleProposals: [String] = []
    private var refusals = 0

    init(answer: Answer, title: String) {
        setTitle(title)
        setCounter(0)
        port.setState(2) { writer in writer.writeBool(false) }
        // Notifications cannot be turned on: every edit is refused, so the value stays false.
        port.on(1, read: { reader throws(OahuFormatError) in try reader.readBool() }) { _, _ in }
        port.on(0, read: { reader throws(OahuFormatError) in try reader.readString() }) { [weak self] port, proposed in
            guard let self else { return }
            proposals.append(proposed)
            let settled = answer.settle(proposed, current: self.title, refusals: refusals)
            if settled.utf8.elementsEqual(self.title.utf8), !settled.utf8.elementsEqual(proposed.utf8) { refusals += 1 }
            setTitle(settled)
        }
        setSubtitle("")
        port.on(2, read: { reader throws(OahuFormatError) in try reader.readString() }) { [weak self] _, proposed in
            guard let self else { return }
            subtitleProposals.append(proposed)
            setSubtitle(answer.settle(proposed, current: subtitle, refusals: 0))
        }
    }

    func makeModel() -> Note {
        Note(connection: OahuConnection(previewPort: port))
    }

    /// A change of the view model's own: the screen receives it as it would a server's.
    func setTitle(_ value: String) {
        title = value
        port.setState(0) { writer throws(OahuWriteError) in try writer.writeString(value) }
    }

    func setSubtitle(_ value: String) {
        subtitle = value
        port.setState(3) { writer throws(OahuWriteError) in try writer.writeString(value) }
    }

    func setCounter(_ value: Int32) {
        counter = value
        port.setState(1) { writer in writer.writeInt(value) }
    }

    func bumpCounter() {
        setCounter(counter + 1)
    }
}
