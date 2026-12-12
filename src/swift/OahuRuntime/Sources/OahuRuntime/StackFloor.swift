import Darwin

/// The stack a thread must have left when a codec starts a record or union value. The widest level measured, of a
/// record holding itself through eight nullable lists in an unoptimized build of a codec that passes a closure for each
/// list and nullable value, takes about 8 KiB from one check to the next, so the reserve holds eight such levels for the
/// reads and writes below the last record. A codec that writes its lists' loops and presence bytes out, as generated
/// codecs do, takes about 4 KiB a level of that record unoptimized, and 64 levels of it still have room on a 512 KiB
/// thread in every build.
let stackReserve = 64 << 10

/// Where a thread's stack would leave less than `stackReserve`. Frozen, so that a reader or writer has a fixed size
/// in a codec's module; only the runtime's own code reads it.
@usableFromInline @frozen
struct StackFloor {
    // The thread the outermost value was entered on, and its stack's top and bottom. That value's own frame stays on
    // the thread until the value ends, so the thread cannot end, and its identity cannot pass to a new thread, before
    // then. A reader or writer moved out of a value outlives that frame, and a new thread can have the ended
    // thread's identity, with its stack elsewhere: for it, the kept bounds are used only when they hold the position.
    // The thread is kept as its address, since `pthread_t` names a module of the SDK that a frozen type's interface
    // cannot show.
    private var outerThread: UInt = 0
    private var outerTop: UInt = 0
    private var outerBottom: UInt = 0

    @usableFromInline
    init() {}

    /// A floor kept as if the outermost value had been entered on `thread` with its stack from `bottom` up to `top`.
    init(keeping thread: pthread_t, top: UInt, bottom: UInt) {
        (outerThread, outerTop, outerBottom) = (UInt(bitPattern: thread), top, bottom)
    }

    /// Whether the current thread has more than `stackReserve` left. `outermost` means that no value of the reader
    /// or writer is entered, so the stack is found for the current thread and kept for the value. Inside the value,
    /// the stack kept is used on that same thread while it holds the position, and otherwise the stack is found
    /// again and not kept.
    @inline(__always)
    mutating func hasRoom(outermost: Bool) -> Bool {
        var marker: UInt8 = 0
        let position = withUnsafeMutablePointer(to: &marker) { UInt(bitPattern: $0) }
        let current = pthread_self()
        if outermost {
            (outerTop, outerBottom) = Self.bounds(of: current)
            outerThread = UInt(bitPattern: current)
        } else if UInt(bitPattern: current) != outerThread || position >= outerTop || position < outerBottom {
            return position > Self.bounds(of: current).bottom &+ UInt(stackReserve)
        }
        // A stack no larger than the reserve has no room at all, since the position is below its top.
        return position > outerBottom &+ UInt(stackReserve)
    }

    private static func bounds(of thread: pthread_t) -> (top: UInt, bottom: UInt) {
        let top = UInt(bitPattern: pthread_get_stackaddr_np(thread))
        return (top, top - UInt(pthread_get_stacksize_np(thread)))
    }
}
