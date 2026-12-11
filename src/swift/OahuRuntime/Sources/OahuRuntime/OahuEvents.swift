import Foundation

extension OahuConnection {
    /// Opens an events stream. It has no replay: each message is one occurrence, equal values included.
    ///
    /// `read` decodes one whole occurrence. The connection subscribes once, whenever the screen starts or stops
    /// iterating. When the stream is unsubscribed or the screen closes, each iteration reads what it still holds and
    /// then ends. If the connection stopped on a fault before or during this call, which returns only where a test's
    /// stop returns, the stream is already ended.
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
/// replaces the oldest. An occurrence reaches every buffer while the connection applies it, on the main actor. A
/// waiting collector resumes later, on its own task's executor, after the sink call that delivered the occurrence has
/// returned; unlike Kotlin's collector, it never runs inside that call. When the stream is unsubscribed or the screen
/// closes, each collector reads what its buffer holds and then ends, occurrences waiting for a first collector are
/// discarded, and a later iteration ends at once. A collector whose task is cancelled ends, and its buffer is freed.
///
/// Iterators may run on any task. An iterator is one collector: do not use it, or a copy of it, from two tasks at once.
public final class OahuEvents<Element: Sendable>: AsyncSequence, @unchecked Sendable {
    // Not an AsyncStream per collector: the hand-off of the startup buffer and the set of collectors would still need
    // this lock, and a stream's own buffer and waiting state could not be seen, so tests could not check that a
    // cancelled collector frees its buffer or wait for a collector to start waiting.
    // Guards everything below. Nothing is called while it is held: continuations resume after it is released.
    private let lock = NSLock()
    // Occurrences kept for the first collector; nil once it has come, or once the stream ended.
    private var startup: [Element]? = []
    private var collectors: [Int: Collector] = [:]
    private var nextID = 0
    private var ended = false
    // Tests learn here that a collector is waiting. It runs outside the lock, on the collector's task.
    private var parked: (@Sendable () -> Void)?

    init() {}

    /// Starts a collector, which receives occurrences from now on, or the held ones if it is the first.
    public func makeAsyncIterator() -> Iterator {
        let id = lock.withLock { () -> Int? in
            guard !ended else { return nil }
            let id = nextID
            nextID += 1
            collectors[id] = Collector(buffer: startup ?? [])
            startup = nil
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
            if Task.isCancelled {
                self.membership = nil
                events.leave(id)
                return nil
            }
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
        let waiting = lock.withLock { () -> [CheckedContinuation<Element??, Never>] in
            guard !ended else { return [] }
            if startup != nil {
                Self.append(value, to: &startup!)
                return []
            }
            var waiting: [CheckedContinuation<Element??, Never>] = []
            for id in collectors.keys {
                if let continuation = collectors[id]!.waiting {
                    collectors[id]!.waiting = nil
                    waiting.append(continuation)
                } else {
                    Self.append(value, to: &collectors[id]!.buffer)
                }
            }
            return waiting
        }
        for continuation in waiting { continuation.resume(returning: .some(value)) }
    }

    func finish() {
        let waiting = lock.withLock { () -> [CheckedContinuation<Element??, Never>] in
            ended = true
            startup = nil
            // A collector that is waiting holds nothing, so it ends now; the others end once they have read theirs.
            let waiting = collectors.compactMap { $0.value.waiting }
            collectors = collectors.filter { $0.value.waiting == nil }
            return waiting
        }
        for continuation in waiting { continuation.resume(returning: .none) }
    }

    private static func append(_ value: Element, to buffer: inout [Element]) {
        if buffer.count == eventCapacity { buffer.removeFirst() }
        buffer.append(value)
    }

    /// Resumes at once with the oldest unread occurrence or with the end, or keeps the continuation for the next one.
    private func wait(_ id: Int, _ continuation: CheckedContinuation<Element??, Never>) {
        let outcome = lock.withLock { () -> WaitOutcome? in
            guard var collector = collectors[id] else { return .resume(.none) }
            if !collector.buffer.isEmpty {
                let value = collector.buffer.removeFirst()
                collectors[id] = collector
                return .resume(.some(value))
            }
            if ended {
                collectors[id] = nil
                return .resume(.none)
            }
            guard collector.waiting == nil else { fatalError("An OahuEvents iterator was used by two tasks at once.") }
            collector.waiting = continuation
            collectors[id] = collector
            return parked.map(WaitOutcome.parked)
        }
        switch outcome {
        case .resume(let next): continuation.resume(returning: next)
        case .parked(let parked): parked()
        case nil: break
        }
    }

    /// Removes the collector and its buffer, ending a wait it is in. Called again, it does nothing.
    private func leave(_ id: Int) {
        let waiting = lock.withLock { collectors.removeValue(forKey: id)?.waiting }
        waiting?.resume(returning: .none)
    }

    private enum WaitOutcome {
        case resume(Element??)
        case parked(@Sendable () -> Void)
    }

    private struct Collector {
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
        lock.withLock { collectors.sorted { $0.key < $1.key }.map(\.value.buffer.count) }
    }

    /// The occurrences waiting for a first collector, or nil once it has come or the stream ended.
    var held: Int? { lock.withLock { startup?.count } }

    func onPark(_ parked: (@Sendable () -> Void)?) {
        lock.withLock { self.parked = parked }
    }
}
