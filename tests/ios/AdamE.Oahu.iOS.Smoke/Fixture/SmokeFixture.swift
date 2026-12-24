import Foundation
import ObjectiveC
@_spi(OahuTesting) import OahuRuntime
import OahuSwiftUI
import SwiftUI

// A test-only fixture for the smoke apps of the iOS and macOS hosts. It is a framework of its own over the Swift runtime
// and Oahu's SwiftUI library as build-xcframeworks.sh builds them, as an app's Swift is, and imports the runtime's
// `OahuTesting` SPI, so it can open streams with each step logged apart and log a fault's stop rather than end the
// process. The smoke finds its classes by their
// Objective-C names and reads back what happened from its log.

/// What the fixture saw, in order. Any thread.
final class FixtureLog: @unchecked Sendable {
    private let lock = NSLock()
    private var lines: [String] = []

    func add(_ line: String) { lock.withLock { lines.append(line) } }

    func take() -> [String] {
        lock.withLock {
            defer { lines = [] }
            return lines
        }
    }
}

let fixtureLog = FixtureLog()

/// Logs when the object it is attached to is released.
private final class ReleaseWitness: NSObject {
    private let name: String

    init(_ name: String) { self.name = name }

    deinit { fixtureLog.add("\(name) released") }
}

nonisolated(unsafe) private var witnessKey: UInt8 = 0

/// A sink that logs what reaches it, raw: whether the bytes were null, and the length; and each completion's id.
@objc(OAHUSmokeRecordingSink)
final class RecordingSink: NSObject, OahuSink {
    nonisolated func receive(_ stream: Int32, bytes: UnsafeRawPointer?, length: Int) {
        let first = bytes.map { " first \($0.load(as: UInt8.self))" } ?? ""
        fixtureLog.add("raw \(stream) bytes \(bytes == nil ? "null" : "set") length \(length)\(first)")
    }

    nonisolated func complete(_ call: Int64) {
        fixtureLog.add("complete \(call)\(Thread.isMainThread ? "" : " off the main thread")")
    }
}

/// Stands between the connection and the port, forwarding every call, and logs each cancel the connection sends.
/// It holds the port weakly, as the connection does, and the fixture keeps it.
private final class CancelLoggingPort: NSObject, OahuPort {
    private weak var port: OahuPort?

    init(_ port: OahuPort) { self.port = port }

    func connect(_ sink: OahuSink) { port?.connect(sink) }
    func subscribe(_ stream: Int32) { port?.subscribe(stream) }
    func unsubscribe(_ stream: Int32) { port?.unsubscribe(stream) }
    func run(_ member: Int32, bytes: UnsafeRawPointer?, length: Int) { port?.run(member, bytes: bytes, length: length) }

    func run(_ member: Int32, call: Int64, bytes: UnsafeRawPointer?, length: Int) -> Bool {
        port?.run(member, call: call, bytes: bytes, length: length) ?? true
    }

    func cancel(_ call: Int64) {
        fixtureLog.add("cancel sent \(call)\(Thread.isMainThread ? "" : " off the main thread")")
        port?.cancel(call)
    }

    func reportFault(_ message: String) { port?.reportFault(message) }
}

/// A keyed list's row: its key alone.
struct FixtureRow: OahuKeyedRow {
    let key: String
}

/// One screen's native side over a port the smoke hands it.
@MainActor
@objc(OAHUSmokeFixture)
public final class SmokeFixture: NSObject {
    private weak var weakPort: OahuPort?
    // Set only to break the port's ownership rule on purpose.
    private var keptPort: OahuPort?
    private var connection: OahuConnection?
    // The port between the connection and the host's port, when the connection logs its cancels.
    private var cancelLoggingPort: OahuPort?
    // The task of the awaited call the fixture keeps, to cancel it.
    private var keptCall: Task<Void, Never>?
    // The rows of the keyed list the fixture opened, as the model would hold them.
    private var rows: OahuKeyedList<FixtureRow>?
    private static let oneByte: UnsafeMutableRawPointer = {
        let pointer = UnsafeMutableRawPointer.allocate(byteCount: 1, alignment: 1)
        pointer.storeBytes(of: 0, as: UInt8.self)
        return pointer
    }()

    /// Takes the port weakly, as the connection does.
    @objc(initWithPort:)
    public init(port: OahuPort) {
        weakPort = port
        super.init()
    }

    /// Everything logged since the last call, one entry per line.
    @objc public static func takeLog() -> String { fixtureLog.take().joined(separator: "\n") }

