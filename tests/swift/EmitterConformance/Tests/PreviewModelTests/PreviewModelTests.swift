import Foundation
import Observation
import OahuSwiftUI
@testable import PreviewModel
import Testing

// A model named Preview holds a handle named Preview, so inside it the model names itself through its alias. Here,
// outside it, Preview is the model and Preview.Preview its handle.
@Swift.MainActor
struct PreviewModelTests {
    @Swift.MainActor
    private final class Change {
        var reported = false
    }

    @Test func refusedEditsNotifyForEveryDistinctSpellingIncludingAnOptionalValue() {
        for (first, second) in [("\u{E9}", "e\u{301}"), ("e\u{301}", "\u{E9}")] {
            var proposals: [String?] = []
            let model = Preview.preview(title: first, subtitle: first) { handle in
                handle.onTitle { _, value in proposals.append(value) }
                handle.onSubtitle { _, value in proposals.append(value) }
            }
            let title = Change(), subtitle = Change()
            withObservationTracking({ _ = model.title }) { MainActor.assumeIsolated { title.reported = true } }
            withObservationTracking({ _ = model.subtitle }) { MainActor.assumeIsolated { subtitle.reported = true } }
            model.title = first
            model.subtitle = first
            #expect(!title.reported)
            #expect(!subtitle.reported)

            model.title = second
            model.subtitle = second
            #expect(title.reported)
            #expect(subtitle.reported)
            #expect(model.title.utf8.elementsEqual(first.utf8))
            #expect(model.subtitle?.utf8.elementsEqual(first.utf8) == true)
            #expect(proposals.compactMap { $0.map { Array($0.utf8) } } == [first, first, second, second].map { Array($0.utf8) })

            let cleared = Change()
            withObservationTracking({ _ = model.subtitle }) { MainActor.assumeIsolated { cleared.reported = true } }
            model.subtitle = nil
            #expect(cleared.reported)
            model._close()
        }
    }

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
