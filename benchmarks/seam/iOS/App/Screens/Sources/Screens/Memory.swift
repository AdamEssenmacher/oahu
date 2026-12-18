import Darwin
import Foundation

/// Counts what each case's calls cost in memory, where the cases time them.
///
/// A block is one transport's calls of one case, made one after another with nothing collected by hand between them,
/// as an app makes them. The managed side is collected before a block, so that it starts from the same state as the
/// others, and again after it, which is timed: it is what the block left the collector to do. Around the calls the
/// block reads, and gives as one line each:
///
/// - the time of all its calls, which unlike a sample's includes every collection the calls set off;
/// - from C#, the bytes allocated, the collections and the time they paused the app;
/// - the process's footprint, which is what iOS holds against the app's limit, and the bytes of its malloc blocks in
///   use, each before, after, at its highest, and once more after the collection that follows the block.
///
/// Each call is in an autorelease pool of its own, as a call from an app's event is in the event's. Without one the
/// loop here would keep every native object that a call autoreleased until the block ended, which no app does.
///
/// The highest figures are read every few calls and not at each, so a peak between two reads is missed. Swift has no
/// collector and nothing here counts its allocations one by one: what the native side allocates and frees inside a
/// call shows only in the time.
///
/// The list has a third block, `peered-kept`: the peered handler making a peer for each row and disposing none, as
/// code that leaves its peers to the collector does. The cases' own peered handler disposes each as soon as the model
/// has the rows.
@MainActor
enum Memory {
    struct Block {
        let name: String
        let step: () -> Void
        /// Runs once the block's figures are read: an even number of calls that are no part of them.
        var after: (() -> Void)? = nil
    }

    struct Case {
        let name: String
        /// Each block's calls, an even number.
        let calls: Int
        /// The calls between two reads of the highest figures.
        let stride: Int
        let blocks: [Block]
    }

    static func run(model: SeamBenchViewModel, handler: PeeredHandler, progress: (String) -> Void) async -> String {
        let cases = [
            Case(name: "noop", calls: 20000, stride: 1000, blocks: [
                Block(name: "oahu", step: { model.noop() }),
                Block(name: "peered", step: { handler.noop() }),
            ]),
            Case(name: "count", calls: 20000, stride: 1000, blocks: [
                Block(name: "oahu", step: { model.increment() }),
                Block(name: "peered", step: { handler.increment() }),
            ]),
            Case(name: "status", calls: 20000, stride: 1000, blocks: [
                Block(name: "oahu", step: { model.nextStatus() }),
                Block(name: "peered-properties", step: { handler.nextStatusByProperties() }),
                Block(name: "peered-call", step: { handler.nextStatusByCall() }),
            ]),
            Case(name: "rows", calls: 200, stride: 1, blocks: [
                Block(name: "oahu", step: { model.nextRows() }),
                Block(name: "peered", step: { handler.nextRows() }),
                // The model holds the last rows it was given, and so their peers live on. Two calls that dispose
                // their peers put rows in their place, so that no peer is left for what runs next.
                Block(name: "peered-kept", step: { handler.nextRowsKept() }, after: { for _ in 0..<2 { handler.nextRows() } }),
            ]),
            Case(name: "document", calls: 100, stride: 1, blocks: [
                Block(name: "oahu", step: { model.nextDocument() }),
                Block(name: "peered", step: { handler.nextDocument() }),
            ]),
            Case(name: "blob", calls: 100, stride: 1, blocks: [
                Block(name: "oahu", step: { model.nextBlob() }),
                Block(name: "peered", step: { handler.nextBlob() }),
            ]),
        ]
        var lines = ""
        for each in cases {
            progress("Counting \(each.name)")
            await Task.yield()
            for block in each.blocks { lines += await measure(each, block, handler) }
        }
        return lines
    }

    private static func measure(_ each: Case, _ block: Block, _ handler: PeeredHandler) async -> String {
        handler.settle()
        await turn()
        spin()
        let footprintBefore = footprint()
        let mallocBefore = mallocInUse()
        var footprintPeak = footprintBefore
        var mallocPeak = mallocBefore
        handler.memoryStart()
        let start = DispatchTime.now().uptimeNanoseconds
        var call = 0
        while call < each.calls {
            autoreleasepool { block.step() }
            call += 1
            if call % each.stride == 0 {
                footprintPeak = max(footprintPeak, footprint())
                mallocPeak = max(mallocPeak, mallocInUse())
            }
        }
        let taken = DispatchTime.now().uptimeNanoseconds - start
        let managed = handler.memoryEnd()
        let footprintAfter = footprint()
        let mallocAfter = mallocInUse()
        let settleStart = DispatchTime.now().uptimeNanoseconds
        handler.settle()
        let settled = DispatchTime.now().uptimeNanoseconds - settleStart
        await turn()
        var figures: [(String, UInt64)] = [
            ("calls", UInt64(each.calls)),
            ("takenNs", taken),
            ("footprintBeforeBytes", footprintBefore),
            ("footprintPeakBytes", max(footprintPeak, footprintAfter)),
            ("footprintAfterBytes", footprintAfter),
            ("footprintSettledBytes", footprint()),
            ("mallocBeforeBytes", mallocBefore),
            ("mallocPeakBytes", max(mallocPeak, mallocAfter)),
            ("mallocAfterBytes", mallocAfter),
            ("mallocSettledBytes", mallocInUse()),
            ("settleNs", settled),
        ]
        if let after = block.after {
            autoreleasepool { after() }
            handler.settle()
            await turn()
        }
        for figure in managed.split(separator: ";") {
            let parts = figure.split(separator: "=")
            if parts.count == 2, let value = UInt64(parts[1]) { figures.append((String(parts[0]), value)) }
        }
        return figures.map { "memory,\(each.name),\(block.name),\($0.0),\($0.1)\n" }.joined()
    }

    /// Lets the main thread's loop turn. A peer the collector finalized releases its native object on the main
    /// thread, which this run otherwise keeps to itself.
    private static func turn() async {
        try? await Task.sleep(nanoseconds: 100_000_000)
    }

    private static var spun: UInt64 = 1

    /// Keeps the processor busy for a fifth of a second, allocating nothing. The collection and the wait before a
    /// block leave the processor slowed, and a block that started on it would time that, where the timed cases'
    /// warm-up leaves it at speed.
    private static func spin() {
        let end = DispatchTime.now().uptimeNanoseconds + 200_000_000
        var value = spun
        while DispatchTime.now().uptimeNanoseconds < end {
            for _ in 0..<1000 { value = value &* 6_364_136_223_846_793_005 &+ 1_442_695_040_888_963_407 }
        }
        spun = value
    }

    /// The memory iOS holds against the app's limit.
    private static func footprint() -> UInt64 {
        var info = task_vm_info_data_t()
        var count = mach_msg_type_number_t(MemoryLayout<task_vm_info_data_t>.size / MemoryLayout<integer_t>.size)
        let result = withUnsafeMutablePointer(to: &info) {
            $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) {
                task_info(mach_task_self_, task_flavor_t(TASK_VM_INFO), $0, &count)
            }
        }
        return result == KERN_SUCCESS ? UInt64(info.phys_footprint) : 0
    }

    /// The bytes of every malloc zone's blocks in use.
    private static func mallocInUse() -> UInt64 {
        var statistics = malloc_statistics_t()
        malloc_zone_statistics(nil, &statistics)
        return UInt64(statistics.size_in_use)
    }
}
