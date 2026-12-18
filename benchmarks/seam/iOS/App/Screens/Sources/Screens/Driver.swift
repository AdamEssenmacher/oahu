import Foundation
import OahuRuntime

/// Times each case over both transports, from the native side, as a screen's own code calls its model.
///
/// A sample is a batch of calls and its time. A call has returned when what it changed is in the native model: the
/// Oahu call delivers before it returns, and the peered handler has set the native model's members. For the list and
/// the document a sample also times two reads of every character of what arrived, one as UTF-8 and one as UTF-16:
/// a string from Oahu is Swift's own, in UTF-8, and one from a peer is an NSString that Swift bridges as it is read,
/// so neither read alone is fair to both. For the blob the read is of every byte, once: both give a `Data`.
///
/// Each case runs its transports in turn, in four blocks each, with a managed collection before every block and a
/// few samples that are not kept at its start, so that neither a warm device nor one transport's garbage counts
/// against the other. After the cases, `Memory` counts what each case's calls allocate and what the collector does.
@MainActor
enum Driver {
    struct Transport {
        let name: String
        let step: () -> Void
        var read: (() -> Int)? = nil
        var read16: (() -> Int)? = nil
    }

    struct Case {
        let name: String
        /// Calls in one sample.
        let batch: Int
        /// Samples of each transport, a multiple of the blocks.
        let samples: Int
        /// Calls of each transport before its first block. Every transport makes an even number of calls in all, so
        /// that each stream ends on the same one of its two values on both sides.
        let warmup: Int
        /// Samples at the start of each block that are not kept.
        let preroll: Int
        let transports: [Transport]
    }

    static let blocks = 4

    static func run(model: SeamBenchViewModel, progress: (String) -> Void) async {
        guard let handler = BenchDriver.handler else { fatalError("The app gave the driver no handler.") }
        let peered = PeeredModel()
        handler.attach(peered)
        var lines = "info,driver,swift\n"
        // Lets the launch finish before anything is timed.
        try? await Task.sleep(nanoseconds: 2_000_000_000)

        let cases = [
            Case(name: "noop", batch: 100, samples: 200, warmup: 20000, preroll: 10, transports: [
                Transport(name: "oahu", step: { model.noop() }),
                Transport(name: "peered", step: { handler.noop() }),
            ]),
            Case(name: "count", batch: 100, samples: 200, warmup: 20000, preroll: 10, transports: [
                Transport(name: "oahu", step: { model.increment() }),
                Transport(name: "peered", step: { handler.increment() }),
            ]),
            Case(name: "status", batch: 100, samples: 200, warmup: 20000, preroll: 10, transports: [
                Transport(name: "oahu", step: { model.nextStatus() }),
                Transport(name: "peered-properties", step: { handler.nextStatusByProperties() }),
                Transport(name: "peered-call", step: { handler.nextStatusByCall() }),
            ]),
            Case(name: "rows", batch: 1, samples: 60, warmup: 20, preroll: 3, transports: [
                Transport(
                    name: "oahu", step: { model.nextRows() },
                    read: { model.rows.reduce(0) { $0 &+ sum($1.key) &+ sum($1.text) &+ ($1.done ? 1 : 0) } },
                    read16: { model.rows.reduce(0) { $0 &+ sum16($1.key) &+ sum16($1.text) &+ ($1.done ? 1 : 0) } }),
                Transport(
                    name: "peered", step: { handler.nextRows() },
                    read: { peered.state.rows.reduce(0) { $0 &+ sum($1.key) &+ sum($1.text) &+ ($1.done ? 1 : 0) } },
                    read16: { peered.state.rows.reduce(0) { $0 &+ sum16($1.key) &+ sum16($1.text) &+ ($1.done ? 1 : 0) } }),
            ]),
            Case(name: "document", batch: 1, samples: 40, warmup: 10, preroll: 2, transports: [
                Transport(name: "oahu", step: { model.nextDocument() }, read: { sum(model.document) }, read16: { sum16(model.document) }),
                Transport(name: "peered", step: { handler.nextDocument() }, read: { sum(peered.state.document) }, read16: { sum16(peered.state.document) }),
            ]),
            Case(name: "blob", batch: 1, samples: 40, warmup: 10, preroll: 2, transports: [
                Transport(name: "oahu", step: { model.nextBlob() }, read: { sum(model.blob) }),
                Transport(name: "peered", step: { handler.nextBlob() }, read: { sum(peered.state.blob) }),
            ]),
        ]

        var failed = false
        for each in cases {
            progress("Running \(each.name)")
            await Task.yield()
            if each.name == "status" {
                if let wrong = statusChanges(model, peered.state, handler) {
                    lines += "fail,status-changes,\(wrong.replacingOccurrences(of: ",", with: ";"))\n"
                    failed = true
                    break
                }
                lines += "check,status-changes,each transport made both changes\n"
            }
            lines += measure(each, handler)
            if let difference = difference(model, peered.state) {
                lines += "fail,\(each.name),\(difference)\n"
                failed = true
                break
            }
            lines += "check,\(each.name),both models hold the same values\n"
        }
        // The memory count runs after every time is taken: one of its cases leaves peers to the collector.
        if !failed {
            lines += await Memory.run(model: model, handler: handler, progress: progress)
            if let difference = difference(model, peered.state) {
                lines += "fail,memory,\(difference)\n"
            } else {
                lines += "check,memory,both models hold the same values\n"
            }
        }
        progress("Done")
        handler.finished(lines: lines)
    }

