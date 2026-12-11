import Darwin

/// The stack a thread must have left when a codec starts a record or union value. The widest level measured, of a
/// record holding itself through eight nullable lists in an unoptimized build of a codec that passes a closure for each
/// list and nullable value, takes about 8 KiB from one check to the next, so the reserve holds eight such levels for the
/// reads and writes below the last record. A codec that writes its lists' loops and presence bytes out, as generated
/// codecs do, takes about 4 KiB a level of that record unoptimized, and 64 levels of it still have room on a 512 KiB
/// thread in every build.
let stackReserve = 64 << 10

/// Where a thread's stack would leave less than `stackReserve`.
struct StackFloor {
    // The thread the outermost value was entered on, and its stack's top and floor. That value's own frame stays on
    // the thread until the value ends, so the thread cannot end, and its identity cannot pass to a new thread, before
    // then. A reader or writer copied out of a value outlives that frame; for it, the top is compared too.
    private var outerThread: pthread_t?
    private var outerTop: UInt = 0
    private var outerFloor: UInt = 0

    /// Whether the current thread has more than `stackReserve` left. `outermost` means that no value of the reader
    /// or writer is entered, so the floor is found for the current thread and kept for the value. Inside the value,
    /// the floor kept is used on that same thread, and on any other the floor is found again and not kept.
    @inline(__always)
    mutating func hasRoom(outermost: Bool) -> Bool {
        var marker: UInt8 = 0
        let position = withUnsafeMutablePointer(to: &marker) { UInt(bitPattern: $0) }
        let current = pthread_self()
        if outermost {
            (outerTop, outerFloor) = Self.bounds(of: current)
            outerThread = current
        } else if current != outerThread || position >= outerTop {
            return position > Self.bounds(of: current).floor
        }
        return position > outerFloor
    }

    private static func bounds(of thread: pthread_t) -> (top: UInt, floor: UInt) {
        let top = UInt(bitPattern: pthread_get_stackaddr_np(thread))
        let size = UInt(pthread_get_stacksize_np(thread))
        // A stack smaller than the reserve has no room at all.
        return (top, size > UInt(stackReserve) ? top - size + UInt(stackReserve) : top)
    }
}
