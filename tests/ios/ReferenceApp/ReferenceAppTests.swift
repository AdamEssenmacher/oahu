import XCTest

final class ReferenceAppTests: XCTestCase {
    // A failed assertion with continueAfterFailure disabled can bypass the rotation test's
    // defer. Start each case in portrait even if the previous case stopped in landscape.
    @MainActor
    override func setUp() async throws {
        try await super.setUp()
        if XCUIDevice.shared.orientation != .portrait {
            XCUIDevice.shared.orientation = .portrait
        }
    }

    @MainActor
    private func background(_ app: XCUIApplication, file: StaticString = #filePath, line: UInt = #line) {
        XCUIDevice.shared.press(.home)
        // The simulator can suspend the app between polls. Accept either background
        // state throughout the wait, but never a terminated app.
        let deadline = ContinuousClock.now + .seconds(10)
        repeat {
            if app.wait(for: .runningBackground, timeout: 0.5) || app.state == .runningBackgroundSuspended {
                return
            }
        } while ContinuousClock.now < deadline
        XCTFail("Expected the app to enter the background, got \(app.state)", file: file, line: line)
    }

    @MainActor
    private func sampleApp(persistent: Bool = false) -> XCUIApplication {
        let app = XCUIApplication(bundleIdentifier: "com.adamessenmacher.oahu.referenceapp")
        app.launchEnvironment["OAHU_PLANNER"] = persistent
            ? UUID().uuidString.replacingOccurrences(of: "-", with: "") : "memory"
        return app
    }

    @MainActor
    func testPlannerRecovery() {
        continueAfterFailure = false
        let app = sampleApp()
        app.launchEnvironment["OAHU_PLANNER"] = "invalid-" + UUID().uuidString.replacingOccurrences(of: "-", with: "")
        defer { app.terminate() }
        app.launch()
        let recovery = app.buttons["Use example tasks"]
        XCTAssertTrue(recovery.waitForExistence(timeout: 5))
        recovery.tap()
        app.alerts.buttons["Cancel"].tap()
        app.buttons["Try again"].tap()
        XCTAssertTrue(recovery.waitForExistence(timeout: 5))
        app.terminate()

        app.launch()
        XCTAssertTrue(recovery.waitForExistence(timeout: 5))
        recovery.tap()
        app.alerts.buttons["Start over"].tap()
        func openAgenda() {
            let projects = app.buttons["Projects"].firstMatch
            XCTAssertTrue(projects.waitForExistence(timeout: 5))
            projects.tap()
            app.buttons["Agenda"].tap()
        }
        openAgenda()
        XCTAssertTrue(app.staticTexts["180 min remaining"].waitForExistence(timeout: 5))
        app.buttons["Complete Check the proof"].tap()
        XCTAssertTrue(app.staticTexts["Changes saved"].waitForExistence(timeout: 5))
        app.terminate()
        app.launch()
        openAgenda()
        XCTAssertTrue(app.staticTexts["120 min remaining"].waitForExistence(timeout: 5))
        XCTAssertTrue(app.buttons["Reopen Check the proof"].exists)
    }

    @MainActor
    func testAgendaAcrossLaunches() {
        continueAfterFailure = false
        let app = sampleApp(persistent: true)
        defer { app.terminate() }
        func openAgenda() {
            app.launch()
            app.buttons["Projects"].firstMatch.tap()
            app.buttons["Agenda"].tap()
        }
        openAgenda()
        XCTAssertTrue(app.staticTexts["180 min remaining"].waitForExistence(timeout: 5))
        app.buttons["Complete Check the proof"].tap()
        XCTAssertTrue(app.staticTexts["120 min remaining"].waitForExistence(timeout: 5))
        XCTAssertTrue(app.staticTexts["Changes saved"].waitForExistence(timeout: 5))
        app.terminate()
        openAgenda()
        XCTAssertTrue(app.staticTexts["120 min remaining"].waitForExistence(timeout: 5))
        XCTAssertTrue(app.buttons["Reopen Check the proof"].exists)
        app.buttons["agenda.studio-proof"].tap()
        app.buttons["Reopen task"].tap()
        app.navigationBars["Task"].buttons.firstMatch.tap()
        XCTAssertTrue(app.staticTexts["180 min remaining"].waitForExistence(timeout: 5))
    }

    @MainActor
    private func largeTextApp() -> XCUIApplication {
        let app = sampleApp()
        app.launchArguments = ["-UIPreferredContentSizeCategoryName", "UICTContentSizeCategoryAccessibilityXXXL"]
        app.launch()
        return app
    }

    @MainActor
    private func audit(_ app: XCUIApplication, after tapped: XCUIElement? = nil) throws {
        // A tap can return while the next screen is still sliding in. The tree then also holds the screen that is
        // leaving, and the Back button is a little under its full size, so an audit could report either. The button
        // tapped goes with its screen, and two trees in a row that match show that nothing is moving.
        if let tapped { XCTAssertTrue(tapped.waitForNonExistence(timeout: 10), "The earlier screen did not leave") }
        let deadline = ContinuousClock.now + .seconds(10)
        var previous = try app.snapshot().dictionaryRepresentation as NSDictionary
        while true {
            let current = try app.snapshot().dictionaryRepresentation as NSDictionary
            if current == previous { break }
            guard ContinuousClock.now < deadline else { return XCTFail("The screen did not stop changing") }
            previous = current
        }
        try app.performAccessibilityAudit(for: [.textClipped, .sufficientElementDescription, .hitRegion, .trait]) { issue in
            print("AX issue", issue.compactDescription, issue.element?.debugDescription ?? "")
            return false
        }
    }

    @MainActor
    func testLargeTextPassword() throws {
        continueAfterFailure = false
        let app = largeTextApp()
        defer { app.terminate() }
        if !app.buttons["Password form"].exists { app.swipeUp() }
        let form = app.buttons["Password form"]
        form.tap()
        XCTAssertTrue(app.secureTextFields["Password"].exists)
        XCTAssertTrue(app.secureTextFields["Confirm password"].exists)
        try audit(app, after: form)
        app.buttons["Show password"].tap()
        XCTAssertTrue(app.textFields["Password"].exists)
        XCTAssertTrue(app.secureTextFields["Confirm password"].exists)
        app.buttons["Hide password"].tap()
        app.swipeUp()
        XCTAssertFalse(app.buttons["Submit"].isEnabled)
    }

    @MainActor
    func testLargeTextCounter() throws {
        continueAfterFailure = false
        let app = largeTextApp()
        defer { app.terminate() }
        try audit(app)
        let counter = app.buttons["Counter"]
        counter.tap()
        try audit(app, after: counter)
        let count = app.descendants(matching: .any)["counter.value"]
        XCTAssertEqual(count.label, "Count")
        XCTAssertEqual(count.value as? String, "41")
        app.buttons["Increment"].tap()
        XCTAssertEqual(count.value as? String, "42")
        app.buttons["Reset"].tap()
        XCTAssertEqual(count.value as? String, "41")
    }

    @MainActor
    func testLargeTextEditing() throws {
        continueAfterFailure = false
        let app = largeTextApp()
        defer { app.terminate() }
        let editing = app.buttons["Text editing"]
        editing.tap()
        let policy = app.buttons["Policy, Accept"]
        XCTAssertGreaterThanOrEqual(policy.frame.height, 44)
        try audit(app, after: editing)
        policy.tap()
        try audit(app)
        app.buttons["Uppercase"].tap()
        XCTAssertTrue(app.buttons["Policy, Uppercase"].waitForExistence(timeout: 5))
        let title = app.textFields["Title"]
        title.tap()
        title.typeText("abc\n")
        if !app.buttons["Save"].exists { app.swipeUp(velocity: .slow) }
        app.buttons["Save"].tap()
        XCTAssertEqual(app.staticTexts["editing.saved"].label, "Saved: ABC")
        app.buttons["Replace from C#"].tap()
        // Return to the field to compare the settled value with both snapshots.
        app.swipeDown()
        XCTAssertEqual(title.value as? String, "From C#")
        XCTAssertEqual(app.staticTexts["editing.managed"].label, "Managed: From C#")
        XCTAssertEqual(app.staticTexts["editing.saved"].label, "Saved: ABC")
        try audit(app)
    }

