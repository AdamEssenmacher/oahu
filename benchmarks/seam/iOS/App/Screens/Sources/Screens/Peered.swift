import Foundation
import Observation

// The peered side's native classes, which the app's C# reaches through a binding, an object and a member at a time.
// They are public, with fixed Objective-C names, as a library that an app binds is.

/// A row as a native object. C# makes one for each row it gives the model.
@objc(OAHUBenchPeeredRow)
public final class PeeredRow: NSObject {
    @objc public let key: String
    @objc public let text: String
    @objc public let done: Bool

    @objc public init(key: String, text: String, done: Bool) {
        self.key = key
        self.text = text
        self.done = done
    }
}

/// What a screen would observe: the counterpart of the generated Oahu model, with the same observation.
@MainActor
@Observable
final class PeeredState {
    struct Status: Equatable {
        var title = ""
        var count = 0
        var busy = false
        var progress = 0.0
    }

    var count = 0
    var status = Status()
    var rows: [PeeredRow] = []
    var document = ""
    var blob = Data()
}

/// The native model as C# sees it: each member stores into the observable state.
@objc(OAHUBenchPeeredModel)
@MainActor
public final class PeeredModel: NSObject {
    let state = PeeredState()

    @objc public var count: Int {
        get { state.count }
        set { state.count = newValue }
    }

    @objc public var title: String {
        get { state.status.title }
        set { state.status.title = newValue }
    }

    @objc public var statusCount: Int {
        get { state.status.count }
        set { state.status.count = newValue }
    }

    @objc public var busy: Bool {
        get { state.status.busy }
        set { state.status.busy = newValue }
    }

    @objc public var progress: Double {
        get { state.status.progress }
        set { state.status.progress = newValue }
    }

    @objc public func setStatus(title: String, count: Int, busy: Bool, progress: Double) {
        state.status = PeeredState.Status(title: title, count: count, busy: busy, progress: progress)
    }

    @objc public var rows: [PeeredRow] {
        get { state.rows }
        set { state.rows = newValue }
    }

    @objc public var document: String {
        get { state.document }
        set { state.document = newValue }
    }

    @objc public var blob: Data {
        get { state.blob }
        set { state.blob = newValue }
    }
}

/// What the driver calls in C#: the peered counterpart of each contract method, and the run's own calls.
@objc(OAHUBenchPeeredHandler)
public protocol PeeredHandler: NSObjectProtocol {
    @objc(attachModel:) func attach(_ model: PeeredModel)
    func noop()
    func increment()
    func nextStatusByProperties()
    func nextStatusByCall()
    func nextRows()
    /// As `nextRows`, but leaves each row's peer to the collector, as code that disposes nothing does.
    func nextRowsKept()
    func nextDocument()
    func nextBlob()
    /// The fields of one of the two statuses as C# holds them, a line each: the title, the count, 1 or 0 for busy,
    /// and the progress.
    @objc(expectedStatus:) func expectedStatus(_ index: Int) -> String
    /// Collects on the managed side.
    func settle()
    /// The managed collections so far.
    func collections() -> Int
    /// Starts a count of what the managed side allocates and collects.
    func memoryStart()
    /// Ends the count and gives its figures, each a name and a value, with a semicolon between one and the next.
    func memoryEnd() -> String
    @objc(finishedWithLines:) func finished(lines: String)
}

/// Holds the handler that the app's C# gives before it shows the screen.
@objc(OAHUBenchDriver)
@MainActor
public final class BenchDriver: NSObject {
    static var handler: PeeredHandler?

    @objc public static func setHandler(_ handler: PeeredHandler) {
        self.handler = handler
    }
}
