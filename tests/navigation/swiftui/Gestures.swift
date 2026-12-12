import XCTest

@MainActor
final class Gestures: XCTestCase {
    func testNavigation() {
        let app = XCUIApplication()
        app.launch()

        func action(_ label: String) {
            app.buttons[label].tap()
        }

        func inspect(_ name: String) {
            let status = app.staticTexts["status"].label
            let visible = app.staticTexts.allElementsBoundByIndex.filter {
                $0.identifier.hasPrefix("mounted-")
            }.map(\.label)
            print("\(name): \(status) visible=\(visible)")
            let shot = XCTAttachment(screenshot: app.screenshot())
            shot.name = name
            shot.lifetime = .keepAlways
            add(shot)
        }

        func drag(to end: CGFloat, hold: TimeInterval = 0.3) {
            let from = app.coordinate(withNormalizedOffset: CGVector(dx: 0.005, dy: 0.45))
            let to = app.coordinate(withNormalizedOffset: CGVector(dx: end, dy: 0.45))
            from.press(forDuration: 0.1, thenDragTo: to, withVelocity: .slow, thenHoldForDuration: hold)
        }

        XCTAssertTrue(app.staticTexts["mounted-a"].waitForExistence(timeout: 5))
        action("ABC")
        inspect("push")
        XCTAssertTrue(app.staticTexts["mounted-c"].exists)
        action("AXY")
        inspect("replace")
        action("Remount")
        inspect("remount")
        XCTAssertEqual(app.staticTexts["mounted-y"].label, "y6")
        action("Pop")
        inspect("programmatic pop")
        XCTAssertEqual(app.staticTexts["status"].label, "r5 ax pops0")
        action("Rebuild")
        inspect("rebuild")
        XCTAssertEqual(app.staticTexts["mounted-x"].label, "x8")
        action("ABC")
        drag(to: 0.18)
        inspect("short drag")
        XCTAssertEqual(app.staticTexts["status"].label, "r7 abc pops0")
        drag(to: 0.85)
        inspect("long drag")
        XCTAssertEqual(app.staticTexts["status"].label, "r8 ab pops1")
        action("ABC")
        let back = app.navigationBars.buttons.firstMatch
        let center = back.coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.5))
        // Releasing over the original button would choose b on both devices.
        // Drag to the second row while the system Back menu is still open.
        center.press(forDuration: 1.2, thenDragTo: center.withOffset(CGVector(dx: 8, dy: 44)),
                     withVelocity: .slow, thenHoldForDuration: 0.3)
        inspect("menu")
        XCTAssertEqual(app.staticTexts["status"].label, "r10 a pops2")
        XCTAssertTrue(app.staticTexts["mounted-a"].exists)
        action("ABC")
        action("Reassert")
        app.navigationBars.buttons.firstMatch.tap()
        inspect("reassert")
        // Sample again after the transition. A status change alone proves no adoption.
        Thread.sleep(forTimeInterval: 1.0)
        inspect("reassert-final")
        action("ABC")
        action("Race")
        drag(to: 0.8, hold: 2)
        inspect("race")
        action("ABC")
        action("Detach")
        drag(to: 0.8, hold: 2)
        inspect("race-detach")
    }
}