    /// Whether Swift sees the object as a port: by a cast, as code that receives it untyped would check, and by the
    /// Objective-C runtime's own question.
    @objc(conformsToPort:)
    public static func conformsToPort(_ object: AnyObject) -> Bool {
        (object as? OahuPort) != nil && (object as? NSObject)?.conforms(to: OahuPort.self) == true
    }

    /// Whether the weakly held port is still alive.
    @objc public var hasPort: Bool { weakPort != nil }

    /// Connects an `OahuConnection` to the port. A fault it detects is logged, not fatal.
    @objc public func connect() {
        guard let port = weakPort else { return fixtureLog.add("connect without a port") }
        let created = OahuConnection(port: port, onStop: { message in fixtureLog.add("stopped: \(message)") })
        objc_setAssociatedObject(created, &witnessKey, ReleaseWitness("connection"), .OBJC_ASSOCIATION_RETAIN)
        connection = created
    }

    /// Connects an `OahuConnection` as ``connect()`` does, through a port that logs each cancel it sends.
    @objc public func connectLoggingCancels() {
        guard let port = weakPort else { return fixtureLog.add("connect without a port") }
        let between = CancelLoggingPort(port)
        cancelLoggingPort = between
        connection = OahuConnection(port: between, onStop: { message in fixtureLog.add("stopped: \(message)") })
    }

    /// Connects an `OahuConnection` to the port with the runtime's own stop, which ends the process with `fatalError`.
    @objc public func connectStoppingProcess() {
        guard let port = weakPort else { return fixtureLog.add("connect without a port") }
        connection = OahuConnection(port: port)
    }

    /// Opens a keyed list of string rows. Logs the replayed rows and each later list the model receives.
    @objc public func openRows(_ stream: Int32) {
        guard let connection else { return fixtureLog.add("open without a connection") }
        let opened = connection.openList(stream) { (reader: inout OahuReader) throws(OahuFormatError) in
            FixtureRow(key: try reader.readString())
        }
        rows = opened.initial
        fixtureLog.add("rows \(stream) = \(Self.keys(opened.initial))")
        opened.onChange { [weak self] list in
            self?.rows = list
            fixtureLog.add("rows \(stream) = \(Self.keys(list))")
        }
    }

    /// The keys of the rows the model holds now, in order, or "none" before a list was opened.
    @objc public func logRows() { fixtureLog.add("holds \(rows.map(Self.keys) ?? "none")") }

    private static func keys(_ list: OahuKeyedList<FixtureRow>) -> String {
        list.map(\.key).joined(separator: ",")
    }

    /// Lets go of the connection, which only the port's sink then keeps.
    @objc public func dropConnection() { connection = nil }

    /// Opens an int state. Its replay must arrive during the subscribe.
    @objc public func openInt(_ stream: Int32) { openInt(stream, member: -1, when: 0, run: 0) }

    /// Opens an int state whose apply of `when` runs `member` with `run`.
    @objc(openInt:member:when:run:)
    public func openInt(_ stream: Int32, member: Int32, when: Int32, run: Int32) {
        open(stream, requiresReplay: true) { (reader: inout OahuReader) throws(OahuFormatError) in
            try reader.readInt()
        } apply: { [weak self] value in
            if member >= 0, value == when { self?.runInt(member, value: run) }
        }
    }

    /// Opens a string state. Its replay must arrive during the subscribe.
    @objc public func openString(_ stream: Int32) {
        open(stream, requiresReplay: true) { (reader: inout OahuReader) throws(OahuFormatError) in
            try reader.readString()
        } apply: { _ in }
    }

    /// Opens an event stream of strings, which has nothing to replay.
    @objc public func openEvent(_ stream: Int32) {
        open(stream, requiresReplay: false) { (reader: inout OahuReader) throws(OahuFormatError) in
            try reader.readString()
        } apply: { _ in }
    }

    /// Opens a state with no value: its messages are empty.
    @objc public func openUnit(_ stream: Int32) {
        open(stream, requiresReplay: true) { (_: inout OahuReader) throws(OahuFormatError) in
            "unit"
        } apply: { _ in }
    }

    @objc(runInt:value:)
    public func runInt(_ member: Int32, value: Int32) {
        connection?.run(member) { writer in writer.writeInt(value) }
        fixtureLog.add("ran \(member) with \(value)")
    }

