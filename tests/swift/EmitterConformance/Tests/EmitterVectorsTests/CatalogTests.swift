// The catalog is generated inside #if DEBUG, as an app's is, so its tests are too: a release build has neither.
#if DEBUG
@testable import EmitterVectors
import Foundation
import OahuRuntime
import Testing

// The preview catalog of the Catalog contract, generated from two previews whose replays C#'s own writer encoded, as
// CatalogConformance.cs in the build tool's tests says: each case's model reads what C# wrote.
@Swift.MainActor
struct CatalogTests {
    // The cases are the previews, in order of their IDs, with their IDs and titles; a title keeps every character the
    // literal escapes.
    @Test func theCasesAreThePreviewsWithTheirIDsAndTitles() {
        #expect(CatalogPreviews.allCases == [.empty, .filled])
        #expect(CatalogPreviews.allCases.map(\.id) == ["catalog-empty", "catalog-filled"])
        #expect(CatalogPreviews(rawValue: "catalog-filled") == .filled)
        #expect(CatalogPreviews.empty.title == "Empty")
        #expect(CatalogPreviews.filled.title == "Every kind: \"quoted\" \\ $dollar \\(paren) \u{E9}\u{4E2D}\u{1F600}\t")
    }

    // Every value kind reads as C# wrote it.
    @Test func theFilledPreviewReadsEveryValueAsCSharpWroteIt() {
        let model = CatalogPreviews.filled.model()

        #expect(model.flag == true)
        #expect(model.count == -42)
        #expect(model.total == 9_000_000_000_123)
        #expect(model.ratio == 2.5)
        #expect(model.name == "Grüße")
        #expect((model.at.timeIntervalSince1970 * 1_000).rounded() == 1_714_979_289_123)
        #expect(model.took == .seconds(5_400) + .nanoseconds(100))
        #expect(model.tint == OahuColor(red: 10, green: 20, blue: 30, alpha: 40))
        #expect(model.shape == .square(side: 7))
        #expect(model.size == .large)
        #expect(model.spot == CatalogSpot(x: 3, y: nil))
        #expect(model.note == "present")
        #expect(model.lists == [[1, 2], nil, []])
        #expect(model.title == "Draft")
        #expect(Swift.Array(model.rows) == [CatalogRow(key: "a", label: "Alpha"), CatalogRow(key: "b", label: "Beta")])
        #expect(model.due == OahuDay(year: 2024, month: 2, day: 29)!)
        #expect(model.alarm == OahuTime(ticksSinceMidnight: 863_999_999_999)!)
        #expect(model.picture == Foundation.Data((0..<49_152).map { UInt8(truncatingIfNeeded: $0) }))
        model._close()
    }

    @Test func theEmptyPreviewReadsTheLeastValues() {
        let model = CatalogPreviews.empty.model()

        #expect(model.flag == false)
        #expect(model.count == 0)
        #expect(model.ratio == 0)
        #expect(model.name == "")
        #expect(model.at == Date(timeIntervalSince1970: 0))
        #expect(model.took == .zero)
        #expect(model.tint == OahuColor(red: 0, green: 0, blue: 0))
        #expect(model.shape == .circle(radius: 1.5))
        #expect(model.size == .small)
        #expect(model.spot == CatalogSpot(x: 0, y: 5))
        #expect(model.note == nil)
        #expect(model.lists == [])
        #expect(model.rows.isEmpty)
        #expect(model.due == OahuDay(year: 1, month: 1, day: 1)!)
        #expect(model.alarm == OahuTime(hour: 0, minute: 0)!)
        #expect(model.picture.isEmpty)
        model._close()
    }

    // An edit is accepted as proposed, as `preview(…)` accepts it.
    @Test func anEditIsAcceptedAsProposed() {
        let model = CatalogPreviews.filled.model()
        model.title = "Renamed"

        #expect(model.title == "Renamed")
        model._close()
    }

    // The closure runs after the captured values, so what it sets or answers is what the model has.
    @Test func theClosureConfiguresTheHandleAfterTheValues() {
        let model = CatalogPreviews.filled.model { preview in
            preview.setTitle("Configured")
            preview.onTitle { _, _ in }
        }
        #expect(model.title == "Configured")

        model.title = "Refused"
        #expect(model.title == "Configured")
        model._close()
    }
}
#endif
