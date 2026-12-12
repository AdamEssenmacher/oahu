import Foundation
import OahuRuntime

/// Reads `bytes` with `read` and returns the error and the bytes the reader has left.
func rejection(
    _ bytes: [UInt8], _ read: (inout OahuReader) throws(OahuFormatError) -> Void
) -> (error: OahuFormatError, remaining: Int)? {
    var reader = OahuReader(bytes)
    do throws(OahuFormatError) {
        try read(&reader)
        return nil
    } catch {
        return (error, reader.remaining)
    }
}

// The thread writes the result before it signals, and the caller reads it only after waiting.
private final class Outcome<T>: @unchecked Sendable {
    var result: Result<T, any Error>?
}

/// Runs `body` on a thread with the given stack and waits for it. Swift Testing records expectations only on
/// the test's own task, so `body` returns what it found and the caller checks it.
func onThread<T: Sendable>(stackSize: Int, _ body: @escaping @Sendable () throws -> T) throws -> T {
    let outcome = Outcome<T>()
    let finished = DispatchSemaphore(value: 0)
    let thread = Thread {
        outcome.result = Result { try body() }
        finished.signal()
    }
    thread.stackSize = stackSize
    thread.start()
    finished.wait()
    guard let result = outcome.result else { preconditionFailure("The thread finished without a result.") }
    return try result.get()
}

/// What `ensureEnd()` throws for the reader, if anything.
func endFailure(_ reader: borrowing OahuReader) -> OahuFormatError? {
    do throws(OahuFormatError) {
        try reader.ensureEnd()
        return nil
    } catch {
        return error
    }
}
