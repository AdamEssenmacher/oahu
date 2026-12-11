import Foundation
import os

extension OahuConnection {
    /// Opens an events stream. It has no replay: each message is one occurrence, equal values included.
    ///
    /// `read` decodes one whole occurrence. The connection subscribes once, however often the screen starts or stops
    /// iterating. Occurrences are buffered in the order they arrive, even when one arrives while another is being read.
    /// When the stream is unsubscribed or the screen closes, each iteration reads what it still holds and
    /// then ends. If the connection has stopped on a fault, or the screen has closed, when the subscribe returns, which
    /// on a fault happens only where a test's stop returns, the stream is ended before it is returned: occurrences that
    /// arrived during the subscribe are discarded, and every iteration ends at once.
    public func openEvents<E: Sendable>(
        _ stream: Int32, read: @escaping (inout OahuReader) throws(OahuFormatError) -> E
    ) -> OahuEvents<E> {
        let events = OahuEvents<E>()
        open(
            stream: stream, requiresReplay: false,
            handler: StreamHandler(
                decode: { reader throws(StreamDecodeFailure) in
                    let value = try StreamDecodeFailure.reading { () throws(OahuFormatError) in try read(&reader) }
                    return { events.publish(value) }
                },
                finish: { events.finish() }))
        // A fault during the subscribe leaves the handler installed, so it would never be finished but by close.
        if isClosed { events.finish() }
        return events
    }
}

/// The most occurrences one iteration holds unread. A further occurrence replaces the oldest.
let eventCapacity = 64

/// One events stream's occurrences, for the screen to iterate.
///
/// Each call to ``makeAsyncIterator()``, as each `for await` loop makes, is a collector. The first collector receives
/// the newest 64 occurrences that arrived since the stream was opened, in order. Each later collector starts with the
/// next occurrence. While no collector is iterating, after the first has come and gone, occurrences are dropped, so a
/// screen that comes back does not repeat an old message.
///
/// Every collector has its own buffer of the newest 64 unread occurrences; when it is full, the next occurrence
/// replaces the oldest. An occurrence reaches every buffer while the connection applies it, on the main actor. Unlike
/// Kotlin's collector, a waiting collector never runs inside the sink call that delivered the occurrence, on its
/// stack. A collector on the main actor runs after that call returns; one on another executor may run while the call
/// is still in progress. So a collector sees the model as it is when the collector runs, which may include state
/// changes that arrived after the occurrence, but never without a change that arrived before it.
///
/// When the stream is unsubscribed or the screen closes, each collector reads what its buffer holds and then ends,
/// occurrences waiting for a first collector are discarded, and a later iteration ends at once. A collector whose task
/// is cancelled ends at its next read, which frees its buffer; until then, a task busy in its loop body keeps
/// buffering. A waiting collector's task is kept by the stream, and so by the connection, until the stream ends or the
/// task is cancelled.
///
/// Iterators may run on any task. An iterator is one collector: do not use it, or a copy of it, from two tasks at once.
public final class OahuEvents<Element: Sendable>: AsyncSequence, Sendable {
    // Not an AsyncStream per collector: the hand-off of the startup buffer and the set of collectors would still need
    // this lock, and a stream's own buffer and waiting state could not be seen, so tests could not check that a
    // cancelled collector frees its buffer or wait for a collector to start waiting.
    // Nothing is called while the lock is held: continuations resume, and the test hook runs, after it is released.
    // Nothing is released under it either: an occurrence may be an object whose deinit reads this stream, so every
    // occurrence, buffer, continuation and closure the state lets go of is handed out of the lock and released there.
    private let state = OSAllocatedUnfairLock(initialState: State())

    private struct State: Sendable {
        // Occurrences kept for the first collector; nil once it has come, or once the stream ended.
        var startup: [Element]? = []
        var collectors: [Int: Collector] = [:]
        var nextID = 0
        var ended = false
        // Tests learn here that a collector is waiting. It runs outside the lock, on the collector's task.
        var parked: (@Sendable () -> Void)?
    }

    init() {}

    /// Starts a collector, which receives occurrences from now on, or the held ones if it is the first.
    public func makeAsyncIterator() -> Iterator {
        let id = state.withLock { state -> Int? in
            guard !state.ended else { return nil }
            let id = state.nextID
            state.nextID += 1
            // The first collector takes the startup buffer itself, so nothing in it is released.
            state.collectors[id] = Collector(buffer: state.startup.take() ?? [])
            return id
        }
        return Iterator(membership: id.map { Membership(events: self, id: $0) })
    }

    /// One collector's place in the stream.
    public struct Iterator: AsyncIteratorProtocol {
        private var membership: Membership?

        fileprivate init(membership: Membership?) {
            self.membership = membership
        }

