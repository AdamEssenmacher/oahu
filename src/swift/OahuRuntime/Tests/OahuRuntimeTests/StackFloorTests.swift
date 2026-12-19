import Darwin
@testable import OahuRuntime
import Testing

// A thread's identity can pass to a new thread once it has ended, and the new thread's stack can lie elsewhere. These
// tests keep bounds for the current thread that do not hold its stack, as such a thread would find them.
struct StackFloorTests {
    private static func currentStack() -> (top: UInt, bottom: UInt) {
        let top = UInt(bitPattern: pthread_get_stackaddr_np(pthread_self()))
        return (top, top - UInt(pthread_get_stacksize_np(pthread_self())))
    }

    @Test func keptBoundsBelowThePositionAreFoundAgain() {
        // A stack smaller than the reserve just below the position, so that the position is above its top and the kept
        // bounds alone would refuse it. This needs `hasRoom`'s own position to lie less than 4 KiB below this one.
        var marker: UInt8 = 0
        let position = withUnsafeMutablePointer(to: &marker) { UInt(bitPattern: $0) }
        var floor = StackFloor(keeping: pthread_self(), top: position - 4096, bottom: position - 8192)
        let room = floor.hasRoom(outermost: false)
        #expect(room)
    }

    @Test func keptBoundsAboveThePositionAreFoundAgain() {
        // A large stack whose top is above this one's and whose floor is above the position.
        let (top, _) = Self.currentStack()
        var floor = StackFloor(keeping: pthread_self(), top: top + (64 << 20), bottom: top + (1 << 20))
        let room = floor.hasRoom(outermost: false)
        #expect(room)
    }

    @Test func keptBoundsThatHoldThePositionAreUsed() {
        // The current stack with its floor set just above the position, so that the kept bounds alone refuse it.
        let (top, _) = Self.currentStack()
        var marker: UInt8 = 0
        let position = withUnsafeMutablePointer(to: &marker) { UInt(bitPattern: $0) }
        var floor = StackFloor(keeping: pthread_self(), top: top, bottom: position - UInt(stackReserve) + 4096)
        let room = floor.hasRoom(outermost: false)
        #expect(!room)
    }
}
