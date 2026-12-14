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

    @MainActor
    func testTitleSettlementAndSave() {
        continueAfterFailure = false
        let app = XCUIApplication(bundleIdentifier: "com.adamessenmacher.oahu.referenceapp")
        app.launch()
        defer { app.terminate() }
        app.buttons["Text editing"].tap()
        app.buttons["Uppercase"].tap()
        let title = app.textFields["Title"]
        title.tap()
        title.typeText("abc")
        app.buttons["Save"].tap()
        XCTAssertTrue(app.staticTexts["editing.saved"].wait(for: \.label, toEqual: "Saved: ABC", timeout: 5))
        XCTAssertEqual(title.value as? String, "ABC")

        app.buttons["Refuse"].tap()
        title.tap()
        for _ in 0..<2 {
            title.typeText("d")
            XCTAssertEqual(title.value as? String, "ABC")
        }
        app.buttons["Replace from C#"].tap()
        XCTAssertEqual(title.value as? String, "From C#")
        XCTAssertEqual(app.staticTexts["editing.saved"].label, "Saved: ABC")
    }

    @MainActor
    func testUppercaseSearch() {
        continueAfterFailure = false
        let app = XCUIApplication(bundleIdentifier: "com.adamessenmacher.oahu.referenceapp")
        app.launch()
        defer { app.terminate() }
        app.buttons["Text editing"].tap()
        app.buttons["Uppercase"].tap()
        app.buttons["Search"].tap()
        let search = app.searchFields.firstMatch
        search.tap()
        search.typeText("map")
        XCTAssertTrue(app.staticTexts["editing.query"].wait(for: \.label, toEqual: "Query: MAP", timeout: 5))
        XCTAssertEqual(search.value as? String, "MAP")
        XCTAssertTrue(app.staticTexts["Pocket map"].exists)
        XCTAssertFalse(app.staticTexts["Atlas"].exists)
    }

    @MainActor
    func testPasswordConfirmation() {
        continueAfterFailure = false
        let app = XCUIApplication(bundleIdentifier: "com.adamessenmacher.oahu.referenceapp")
        app.launch()
        defer { app.terminate() }
        app.buttons["Password form"].tap()
        let submit = app.buttons["Submit"]
        let reset = app.buttons["Reset"]
        XCTAssertTrue(submit.waitForExistence(timeout: 5))
        XCTAssertFalse(submit.isEnabled)
        let first = app.secureTextFields["Password"]
        let second = app.secureTextFields["Confirm password"]
        first.tap()
        first.typeText("abc\n")
        second.typeText("ab")
        XCTAssertFalse(submit.isEnabled)
        second.typeText("c")
        XCTAssertTrue(submit.wait(for: \.isEnabled, toEqual: true, timeout: 5))
        app.buttons["Show password"].tap()
        XCTAssertTrue(app.textFields["Password"].exists)
        app.buttons["Hide password"].tap()
        XCTAssertTrue(first.exists)
        XCTAssertTrue(submit.isEnabled)
        submit.tap()
        XCTAssertFalse(reset.isEnabled)
        XCTAssertFalse(submit.isEnabled)
        first.tap()
        first.typeText("a")
        XCTAssertTrue(reset.isEnabled)
        reset.tap()
        XCTAssertFalse(reset.isEnabled)
    }
}
