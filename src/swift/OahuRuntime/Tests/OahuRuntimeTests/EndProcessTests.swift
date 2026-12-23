import Foundation
import Testing
@testable import OahuRuntime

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

        #expect(Self.output(result).contains(/OahuRuntimeTests\/EndProcessTests\.swift:[0-9]+: Fatal error: Stopped here\.\n/))
    }

    /// A closed standard error loses the message, and the process still ends.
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
#endif
