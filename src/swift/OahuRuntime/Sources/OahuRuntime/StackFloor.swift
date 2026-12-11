import Darwin

/// The stack a thread must have left when a codec starts a record or union value. One level of the deepest contract
/// value, a record holding itself through eight lists, takes at most about 5.5 KiB from one check to the next, in an
/// unoptimized build of a codec that passes a closure for each list. The reserve holds more than ten such levels, for
/// the reads and writes below the last record and for wider records, and still leaves that deepest value, 64 records
/// deep, room on a 512 KiB thread in every build.
let stackReserve = 64 << 10

/// Where the current thread's stack would leave less than `stackReserve`, kept for the thread it was found on.
struct StackFloor {
    private var thread: pthread_t?
    private var floor: UInt = 0

    /// Whether the current thread has more than `stackReserve` left. `outermost` means that no value of the reader
    /// or writer is entered, so the thread that found the floor may have ended and another may reuse its identity:
    /// the floor is found again. Inside a value, its thread is still running, so an equal `pthread_self()` is the
    /// same thread, and an unequal one, from a codec that ran part of the value on another thread, finds it again.
    @inline(__always)
    mutating func hasRoom(outermost: Bool) -> Bool {
        let current = pthread_self()
        if outermost || thread != current {
            let top = UInt(bitPattern: pthread_get_stackaddr_np(current))
            let size = UInt(pthread_get_stacksize_np(current))
            // A stack smaller than the reserve has no room at all.
            floor = size > UInt(stackReserve) ? top - size + UInt(stackReserve) : top
            thread = current
        }
        var marker: UInt8 = 0
        return withUnsafeMutablePointer(to: &marker) { UInt(bitPattern: $0) } > floor
    }
}