    @MainActor
    func testFilteredDeletionAcrossTabs() {
        continueAfterFailure = false
        let app = sampleApp()
        app.launch()
        defer { app.terminate() }
        app.buttons["Projects"].firstMatch.tap()
        app.buttons["Field guide"].tap()
        let proof = app.buttons["Check the proof"]
        let review = app.buttons["Review illustrations"]
        for row in [proof, review] {
            row.tap()
            app.buttons["Add to Favorites"].tap()
            app.navigationBars["Task"].buttons.firstMatch.tap()
        }
        app.buttons["Filters"].tap()
        app.switches["Favorites only"].switches.firstMatch.tap()
        app.buttons["Done"].tap()
        app.buttons["Edit"].tap()
        for row in [proof, review] {
            row.coordinate(withNormalizedOffset: CGVector(dx: 0.06, dy: 0.5)).tap()
        }
        app.buttons["Favorites"].firstMatch.tap()
        proof.tap()
        app.buttons["Remove from Favorites"].tap()
        app.buttons["Projects"].firstMatch.tap()
        XCTAssertFalse(proof.exists)
        let circle = review.coordinate(withNormalizedOffset: CGVector(dx: 0.06, dy: 0.5))
        circle.tap()
        XCTAssertFalse(app.buttons["Delete selected"].isEnabled)
        circle.tap()
        app.buttons["Delete selected"].tap()
        XCTAssertTrue(app.staticTexts["No matching tasks"].waitForExistence(timeout: 5))
        app.buttons["Filters"].tap()
        app.switches["Favorites only"].switches.firstMatch.tap()
        app.buttons["Done"].tap()
        XCTAssertTrue(proof.waitForExistence(timeout: 5))
        XCTAssertFalse(review.exists)
    }

    @MainActor
    func testLinksDismissListSheets() throws {
        continueAfterFailure = false
        let app = sampleApp()
        let proof = try XCTUnwrap(URL(string: "oahu-reference://task/studio-proof"))
        let garden = try XCTUnwrap(URL(string: "oahu-reference://task/home-seedlings"))
        app.launch()
        defer { app.terminate() }
        app.buttons["Projects"].firstMatch.tap()
        app.buttons["Field guide"].tap()
        for action in ["New task", "Filters"] {
            app.buttons[action].tap()
            XCTAssertTrue(app.buttons["Cancel"].waitForExistence(timeout: 5))
            app.open(proof)
            XCTAssertTrue(app.buttons["Edit task"].wait(for: \.isHittable, toEqual: true, timeout: 5))
            XCTAssertFalse(app.buttons["Cancel"].exists)
            app.navigationBars["Task"].buttons.firstMatch.tap()
        }
        let search = app.searchFields.firstMatch
        search.tap()
        search.typeText("proof")
        XCTAssertFalse(app.buttons["Review illustrations"].exists)
        app.open(garden)
        XCTAssertTrue(app.staticTexts["Choose seedlings"].waitForExistence(timeout: 5))
        app.navigationBars["Task"].buttons.firstMatch.tap()
        XCTAssertTrue(app.buttons["Choose seedlings"].waitForExistence(timeout: 5))
    }

    @MainActor
    func testRenameAcrossSizeClasses() throws {
        continueAfterFailure = false
        let device = XCUIDevice.shared
        let original = device.orientation
        let app = sampleApp()
        defer {
            app.terminate()
            device.orientation = original == .unknown ? .portrait : original
        }
        device.orientation = .portrait
        app.launch()
        app.buttons["Projects"].firstMatch.tap()
        let portrait = app.frame
        let menu = app.buttons["workspace.menu"]
        try XCTSkipUnless(menu.exists, "Use a phone that switches to a sidebar in landscape.")
        device.orientation = .landscapeLeft
        try XCTSkipUnless(menu.waitForNonExistence(timeout: 3), "Use a Max-size phone for the size-class transition.")
        app.buttons["Field guide"].tap()
        app.buttons["Check the proof"].tap()
        app.buttons["Rename in place"].tap()
        let field = app.textFields["Title"]
        field.tap()
        field.typeText(" draft\n")
        let draft = try XCTUnwrap(field.value as? String)
        XCTAssertTrue(draft.contains("draft"))
        device.orientation = .portrait
        XCTAssertTrue(app.wait(for: \.frame, toEqual: portrait, timeout: 5))
        XCTAssertTrue(field.waitForExistence(timeout: 5))
        XCTAssertEqual(field.value as? String, draft)
        app.buttons["Favorites"].firstMatch.tap()
        app.alerts.buttons["Keep editing"].tap()
        XCTAssertEqual(field.value as? String, draft)
        app.buttons["Favorites"].firstMatch.tap()
        app.alerts.buttons["Discard"].tap()
        XCTAssertTrue(app.staticTexts["No favorites"].waitForExistence(timeout: 5))
    }

    @MainActor
    func testAdaptiveEditorAndSession() throws {
        continueAfterFailure = false
        let device = XCUIDevice.shared
        let original = device.orientation
        let app = sampleApp(persistent: true)
        defer {
            app.terminate()
            device.orientation = original == .unknown ? .portrait : original
        }
        device.orientation = .portrait
        app.launch()
        let portrait = app.frame
        let landscape = CGRect(x: 0, y: 0, width: portrait.height, height: portrait.width)
        XCTAssertLessThan(portrait.width, portrait.height)
        app.buttons["Projects"].firstMatch.tap()
        let menu = app.buttons["workspace.menu"]
        if menu.exists { menu.tap() }
        app.buttons["Home"].tap()
        app.buttons["Garden"].tap()
        app.buttons["Choose seedlings"].tap()
        app.buttons["Add to Favorites"].tap()
        app.buttons["Edit task"].tap()
        app.steppers.buttons["Increment"].tap()
        let title = app.textFields["Title"]
        title.tap()
        title.typeText(" draft")
        let draft = try XCTUnwrap(title.value as? String)
        XCTAssertTrue(draft.contains("draft"))
        device.orientation = .landscapeLeft
        XCTAssertTrue(app.wait(for: \.frame, toEqual: landscape, timeout: 8))
        XCTAssertTrue(app.buttons["Save"].wait(for: \.isHittable, toEqual: true, timeout: 5))
        XCTAssertEqual(title.value as? String, draft)
        background(app)
        app.activate()
        XCTAssertTrue(app.wait(for: .runningForeground, timeout: 5))
        XCTAssertTrue(app.wait(for: \.frame, toEqual: landscape, timeout: 8))
        XCTAssertEqual(title.value as? String, draft)
        device.orientation = .portrait
        XCTAssertTrue(app.wait(for: \.frame, toEqual: portrait, timeout: 8))
        app.buttons["Cancel"].tap()
        app.alerts.buttons["Keep editing"].tap()
        XCTAssertEqual(title.value as? String, draft)
        app.buttons["Save"].tap()
        XCTAssertTrue(app.staticTexts[draft].waitForExistence(timeout: 5))
        app.buttons["Schedule"].tap()
        XCTAssertTrue(app.staticTexts["schedule.interval"].wait(for: \.label, toEqual: "01:30 → 03:45 · 75 min", timeout: 5))
        app.navigationBars["Schedule"].buttons.firstMatch.tap()
        app.buttons["Favorites"].firstMatch.tap()
        app.buttons[draft].tap()
        device.orientation = .landscapeRight
        XCTAssertTrue(app.wait(for: \.frame, toEqual: landscape, timeout: 8))
        XCTAssertTrue(app.staticTexts[draft].exists)
        app.buttons["Projects"].firstMatch.tap()
        XCTAssertTrue(app.staticTexts[draft].exists)
        app.navigationBars["Task"].buttons.firstMatch.tap()
        XCTAssertTrue(app.navigationBars["Garden"].waitForExistence(timeout: 5))
        // On iOS 17.5, terminating during rotation can relaunch the app without
        // the test's planner identifier. Rotate while the app is stopped.
        app.terminate()
        device.orientation = .portrait
        app.launch()
        app.buttons["Projects"].firstMatch.tap()
        XCTAssertTrue(app.buttons["Field guide"].waitForExistence(timeout: 5))
        if menu.exists { menu.tap() }
        app.buttons["Home"].tap()
        app.buttons["Garden"].tap()
        app.buttons[draft].tap()
        XCTAssertTrue(app.buttons["Remove from Favorites"].exists)
    }

    @MainActor
    func testAdaptiveInbox() {
        continueAfterFailure = false
        let device = XCUIDevice.shared
        let original = device.orientation
        let app = sampleApp()
        defer {
            app.terminate()
            device.orientation = original == .unknown ? .portrait : original
        }
        device.orientation = .portrait
        app.launch()
        let portrait = app.frame
        let landscape = CGRect(x: 0, y: 0, width: portrait.height, height: portrait.width)
        XCTAssertLessThan(portrait.width, portrait.height)
        app.buttons["Projects"].firstMatch.tap()
        app.buttons["Task inbox"].tap()
        app.buttons["Refresh inbox"].tap()
        XCTAssertTrue(app.staticTexts["inbox.completions"].wait(for: \.label, toEqual: "Completed refreshes: 1", timeout: 5))
        app.buttons["Hold next reply"].tap()
        XCTAssertTrue(app.buttons["Release reply"].waitForExistence(timeout: 5))
        device.orientation = .landscapeRight
        XCTAssertTrue(app.wait(for: \.frame, toEqual: landscape, timeout: 8))
        XCTAssertTrue(app.staticTexts["Refreshing inbox"].exists)
        background(app)
        app.activate()
        XCTAssertTrue(app.wait(for: .runningForeground, timeout: 5))
        XCTAssertTrue(app.wait(for: \.frame, toEqual: landscape, timeout: 8))
        device.orientation = .portrait
        XCTAssertTrue(app.wait(for: \.frame, toEqual: portrait, timeout: 8))
        app.buttons["Release reply"].tap()
        XCTAssertTrue(app.staticTexts["Review delivery 2"].waitForExistence(timeout: 5))
        XCTAssertEqual(app.staticTexts["inbox.completions"].label, "Completed refreshes: 2")
        XCTAssertEqual(app.staticTexts["inbox.heldReturns"].label, "Held calls returned: 1")
    }

