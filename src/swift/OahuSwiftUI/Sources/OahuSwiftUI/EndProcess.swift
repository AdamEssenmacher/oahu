import Foundation
import os

/// Ends the process for a broken rule, after writing `message` to the unified log and to standard error on the line
/// `fatalError` writes: the caller's file and line, `Fatal error:` and the message.
///
/// In the log the line can be read afterwards on a device with no console: at fault level, under the subsystem
/// `com.adamessenmacher.oahu` and the category `stop`. The log cuts an entry after about 1 KB; standard error gets the
/// whole line. The log comes first, because the write to standard error may not return: it waits while a pipe there is
/// full, and SIGPIPE can end the process in it when that pipe has no reader.
///
/// Every stop this module makes on purpose goes through it, and none through `fatalError`, `precondition` or another
/// trap. A trap does not end every process: on arm64 under CoreCLR, a trap instruction that native code runs on a .NET
/// thread leaves the thread spinning inside the runtime's exception handling, so the app freezes instead of ending
/// (https://github.com/dotnet/runtime/issues/138266). `abort()` ends the process there as everywhere else.
///
/// The Swift runtime has the same function in a file of the same name, internal as this one is, so that the runtime
/// exports nothing for this library. Keep the two alike.
@inline(never)
func endProcess(_ message: String, file: StaticString = #fileID, line: UInt = #line) -> Never {
    let stop = "\(file):\(line): Fatal error: \(message)"
    Logger(subsystem: "com.adamessenmacher.oahu", category: "stop").fault("\(stop, privacy: .public)")
    // Written straight to the descriptor, so nothing is left in a buffer that abort() would drop.
    var rest = Array("\(stop)\n".utf8)[...]
    while !rest.isEmpty {
        let written = rest.withUnsafeBytes { write(STDERR_FILENO, $0.baseAddress, $0.count) }
        if written > 0 {
            rest = rest.dropFirst(written)
        } else if written == 0 || errno != EINTR {
            // Standard error is closed or takes nothing more. The process ends all the same.
            break
        }
    }
    abort()
}
