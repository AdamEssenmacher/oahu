import Foundation
import Testing
@testable import OahuSwiftUI

// Exit tests run on the build machine only.
#if compiler(>=6.2) && os(macOS)
struct EndProcessTests {
    /// The line `fatalError` writes, with the same file and line, is what `endProcess` writes, whole; and the process
    /// ends by `abort()`, not by a trap.
    @Test func itWritesTheLineFatalErrorWritesAndAborts() async {
        let trap = await #expect(processExitsWith: .failure, observing: [\.standardErrorContent]) {
            fatalError("The rule, naïve and\nin two lines.", file: "Module/File.swift", line: 12)
        }
        let stop = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            endProcess("The rule, naïve and\nin two lines.", file: "Module/File.swift", line: 12)
        }

        let line = "Module/File.swift:12: Fatal error: The rule, naïve and\nin two lines.\n"
        #expect(Self.output(trap).contains(line))
        #expect(Self.output(stop).contains(line))
    }

    /// Without a file and line, the caller's are written: the module and the file's name.
    @Test func itNamesItsCaller() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            endProcess("Stopped here.")
        }

        #expect(Self.output(result).contains(/OahuSwiftUITests\/EndProcessTests\.swift:[0-9]+: Fatal error: Stopped here\.\n/))
    }

    /// The unified log holds the whole line that standard error got, as a fault, after the process has aborted. The
    /// child makes the token, because an exit test's body cannot capture a value with every compiler this builds with,
    /// and the line is read from its standard error.
    @Test func itLogsTheLineItWrites() async throws {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            endProcess("Logged \(UUID().uuidString).")
        }
        let written = Self.output(result).split(separator: "\n").first { $0.contains(": Fatal error: Logged ") }
        let line = String(try #require(written))
        let token = try #require(line.split(separator: " ").last).dropLast()

        let read = try await Self.logged(token)
        #expect(read.entries == [LogRead.Entry(eventMessage: line, messageType: "Fault")], "\(read.errors)")
    }

    /// A standard error that is a pipe with no reader loses the line, and the process still ends by `abort()`, not by
    /// SIGPIPE. The unified log has the line.
    @Test func itAbortsOnAPipeWithNoReader() async throws {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardOutputContent]) {
            let token = printToken()
            guard breakStandardError() else { return }
            await stopOnTheMainThread(holding: token)
        }
        try await Self.expectLogged(result)
    }

    /// The system sends SIGPIPE to the process, not to the thread that writes, so a stop on another thread is its own
    /// case.
    @Test func itAbortsOnAPipeWithNoReaderOffTheMainThread() async throws {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardOutputContent]) {
            let token = printToken()
            guard breakStandardError() else { return }
            endProcess("Logged \(token).", file: "Module/File.swift", line: 12)
        }
        try await Self.expectLogged(result)
    }

    /// A standard error that is a full pipe, which its reader holds open and does not read, holds the stop up for a
    /// second and no longer. The child bounds the stop itself, because the parent's clock also counts the child's launch
    /// and the report of its end, which take seconds on a busy machine: a stop that waits longer ends by SIGALRM.
    @Test func itAbortsOnAFullPipe() async throws {
        let start = ContinuousClock.now
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardOutputContent]) {
            let token = printToken()
            guard fillStandardError() else { return }
            alarm(10)
            endProcess("Logged \(token).", file: "Module/File.swift", line: 12)
        }
        print("A stop with a full pipe as standard error took \(start.duration(to: .now)), its child's launch included.")
        try await Self.expectLogged(result)
    }

    /// The unified log holds the stop whose token the child gave on standard output, because standard error is lost.
    private static func expectLogged(_ result: ExitTest.Result?) async throws {
        let output = String(decoding: result?.standardOutputContent ?? [], as: UTF8.self)
        let token = try #require(output.firstMatch(of: /Token ([0-9A-F-]+)\./)).1

        let read = try await logged(token)
        let line = "Module/File.swift:12: Fatal error: Logged \(token)."
        #expect(read.entries == [LogRead.Entry(eventMessage: line, messageType: "Fault")], "\(read.errors)")
    }

    private static func logged(_ token: Substring) async throws -> LogRead {
        // The child hands the entry to the log daemon and does not wait for it, so nothing promises that the entry is
        // in the store when the child has ended. A read that finds none is therefore repeated, a few times at most.
        var read = LogRead()
        var reads = 0
        while read.entries.isEmpty, reads < 5 {
            read = try await LogRead.stops(holding: token)
            reads += 1
        }
        if reads > 1 { print("The unified log had the stop after \(reads) reads: \(!read.entries.isEmpty)") }
        return read
    }

    /// A closed standard error loses the line there, and the process still ends.
    @Test func itAbortsWithStandardErrorClosed() async {
        await #expect(processExitsWith: .signal(SIGABRT)) {
            close(STDERR_FILENO)
            endProcess("Nobody reads this.")
        }
    }

    private static func output(_ result: ExitTest.Result?) -> String {
        String(decoding: result?.standardErrorContent ?? [], as: UTF8.self)
    }
}

