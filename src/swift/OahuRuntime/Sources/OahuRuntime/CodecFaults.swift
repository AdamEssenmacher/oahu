import Foundation

// The process stops for a fault in a codec. An `@inlinable` method is compiled into the codec's module with that
// module's checks, so under `-Ounchecked` a `precondition` in it would be dropped and a `preconditionFailure` would be
// taken as unreachable. Such a method compares inline, a real branch in any build, and on failure calls one of these,
// which stay in the runtime and stop in every build of it.
//
// A codec that a connection runs reports the fault to its port first, as every other fault of the connection is
// reported. The connection marks each codec run it starts, the decode of a message and the encode of a member's
// argument, and the stop reads the mark:
//
// - Under a mark, the fault goes through that connection's fault path, the one every fault of the connection takes:
//   latched, reported to its port once, then stopped by the connection's stop, which in an app is a `fatalError`. The
//   report is synchronous, on the main thread where the codec runs, as the port's contract asks. A stop that returns,
//   as the one a test gives with `onStop` does, is followed by a trap here, so these functions never return: the
//   test sees one report, then its stop, then the process ends. A connection that has already faulted reports nothing
//   more and the trap follows at once. So does a codec fault inside the port's report, since the fault is latched
//   before the report: the trap then comes inside the report, and the stop does not run.
// - With no mark, as for a codec a test or tool runs on its own, the process stops with the rule alone.
//
// Either way the stop is a `fatalError`, which keeps its message in every build, where a `preconditionFailure` loses
// it in an optimized one. Under a mark the message names the stream or member, in the form Kotlin's connection
// reports a codec misuse in a decode, `Stream 4 failed during delivery: A list item must consume at least one byte.`
//
// The mark is a static of the main actor. A connection is isolated to the main actor and runs every codec it marks
// there, so only the main thread ever sets it, and a codec running on any other thread is never under one: there the
// stop reads no mark. Each run puts back the mark it found when it ends, by return or by throw, so a codec run nested
// inside another faults through the connection whose run is innermost: when a decoder or an argument's writer runs a
// member of another connection, a fault in that argument's writer is the other connection's, and one in the outer
// codec after the call returns is its own again; a message that a decoder causes to be delivered to the same
// connection is decoded under its own stream's mark. A codec that a marked run itself calls, such as a reader over
// other bytes inside a decoder, is that run's and faults through it. The connection marks nothing else: a preview
// port's writers and member readers, a value's apply and a member's port call run with the mark that was in place
// before, which outside a marked run is none.

/// The connection whose codec runs on the main thread, and the stream or member it runs for.
@MainActor
enum CodecRun {
    enum Purpose {
        case decoding(stream: Int32)
        case encoding(member: Int32)
    }

    private static var current: (connection: OahuConnection, purpose: Purpose)?

    /// Runs `body` as a codec run of `connection`, and puts back the mark it found when `body` returns or throws.
    static func marking<Value, Failure: Error>(
        _ connection: OahuConnection, _ purpose: Purpose, _ body: () throws(Failure) -> Value
    ) throws(Failure) -> Value {
        let outer = current
        current = (connection, purpose)
        defer { current = outer }
        return try body()
    }

    /// Raises the fault through the marked connection, if there is one, and returns the message to stop with.
    fileprivate static func raise(_ fault: String) -> String {
        guard let (connection, purpose) = current else { return fault }
        let message = switch purpose {
        case .decoding(let stream): "Stream \(stream) failed during delivery: \(fault)"
        case .encoding(let member): "Member \(member) failed while writing its argument: \(fault)"
        }
        connection.raiseCodecFault(message)
        return message
    }
}

/// Reports `fault` through the connection whose codec run is innermost, if any, then stops the process.
@inline(never)
private func stopOnCodecFault(_ fault: String) -> Never {
    let message = Thread.isMainThread ? MainActor.assumeIsolated { CodecRun.raise(fault) } : fault
    fatalError(message)
}

@usableFromInline @inline(never)
func stopOnNoValues() -> Never {
    stopOnCodecFault("An enum or union has at least one value or case.")
}

@usableFromInline @inline(never)
func stopOnIndexOutOfRange() -> Never {
    stopOnCodecFault("An index must be below the number of values or cases.")
}

@usableFromInline @inline(never)
func stopOnItemReadNothing() -> Never {
    stopOnCodecFault("A list item must consume at least one byte.")
}

@usableFromInline @inline(never)
func stopOnItemWroteNothing() -> Never {
    stopOnCodecFault("A list item must occupy at least one byte.")
}