    @objc public func runEmpty(_ member: Int32) {
        connection?.run(member) { _ in }
        fixtureLog.add("ran \(member)")
    }

    /// Runs the member awaited through the connection, in a task that logs when the call returns.
    @objc public func runAwaitedEmpty(_ member: Int32) {
        guard let connection else { return fixtureLog.add("run without a connection") }
        Task {
            await connection.runAwaited(member) { _ in }
            fixtureLog.add("awaited \(member) returned")
        }
        fixtureLog.add("started awaited \(member)")
    }

    /// Runs the member awaited through the connection, as ``runAwaitedEmpty(_:)`` does, and keeps its task.
    @objc public func runAwaitedKept(_ member: Int32) {
        guard let connection else { return fixtureLog.add("run without a connection") }
        keptCall = Task {
            await connection.runAwaited(member) { _ in }
            fixtureLog.add("awaited \(member) returned")
        }
        fixtureLog.add("started awaited \(member)")
    }

    /// Cancels the kept task of an awaited call.
    @objc public func cancelKeptCall() {
        keptCall?.cancel()
        fixtureLog.add("cancelled the awaited task")
    }

    /// Asks the port directly to cancel the call with the id.
    @objc public func cancelRaw(_ call: Int64) {
        guard let port = weakPort else { return fixtureLog.add("cancel without a port") }
        port.cancel(call)
        fixtureLog.add("cancelled raw \(call)")
    }

    @objc public func unsubscribe(_ stream: Int32) { connection?.unsubscribe(stream) }

    @objc public func close() { connection?.close() }

    /// Calls the port directly with bytes that are null or one byte, and any length.
    @objc(runRaw:nullBytes:length:)
    public func runRaw(_ member: Int32, nullBytes: Bool, length: Int) {
        weakPort?.run(member, bytes: nullBytes ? nil : UnsafeRawPointer(Self.oneByte), length: length)
        fixtureLog.add("ran raw \(member)")
    }

    /// Runs the member awaited on the port directly, with the call's id, and logs what the port answered.
    @objc(runRawAwaited:call:nullBytes:length:)
    public func runRawAwaited(_ member: Int32, call: Int64, nullBytes: Bool, length: Int) {
        guard let port = weakPort else { return fixtureLog.add("run without a port") }
        let completed = port.run(
            member, call: call, bytes: nullBytes ? nil : UnsafeRawPointer(Self.oneByte), length: length)
        fixtureLog.add("ran awaited raw \(member) call \(call) returned \(completed)")
    }

    /// Connects a recording sink to the port in place of a connection, and lets the port keep it alone.
    @objc public func connectRecordingSink() {
        let sink = RecordingSink()
        objc_setAssociatedObject(sink, &witnessKey, ReleaseWitness("recording sink"), .OBJC_ASSOCIATION_RETAIN)
        weakPort?.connect(sink)
    }

    @objc public func subscribeRaw(_ stream: Int32) { weakPort?.subscribe(stream) }

    @objc public func reportFault(_ message: String) { weakPort?.reportFault(message) }

    /// Reports the fault from a thread of its own, and waits for it.
    @objc public func reportFaultOffMain(_ message: String) {
        guard let port = weakPort else { return }
        nonisolated(unsafe) let unsafePort = port
        let done = DispatchSemaphore(value: 0)
        let thread = Thread {
            unsafePort.reportFault(message)
            done.signal()
        }
        thread.start()
        done.wait()
    }

    /// Breaks the rule: keeps the port strongly, so that it outlives the host's Dispose.
    @objc public func keepPortStrongly() { keptPort = weakPort }

    /// Calls the port that was kept.
    @objc public func callKeptPort() { keptPort?.subscribe(0) }

    private func open<Value>(
        _ stream: Int32, requiresReplay: Bool,
        decode: @escaping @MainActor (inout OahuReader) throws(OahuFormatError) -> Value,
        apply: @escaping @MainActor (Value) -> Void
    ) {
        guard let connection else { return fixtureLog.add("open without a connection") }
        connection.open(
            stream, requiresReplay: requiresReplay,
            decode: { (reader: inout OahuReader) throws(OahuFormatError) -> Value in
                let value = try decode(&reader)
                fixtureLog.add("decode \(stream) = \(value)")
                return value
            },
            apply: { value in
                fixtureLog.add("apply \(stream) = \(value)")
                apply(value)
            },
            finish: { fixtureLog.add("finish \(stream)") })
        fixtureLog.add("opened \(stream)")
    }
}