        /// The next occurrence, or nil once the stream has ended and this collector has read what it held, or once
        /// its task is cancelled.
        public mutating func next() async -> Element? {
            guard let membership else { return nil }
            let events = membership.events
            let id = membership.id
            // On a task already cancelled, the handler runs first: the collector leaves, and the wait ends with nil.
            let next: Element?? = await withTaskCancellationHandler {
                await withCheckedContinuation { continuation in events.wait(id, continuation) }
            } onCancel: {
                events.leave(id)
            }
            guard case .some(let value) = next else {
                self.membership = nil
                return nil
            }
            return value
        }
    }

    func publish(_ value: Element) {
        let (waiting, evicted) = state.withLock { state -> ([CheckedContinuation<Element??, Never>], [Element]) in
            guard !state.ended else { return ([], []) }
            var evicted: [Element] = []
            if state.startup != nil {
                Self.append(value, to: &state.startup!, evicting: &evicted)
                return ([], evicted)
            }
            var waiting: [CheckedContinuation<Element??, Never>] = []
            for id in state.collectors.keys {
                if let continuation = state.collectors[id]!.waiting {
                    state.collectors[id]!.waiting = nil
                    waiting.append(continuation)
                } else {
                    Self.append(value, to: &state.collectors[id]!.buffer, evicting: &evicted)
                }
            }
            return (waiting, evicted)
        }
        // The replaced occurrences are released here, after the lock.
        withExtendedLifetime(evicted) {}
        for continuation in waiting { continuation.resume(returning: .some(value)) }
    }

    func finish() {
        let (waiting, discarded) = state.withLock { state -> ([CheckedContinuation<Element??, Never>], [Element]?) in
            state.ended = true
            let discarded = state.startup.take()
            // A collector that is waiting holds nothing, so it ends now; the others end once they have read theirs.
            let waiting = state.collectors.compactMap { $0.value.waiting }
            state.collectors = state.collectors.filter { $0.value.waiting == nil }
            return (waiting, discarded)
        }
        // The occurrences no first collector came for are released here, after the lock.
        withExtendedLifetime(discarded) {}
        for continuation in waiting { continuation.resume(returning: .none) }
    }

    private static func append(_ value: Element, to buffer: inout [Element], evicting evicted: inout [Element]) {
        if buffer.count == eventCapacity { evicted.append(buffer.removeFirst()) }
        buffer.append(value)
    }

    /// Resumes at once with the oldest unread occurrence or with the end, or keeps the continuation for the next one.
    private func wait(_ id: Int, _ continuation: CheckedContinuation<Element??, Never>) {
        let outcome = state.withLock { state -> WaitOutcome? in
            guard var collector = state.collectors[id] else { return .resume(.none) }
            if !collector.buffer.isEmpty {
                let value = collector.buffer.removeFirst()
                state.collectors[id] = collector
                return .resume(.some(value))
            }
            if state.ended {
                state.collectors[id] = nil
                return .resume(.none)
            }
            guard collector.waiting == nil else { return .usedTwice }
            collector.waiting = continuation
            state.collectors[id] = collector
            return state.parked.map(WaitOutcome.parked)
        }
        switch outcome {
        case .resume(let next): continuation.resume(returning: next)
        case .parked(let parked): parked()
        case .usedTwice: fatalError("An OahuEvents iterator was used by two tasks at once.")
        case nil: break
        }
    }

    /// Removes the collector and its buffer, ending a wait it is in. Called again, it does nothing.
    private func leave(_ id: Int) {
        // The collector, with its buffer, is released here, after the lock.
        let removed = state.withLock { $0.collectors.removeValue(forKey: id) }
        removed?.waiting?.resume(returning: .none)
    }

    private enum WaitOutcome {
        case resume(Element??)
        case parked(@Sendable () -> Void)
        case usedTwice
    }

    private struct Collector: Sendable {
        var buffer: [Element]
        var waiting: CheckedContinuation<Element??, Never>?
    }

    /// Ties a collector to its iterator: when the last copy of the iterator goes, the collector leaves.
    fileprivate final class Membership: Sendable {
        let events: OahuEvents
        let id: Int

        init(events: OahuEvents, id: Int) {
            self.events = events
            self.id = id
        }

        deinit { events.leave(id) }
    }
}

// For tests: what the stream holds, and a hook that runs when a collector starts waiting.
extension OahuEvents {
    /// The number of collectors, and the unread occurrences each holds, by start order.
    var buffered: [Int] {
        state.withLock { $0.collectors.sorted { $0.key < $1.key }.map(\.value.buffer.count) }
    }

    /// The occurrences waiting for a first collector, or nil once it has come or the stream ended.
    var held: Int? { state.withLock { $0.startup?.count } }

    func onPark(_ parked: (@Sendable () -> Void)?) {
        let replaced = state.withLock { state in
            defer { state.parked = parked }
            return state.parked
        }
        withExtendedLifetime(replaced) {}
    }
}
