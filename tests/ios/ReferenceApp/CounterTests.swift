import XCTest

final class CounterTests: XCTestCase {
    @MainActor
    func testCounterRoundTrip() {
        continueAfterFailure = false
        let app = XCUIApplication(bundleIdentifier: "com.adamessenmacher.oahu.referenceapp")
        app.launch()
        defer { app.terminate() }
        let count = app.staticTexts["counter.value"]
        XCTAssertTrue(count.waitForExistence(timeout: 15))
        XCTAssertEqual(count.label, "41")
        app.buttons["Increment"].tap()
        XCTAssertTrue(count.wait(for: \.label, toEqual: "42", timeout: 5))
        app.buttons["Reset"].tap()
        XCTAssertTrue(count.wait(for: \.label, toEqual: "41", timeout: 5))
    }
}
