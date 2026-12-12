import OahuSwiftUI
import SwiftUI
import Testing

@MainActor
struct MountLookupTests {
    @Test func aDeferredPlacementCanCheckRegistrationAgain() {
        let first = OahuScreen(onClose: {}) { EmptyView() }
        let second = OahuScreen(onClose: {}) { EmptyView() }
        let a = OahuMounts.register(first)
        let b = OahuMounts.register(second)
        defer {
            first.close()
            second.close()
        }

        #expect(!OahuMounts.isRegistered(0))
        #expect([a, b].allSatisfy { OahuMounts.isRegistered($0) })
        OahuMounts.unregister(b)
        #expect(![a, b].allSatisfy { OahuMounts.isRegistered($0) })
        #expect(OahuMounts.isRegistered(a))
        first.close()
        #expect(!OahuMounts.isRegistered(a))
    }
}
