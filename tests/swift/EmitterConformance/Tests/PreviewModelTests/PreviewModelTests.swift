import Foundation
import OahuSwiftUI
@testable import PreviewModel
import Testing

// A model named Preview holds a handle named Preview, so inside it the model names itself through its alias. Here,
// outside it, Preview is the model and Preview.Preview its handle.
@Swift.MainActor
struct PreviewModelTests {
    @Test func aModelNamedPreviewPlaysOnItsHandle() {
        var renamed: [Swift.String] = []
        let model: Preview = Preview.preview(title: "t") { (handle: Preview.Preview) in
            handle.onRename { handle, title in
                renamed.append(title)
                handle.setTitle(title)
            }
        }
        #expect(model.title == "t")

        model.title = "u"
        #expect(model.title == "u")

        model.rename("v")
        #expect(model.title == "v")
        #expect(renamed == ["v"])
    }

    // The provider of a model named Preview is found by the Objective-C name the host looks up.
    @Test func theHostFindsTheProviderOfAModelNamedPreview() throws {
        let found: AnyClass = try #require(NSClassFromString("OAHUPreviewScreenProvider"))
        #expect(class_conformsToProtocol(found, objc_getProtocol("OAHUScreenProvider")))
    }
}