    private static func measure(_ each: Case, _ handler: PeeredHandler) -> String {
        var lines = ""
        var sink = 0
        for transport in each.transports {
            autoreleasepool {
                for _ in 0..<each.warmup { transport.step() }
                if let read = transport.read { sink &+= read() }
                if let read16 = transport.read16 { sink &+= read16() }
            }
        }
        var collections = [Int](repeating: 0, count: each.transports.count)
        let perBlock = each.samples / blocks
        for block in 0..<blocks {
            for (index, transport) in each.transports.enumerated() {
                handler.settle()
                var delivered = [UInt64](repeating: 0, count: perBlock)
                var read = [UInt64](repeating: 0, count: perBlock)
                var read16 = [UInt64](repeating: 0, count: perBlock)
                autoreleasepool {
                    for _ in 0..<each.preroll * each.batch { transport.step() }
                }
                let before = handler.collections()
                for sample in 0..<perBlock {
                    // A pool for each sample's calls, drained inside the time, as the main loop drains one after
                    // each event in an app. Without it every native object a call autoreleases, such as a peered
                    // row, would stay until the whole case ended, and the case would run on a heap that only grows.
                    let start = DispatchTime.now().uptimeNanoseconds
                    autoreleasepool {
                        for _ in 0..<each.batch { transport.step() }
                    }
                    let arrived = DispatchTime.now().uptimeNanoseconds
                    delivered[sample] = arrived - start
                    // The UTF-8 read comes first, so a string that is bridged once pays for it there.
                    if let readAll = transport.read {
                        autoreleasepool { sink &+= readAll() }
                        read[sample] = DispatchTime.now().uptimeNanoseconds - arrived
                    }
                    if let readAll = transport.read16 {
                        let from = DispatchTime.now().uptimeNanoseconds
                        autoreleasepool { sink &+= readAll() }
                        read16[sample] = DispatchTime.now().uptimeNanoseconds - from
                    }
                }
                collections[index] += handler.collections() - before
                for sample in 0..<perBlock {
                    lines += "sample,\(each.name),\(transport.name),\(block),\(sample),\(each.batch),\(delivered[sample]),\(read[sample]),\(read16[sample])\n"
                }
            }
        }
        for (index, transport) in each.transports.enumerated() {
            lines += "gc,\(each.name),\(transport.name),\(collections[index])\n"
        }
        // The reads' sum is used, so that no read is compiled away.
        lines += "info,readSum.\(each.name),\(sink)\n"
        return lines
    }

    /// Has each status transport make its two changes, one call each, and checks the model after each against the
    /// fields C# holds for that status. The check after the case cannot tell the transports apart: each makes an even
    /// number of calls and so ends on the status it started on, and the two peered ones change the same model. Each
    /// leaves the status it found, so nothing is changed for the timing that follows. Nil when all is as expected.
    private static func statusChanges(_ model: SeamBenchViewModel, _ peered: PeeredState, _ handler: PeeredHandler) -> String? {
        let oahu: () -> PeeredState.Status = {
            let status = model.status
            return PeeredState.Status(title: status.title, count: Int(status.count), busy: status.busy, progress: status.progress)
        }
        let transports: [(String, () -> Void, () -> PeeredState.Status)] = [
            ("oahu", { model.nextStatus() }, oahu),
            ("peered-properties", { handler.nextStatusByProperties() }, { peered.status }),
            ("peered-call", { handler.nextStatusByCall() }, { peered.status }),
        ]
        for (name, step, read) in transports {
            // Every transport starts on the first status, so its first call makes the second.
            for index in [1, 0] {
                step()
                let fields = handler.expectedStatus(index).split(separator: "\n", omittingEmptySubsequences: false)
                guard fields.count == 4, let count = Int(fields[1]), let progress = Double(fields[3]) else {
                    return "C# gave status \(index) as \(fields)"
                }
                let expected = PeeredState.Status(title: String(fields[0]), count: count, busy: fields[2] == "1", progress: progress)
                let found = read()
                if found != expected { return "\(name) left \(found) where C# holds \(expected)" }
            }
        }
        return nil
    }

    /// Every byte, read once.
    private static func sum(_ bytes: Data) -> Int {
        bytes.withUnsafeBytes { buffer in
            var total = 0
            for byte in buffer { total &+= Int(byte) }
            return total
        }
    }

    /// Every byte of the text as UTF-8, read once.
    private static func sum(_ text: String) -> Int {
        var total = 0
        for byte in text.utf8 { total &+= Int(byte) }
        return total
    }

    /// Every code unit of the text as UTF-16, read once.
    private static func sum16(_ text: String) -> Int {
        var total = 0
        for unit in text.utf16 { total &+= Int(unit) }
        return total
    }

    /// What the two models hold differently, or nil when they hold the same values.
    private static func difference(_ model: SeamBenchViewModel, _ peered: PeeredState) -> String? {
        if Int(model.count) != peered.count { return "count \(model.count) and \(peered.count)" }
        let status = model.status
        if status.title != peered.status.title || Int(status.count) != peered.status.count
            || status.busy != peered.status.busy || status.progress != peered.status.progress {
            return "status \(status) and \(peered.status)"
        }
        if model.rows.count != peered.rows.count { return "\(model.rows.count) rows and \(peered.rows.count)" }
        for (row, other) in zip(model.rows, peered.rows) where row.key != other.key || row.text != other.text || row.done != other.done {
            return "row \(row.key) and \(other.key)"
        }
        if model.document != peered.document { return "documents of \(model.document.utf8.count) and \(peered.document.utf8.count) bytes" }
        if model.blob != peered.blob { return "blobs of \(model.blob.count) and \(peered.blob.count) bytes" }
        return nil
    }
}
