import XCTest

/// The History screen opens from Settings › Telescope. The simulated star is never logged, so it is empty.
final class HistoryUITests: XCTestCase {
    override func setUp() {
        continueAfterFailure = false
    }

    @MainActor
    func testHistoryShowsEmptyState() throws {
        let app = XCUIApplication()
        app.launchArguments = ["-uiTestReset", "-appRole", "scopeCamera", "-observingMode", "night", "-useSimulatedStar", "YES"]
        app.launch()

        let settings = app.buttons["Settings"]
        XCTAssertTrue(settings.waitForExistence(timeout: 30))
        settings.tap()
        let history = app.buttons["History"]
        XCTAssertTrue(history.waitForExistence(timeout: 5))
        history.tap()
        XCTAssertTrue(app.navigationBars["History"].waitForExistence(timeout: 5))
        let empty = app.staticTexts.matching(NSPredicate(format: "label BEGINSWITH 'No sessions yet.'")).firstMatch
        XCTAssertTrue(empty.waitForExistence(timeout: 10), "An unused telescope has no history")
    }
}
