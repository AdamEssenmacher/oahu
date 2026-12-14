import XCTest

final class ReferenceAppTests: XCTestCase {
    @MainActor
    func testCounterRoundTrip() {
        continueAfterFailure = false
        let app = XCUIApplication(bundleIdentifier: "com.adamessenmacher.oahu.referenceapp")
        app.launch()
        defer { app.terminate() }
        app.buttons["Counter"].tap()
        let count = app.staticTexts["counter.value"]
        XCTAssertTrue(count.waitForExistence(timeout: 15))
        XCTAssertEqual(count.label, "41")
        app.buttons["Increment"].tap()
        XCTAssertTrue(count.wait(for: \.label, toEqual: "42", timeout: 5))
        app.buttons["Reset"].tap()
        XCTAssertTrue(count.wait(for: \.label, toEqual: "41", timeout: 5))
    }

    @MainActor
    func testTwoVisitsShareAFavoriteButKeepTheirOwnHistory() {
        continueAfterFailure = false
        let app = XCUIApplication(bundleIdentifier: "com.adamessenmacher.oahu.referenceapp")
        app.launch()
        defer { app.terminate() }

        let tabs = app.tabBars.buttons
        tabs["Projects"].tap()
        app.buttons["Field guide"].tap()
        app.buttons["Check the proof"].tap()
        app.buttons["Add to Favorites"].tap()
        XCTAssertTrue(app.buttons["Remove from Favorites"].waitForExistence(timeout: 5))

        tabs["Favorites"].tap()
        app.buttons["Check the proof"].tap()
        app.navigationBars["Task"].buttons.firstMatch.tap()
        XCTAssertTrue(app.buttons["Check the proof"].waitForExistence(timeout: 5))
        app.buttons["Check the proof"].tap()
        app.buttons["Remove from Favorites"].tap()
        tabs["Projects"].tap()
        XCTAssertTrue(app.buttons["Add to Favorites"].waitForExistence(timeout: 5))
        app.navigationBars["Task"].buttons.firstMatch.tap()
        XCTAssertTrue(app.navigationBars["Field guide"].waitForExistence(timeout: 5))
    }
}