    @MainActor
    func testRemovingPreviewCancelsOnlyItsInvocation() {
        continueAfterFailure = false
        let app = sampleApp()
        app.launch()
        defer { app.terminate() }
        app.buttons["View cancellation"].tap()
        let details = app.staticTexts["loads.details"]
        let preview = app.staticTexts["loads.preview"]
        let returns = app.staticTexts["loads.returns"]
        XCTAssertTrue(details.wait(for: \.label, toEqual: "Details: Loading", timeout: 10))
        app.buttons["Show preview"].tap()
        XCTAssertTrue(preview.wait(for: \.label, toEqual: "Preview: Loading", timeout: 5))
        app.buttons["Hide preview"].tap()
        XCTAssertTrue(preview.wait(for: \.label, toEqual: "Preview: Cleaning up", timeout: 5))
        XCTAssertEqual(details.label, "Details: Loading")
        XCTAssertEqual(returns.label, "Preview calls returned: 0")

        app.buttons["Finish details"].tap()
        XCTAssertTrue(details.wait(for: \.label, toEqual: "Details: Loaded", timeout: 5))
        XCTAssertTrue(returns.wait(for: \.label, toEqual: "Preview calls returned: 1", timeout: 5))
        XCTAssertEqual(preview.label, "Preview: Cancelled")

        app.buttons["Show preview"].tap()
        app.buttons["Finish preview"].tap()
        XCTAssertTrue(returns.wait(for: \.label, toEqual: "Preview calls returned: 2", timeout: 5))
        XCTAssertEqual(preview.label, "Preview: Loaded")
    }

    @MainActor
    func testCounterRoundTrip() {
        continueAfterFailure = false
        let app = sampleApp()
        app.launch()
        defer { app.terminate() }
        // Wait for the gallery entry or the standalone guide's root counter.
        let count = app.descendants(matching: .any)["counter.value"]
        let entry = NSPredicate(format: "identifier == 'counter.value' OR (elementType == %d AND label == 'Counter')",
                                XCUIElement.ElementType.button.rawValue)
        XCTAssertTrue(app.descendants(matching: .any).matching(entry).firstMatch.waitForExistence(timeout: 15))
        if !count.exists { app.buttons["Counter"].tap() }
        XCTAssertTrue(count.waitForExistence(timeout: 15))
        XCTAssertEqual(count.label, "Count")
        XCTAssertEqual(count.value as? String, "41")
        app.buttons["Increment"].tap()
        XCTAssertEqual(count.value as? String, "42")
        app.buttons["Reset"].tap()
        XCTAssertEqual(count.value as? String, "41")
    }

    @MainActor
    func testTwoVisitsShareAFavoriteButKeepTheirOwnHistory() {
        continueAfterFailure = false
        let app = sampleApp()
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
        // An unchanged inline edit still supports the system edge swipe.
        app.buttons["Rename in place"].tap()
        XCTAssertTrue(app.textFields["Title"].waitForExistence(timeout: 5))
        app.coordinate(withNormalizedOffset: CGVector(dx: 0.001, dy: 0.5))
            .press(forDuration: 0.1, thenDragTo: app.coordinate(withNormalizedOffset: CGVector(dx: 0.9, dy: 0.5)))
        XCTAssertTrue(app.navigationBars["Field guide"].waitForExistence(timeout: 5))
    }

