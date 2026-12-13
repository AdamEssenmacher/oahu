import Foundation
import OahuSwiftUI
import Testing

// Each contract's generated screen provider is found by the Objective-C name the iOS host looks up, OAHU<N>ScreenProvider,
// and is a screen provider to Objective-C, though the class is internal to its module.
struct ScreenProviderLookupTests {
    @Test(arguments: ["Hostile", "Names", "WireValues"])
    func theHostFindsEachProviderByItsObjectiveCName(_ contract: Swift.String) throws {
        let found: AnyClass = try #require(NSClassFromString("OAHU\(contract)ScreenProvider"))
        #expect(class_conformsToProtocol(found, objc_getProtocol("OAHUScreenProvider")))
        #expect(found is (NSObject & OahuScreenProvider).Type)
    }
}
