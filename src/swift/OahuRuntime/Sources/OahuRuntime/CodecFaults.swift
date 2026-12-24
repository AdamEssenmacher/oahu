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
//   latched, reported to its port once, then stopped by the connection's stop, which in an app is `endProcess`. The
//   report is synchronous, on the main thread where the codec runs, as the port's contract asks. A stop that returns,
//   as the one a test gives with `onStop` does, is followed by `endProcess` here, so these functions never return: the
//   test sees one report, then its stop, then the process ends. A connection that has already faulted reports nothing
//   more and the end follows at once.
// - With no mark, as for a codec a test or tool runs on its own, the process stops with the rule alone.
//
// Either way the stop is `endProcess`, which writes its message in every build, where a `preconditionFailure` loses
// it in an optimized one. Under a mark the message names the stream or member, in the form Kotlin's connection
// reports a codec misuse in a decode, `Stream 4 failed during delivery: A list item must consume at least one byte.`
//
// A mark covers exactly the codec the connection hands to the runtime for a stream or a member: the stream handler's
// decode, and the writer passed to `run` or to `runAwaited`. Everything else the connection calls runs with no mark,
// because each of its entry points, `open`, `run`, `runAwaited`, `unsubscribe`, `close`, the sink's `receive` and
// `complete`, the apply of a held value, a fault, the connect in its initializer and the cancel of an awaited call
// that a cancelled task sends from a later turn, clears the mark for its whole body and sets one only around that
// codec. `runAwaited` does so in two scopes, one for what it does before the port call and one for the port call, and
// both end before the call can wait, so no mark is held while it waits. So these run unmarked: the port's `connect`,
// `subscribe`, `unsubscribe`, `run`, awaited `run`, `cancel` and `reportFault`, the connection's stop (`onStop` in a
// test), each apply and each handler's finishing step. A preview port's own
// writers, row keys and member readers run unmarked too, as its code and not the screen's, even when the screen's
// codec called the port. A codec fault in any of them stops with the rule alone, as a fault inside the port's report
// does: the fault the report is for was latched before it.
//
// The mark is a static of the main actor. A connection is isolated to the main actor and runs every codec it marks
// there, so only the main thread ever sets it, and a codec running on any other thread is never under one: there the
// stop reads no mark. Each scope puts back the mark it found when it ends, by return or by throw, so nested runs
// fault through the innermost: when a decoder or an argument's writer runs a member of another connection, a fault
// in that argument's writer is the other connection's, the other port's `run` is unmarked, and once that `run`
// returns the outer codec is under its own mark again. A message that a decoder causes to be delivered to the same
// connection is decoded under its own stream's mark. A codec that a marked codec calls directly, such as a reader
// over other bytes inside a decoder, is part of it and faults through its mark.
//
// A reader or writer dropped inside a record or union value is seen only by its deinit, so that fault belongs to the
// codec run in which it is dropped, which is where a codec that swaps readers or writers inside a value drops it. A
// codec that keeps the swapped one in storage that outlives its run has it attributed to wherever it is released: to
// another marked run if released inside one, and otherwise, on another thread or outside any run, to none.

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

    /// Runs `body` with no mark, and puts back the mark it found when `body` returns or throws.
    static func unmarked<Value, Failure: Error>(_ body: () throws(Failure) -> Value) throws(Failure) -> Value {
        let outer = current
        current = nil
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
    endProcess(message)
}

/// Stops for a reader or writer dropped inside a value. Only its deinit can see the drop, so the fault belongs to the
/// codec run in which it is dropped.
@inline(never)
func stopOnDroppedInsideValue(_ what: String) -> Never {
    stopOnCodecFault("A \(what) was dropped inside a record or union value.")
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