    @MainActor
    func testTitleSettlementAndSave() {
        continueAfterFailure = false
        let app = sampleApp()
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

        // Saving with the software keyboard visible can scroll the policy offscreen.
        if !app.buttons["Refuse"].exists { app.staticTexts["editing.saved"].swipeDown() }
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
    func testSelectiveRefusal() {
        continueAfterFailure = false
        let app = sampleApp()
        app.launch()
        defer { app.terminate() }
        app.buttons["Text editing"].tap()
        app.buttons["Letters"].tap()
        let title = app.textFields["Title"]
        title.tap()
        title.typeText("ab1c")
        app.buttons["Save"].tap()
        XCTAssertTrue(app.staticTexts["editing.saved"].wait(for: \.label, toEqual: "Saved: abc", timeout: 5))
        XCTAssertEqual(title.value as? String, "abc")
    }

    // Only matching traces and settled values identify a missing suffix.
    // A stale notification alone proves nothing.
    private enum SearchResult: Equatable {
        case complete, missing(String), settlement, inconclusive
    }

    private func classify(_ changes: String, _ field: String, _ query: String) -> SearchResult {
        if field == "MAP" && query == "Query: MAP" { return .complete }
        if field == "M" && query == "Query: M" && changes == "UIKit m / Binding m" { return .missing("ap") }
        if field == "MA" && query == "Query: MA" && changes == "UIKit m ma / Binding m ma" { return .missing("p") }
        if changes.contains(" map") || query != "Query: " + field || field != field.uppercased() {
            return .settlement
        }
        return .inconclusive
    }

    func testSearchDeliveryClassification() {
        XCTAssertEqual(classify("UIKit m / Binding m", "M", "Query: M"), .missing("ap"))
        XCTAssertEqual(classify("UIKit m ma / Binding m ma", "MA", "Query: MA"), .missing("p"))
        XCTAssertEqual(classify("UIKit m ma map / Binding m ma", "MA", "Query: MA"), .settlement)
        XCTAssertEqual(classify("UIKit m ma / Binding m ma map", "MA", "Query: MA"), .settlement)
        XCTAssertEqual(classify("UIKit m ma / Binding m ma", "MA", "Query: M"), .settlement)
        XCTAssertEqual(classify("UIKit m / Binding m", "m", "Query: m"), .settlement)
        XCTAssertEqual(classify("UIKit m m m / Binding m", "M", "Query: M"), .inconclusive)
        XCTAssertEqual(classify("", "MA", "Query: MA"), .inconclusive)
        // A later notification can report already-replaced text on newer iOS.
        XCTAssertEqual(classify("UIKit m m m / Binding m ma map", "MAP", "Query: MAP"), .complete)
    }

    @MainActor
    func testUppercaseSearch() {
        checkSearch(burst: "map")
    }

    @MainActor
    func testSearchDeliveryRecovery() {
        // Deliberately supply just the prefix to exercise the one suffix attempt.
        checkSearch(burst: "m", expectedMissingSuffix: "ap")
    }

    @MainActor
    private func checkSearch(burst: String, expectedMissingSuffix: String? = nil) {
        continueAfterFailure = false
        let app = sampleApp()
        app.launchEnvironment["OAHU_CHECK_SEARCH"] = "1"
        app.launch()
        defer { app.terminate() }
        app.buttons["Text editing"].tap()
        app.buttons["Uppercase"].tap()
        app.buttons["Search"].tap()
        let search = app.searchFields.firstMatch
        let query = app.staticTexts["editing.query"]
        search.tap()
        search.typeText(burst)
        let expected = "Query: " + burst.uppercased()
        _ = query.wait(for: \.label, toEqual: expected, timeout: 5)
        let settled = NSPredicate(format: "value == %@", burst.uppercased())
        _ = XCTWaiter.wait(for: [XCTNSPredicateExpectation(predicate: settled, object: search)], timeout: 2)
        let changes = query.value as? String ?? ""
        let field = search.value as? String ?? ""
        let label = query.label
        let evidence = "\(changes), field=\(field), \(label)"
        switch classify(changes, field, label) {
        case .complete:
            XCTAssertNil(expectedMissingSuffix, "The recovery control must exercise a missing suffix")
        case .missing(let suffix):
            guard suffix == expectedMissingSuffix else {
                XCTFail("Search input delivery failure (\(evidence)). Missing \(suffix). No retry.")
                return
            }
            XCTContext.runActivity(named: "Input delivery (\(evidence)). Type only \(suffix) once") { _ in
                search.typeText(suffix)
            }
        case .settlement:
            XCTFail("Search settlement mismatch (\(evidence))")
            return
        case .inconclusive:
            XCTFail("Inconclusive search delivery (\(evidence)). No retry.")
            return
        }
        XCTAssertTrue(query.wait(for: \.label, toEqual: "Query: MAP", timeout: 5), "Final search settlement after \(evidence)")
        XCTAssertEqual(search.value as? String, "MAP")
        XCTAssertTrue(app.staticTexts["Pocket map"].exists)
        XCTAssertFalse(app.staticTexts["Atlas"].exists)
        XCTAssertFalse(app.staticTexts["Field guide"].exists)
    }

    @MainActor
    func testPasswordConfirmation() {
        continueAfterFailure = false
        let app = sampleApp()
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

    @MainActor
    func testWorkspaceSelection() {
        continueAfterFailure = false
        let app = sampleApp()
        app.launch()
        defer { app.terminate() }
        app.buttons["Projects"].firstMatch.tap()
        let menu = app.buttons["workspace.menu"]
        let compact = menu.exists
        if compact {
            let root = app.navigationBars["Projects"]
            XCTAssertEqual(root.buttons.count, 1, "Only the workspace menu belongs on the compact root")
            menu.tap()
        } else {
            // A sidebar can replace the workspace while the old detail is still visible.
            app.buttons["Task inbox"].tap()
            app.buttons["Hold next reply"].tap()
            XCTAssertTrue(app.buttons["Release reply"].waitForExistence(timeout: 5))
        }
        app.buttons["Home"].tap()
        XCTAssertTrue(app.buttons["Garden"].waitForExistence(timeout: 5))
        if !compact {
            app.buttons["Hide Sidebar"].tap()
            XCTAssertTrue(app.buttons["Show Sidebar"].waitForExistence(timeout: 5))
            XCTAssertTrue(app.buttons["Garden"].isHittable)
            app.buttons["Show Sidebar"].tap()
            XCTAssertTrue(app.buttons["Home"].waitForExistence(timeout: 5))
            XCTAssertTrue(app.buttons["Home"].isSelected)
        }
        app.buttons["Garden"].tap()
        XCTAssertTrue(app.buttons["Choose seedlings"].waitForExistence(timeout: 5))
        app.navigationBars["Garden"].buttons.firstMatch.tap()
        if compact {
            XCTAssertTrue(menu.waitForExistence(timeout: 5))
            XCTAssertEqual(app.navigationBars["Projects"].buttons.count, 1)
            menu.tap()
        }
        app.buttons["Studio"].tap()
        XCTAssertTrue(app.buttons["Field guide"].waitForExistence(timeout: 5))
        if !compact {
            app.buttons["Task inbox"].tap()
            XCTAssertTrue(app.buttons["Hold next reply"].waitForExistence(timeout: 5))
            XCTAssertFalse(app.buttons["Release reply"].exists)
        }
    }

    @MainActor
    func testScheduleAcrossClockChange() {
        continueAfterFailure = false
        let app = sampleApp()
        app.launch()
        defer { app.terminate() }
        app.buttons["Projects"].firstMatch.tap()
        app.buttons["Field guide"].tap()
        app.buttons["Check the proof"].tap()
        app.buttons["Schedule"].tap()
        let interval = app.staticTexts["schedule.interval"]
        XCTAssertTrue(interval.wait(for: \.label, toEqual: "01:30 → 03:30 · 60 min", timeout: 5))
        // SwiftUI exposes the labeled form row and the actual switch as separate elements.
        let due = app.switches["Due date"].switches.firstMatch
        due.tap()
        let day = app.staticTexts["schedule.day"]
        XCTAssertTrue(day.waitForExistence(timeout: 5))
        let originalDay = day.label
        XCTAssertEqual(originalDay, "Day: 2026-3-8")
        app.buttons["London"].tap()
        XCTAssertTrue(interval.wait(for: \.label, toEqual: "06:30 → 07:30 · 60 min", timeout: 5))
        XCTAssertEqual(day.label, originalDay)
        app.steppers.buttons["Increment"].tap()
        XCTAssertTrue(interval.wait(for: \.label, toEqual: "06:30 → 07:45 · 75 min", timeout: 5))
        let clamp = app.buttons["Set end to start"]
        if !clamp.isHittable { interval.swipeUp() }
        clamp.tap()
        XCTAssertTrue(interval.wait(for: \.label, toEqual: "06:30 → 06:45 · 15 min", timeout: 5))
        app.navigationBars["Schedule"].buttons.firstMatch.tap()
        app.buttons["Schedule"].tap()
        XCTAssertTrue(interval.wait(for: \.label, toEqual: "01:30 → 01:45 · 15 min", timeout: 5))
        XCTAssertEqual(day.label, originalDay)
        due.tap()
        XCTAssertTrue(day.waitForNonExistence(timeout: 5))
    }

    @MainActor
    func testReminderSurvivesZoneChangeAndReopen() {
        continueAfterFailure = false
        let app = sampleApp()
        app.launch()
        defer { app.terminate() }
        app.buttons["Projects"].firstMatch.tap()
        app.buttons["Field guide"].tap()
        app.buttons["Check the proof"].tap()
        app.buttons["Schedule"].tap()
        // With Due date off the pickers are Start, End and Daily reminder.
        let reminder = app.datePickers.element(boundBy: 2)
        let minutes = app.pickerWheels.element(boundBy: 1)
        reminder.tap()
        XCTAssertTrue(minutes.waitForExistence(timeout: 5))
        minutes.adjust(toPickerWheelValue: "15")
        app.navigationBars["Schedule"].tap()
        XCTAssertTrue(minutes.waitForNonExistence(timeout: 5))
        app.buttons["London"].tap()
        reminder.tap()
        XCTAssertTrue(minutes.waitForExistence(timeout: 5))
        XCTAssertTrue((minutes.value as? String)?.hasPrefix("15") == true)
        app.navigationBars["Schedule"].tap()
        XCTAssertTrue(minutes.waitForNonExistence(timeout: 5))
        app.navigationBars["Schedule"].buttons.firstMatch.tap()
        app.buttons["Schedule"].tap()
        reminder.tap()
        XCTAssertTrue(minutes.waitForExistence(timeout: 5))
        XCTAssertTrue((minutes.value as? String)?.hasPrefix("15") == true)
    }

    @MainActor
    func testEditorDismissal() throws {
        continueAfterFailure = false
        let app = sampleApp()
        app.launch()
        defer { app.terminate() }
        app.buttons["Projects"].firstMatch.tap()
        app.buttons["Field guide"].tap()
        app.buttons["Check the proof"].tap()
        let editor = app.navigationBars["Edit task"]
        let title = app.textFields["Title"]
        app.buttons["Edit task"].tap()
        XCTAssertTrue(editor.waitForExistence(timeout: 5))
        // Test dismissal from medium independently of large-to-medium detent snapping.
        app.buttons["Sheet Grabber"].coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.5))
            .press(forDuration: 0.1, thenDragTo: app.coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.97)))
        XCTAssertTrue(editor.waitForNonExistence(timeout: 5))

        app.buttons["Edit task"].tap()
        let initial = editor.frame.minY
        app.buttons["Sheet Grabber"].swipeUp()
        XCTAssertLessThan(editor.frame.minY, initial)
        XCTAssertFalse(app.buttons["Save"].isEnabled)
        app.buttons["Cancel"].tap()
        XCTAssertTrue(editor.waitForNonExistence(timeout: 5))

        app.buttons["Edit task"].tap()
        app.steppers.buttons["Increment"].tap()
        app.buttons["Sheet Grabber"].coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.5))
            .press(forDuration: 0.1, thenDragTo: app.coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.97)))
        app.alerts.buttons["Keep editing"].tap()
        XCTAssertEqual(app.steppers.firstMatch.value as? String, "75")
        let cancel = app.buttons["Cancel"]
        XCTAssertTrue(cancel.wait(for: \.isHittable, toEqual: true, timeout: 5))
        cancel.tap()
        app.alerts.buttons["Discard"].tap()
        XCTAssertTrue(editor.waitForNonExistence(timeout: 5))

        app.buttons["Edit task"].tap()
        XCTAssertEqual(app.steppers.firstMatch.value as? String, "60")
        XCTAssertFalse(app.buttons["Save"].isEnabled)
        app.steppers.buttons["Increment"].tap()
        title.tap()
        title.typeText(" revised")
        let changed = try XCTUnwrap(title.value as? String)
        XCTAssertTrue(changed.contains("revised"))
        app.buttons["Save"].tap()
        XCTAssertTrue(editor.waitForNonExistence(timeout: 5))
        XCTAssertTrue(app.staticTexts[changed].exists)
        app.buttons["Schedule"].tap()
        XCTAssertTrue(app.staticTexts["schedule.interval"].wait(for: \.label, toEqual: "01:30 → 03:45 · 75 min", timeout: 5))
        app.navigationBars["Schedule"].buttons.firstMatch.tap()
        app.navigationBars["Task"].buttons.firstMatch.tap()
        XCTAssertTrue(app.buttons[changed].waitForExistence(timeout: 5))
    }

    @MainActor
    func testNewTaskDraftAndShare() {
        continueAfterFailure = false
        let app = sampleApp()
        app.launch()
        defer { app.terminate() }
        app.buttons["Projects"].firstMatch.tap()
        app.buttons["Field guide"].tap()
        let newTask = app.buttons["New task"]
        newTask.tap()
        let title = app.textFields["Task title"]
        title.tap()
        title.typeText("Draft")
        app.buttons["Sheet Grabber"].coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.5))
            .press(forDuration: 0.1, thenDragTo: app.coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.97)))
        XCTAssertTrue(title.waitForNonExistence(timeout: 5))
        newTask.tap()
        XCTAssertEqual(title.value as? String, "Draft")
        app.buttons["Cancel"].tap()
        app.alerts.buttons["Keep editing"].tap()
        XCTAssertEqual(title.value as? String, "Draft")
        app.buttons["Cancel"].tap()
        app.alerts.buttons["Discard"].tap()
        XCTAssertTrue(title.waitForNonExistence(timeout: 5))
        XCTAssertTrue(newTask.wait(for: \.isHittable, toEqual: true, timeout: 5))
        newTask.tap()
        XCTAssertFalse(app.buttons["Add"].isEnabled)
        app.buttons["Cancel"].tap()
        let proof = app.buttons["Check the proof"]
        proof.tap()
        XCTAssertTrue(app.buttons["Share task link"].waitForExistence(timeout: 5))
        app.buttons["Add to Favorites"].tap()
        app.tabBars.buttons["Favorites"].tap()
        proof.press(forDuration: 1)
        XCTAssertTrue(app.buttons["Share task link"].waitForExistence(timeout: 5))
    }

    // The share sheet runs the extension in a process of its own, where OahuSettled finds its field from UIKit's
    // editing notifications and not from the application. The caret is what tells: a field it did not find still shows
    // the settled text, with the caret at the end.
    @MainActor
    func testShareExtension() {
        continueAfterFailure = false
        let app = sampleApp()
        app.launch()
        defer { app.terminate() }
        app.buttons["Projects"].firstMatch.tap()
        app.buttons["Field guide"].tap()
        app.buttons["Check the proof"].tap()
        let share = app.buttons["Share task link"]
        XCTAssertTrue(share.waitForExistence(timeout: 5))
        share.tap()
        // The sheet names an extension's cell after the app that holds it.
        let cell = app.cells["ReferenceApp"].firstMatch
        // The cell exists while the sheet still slides in, and a tap then does nothing. It is hittable once the sheet
        // is in place. The first share sheet a new simulator opens takes about ten times longer than the next ones,
        // and on a slow machine the extension's own sheet can stay blank for more than 30 s while its process starts.
        XCTAssertTrue(cell.wait(for: \.isHittable, toEqual: true, timeout: 60))
        cell.tap()

        let link = app.staticTexts["share.link"]
        XCTAssertTrue(link.waitForExistence(timeout: 90))
        XCTAssertTrue(link.wait(for: \.label, toEqual: "oahu-reference://task/studio-proof", timeout: 5))

        func shows(_ field: XCUIElement, _ text: String, line: UInt = #line) {
            let shown = XCTNSPredicateExpectation(predicate: NSPredicate(format: "value == %@", text), object: field)
            XCTAssertEqual(XCTWaiter().wait(for: [shown], timeout: 5), .completed,
                           "\(String(describing: field.value))", line: line)
        }
        let note = app.descendants(matching: .any)["share.note"].firstMatch
        note.tap()
        note.typeText("Read this")
        shows(note, "Read this")

        let label = app.textFields["Label"]
        label.tap()
        label.typeText("ab1c")
        shows(label, "ABC")
        let managed = app.staticTexts["share.managed"]
        XCTAssertTrue(managed.wait(for: \.label, toEqual: "Managed: ABC", timeout: 5))
        // The simulator can drop an arrow key, in a plain TextField too. More of them than letters reach the start.
        for _ in 0..<8 { label.typeKey(.leftArrow, modifierFlags: []) }
        label.typeText("x")
        shows(label, "XABC")
        label.typeText("y")
        shows(label, "XYABC")
        XCTAssertTrue(managed.wait(for: \.label, toEqual: "Managed: XYABC", timeout: 5))

        app.buttons["Done"].tap()
        XCTAssertTrue(link.waitForNonExistence(timeout: 10))
        XCTAssertTrue(share.wait(for: \.isHittable, toEqual: true, timeout: 10))
    }

    @MainActor
    func testWorkspaceDrawer() {
        continueAfterFailure = false
        let app = sampleApp()
        app.launch()
        defer { app.terminate() }
        app.buttons["Workspace drawer"].tap()
        app.buttons["Show workspaces"].tap()
        let start = app.staticTexts["Workspaces"].coordinate(withNormalizedOffset: CGVector(dx: 0.9, dy: 0.5))
        start.press(forDuration: 0.1, thenDragTo: start.withOffset(CGVector(dx: -45, dy: 0)))
        XCTAssertTrue(app.buttons["Home"].isHittable)
        app.buttons["Home"].tap()
        app.buttons["Projects"].firstMatch.tap()
        XCTAssertTrue(app.buttons["Garden"].waitForExistence(timeout: 5))
    }

    @MainActor
    func testProjectsTabSelectedAgain() {
        continueAfterFailure = false
        let app = sampleApp()
        app.launch()
        defer { app.terminate() }
        // An iPad shows its tabs outside a tab bar.
        let tab = app.buttons["Projects"].firstMatch
        tab.tap()
        XCTAssertTrue(app.buttons["Field guide"].waitForExistence(timeout: 5))
        // Selecting the selected tab pops to the root, which in a compact split view is the sidebar.
        tab.tap()
        XCTAssertTrue(app.buttons["Field guide"].waitForExistence(timeout: 5))
        XCTAssertTrue(app.buttons["Field guide"].isHittable)
        app.buttons["Field guide"].tap()
        app.buttons["Check the proof"].tap()
        XCTAssertTrue(app.buttons["Edit task"].waitForExistence(timeout: 5))
        tab.tap()
        // The task's Back button is also named Field guide, so look for a row only the root has.
        // iOS 17 keeps the task open instead.
        let agenda = app.buttons["Agenda"]
        if agenda.waitForExistence(timeout: 5) {
            XCTAssertTrue(agenda.isHittable)
        } else {
            XCTAssertTrue(app.buttons["Edit task"].isHittable)
        }
    }

    @MainActor
    func testProjectsTabSelectedAgainDuringRename() throws {
        continueAfterFailure = false
        let app = sampleApp()
        app.launch()
        defer { app.terminate() }
        let tab = app.buttons["Projects"].firstMatch
        tab.tap()
        app.buttons["Field guide"].tap()
        app.buttons["Check the proof"].tap()
        app.buttons["Rename in place"].tap()
        let title = app.textFields["Title"]
        title.tap()
        // Return hides the keyboard, which covers the tab bar on an iPhone.
        title.typeText(" revised\n")
        // Selecting the selected tab pops to the root. An unsaved title stays on screen and asks first.
        tab.tap()
        let keep = app.alerts.buttons["Keep editing"]
        guard keep.waitForExistence(timeout: 5) else {
            // iOS 17 and 18 keep the task open and ask nothing.
            XCTAssertTrue(try XCTUnwrap(title.value as? String).contains("revised"))
            return
        }
        keep.tap()
        XCTAssertTrue(title.waitForExistence(timeout: 5))
        XCTAssertTrue(try XCTUnwrap(title.value as? String).contains("revised"))
        tab.tap()
        app.alerts.buttons["Discard"].tap()
        let agenda = app.buttons["Agenda"]
        XCTAssertTrue(agenda.waitForExistence(timeout: 5))
        XCTAssertTrue(agenda.isHittable)
        // The discarded draft no longer guards the next tab.
        app.buttons["Explore"].firstMatch.tap()
        XCTAssertTrue(app.buttons["Counter"].waitForExistence(timeout: 5))
        XCTAssertFalse(app.alerts.firstMatch.exists)
    }

    @MainActor
    func testFavoritesTabSelectedAgainDuringRename() throws {
        continueAfterFailure = false
        let app = sampleApp()
        app.launch()
        defer { app.terminate() }
        app.buttons["Projects"].firstMatch.tap()
        app.buttons["Field guide"].tap()
        app.buttons["Check the proof"].tap()
        app.buttons["Add to Favorites"].tap()
        let tab = app.buttons["Favorites"].firstMatch
        tab.tap()
        app.buttons["Check the proof"].tap()
        app.buttons["Rename in place"].tap()
        let title = app.textFields["Title"]
        title.tap()
        // Return hides the keyboard, which covers the tab bar on an iPhone.
        title.typeText(" revised\n")
        // The Favorites stack pops to its root as the Projects stack does, and asks first in the same way.
        tab.tap()
        let keep = app.alerts.buttons["Keep editing"]
        guard keep.waitForExistence(timeout: 5) else {
            // iOS 17 keeps the task open and asks nothing.
            XCTAssertTrue(try XCTUnwrap(title.value as? String).contains("revised"))
            return
        }
        keep.tap()
        XCTAssertTrue(title.waitForExistence(timeout: 5))
        XCTAssertTrue(try XCTUnwrap(title.value as? String).contains("revised"))
        tab.tap()
        // A tap while the alert is still appearing is ignored.
        let discard = app.alerts.buttons["Discard"]
        XCTAssertTrue(discard.wait(for: \.isHittable, toEqual: true, timeout: 5))
        discard.tap()
        XCTAssertTrue(app.staticTexts["favorites.count"].waitForExistence(timeout: 5))
        XCTAssertFalse(title.exists)
        // The discarded draft no longer guards the next tab.
        app.buttons["Explore"].firstMatch.tap()
        XCTAssertTrue(app.buttons["Counter"].waitForExistence(timeout: 5))
        XCTAssertFalse(app.alerts.firstMatch.exists)
    }

    @MainActor
    func testWorkspaceChangeWithFavoriteOpen() {
        continueAfterFailure = false
        let app = sampleApp()
        app.launch()
        defer { app.terminate() }
        app.buttons["Projects"].firstMatch.tap()
        app.buttons["Field guide"].tap()
        app.buttons["Check the proof"].tap()
        app.buttons["Add to Favorites"].tap()
        let favorites = app.buttons["Favorites"].firstMatch
        favorites.tap()
        app.buttons["Check the proof"].tap()
        XCTAssertTrue(app.buttons["Rename in place"].waitForExistence(timeout: 5))
        app.buttons["Explore"].firstMatch.tap()
        app.buttons["Workspace drawer"].tap()
        app.buttons["Show workspaces"].tap()
        app.buttons["Home"].tap()
        // iOS 17 and 18 stop the app here if the change replaced the stack with the task open.
        favorites.tap()
        XCTAssertTrue(app.staticTexts["No favorites"].waitForExistence(timeout: 5))
        XCTAssertFalse(app.buttons["Rename in place"].exists)
        // The first workspace comes back at its grid, and its task still opens.
        app.buttons["Explore"].firstMatch.tap()
        app.buttons["Show workspaces"].tap()
        app.buttons["Studio"].tap()
        favorites.tap()
        XCTAssertTrue(app.staticTexts["favorites.count"].waitForExistence(timeout: 5))
        app.buttons["Check the proof"].tap()
        XCTAssertTrue(app.buttons["Rename in place"].waitForExistence(timeout: 5))
    }

    @MainActor
    func testNativeFilters() {
        continueAfterFailure = false
        let app = sampleApp()
        app.launch()
        defer { app.terminate() }
        app.buttons["Projects"].firstMatch.tap()
        app.buttons["Field guide"].tap()
        app.buttons["Filters"].tap()
        app.switches["Favorites only"].switches.firstMatch.tap()
        app.buttons["Cancel"].tap()
        XCTAssertTrue(app.buttons["Check the proof"].waitForExistence(timeout: 5))
        app.buttons["Filters"].tap()
        app.switches["Favorites only"].switches.firstMatch.tap()
        app.buttons["Done"].tap()
        XCTAssertTrue(app.staticTexts["No matching tasks"].waitForExistence(timeout: 5))
        app.buttons["Filters"].tap()
        app.switches["Favorites only"].switches.firstMatch.tap()
        app.buttons["Done"].tap()
        XCTAssertTrue(app.buttons["Check the proof"].waitForExistence(timeout: 5))
    }

    @MainActor
    func testDependentControls() throws {
        continueAfterFailure = false
        let app = sampleApp()
        app.launch()
        defer { app.terminate() }
        app.buttons["Dependent controls"].tap()
        let toggle = app.switches["Alerts"].switches.firstMatch
        let summary = app.staticTexts["controls.summary"]
        toggle.tap()
        XCTAssertEqual(toggle.value as? String, "0")
        XCTAssertEqual(summary.label, "Alerts off")
        app.buttons["Allow alerts"].tap()
        toggle.tap()
        XCTAssertTrue(summary.wait(for: \.label, toEqual: "Daily · 50% · 1x", timeout: 5))
        app.buttons["Weekly"].tap()
        app.steppers.buttons["Increment"].tap()
        let slider = app.sliders["Volume"]
        slider.adjust(toNormalizedSliderPosition: 0.73)
        let value = try XCTUnwrap(slider.value as? String)
        let level = try XCTUnwrap(Int(value.prefix(while: { $0.isNumber })))
        XCTAssertGreaterThan(level, 50)
        XCTAssertEqual(level % 5, 0)
        XCTAssertEqual(summary.label, "Weekly · \(level)% · 2x")
        app.buttons["Lower maximum to 30%"].tap()
        XCTAssertTrue(summary.wait(for: \.label, toEqual: "Weekly · 30% · 2x", timeout: 5))
        XCTAssertEqual(slider.value as? String, "30 percent")
        app.buttons["Reset"].tap()
        XCTAssertFalse(slider.exists)
        XCTAssertEqual(summary.label, "Alerts off")
        app.buttons["Allow alerts"].tap()
        toggle.tap()
        XCTAssertTrue(summary.wait(for: \.label, toEqual: "Daily · 50% · 1x", timeout: 5))
        XCTAssertTrue(app.buttons["Lower maximum to 30%"].isEnabled)
        XCTAssertEqual(slider.value as? String, "50 percent")
    }

    // A simulator starts its drag service, druid, at the first drag. Holding druid stopped for 3 s or more during a
    // drag made the row drop back with no onMove, or made SwiftUI report another move. Whether that is what fails on
    // hosted simulators is not known. This press starts druid in a launch that is then thrown away: sampleApp keeps
    // its tasks in memory, so quitting undoes whatever a lost press did to the list. Nothing waits for druid. The
    // next launch and the steps before the drag are all the time it gets, and a druid that is still stalled then
    // loses that drag too. After this, no test makes a first drag while druid starts.
    @MainActor
    private func startDragService(in app: XCUIApplication) {
        app.launch()
        app.tabBars.buttons["Projects"].tap()
        app.buttons["Field guide"].tap()
        app.buttons["Edit"].tap()
        app.buttons.matching(NSPredicate(format: "label BEGINSWITH %@", "Reorder")).firstMatch.press(forDuration: 1)
        app.terminate()
    }

    @MainActor
    func testMoveOpenTaskAndDeleteSelection() {
        continueAfterFailure = false
        let app = sampleApp()
        startDragService(in: app)
        app.launch()
        defer { app.terminate() }
        app.tabBars.buttons["Projects"].tap()
        app.buttons["Field guide"].tap()
        app.buttons["Check the proof"].tap()
        app.buttons["Add to Favorites"].tap()
        app.navigationBars["Task"].buttons.firstMatch.tap()
        app.tabBars.buttons["Favorites"].tap()
        app.buttons["Check the proof"].tap()
        app.tabBars.buttons["Projects"].tap()
        app.buttons["Edit"].tap()

        let proof = app.buttons["Check the proof"]
        let review = app.buttons["Review illustrations"]
        // Older iOS versions label every handle "Reorder". Newer ones append the task title.
        let handles = app.buttons.matching(NSPredicate(format: "label BEGINSWITH %@", "Reorder"))
        XCTAssertEqual(handles.count, 3)
        // The move below is judged by where the proof ends, so the rows have to start in the example's order.
        let update = app.buttons["Update references"]
        XCTAssertLessThan(proof.frame.minY, review.frame.minY)
        XCTAssertLessThan(review.frame.minY, update.frame.minY)
        let target = handles.element(boundBy: 2).coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.9))
        // If the app stalls until the finger has lifted, the row drops back where it was and SwiftUI never calls
        // onMove. The hold at the target gives a slow app time to follow the drag first.
        handles.element(boundBy: 0).coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.5))
            .press(forDuration: 0.5, thenDragTo: target, withVelocity: .slow, thenHoldForDuration: 2)
        // The rows' frames are read one after the other, so while the list settles the first can be from before the
        // move and the second from after it. Read both again until they agree on the new order.
        let deadline = ContinuousClock.now + .seconds(5)
        while proof.frame.minY <= update.frame.minY, ContinuousClock.now < deadline {
            Thread.sleep(forTimeInterval: 0.1)
        }
        XCTAssertGreaterThan(proof.frame.minY, update.frame.minY)
        app.buttons["Done"].tap()

        review.tap()
        app.buttons["Add to Favorites"].tap()
        app.navigationBars["Task"].buttons.firstMatch.tap()
        app.tabBars.buttons["Favorites"].tap()
        XCTAssertTrue(app.staticTexts["Check the proof"].waitForExistence(timeout: 5))
        app.tabBars.buttons["Projects"].tap()
        app.buttons["Edit"].tap()
        // Tap the native selection circles alongside the disabled navigation links.
        for row in [proof, review] {
            row.coordinate(withNormalizedOffset: CGVector(dx: 0.06, dy: 0.5)).tap()
        }
        XCTAssertTrue(app.buttons["Delete selected"].isEnabled)
        app.buttons["Delete selected"].tap()
        XCTAssertTrue(proof.waitForNonExistence(timeout: 5))
        XCTAssertFalse(review.exists)
        XCTAssertTrue(app.buttons["Update references"].exists)
        app.tabBars.buttons["Favorites"].tap()
        XCTAssertTrue(app.staticTexts["Task deleted"].waitForExistence(timeout: 5))
        app.navigationBars["Task"].buttons.firstMatch.tap()
        XCTAssertTrue(app.staticTexts["No favorites"].waitForExistence(timeout: 5))

        app.tabBars.buttons["Projects"].tap()
        app.buttons["Undo Delete"].tap()
        XCTAssertTrue(proof.waitForExistence(timeout: 5))
        XCTAssertLessThan(review.frame.minY, app.buttons["Update references"].frame.minY)
        XCTAssertGreaterThan(proof.frame.minY, app.buttons["Update references"].frame.minY)
        app.tabBars.buttons["Favorites"].tap()
        XCTAssertTrue(app.staticTexts["favorites.count"].wait(for: \.label, toEqual: "2 favorites", timeout: 5))
        proof.tap()
        XCTAssertTrue(app.buttons["Remove from Favorites"].waitForExistence(timeout: 5))
        app.buttons["Remove from Favorites"].tap()
        XCTAssertTrue(app.buttons["Add to Favorites"].waitForExistence(timeout: 5))
    }

    @MainActor
    func testSearchAndSwipeDelete() {
        continueAfterFailure = false
        let app = sampleApp()
        app.launch()
        defer { app.terminate() }
        app.tabBars.buttons["Projects"].tap()
        app.buttons["Field guide"].tap()
        app.buttons["New task"].tap()
        let title = app.textFields["Task title"]
        title.tap()
        title.typeText("Print copies")
        app.buttons["Add"].tap()
        let added = app.buttons["Print copies"]
        XCTAssertTrue(added.waitForExistence(timeout: 5))
        let search = app.searchFields.firstMatch
        search.tap()
        search.typeText("copies")
        XCTAssertTrue(app.buttons["Check the proof"].waitForNonExistence(timeout: 5))
        added.swipeLeft()
        if app.buttons["Delete"].exists { app.buttons["Delete"].tap() }
        XCTAssertTrue(app.staticTexts["No matching tasks"].waitForExistence(timeout: 5))
        search.buttons.firstMatch.tap()
        XCTAssertTrue(app.buttons["Check the proof"].waitForExistence(timeout: 5))
        XCTAssertFalse(added.exists)
    }

    @MainActor
    func testInboxRefreshOrderRetryAndImport() {
        continueAfterFailure = false
        let app = sampleApp()
        app.launch()
        defer { app.terminate() }
        app.tabBars.buttons["Projects"].tap()
        app.buttons["Task inbox"].tap()
        let count = app.staticTexts["inbox.completions"]
        let hold = app.buttons["Hold next reply"]
        let returns = app.staticTexts["inbox.heldReturns"]
        hold.tap()
        XCTAssertTrue(app.staticTexts["Refreshing inbox"].waitForExistence(timeout: 5))
        app.buttons["Refresh inbox"].tap()
        let second = app.staticTexts["Review delivery 2"]
        XCTAssertTrue(second.waitForExistence(timeout: 5))
        // Delivery 2 published a success, but the first invocation is still suspended.
        XCTAssertTrue(count.wait(for: \.label, toEqual: "Completed refreshes: 1", timeout: 5))
        XCTAssertEqual(returns.label, "Held calls returned: 0")
        app.buttons["Release reply"].tap()
        // A superseded call emits no event. Its own await must still resume.
        XCTAssertTrue(returns.wait(for: \.label, toEqual: "Held calls returned: 1", timeout: 5))
        XCTAssertTrue(hold.waitForExistence(timeout: 5))
        XCTAssertTrue(second.exists)
        XCTAssertEqual(count.label, "Completed refreshes: 1")

        app.buttons["Simulate offline"].tap()
        XCTAssertTrue(app.staticTexts["Inbox is offline."].waitForExistence(timeout: 5))
        XCTAssertTrue(second.exists)
        XCTAssertEqual(count.label, "Completed refreshes: 1")
        app.buttons["Retry"].tap()
        XCTAssertTrue(count.wait(for: \.label, toEqual: "Completed refreshes: 2", timeout: 5))
        XCTAssertFalse(app.staticTexts["Inbox is offline."].exists)
        XCTAssertTrue(app.staticTexts["Review delivery 4"].exists)
        app.buttons["Add to project"].tap()
        app.navigationBars["Task inbox"].buttons.firstMatch.tap()
        app.buttons["Field guide"].tap()
        XCTAssertTrue(app.buttons["Review delivery 4"].waitForExistence(timeout: 5))
    }

    @MainActor
    func testInboxPullCancelAndDismiss() {
        continueAfterFailure = false
        let app = sampleApp()
        app.launch()
        defer { app.terminate() }
        app.tabBars.buttons["Projects"].tap()
        app.buttons["Task inbox"].tap()
        let count = app.staticTexts["inbox.completions"]
        let hold = app.buttons["Hold next reply"]
        let returns = app.staticTexts["inbox.heldReturns"]
        let first = app.staticTexts["Review delivery 1"]
        let start = app.staticTexts["Pull down to fetch a task."].coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.5))
        start.press(forDuration: 0.1, thenDragTo: start.withOffset(CGVector(dx: 0, dy: 460)),
                    withVelocity: .default, thenHoldForDuration: 0.4)
        XCTAssertTrue(first.waitForExistence(timeout: 5))
        XCTAssertTrue(count.wait(for: \.label, toEqual: "Completed refreshes: 1", timeout: 5))
        hold.tap()
        app.buttons["Cancel"].tap()
        XCTAssertTrue(returns.wait(for: \.label, toEqual: "Held calls returned: 1", timeout: 5))
        XCTAssertTrue(hold.waitForExistence(timeout: 5))
        XCTAssertTrue(first.exists)
        XCTAssertEqual(count.label, "Completed refreshes: 1")

        // Switching tabs hides this placement but keeps its navigation history.
        hold.tap()
        XCTAssertTrue(app.buttons["Release reply"].waitForExistence(timeout: 5))
        app.tabBars.buttons["Favorites"].tap()
        app.tabBars.buttons["Projects"].tap()
        XCTAssertTrue(hold.waitForExistence(timeout: 5))
        XCTAssertTrue(first.exists)
        XCTAssertEqual(count.label, "Completed refreshes: 1")

        hold.tap()
        XCTAssertTrue(app.buttons["Release reply"].waitForExistence(timeout: 5))
        app.navigationBars["Task inbox"].buttons.firstMatch.tap()
        app.buttons["Task inbox"].tap()
        XCTAssertTrue(hold.waitForExistence(timeout: 5))
        XCTAssertFalse(app.buttons["Cancel"].exists)
        XCTAssertTrue(first.exists)
        XCTAssertEqual(count.label, "Completed refreshes: 0")
        XCTAssertEqual(returns.label, "Held calls returned: 0")
        app.buttons["Refresh inbox"].tap()
        XCTAssertTrue(count.wait(for: \.label, toEqual: "Completed refreshes: 1", timeout: 5))
    }

    @MainActor
    func testExistingSettingsModel() {
        continueAfterFailure = false
        let app = sampleApp()
        app.launch()
        defer { app.terminate() }
        app.buttons["Digest settings"].tap()
        let daily = app.switches["Daily digest"].switches.firstMatch
        let save = app.buttons["Save frequency"]
        XCTAssertTrue(app.staticTexts["Saved weekly digest"].waitForExistence(timeout: 5))
        XCTAssertFalse(save.isEnabled)
        daily.tap()
        XCTAssertTrue(save.isEnabled)
        save.tap()
        XCTAssertTrue(app.staticTexts["Saved daily digest"].waitForExistence(timeout: 5))
        XCTAssertFalse(save.isEnabled)

        app.buttons["Apply preset"].tap()
        XCTAssertEqual(daily.value as? String, "0")
        XCTAssertTrue(save.isEnabled)
        XCTAssertTrue(app.staticTexts["Work phone"].waitForExistence(timeout: 5))
        XCTAssertTrue(app.staticTexts["Desktop"].exists)
        XCTAssertFalse(app.staticTexts["Tablet"].exists)
        XCTAssertFalse(app.staticTexts["Personal phone"].exists)

        app.buttons["Update previous devices"].tap()
        let previous = app.staticTexts["digest.previous"]
        XCTAssertTrue(previous.wait(for: \.label, toEqual: "Previous: Old phone, Tablet, Old watch", timeout: 5))
        XCTAssertTrue(app.staticTexts["Work phone"].exists)
        XCTAssertFalse(app.staticTexts["Old phone"].exists)
        XCTAssertFalse(app.staticTexts["Old watch"].exists)

        app.buttons["Update current devices"].tap()
        XCTAssertTrue(app.staticTexts["New watch"].waitForExistence(timeout: 5))
        XCTAssertTrue(app.staticTexts["New phone"].exists)
        XCTAssertFalse(app.staticTexts["Work phone"].exists)
        XCTAssertEqual(previous.label, "Previous: Old phone, Tablet, Old watch")
        save.tap()
        XCTAssertTrue(app.staticTexts["Saved weekly digest"].waitForExistence(timeout: 5))
        XCTAssertFalse(save.isEnabled)
    }

    @MainActor
    func testTaskLinksAndBack() throws {
        continueAfterFailure = false
        let app = sampleApp()
        let proof = try XCTUnwrap(URL(string: "oahu-reference://task/studio-proof"))
        let garden = try XCTUnwrap(URL(string: "oahu-reference://task/home-seedlings"))
        // Created tasks use 32 hex digits. This valid, unseeded key cannot be generated.
        let missing = try XCTUnwrap(URL(string: "oahu-reference://task/studio-missingfixture"))
        app.terminate()
        app.open(missing)
        XCTAssertTrue(app.staticTexts["Task unavailable"].waitForExistence(timeout: 10))
        // A cold system URL launch can ignore XCTest's launch environment.
        // Start the mutating part with an isolated gallery.
        app.terminate()
        app.launch()
        app.open(proof)
        defer { app.terminate() }
        XCTAssertTrue(app.staticTexts["Check the proof"].waitForExistence(timeout: 10))
        app.buttons["Add to Favorites"].tap()
        app.buttons["Rename in place"].tap()
        let title = app.textFields["Title"]
        title.tap()
        title.typeText(" revised")
        app.navigationBars["Rename task"].buttons["Back"].tap()
        app.alerts.buttons["Keep editing"].tap()
        XCTAssertTrue(try XCTUnwrap(title.value as? String).contains("revised"))

        if app.buttons["Hide Sidebar"].exists {
            app.buttons["Home"].tap()
            app.alerts.buttons["Keep editing"].tap()
            XCTAssertTrue(app.buttons["Studio"].isSelected)
            XCTAssertTrue(try XCTUnwrap(title.value as? String).contains("revised"))
        }

        app.open(garden)
        app.alerts.buttons["Keep editing"].tap()
        XCTAssertTrue(try XCTUnwrap(title.value as? String).contains("revised"))
        app.open(garden)
        app.alerts.buttons["Discard"].tap()
        XCTAssertTrue(app.staticTexts["Choose seedlings"].waitForExistence(timeout: 5))
        app.navigationBars["Task"].buttons.firstMatch.tap()
        XCTAssertTrue(app.navigationBars["Garden"].waitForExistence(timeout: 5))
        app.open(proof)
        XCTAssertTrue(app.buttons["Remove from Favorites"].waitForExistence(timeout: 5))
        XCTAssertTrue(app.staticTexts["Check the proof"].exists)
        app.open(proof)
        XCTAssertTrue(app.buttons["Remove from Favorites"].waitForExistence(timeout: 5))
        app.navigationBars["Task"].buttons.firstMatch.tap()
        XCTAssertTrue(app.navigationBars["Field guide"].waitForExistence(timeout: 5))
    }

    @MainActor
    func testTaskLinkDuringSheetAndAfterDeletion() throws {
        continueAfterFailure = false
        let app = sampleApp()
        let proof = try XCTUnwrap(URL(string: "oahu-reference://task/studio-proof"))
        let garden = try XCTUnwrap(URL(string: "oahu-reference://task/home-seedlings"))
        app.launch()
        defer { app.terminate() }
        app.open(proof)
        XCTAssertTrue(app.staticTexts["Check the proof"].waitForExistence(timeout: 10))
        // Opening each URL can wait for animations. Check sequential links and Back here.
        // CheckNavigation.swift holds the dismissal completion until after the second link.
        app.buttons["Edit task"].tap()
        XCTAssertTrue(app.steppers.firstMatch.waitForExistence(timeout: 5))
        app.open(proof)
        app.open(garden)
        XCTAssertTrue(app.staticTexts["Choose seedlings"].waitForExistence(timeout: 5))
        app.navigationBars["Task"].buttons.firstMatch.tap()
        XCTAssertTrue(app.navigationBars["Garden"].waitForExistence(timeout: 5))

        app.open(proof)
        XCTAssertTrue(app.staticTexts["Check the proof"].waitForExistence(timeout: 5))
        app.buttons["Edit task"].tap()
        app.steppers.buttons["Increment"].tap()
        app.open(garden)
        app.alerts.buttons["Keep editing"].tap()
        XCTAssertEqual(app.steppers.firstMatch.value as? String, "75")
        app.open(garden)
        app.alerts.buttons["Discard"].tap()
        XCTAssertTrue(app.staticTexts["Choose seedlings"].waitForExistence(timeout: 5))

        app.open(proof)
        XCTAssertTrue(app.staticTexts["Check the proof"].waitForExistence(timeout: 5))
        app.navigationBars["Task"].buttons.firstMatch.tap()
        let row = app.buttons["Check the proof"]
        row.swipeLeft()
        if app.buttons["Delete"].exists { app.buttons["Delete"].tap() }
        XCTAssertTrue(row.waitForNonExistence(timeout: 5))
        app.buttons["New task"].tap()
        let title = app.textFields["Task title"]
        title.tap()
        title.typeText("Check the proof")
        app.buttons["Add"].tap()
        XCTAssertTrue(row.waitForExistence(timeout: 5))
        app.open(proof)
        XCTAssertTrue(app.staticTexts["Task unavailable"].waitForExistence(timeout: 5))
        XCTAssertFalse(app.buttons["Edit task"].exists)
        app.navigationBars["Task"].buttons.firstMatch.tap()
        row.tap()
        XCTAssertTrue(app.buttons["Edit task"].waitForExistence(timeout: 5))
    }

    @MainActor
    func testPlannerJourney() throws {
        continueAfterFailure = false
        let app = sampleApp()
        app.launch()
        defer { app.terminate() }
        let projects = app.tabBars.buttons["Projects"]
        let favorites = app.tabBars.buttons["Favorites"]
        let title = app.textFields["Title"]
        let heading = app.navigationBars["Edit task"]
        let interval = app.staticTexts["schedule.interval"]

        projects.tap()
        app.buttons["Field guide"].tap()
        app.buttons["New task"].tap()
        let newTitle = app.textFields["Task title"]
        newTitle.tap()
        newTitle.typeText("Night walk")
        app.buttons["Add"].tap()
        app.buttons["Night walk"].tap()
        app.buttons["Schedule"].tap()
        app.steppers.buttons["Increment"].tap()
        XCTAssertTrue(interval.wait(for: \.label, toEqual: "01:30 → 03:45 · 75 min", timeout: 5))
        app.navigationBars["Schedule"].buttons.firstMatch.tap()

        // Fail the first write. The saved title and duration must both survive.
        app.buttons["Edit task"].tap()
        app.buttons["Sheet Grabber"].swipeUp()
        app.steppers.buttons["Increment"].tap()
        app.switches["Fail next save"].switches.firstMatch.tap()
        title.tap()
        title.typeText(" outside")
        let draft = try XCTUnwrap(title.value as? String)
        XCTAssertTrue(draft.contains("outside"))
        app.buttons["Save"].tap()
        let saved = app.staticTexts["editor.saved"]
        XCTAssertTrue(saved.wait(for: \.label, toEqual: "Saved: Night walk · 75 min", timeout: 5))
        XCTAssertEqual(title.value as? String, draft)
        XCTAssertEqual(app.steppers.firstMatch.value as? String, "90")
        app.buttons["Retry"].tap()
        XCTAssertTrue(heading.waitForNonExistence(timeout: 5))
        XCTAssertTrue(app.staticTexts[draft].waitForExistence(timeout: 5))

        app.buttons["Add to Favorites"].tap()
        favorites.tap()
        XCTAssertTrue(app.staticTexts["favorites.count"].wait(for: \.label, toEqual: "1 favorite", timeout: 5))
        app.buttons[draft].tap()
        app.buttons["Schedule"].tap()
        XCTAssertTrue(interval.wait(for: \.label, toEqual: "01:30 → 04:00 · 90 min", timeout: 5))
        app.navigationBars["Schedule"].buttons.firstMatch.tap()

        // Rename from Favorites while Projects still has its own visit to this task.
        app.buttons["Rename in place"].tap()
        title.tap()
        title.typeText(" today")
        let renamed = try XCTUnwrap(title.value as? String)
        XCTAssertTrue(renamed.contains("today"))
        app.buttons["Save title"].tap()
        XCTAssertTrue(app.staticTexts[renamed].waitForExistence(timeout: 5))
        projects.tap()
        XCTAssertTrue(app.staticTexts[renamed].waitForExistence(timeout: 5))
        XCTAssertTrue(app.buttons["Remove from Favorites"].exists)
        app.navigationBars["Task"].buttons.firstMatch.tap()
        let row = app.buttons[renamed]
        XCTAssertTrue(row.waitForExistence(timeout: 5))
        XCTAssertFalse(app.buttons[draft].exists)

        // The new task is the last row. Filter to keep it visible on compact screens.
        app.buttons["Filters"].tap()
        app.switches["Favorites only"].switches.firstMatch.tap()
        app.buttons["Done"].tap()
        XCTAssertTrue(row.wait(for: \.isHittable, toEqual: true, timeout: 5))
        row.swipeLeft()
        if app.buttons["Delete"].exists { app.buttons["Delete"].tap() }
        XCTAssertTrue(row.waitForNonExistence(timeout: 5))
        favorites.tap()
        XCTAssertTrue(app.staticTexts["Task deleted"].waitForExistence(timeout: 5))
        XCTAssertFalse(app.buttons["Edit task"].exists)
        app.navigationBars["Task"].buttons.firstMatch.tap()
        XCTAssertTrue(app.staticTexts["No favorites"].waitForExistence(timeout: 5))
    }
}
