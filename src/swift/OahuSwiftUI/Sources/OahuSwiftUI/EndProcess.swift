import Foundation
import os

/// Ends the process for a broken rule, after writing `message` to the unified log and to standard error on the line
/// `fatalError` writes: the caller's file and line, `Fatal error:` and the message.
///
/// In the log the line can be read afterwards on a device with no console: at fault level, under the subsystem
/// `com.adamessenmacher.oahu` and the category `stop`. The log cuts an entry after about 1 KB; standard error gets the
/// whole line. Whatever standard error is, the process ends by `abort()`: a pipe there that has no reader loses the line,
/// and one that is full holds the stop up for a second at most. The line is also lost if no thread can be started for
/// the write. The log comes first, so it has the line in each case.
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
    // A write to a pipe with no reader then fails, instead of ending the process by a signal. This holds for the whole
    // process, which ends below.
    signal(SIGPIPE, SIG_IGN)
    writeToStandardError("\(stop)\n")
    abort()
}

/// The longest a stop waits for its line to be written to standard error, in seconds. A write takes far less, except to
/// a pipe that is full and that nobody drains, where it would never end.
private let standardErrorTimeLimit = 1.0

/// Writes `line` to standard error on a thread of its own, and returns when it is written or the time limit is over. The
/// caller stays the thread that aborts, so a crash report shows the stop's own stack. If no thread can be started, it
/// writes nothing: a write on the caller's thread has no time limit, and the unified log has the line.
private func writeToStandardError(_ line: String) {
    let write = StandardErrorWrite(line)
    var attributes = pthread_attr_t()
    pthread_attr_init(&attributes)
    pthread_attr_setdetachstate(&attributes, PTHREAD_CREATE_DETACHED)
    // The caller can be the main thread, and it waits for this one.
    pthread_attr_set_qos_class_np(&attributes, QOS_CLASS_USER_INTERACTIVE, 0)
    var thread: pthread_t?
    let context = Unmanaged.passRetained(write)
    let failure = pthread_create(&thread, &attributes, { context in
        Unmanaged<StandardErrorWrite>.fromOpaque(context).takeRetainedValue().run()
        return nil
    }, context.toOpaque())
    guard failure == 0 else {
        context.release()
        return
    }
    _ = write.done.wait(timeout: .now() + standardErrorTimeLimit)
}

private final class StandardErrorWrite: Sendable {
    let done = DispatchSemaphore(value: 0)
    private let line: String

    init(_ line: String) {
        self.line = line
    }

    func run() {
        // Written straight to the descriptor, so nothing is left in a buffer that abort() would drop.
        var rest = Array(line.utf8)[...]
        while !rest.isEmpty {
            let written = rest.withUnsafeBytes { write(STDERR_FILENO, $0.baseAddress, $0.count) }
            if written > 0 {
                rest = rest.dropFirst(written)
            } else if written == 0 || errno != EINTR {
                // Standard error is closed or takes nothing more. The process ends all the same.
                break
            }
        }
        done.signal()
    }
}
