import os

/// Issues the marks that tie a list cursor to the reader or writer that made it.
enum ListOwner {
    private static let last = OSAllocatedUnfairLock(initialState: UInt32(0))

    /// A mark other than zero. After 4,294,967,295 marks they start again from one.
    static func next() -> UInt32 {
        last.withLock { last in
            last = last == .max ? 1 : last + 1
            return last
        }
    }
}