/// A new token, which the parent reads from standard output.
private func printToken() -> String {
    let token = UUID().uuidString
    print("Token \(token).")
    fflush(stdout)
    return token
}

/// Makes standard error a pipe with no reader, with SIGPIPE's default action, which ends the process.
private func breakStandardError() -> Bool {
    signal(SIGPIPE, SIG_DFL)
    var ends: [Int32] = [0, 0]
    return pipe(&ends) == 0 && dup2(ends[1], STDERR_FILENO) >= 0 && close(ends[0]) == 0
}

/// Makes standard error a pipe that has a reader and takes not one byte more, so a write to it waits.
private func fillStandardError() -> Bool {
    var ends: [Int32] = [0, 0]
    guard pipe(&ends) == 0, dup2(ends[1], STDERR_FILENO) >= 0 else { return false }
    let flags = fcntl(STDERR_FILENO, F_GETFL)
    guard fcntl(STDERR_FILENO, F_SETFL, flags | O_NONBLOCK) == 0 else { return false }
    var byte: UInt8 = 0
    while write(STDERR_FILENO, &byte, 1) == 1 {}
    return errno == EAGAIN && fcntl(STDERR_FILENO, F_SETFL, flags) == 0
}

/// Stops through `endProcess` on the main thread. It is a function that returns nothing, and not a closure given to
/// `MainActor.run`, whose result would be `Never`: the Swift of some Xcodes then reports the rest of an exit test's body
/// as never executed, which a build with warnings as errors refuses.
@MainActor private func stopOnTheMainThread(holding token: String) {
    endProcess("Logged \(token).", file: "Module/File.swift", line: 12)
}

/// What `log show` found of this library's stops.
private struct LogRead {
    struct Entry: Decodable, Equatable {
        let eventMessage: String
        let messageType: String
    }

    var entries: [Entry] = []
    var errors = ""

    static func stops(holding token: Substring) async throws -> LogRead {
        // On a queue of its own, because the wait for `log` blocks its thread.
        try await withCheckedThrowingContinuation { continuation in
            DispatchQueue.global().async { continuation.resume(with: Result { try show(token) }) }
        }
    }

    private static func show(_ token: Substring) throws -> LogRead {
        let log = Process()
        log.executableURL = URL(fileURLWithPath: "/usr/bin/log")
        log.arguments = [
            "show", "--last", "2m", "--style", "ndjson", "--predicate",
            "subsystem == \"com.adamessenmacher.oahu\" AND category == \"stop\" AND eventMessage CONTAINS \"\(token)\"",
        ]
        let (output, errors) = (Pipe(), Pipe())
        log.standardOutput = output
        log.standardError = errors
        try log.run()
        let lines = output.fileHandleForReading.readDataToEndOfFile().split(separator: UInt8(ascii: "\n"))
        let complaints = String(decoding: errors.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self)
        log.waitUntilExit()
        // The last line counts the entries and is not one.
        let entries = lines.compactMap { try? JSONDecoder().decode(Entry.self, from: $0) }
        return LogRead(entries: entries, errors: "log ended with \(log.terminationStatus). \(complaints)")
    }
}
#endif
